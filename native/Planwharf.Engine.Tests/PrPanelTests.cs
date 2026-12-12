// Port of the module-alone cases in engine/pr-panel.test.cjs.
using System.Globalization;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class PrPanelTests
{
    [Theory]
    [InlineData("part-2", "MERGED", "2026-12-11T12:00:00Z", "MERGED")]
    [InlineData("part-2", "merged", "2026-12-11T12:00:00Z", "MERGED")]
    [InlineData("other", "MERGED", "2026-12-11T12:00:00Z", "MISSING")]
    [InlineData("part-2", "MERGED", "", "MISSING")]
    [InlineData("part-2", "MERGED", "invalid", "MISSING")]
    [InlineData("part-2", "CLOSED", "2026-12-11T12:00:00Z", "MISSING")]
    [InlineData("part-2", "CLOSED", "", "CLOSED")]
    [InlineData("part-2", "OPEN", "", "OPEN")]
    public async Task Branch_reader_requires_explicit_merge_evidence(string branch, string state, string mergedAt, string expected)
    {
        var folder = ScenarioParityTests.RealRootForTests(Path.GetTempPath());
        var calls = new List<string[]>();
        var result = await PrPanel.ReadBranchPullRequestAsync(folder, "part-2", (cwd, command, args) =>
        {
            Assert.Equal(folder, cwd);
            Assert.Equal("gh", command);
            calls.Add(args);
            return Task.FromResult(new PrCommandResult(0, new JsonArray(new JsonObject
                { ["headRefName"] = branch, ["state"] = state, ["mergedAt"] = mergedAt }).ToJsonString()));
        });
        Assert.Equal(expected, result.State);
        Assert.Equal(expected == "MERGED", result.Merged);
        Assert.Equal(expected == "CLOSED", result.ClosedWithoutMerge);
        foreach (var query in new[] { "merged", "closed", "open" })
            Assert.Contains(calls, args => args.SequenceEqual(["pr", "list", "--state", query, "--limit", "200", "--json", "headRefName,state,mergedAt"]));
    }

    [Theory]
    [InlineData(1, "", "spawn gh ENOENT")]
    [InlineData(1, "", "auth required")]
    [InlineData(0, "{broken", "")]
    [InlineData(0, "{}", "")]
    [InlineData(0, "null", "")]
    [InlineData(0, "", "")]
    [InlineData(0, "   ", "")]
    public async Task Branch_reader_never_interprets_failed_reads_as_closed(int code, string stdout, string stderr)
    {
        var folder = ScenarioParityTests.RealRootForTests(Path.GetTempPath());
        var result = await PrPanel.ReadBranchPullRequestAsync(folder, "part-2",
            (_, _, _) => Task.FromResult(new PrCommandResult(code, stdout, stderr)));
        Assert.False(result.Readable);
        Assert.False(result.Merged);
        Assert.False(result.ClosedWithoutMerge);
        Assert.False((await PrPanel.ReadBranchPullRequestAsync(null, "part-2")).Readable);
        Assert.False((await PrPanel.ReadBranchPullRequestAsync(folder, "")).Readable);
        Assert.False((await PrPanel.ReadBranchPullRequestAsync(folder, "part-2",
            (_, _, _) => throw new IOException())).Readable);
    }

    [Fact]
    public async Task Branch_reader_requires_string_mergedAt_and_prefers_merged_over_open_and_closed()
    {
        var folder = ScenarioParityTests.RealRootForTests(Path.GetTempPath());
        var nonStringMergedAt = await PrPanel.ReadBranchPullRequestAsync(folder, "part-2",
            (_, _, args) => Task.FromResult(new PrCommandResult(0, args[Array.IndexOf(args, "--state") + 1] == "merged"
                ? """[{"headRefName":"part-2","state":"MERGED","mergedAt":12.11}]"""
                : "[]")));
        Assert.Equal("MISSING", nonStringMergedAt.State);
        Assert.False(nonStringMergedAt.Merged);

        var mergedAndOpen = await PrPanel.ReadBranchPullRequestAsync(folder, "part-2",
            (_, _, args) => Task.FromResult(new PrCommandResult(0, args[Array.IndexOf(args, "--state") + 1] switch
            {
                "merged" => """[{"headRefName":"part-2","state":"MERGED","mergedAt":"2026-12-11T12:00:00Z"}]""",
                "open" => """[{"headRefName":"part-2","state":"OPEN","mergedAt":null}]""",
                _ => """[{"headRefName":"part-2","state":"CLOSED","mergedAt":null}]"""
            })));
        Assert.Equal("MERGED", mergedAndOpen.State);
        Assert.True(mergedAndOpen.Merged);
        Assert.Equal("2026-12-11T12:00:00.000Z", mergedAndOpen.MergedAt);
    }

    [Theory]
    [InlineData(false, "MERGED")]
    [InlineData(true, "UNKNOWN")]
    public async Task Branch_reader_prioritizes_merge_evidence_and_requires_readable_history(bool failMerged, string expected)
    {
        var result = await PrPanel.ReadBranchPullRequestAsync(ScenarioParityTests.RealRootForTests(Path.GetTempPath()), "part-2",
            (_, _, args) =>
            {
                var state = args[Array.IndexOf(args, "--state") + 1];
                if (state == "merged" && failMerged) return Task.FromResult(new PrCommandResult(1, "", "auth required"));
                return Task.FromResult(new PrCommandResult(0, state == "merged"
                    ? """[{"headRefName":"part-2","state":"MERGED","mergedAt":"2026-12-11T12:00:00Z"}]"""
                    : """[{"headRefName":"part-2","state":"CLOSED","mergedAt":null}]"""));
            });
        Assert.Equal(expected, result.State);
        if (!failMerged) Assert.Equal("2026-12-11T12:00:00.000Z", result.MergedAt);
        Assert.False(result.ClosedWithoutMerge);
    }

    [Fact]
    public async Task Branch_reader_waits_when_a_closed_pull_request_was_replaced_by_an_open_one()
    {
        var result = await PrPanel.ReadBranchPullRequestAsync(ScenarioParityTests.RealRootForTests(Path.GetTempPath()), "part-2",
            (_, _, args) => Task.FromResult(new PrCommandResult(0, args[Array.IndexOf(args, "--state") + 1] switch
            {
                "closed" => """[{"headRefName":"part-2","state":"CLOSED","mergedAt":null}]""",
                "open" => """[{"headRefName":"part-2","state":"OPEN","mergedAt":null}]""",
                _ => "[]",
            })));
        Assert.Equal("OPEN", result.State);
        Assert.False(result.ClosedWithoutMerge);
        Assert.False(result.Merged);
    }

    static readonly long Now = DateTimeOffset.Parse("2026-11-21T12:00:00Z", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUnixTimeMilliseconds();
    static string Day(int n) => DateTimeOffset.FromUnixTimeMilliseconds(Now - n * 24L * 60 * 60 * 1000).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    static JsonNode JsonNull() => JsonNode.Parse("null")!;

    static JsonObject Pr(int number) => new()
    {
        ["number"] = number, ["title"] = "Work " + number, ["headRefName"] = "feat/" + number,
        ["url"] = "https://github.com/acme/app/pull/" + number, ["state"] = "OPEN",
        ["createdAt"] = Day(2), ["updatedAt"] = Day(1), ["mergedAt"] = JsonNull(), ["closedAt"] = JsonNull(),
        ["mergeable"] = "MERGEABLE", ["statusCheckRollup"] = new JsonArray(),
        ["author"] = new JsonObject { ["login"] = "octocat" }, ["body"] = ""
    };

    static JsonObject Check(string name, string conclusion = "", string? status = null) => new()
    {
        ["name"] = name, ["conclusion"] = conclusion,
        ["status"] = status ?? (conclusion.Length > 0 ? "COMPLETED" : "IN_PROGRESS")
    };

    static string OpenJson { get; } = BuildOpen();
    static string MergedJson { get; } = BuildMerged();
    static string ClosedJson { get; } = BuildClosed();
    static string RunsJson { get; } = new JsonArray
    {
        Run("build", "failure", 1), Run("build", "failure", 2), Run("test", "failure", 3),
        Run("build", "success", 1), Run("lint", "failure", 45)
    }.ToJsonString();

    static JsonObject Run(string name, string conclusion, int day) => new() { ["name"] = name, ["conclusion"] = conclusion, ["createdAt"] = Day(day) };

    static string BuildOpen()
    {
        var conflicting = Pr(12);
        conflicting["mergeable"] = "CONFLICTING";
        conflicting["statusCheckRollup"] = new JsonArray { Check("build", "FAILURE"), Check("lint", "", "IN_PROGRESS") };
        conflicting["updatedAt"] = Day(0);
        var own = Pr(11);
        own["statusCheckRollup"] = new JsonArray { Check("build", "SUCCESS"), Check("test", "SKIPPED") };
        own["body"] = "Opened by Planwharf from the push button.";
        var plain = Pr(9);
        plain["statusCheckRollup"] = new JsonArray { Check("build", "SUCCESS") };
        return new JsonArray { conflicting, own, plain }.ToJsonString();
    }

    static string BuildMerged()
    {
        var rows = new JsonArray();
        for (var index = 0; index < 35; index++)
        {
            var row = Pr(100 - index);
            var mergedAt = Day(index);
            row["state"] = "MERGED"; row["createdAt"] = Day(index + 3); row["mergedAt"] = mergedAt; row["closedAt"] = mergedAt; row["mergeable"] = "UNKNOWN";
            rows.Add((JsonNode)row);
        }
        var old = Pr(1);
        old["state"] = "MERGED"; old["createdAt"] = Day(80); old["mergedAt"] = Day(40); old["closedAt"] = Day(40); old["mergeable"] = "UNKNOWN";
        rows.Add((JsonNode)old);
        return rows.ToJsonString();
    }

    static string BuildClosed()
    {
        var recent = Pr(7);
        recent["state"] = "CLOSED"; recent["closedAt"] = Day(1); recent["mergeable"] = "UNKNOWN";
        var own = Pr(6);
        own["state"] = "CLOSED"; own["closedAt"] = Day(4); own["mergeable"] = "UNKNOWN";
        own["body"] = "Opened by Planwharf from the push button.";
        return new JsonArray { recent, own }.ToJsonString();
    }

    static JsonArray Works() => new(new JsonObject
    {
        ["number"] = 11, ["goal"] = "Add the forecast page", ["startedAt"] = Day(5), ["completedAt"] = Day(2), ["lead"] = "Grok 4.7",
        ["steps"] = new JsonArray
        {
            new JsonObject { ["title"] = "Build the page", ["model"] = "Opus 5.5" },
            new JsonObject { ["title"] = "Verify the work independently", ["model"] = "GPT-6" }
        }
    });

    static JsonArray Fixes() => new(
        new JsonObject { ["number"] = 100, ["result"] = "fixed", ["text"] = "Pushed to feat/100." },
        new JsonObject { ["number"] = 99, ["result"] = "failed", ["text"] = "The push was refused." });

    sealed class Gh
    {
        public readonly List<string[]> Calls = [];
        readonly object gate = new();
        public string Open = OpenJson, Merged = MergedJson, Closed = ClosedJson, Runs = RunsJson;
        public Task<PrCommandResult> Run(string folder, string command, string[] args)
        {
            lock (gate) Calls.Add([command, ..args]);
            Assert.Equal("/work", folder);
            Assert.Equal("gh", command);
            if (args.Length > 0 && args[0] == "run") return Task.FromResult(new PrCommandResult(0, Runs));
            var at = Array.IndexOf(args, "--state");
            var state = at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
            return Task.FromResult(new PrCommandResult(0, state == "open" ? Open : state == "merged" ? Merged : Closed));
        }
    }

    static Task<JsonObject> Panel(Gh gh, string? state = null, string? author = null, int? offset = null, JsonArray? works = null, JsonArray? fixes = null, JsonArray? fixing = null, string? folder = "/work")
        => PrPanel.PullRequestPanelAsync(folder, gh.Run, Now, state, author, offset, works, fixes, fixing);

    static JsonObject Item(JsonObject panel, int number)
    {
        foreach (var item in (JsonArray)panel["items"]!)
            if (item is JsonObject row && row["number"]!.GetValue<int>() == number) return row;
        throw new Xunit.Sdk.XunitException("missing pull request " + number);
    }

    static bool Bool(JsonObject row, string key) => row[key]!.GetValue<bool>();
    static string Str(JsonObject row, string key) => row[key]!.GetValue<string>();

    [Theory]
    [InlineData("published", "published", true)]
    [InlineData("no-change", "no-change", false)]
    [InlineData("stopped", "stopped", false)]
    [InlineData("push-refused", "push-refused", false)]
    [InlineData("failed", "failed", false)]
    public async Task Persisted_fix_outcome_is_mapped_without_claiming_checks_passed(string result, string expected, bool published)
    {
        var panel = await Panel(new Gh(), fixes: new JsonArray(new JsonObject
        {
            ["number"] = 12, ["result"] = result, ["text"] = "Outcome details."
        }));

        var row = Item(panel, 12);
        Assert.Equal(expected, Str(row, "fixStatus"));
        Assert.Equal(published, Bool(row, "fixed"));
        Assert.Equal("Outcome details.", Str(row, "fixText"));
        Assert.Equal("red", Str((JsonObject)((JsonArray)row["checks"]!)[0]!, "state"));
    }

    [Fact]
    public async Task Open_pull_requests_keep_checks_conflicts_and_the_work_behind_a_Planwharf_pull_request()
    {
        var gh = new Gh();
        var panel = await Panel(gh, "open", works: Works(), fixes: Fixes());
        Assert.True(Bool(panel, "ok"));
        Assert.Equal(3, ((JsonArray)panel["items"]!).Count);
        var conflicting = Item(panel, 12);
        Assert.True(Bool(conflicting, "conflicts"));
        Assert.Equal("[{\"name\":\"build\",\"state\":\"red\"},{\"name\":\"lint\",\"state\":\"running\"}]", conflicting["checks"]!.ToJsonString());
        Assert.True(Bool(conflicting, "canFix"));
        Assert.Equal("feat/12", Str(conflicting, "branch"));
        Assert.Equal(Day(2), Str(conflicting, "openedAt"));
        var own = Item(panel, 11);
        Assert.True(Bool(own, "byPlanwharf"));
        var work = (JsonObject)own["work"]!;
        Assert.Equal("Add the forecast page", Str(work, "goal"));
        Assert.Equal("Grok 4.7", Str(work, "lead"));
        Assert.Equal("GPT-6", Str((JsonObject)((JsonArray)work["steps"]!)[1]!, "model"));
        Assert.False(Bool(own, "canFix"));
        Assert.False(Bool(Item(panel, 9), "byPlanwharf"));
        Assert.Contains(gh.Calls, args => args.Contains("open"));
        Assert.Contains(gh.Calls, args => args.SequenceEqual(["gh", "pr", "list", "--state", "open", "--limit", "100", "--json", "number,title,headRefName,state,createdAt,updatedAt,mergedAt,closedAt,mergeable,statusCheckRollup,url,author,body"]));
        Assert.Contains(gh.Calls, args => args.SequenceEqual(["gh", "pr", "list", "--state", "merged", "--limit", "200", "--json", "number,title,headRefName,state,createdAt,updatedAt,mergedAt,closedAt,mergeable,statusCheckRollup,url,author,body"]));
        Assert.Contains(gh.Calls, args => args.SequenceEqual(["gh", "run", "list", "--limit", "200", "--json", "name,conclusion,createdAt"]));
    }

    [Fact]
    public async Task History_pages_merged_and_closed_pull_requests_and_the_summary_counts_the_last_30_days()
    {
        var panel = await Panel(new Gh(), "merged", works: Works(), fixes: Fixes());
        var items = (JsonArray)panel["items"]!;
        Assert.Equal(30, items.Count);
        Assert.True(Bool(panel, "more"));
        Assert.Equal(100, ((JsonObject)items[0]!)["number"]!.GetValue<int>());
        Assert.Equal("merged", Str((JsonObject)items[0]!, "state"));
        Assert.True(Bool((JsonObject)items[0]!, "fixed"));
        Assert.True(((JsonObject)items[0]!)["durationMs"]!.GetValue<int>() > 0);
        var next = await Panel(new Gh(), "merged", offset: 30, works: Works(), fixes: Fixes());
        var rest = (JsonArray)next["items"]!;
        Assert.Equal(6, rest.Count);
        Assert.False(Bool(next, "more"));
        Assert.Contains(rest.OfType<JsonObject>(), item => item["number"]!.GetValue<int>() == 1);
        // Numbers 100 down to 70 merged within 30 days. Number 1 is 40 days ago.
        var summary = (JsonObject)panel["summary"]!;
        Assert.Equal(31, summary["merged"]!.GetValue<int>());
        Assert.Equal(2, summary["neededFix"]!.GetValue<int>());
        Assert.Equal(3 * 24 * 60 * 60 * 1000, summary["medianMergeMs"]!.GetValue<int>());
        Assert.Equal("[{\"name\":\"build\",\"count\":2},{\"name\":\"test\",\"count\":1}]", summary["failedChecks"]!.ToJsonString());
        var closedPage = await Panel(new Gh(), "closed");
        Assert.Equal(new[] { 7, 6 }, ((JsonArray)closedPage["items"]!).OfType<JsonObject>().Select(item => item["number"]!.GetValue<int>()).ToArray());
        Assert.Equal("closed", Str((JsonObject)((JsonArray)closedPage["items"]!)[0]!, "state"));
    }

    [Fact]
    public async Task Filters_keep_pull_requests_opened_by_Planwharf_or_by_others()
    {
        var own = await Panel(new Gh(), "open", "planwharf", works: Works());
        Assert.Equal(new[] { 11 }, Numbers(own));
        var others = await Panel(new Gh(), "open", "others", works: Works());
        Assert.Equal(new[] { 9, 12 }, Numbers(others).OrderBy(number => number).ToArray());
        var closedOwn = await Panel(new Gh(), "closed", "planwharf");
        Assert.Equal(new[] { 6 }, Numbers(closedOwn));
    }

    static int[] Numbers(JsonObject panel) => ((JsonArray)panel["items"]!).OfType<JsonObject>().Select(item => item["number"]!.GetValue<int>()).ToArray();

    [Fact]
    public async Task A_fix_that_is_running_is_shown_and_it_is_not_offered_again()
    {
        var panel = await Panel(new Gh(), "open", fixing: new JsonArray(new JsonObject
        {
            ["number"] = 12, ["startedAt"] = Day(0), ["text"] = "Opus is fixing pull request #12."
        }));
        var row = Item(panel, 12);
        Assert.Equal("running", Str(row, "fixStatus"));
        Assert.False(Bool(row, "canFix"));
        Assert.Matches("fixing pull request #12", Str(row, "fixText"));
        var shown = Assert.IsType<JsonObject>(Assert.Single((JsonArray)panel["fixing"]!));
        Assert.Equal(12, shown["number"]!.GetValue<int>());
        Assert.Equal(Day(0), Str(shown, "startedAt"));
        Assert.Equal("Opus is fixing pull request #12.", Str(shown, "text"));
    }

    [Fact]
    public async Task A_running_fix_carries_its_progress()
    {
        var panel = await Panel(new Gh(), "open", fixing: new JsonArray(new JsonObject
        {
            ["number"] = 12, ["startedAt"] = Day(0), ["text"] = "Opus is fixing pull request #12.",
            ["model"] = "Opus 5.5", ["stage"] = "Working on the fix.", ["activity"] = "Running npm test"
        }));
        var row = Item(panel, 12);
        Assert.Equal("{\"model\":\"Opus 5.5\",\"stage\":\"Working on the fix.\",\"activity\":\"Running npm test\",\"startedAt\":\"" + Day(0) + "\"}", row["fixProgress"]!.ToJsonString());
        var other = ((JsonArray)panel["items"]!).OfType<JsonObject>().First(item => item["number"]!.GetValue<int>() != 12);
        var json = other.ToJsonString();
        Assert.Contains("\"fixProgress\":null", json);
        Assert.Contains("\"work\":null", json);
        Assert.Contains("\"fixStatus\":null", json);
        Assert.Contains("\"mergedAt\":null", json);
    }

    [Fact]
    public async Task Without_gh_the_panel_says_what_to_install_and_does_not_throw()
    {
        var panel = await PrPanel.PullRequestPanelAsync("/work", (_, _, _) => Task.FromResult(new PrCommandResult(1, "", "spawn gh ENOENT")), Now);
        Assert.False(Bool(panel, "ok"));
        Assert.True(Bool(panel, "missing"));
        Assert.Equal(PrPanel.Install, Str(panel, "reason"));
    }

    [Fact]
    public async Task A_folder_with_no_gh_command_is_reported_from_the_spawn_error()
    {
        var panel = await PrPanel.PullRequestPanelAsync("/work", (_, _, _) => Task.FromResult(new PrCommandResult(1, "", "'gh' is not recognized as an internal or external command")), Now);
        Assert.True(Bool(panel, "missing"));
        Assert.Equal(PrPanel.Install, Str(panel, "reason"));
    }

    // The JavaScript case also stores the number through the orchestrator. That half is not this module.
    [Fact]
    public async Task The_push_keeps_the_pull_request_number_on_the_work_behind_it()
    {
        var works = new JsonArray(new JsonObject
        {
            ["number"] = 11, ["goal"] = "Add a forecast page", ["lead"] = "Grok 4.7",
            ["steps"] = new JsonArray(new JsonObject { ["title"] = "Build the page", ["model"] = "Opus 5.5" })
        });
        var fixes = new JsonArray(new JsonObject { ["number"] = 11, ["result"] = "fixed", ["text"] = "Pushed to feat/forecast." });
        var one = new JsonArray(Pr(11)).ToJsonString();
        var panel = await PrPanel.PullRequestPanelAsync("/work", (_, _, _) => Task.FromResult(new PrCommandResult(0, one)), Now, "open", works: works, fixes: fixes);
        Assert.True(Bool(Item(panel, 11), "byPlanwharf"));
        Assert.Equal("Grok 4.7", Str((JsonObject)Item(panel, 11)["work"]!, "lead"));
        Assert.True(Bool(Item(panel, 11), "fixed"));
    }

    [Fact]
    public async Task A_readable_gh_error_is_returned_and_an_empty_project_folder_is_refused()
    {
        var denied = await PrPanel.PullRequestPanelAsync("/work", (_, _, args) => Task.FromResult(args[0] == "run"
            ? new PrCommandResult(1, "", "no actions") : new PrCommandResult(1, "", "auth required")), Now);
        Assert.False(Bool(denied, "ok"));
        Assert.False(denied.ContainsKey("missing"));
        Assert.Matches("auth required", Str(denied, "reason"));
        var bare = await PrPanel.PullRequestPanelAsync(null, (_, _, _) => Task.FromResult(new PrCommandResult(0, "[]")), Now);
        Assert.False(Bool(bare, "ok"));
        Assert.Matches("no folder", Str(bare, "reason"));
    }

    [Fact]
    public async Task A_check_GitHub_cancelled_is_cancelled_not_red_and_can_still_be_fixed()
    {
        Assert.Equal("cancelled", PrPanel.CheckState(new JsonObject { ["conclusion"] = "CANCELLED" }));
        Assert.Equal("cancelled", PrPanel.CheckState(new JsonObject { ["conclusion"] = "STARTUP_FAILURE" }));
        Assert.Equal("red", PrPanel.CheckState(new JsonObject { ["conclusion"] = "FAILURE" }));
        var row = Pr(4);
        row["statusCheckRollup"] = new JsonArray(new JsonObject { ["name"] = "build", ["conclusion"] = "CANCELLED", ["status"] = "COMPLETED" });
        var json = new JsonArray(row).ToJsonString();
        var panel = await PrPanel.PullRequestPanelAsync("/work", (_, _, args) => Task.FromResult(args[0] == "run"
            ? new PrCommandResult(0, "[]") : new PrCommandResult(0, json)), Now, "open");
        var item = Item(panel, 4);
        Assert.Equal("cancelled", Str((JsonObject)((JsonArray)item["checks"]!)[0]!, "state"));
        Assert.True(Bool(item, "canFix"));
    }

    [Theory]
    [InlineData("SUCCESS", null, null, "green")]
    [InlineData("NEUTRAL", null, null, "green")]
    [InlineData("skipped", null, null, "green")]
    [InlineData("CANCELLED", null, null, "cancelled")]
    [InlineData("STARTUP_FAILURE", null, null, "cancelled")]
    [InlineData("FAILURE", null, null, "red")]
    [InlineData("TIMED_OUT", null, null, "red")]
    [InlineData("ACTION_REQUIRED", null, null, "red")]
    [InlineData("ERROR", null, null, "red")]
    [InlineData("", null, "IN_PROGRESS", "running")]
    [InlineData(null, null, "QUEUED", "running")]
    [InlineData(null, null, "WAITING", "running")]
    [InlineData(null, null, "REQUESTED", "running")]
    [InlineData(null, "SUCCESS", null, "green")]
    [InlineData("", "FAILURE", null, "red")]
    [InlineData("PENDING", null, null, "running")]
    [InlineData("EXPECTED", null, null, "running")]
    [InlineData("SOMETHING_ELSE", null, null, "running")]
    public void CheckState_maps_conclusions_statuses_and_commit_status_fallback(string? conclusion, string? state, string? status, string expected)
    {
        var check = new JsonObject();
        if (conclusion is not null) check["conclusion"] = conclusion;
        if (state is not null) check["state"] = state;
        if (status is not null) check["status"] = status;
        Assert.Equal(expected, PrPanel.CheckState(check));
        Assert.Equal("running", PrPanel.CheckState(null));
    }

    [Fact]
    public async Task Parse_failures_exceptions_and_closed_read_tolerance_match_javascript()
    {
        var invalidOpen = await PrPanel.PullRequestPanelAsync("/work", (_, _, args) => Task.FromResult(
            args[0] == "pr" && args.Contains("open") ? new PrCommandResult(0, "{bad json") : new PrCommandResult(0, "[]")), Now);
        Assert.False(Bool(invalidOpen, "ok"));
        Assert.Equal("Pull request list was not readable.", Str(invalidOpen, "reason"));

        var failedMerged = await PrPanel.PullRequestPanelAsync("/work", (_, _, args) => Task.FromResult(
            args[0] == "pr" && args.Contains("merged") ? new PrCommandResult(1, "", "merged boom\nsecond line") : new PrCommandResult(0, "[]")), Now, "open");
        Assert.False(Bool(failedMerged, "ok"));
        Assert.Equal("merged boom", Str(failedMerged, "reason"));

        var failedClosedOnOpen = await PrPanel.PullRequestPanelAsync("/work", (_, _, args) => Task.FromResult(
            args[0] == "pr" && args.Contains("closed") ? new PrCommandResult(1, "", "closed boom") : new PrCommandResult(0, "[]")), Now, "open");
        Assert.True(Bool(failedClosedOnOpen, "ok"));

        var failedClosedOnClosed = await PrPanel.PullRequestPanelAsync("/work", (_, _, args) => Task.FromResult(
            args[0] == "pr" && args.Contains("closed") ? new PrCommandResult(1, "", "closed boom") : new PrCommandResult(0, "[]")), Now, "closed");
        Assert.False(Bool(failedClosedOnClosed, "ok"));
        Assert.Equal("closed boom", Str(failedClosedOnClosed, "reason"));

        var thrown = await PrPanel.PullRequestPanelAsync("/work", (_, _, _) => throw new InvalidOperationException("runner crashed"), Now);
        Assert.False(Bool(thrown, "ok"));
        Assert.Equal("runner crashed", Str(thrown, "reason"));
    }

    [Fact]
    public async Task Summary_top_five_failed_checks_even_median_bare_fixing_and_sorting_tiebreakers()
    {
        var pr1 = Pr(10); pr1["state"] = "MERGED"; pr1["createdAt"] = Day(3); pr1["mergedAt"] = Day(1);
        var pr2 = Pr(20); pr2["state"] = "MERGED"; pr2["createdAt"] = Day(5); pr2["mergedAt"] = Day(1);
        var openA = Pr(5); openA["updatedAt"] = Day(0); openA["statusCheckRollup"] = new JsonArray(new JsonObject { ["context"] = "ci/legacy", ["state"] = "FAILURE" });
        var openB = Pr(8); openB["updatedAt"] = Day(0);
        var runs = new JsonArray(
            Run("zeta", "failure", 1), Run("alpha", "failure", 1), Run("beta", "failure", 1), Run("beta", "failure", 2),
            Run("gamma", "timed_out", 1), Run("gamma", "action_required", 2), Run("gamma", "error", 3),
            Run("delta", "startup_failure", 1), Run("epsilon", "failure", 1), Run("cancelled-run", "cancelled", 1)).ToJsonString();

        var panel = await PrPanel.PullRequestPanelAsync("/work", (_, _, args) =>
        {
            if (args[0] == "run") return Task.FromResult(new PrCommandResult(0, runs));
            var st = args[Array.IndexOf(args, "--state") + 1];
            return Task.FromResult(new PrCommandResult(0, st == "open" ? new JsonArray(openA, openB).ToJsonString()
                : st == "merged" ? new JsonArray(pr1, pr2).ToJsonString() : "[]"));
        }, Now, state: "bogus", author: "bogus", offset: -5,
            fixes: new JsonArray(new JsonObject { ["number"] = 8, ["result"] = "failed", ["text"] = "Failed before" }),
            fixing: new JsonArray(5));

        Assert.Equal("open", Str(panel, "state"));
        Assert.Equal("all", Str(panel, "author"));
        Assert.Equal(0, panel["offset"]!.GetValue<int>());
        Assert.Equal(new[] { 8, 5 }, Numbers(panel));
        Assert.Equal("failed", Str(Item(panel, 8), "fixStatus"));
        Assert.Equal("Failed before", Str(Item(panel, 8), "fixText"));
        Assert.Equal("running", Str(Item(panel, 5), "fixStatus"));
        Assert.False(Bool(Item(panel, 5), "canFix"));
        Assert.Equal("ci/legacy", Str((JsonObject)((JsonArray)Item(panel, 5)["checks"]!)[0]!, "name"));
        Assert.Equal("red", Str((JsonObject)((JsonArray)Item(panel, 5)["checks"]!)[0]!, "state"));

        var summary = (JsonObject)panel["summary"]!;
        Assert.Equal(3 * 24 * 60 * 60 * 1000, summary["medianMergeMs"]!.GetValue<int>());
        Assert.Equal("[{\"name\":\"gamma\",\"count\":3},{\"name\":\"beta\",\"count\":2},{\"name\":\"alpha\",\"count\":1},{\"name\":\"delta\",\"count\":1},{\"name\":\"epsilon\",\"count\":1}]",
            summary["failedChecks"]!.ToJsonString());
    }
}
