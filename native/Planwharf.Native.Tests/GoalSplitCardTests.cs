using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class GoalSplitCardTests
{
    sealed class CaptureConnection : IEngineConnection
    {
        public string? Method, Path, Body;
        public List<(string Method, string Path, string? Body)> Calls { get; } = [];
        public Func<string, string, string?, CancellationToken, Task<EngineReply>>? Responder { get; set; }
        public EngineReply Reply = new(200, "{}");
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public async Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Method = method; Path = path; Body = jsonBody;
            Calls.Add((method, path, jsonBody));
            if (Responder is not null) return await Responder(method, path, jsonBody, ct);
            return Reply;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Owner_facade_sends_all_three_identities_and_surfaces_refusal()
    {
        var connection = new CaptureConnection();
        var api = new PlanwharfApi(connection);
        await api.DoWholeGoalAsync("alpha", "goal-1", "task-1");
        Assert.Equal("POST", connection.Method);
        Assert.Equal("/api/orchestrator/goal-split/whole", connection.Path);
        var body = JsonNode.Parse(connection.Body!)!;
        Assert.Equal("alpha", body["projectId"]!.GetValue<string>());
        Assert.Equal("goal-1", body["goalId"]!.GetValue<string>());
        Assert.Equal("task-1", body["taskId"]!.GetValue<string>());
        connection.Reply = new EngineReply(400, "{\"error\":\"A part has already started\"}");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => api.DoWholeGoalAsync("alpha", "goal-1", "task-1"));
        Assert.Equal("A part has already started", failure.Message);
    }

    static JsonObject Row()
    {
        const string goal = "Build a large feature";
        return new JsonObject
        {
            ["id"] = "alpha", ["goal"] = goal,
            ["megaTask"] = new JsonObject { ["id"] = "mt-part", ["status"] = "READY_FOR_APPROVAL" },
            ["subTasks"] = new JsonArray(new JsonObject { ["status"] = "PENDING" }),
            ["goalSize"] = new JsonObject
            {
                ["verdict"] = "too-big", ["goalId"] = GoalSplitting.GoalId(goal), ["taskId"] = "task-parent",
                ["parts"] = new JsonArray(
                    new JsonObject { ["id"] = "part-one", ["title"] = "First change", ["branch"] = "feature/one" },
                    new JsonObject { ["id"] = "part-two", ["title"] = "Second change", ["branch"] = "feature/two", ["status"] = "suggested" })
            },
            ["goalSplit"] = new JsonObject
            {
                ["goalId"] = GoalSplitting.GoalId(goal), ["partId"] = "part-one", ["partTaskId"] = "task-part",
                ["stage"] = "proposed"
            }
        };
    }

    [Fact]
    public void Lists_titles_statuses_and_branches_and_binds_the_current_part_task()
    {
        var split = ProjectViews.Split(Row())!;
        Assert.Equal(GoalSplitting.GoalId("Build a large feature"), split.GoalId);
        Assert.Equal("task-part", split.TaskId);
        Assert.Equal(["First change", "Second change"], split.Parts.Select(part => part.Title));
        Assert.Equal(["building", "suggested"], split.Parts.Select(part => part.Status));
        Assert.Equal(["feature/one", "feature/two"], split.Parts.Select(part => part.Branch));
        Assert.True(split.CanDoWhole);
    }

    [Fact]
    public void Restart_and_override_keep_history_without_offering_a_second_submission()
    {
        var row = Row();
        row["goalSplit"]!["stage"] = "built";
        Assert.Equal("built", ProjectViews.Split(JsonNode.Parse(row.ToJsonString())!.AsObject())!.Parts[0].Status);
        row["goalSize"]!["override"] = "whole";
        var restored = ProjectViews.Split(JsonNode.Parse(row.ToJsonString())!.AsObject())!;
        Assert.Equal(["dropped", "dropped"], restored.Parts.Select(part => part.Status));
        Assert.False(restored.CanDoWhole);
    }

    [Fact]
    public void Hides_stale_assessment_and_disables_unsafe_transition()
    {
        var row = Row();
        row["goal"] = "A different goal";
        Assert.Null(ProjectViews.Split(row));
        row = Row();
        row["subTasks"]![0]!["attemptIds"] = new JsonArray("attempt-1");
        Assert.False(ProjectViews.Split(row)!.CanDoWhole);
        row = Row();
        row["megaTask"]!["taskId"] = "task-newer";
        Assert.Null(ProjectViews.Split(row));
        row = Row();
        row["megaTask"]!["detached"] = true;
        Assert.False(ProjectViews.Split(row)!.CanDoWhole);
        row = Row();
        row.Remove("goalSplit");
        row["goalSize"]!["partsWritten"] = true;
        var beforeSplit = ProjectViews.Split(row);
        Assert.NotNull(beforeSplit);
        Assert.True(beforeSplit!.CanDoWhole);
        Assert.Equal("task-parent", beforeSplit.TaskId);
        row = Row();
        row.Remove("goalSize");
        Assert.Null(ProjectViews.Split(row));
    }

    [AvaloniaFact]
    public async Task Native_button_sets_accessible_name_prevents_double_submit_and_recovers_on_refusal()
    {
        var state = SampleState.Working();
        state["providers"] = new JsonArray();
        var row = state["projects"]![0]!.AsObject();
        var saved = Row();
        row["goal"] = saved["goal"]!.DeepClone();
        row["goalSize"] = saved["goalSize"]!.DeepClone();
        row["goalSplit"] = saved["goalSplit"]!.DeepClone();
        row["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        row["subTasks"] = saved["subTasks"]!.DeepClone();

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connectionCalls = 0;
        var connection = new CaptureConnection
        {
            Responder = async (method, path, body, _) =>
            {
                if (method == "POST" && path == "/api/orchestrator/goal-split/whole")
                {
                    connectionCalls++;
                    entered.TrySetResult();
                    await gate.Task;
                    if (connectionCalls == 1)
                        return new EngineReply(400, """{"error":"The whole goal could not be restored."}""");
                    row["goalSize"]!["override"] = "whole";
                    row["megaTask"]!["status"] = "RUNNING";
                    return new EngineReply(200, state.ToJsonString());
                }
                return new EngineReply(200, state.ToJsonString());
            }
        };

        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            window.Show();
            window.Show(state);
            window.Connect(new PlanwharfApi(connection));
            window.UpdateLayout();

            Button? WholeButton() => window.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Do it all at once");

            var button = WholeButton();
            Assert.NotNull(button);
            Assert.Equal("Do it all at once", Avalonia.Automation.AutomationProperties.GetName(button!));

            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(button.IsEnabled);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Single(connection.Calls, call => call.Path == "/api/orchestrator/goal-split/whole");

            gate.SetResult();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !WholeButton()!.IsEnabled) await Task.Delay(20);
            window.UpdateLayout();
            Assert.True(WholeButton()!.IsEnabled);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                block => (block.Text ?? "").Contains("The whole goal could not be restored.", StringComparison.Ordinal));

            // Second attempt succeeds and updates the card immediately.
            gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gate.SetResult();
            WholeButton()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && WholeButton() is not null) await Task.Delay(20);
            window.UpdateLayout();
            Assert.Null(WholeButton());
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                block => (block.Text ?? "").Contains("dropped", StringComparison.Ordinal));
            var post = connection.Calls.Last(call => call.Path == "/api/orchestrator/goal-split/whole");
            var bodyJson = JsonNode.Parse(post.Body!)!;
            Assert.Equal("weather", bodyJson["projectId"]!.GetValue<string>());
            Assert.Equal(GoalSplitting.GoalId("Build a large feature"), bodyJson["goalId"]!.GetValue<string>());
            Assert.Equal("task-part", bodyJson["taskId"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Checking_card_preserves_split_history_while_lead_checks_completed_work()
    {
        var state = SampleState.Finished(stopReason: null, enabled: true);
        var row = state["projects"]![0]!.AsObject();
        var saved = Row();
        row["goal"] = saved["goal"]!.DeepClone();
        row["goalSize"] = saved["goalSize"]!.DeepClone();
        row["goalSize"]!["override"] = "whole";
        row["goalSplit"] = saved["goalSplit"]!.DeepClone();

        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            window.Show();
            window.Show(state);
            window.UpdateLayout();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(texts, text => text == "Planwharf is checking the result");
            Assert.DoesNotContain(texts, text => text == "Work finished");
            Assert.Contains(texts, text => text.Contains("split into 2 parts", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.Contains("dropped", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Native_card_lists_saved_parts_and_hides_action_after_override()
    {
        var state = SampleState.Working();
        var row = state["projects"]![0]!.AsObject();
        var saved = Row();
        row["goal"] = saved["goal"]!.DeepClone();
        row["goalSize"] = saved["goalSize"]!.DeepClone();
        row["goalSplit"] = saved["goalSplit"]!.DeepClone();
        row["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        row["subTasks"] = saved["subTasks"]!.DeepClone();
        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            window.Show();
            window.Show(state);
            window.UpdateLayout();
            string[] Texts() => window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(Texts(), text => text.Contains("split into 2 parts", StringComparison.Ordinal));
            Assert.Contains(Texts(), text => text.Contains("First change", StringComparison.Ordinal) && text.Contains("feature/one", StringComparison.Ordinal));
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Do it all at once"));
            row["goalSize"]!["override"] = "whole";
            window.Show(state);
            window.UpdateLayout();
            Assert.Contains(Texts(), text => text.Contains("dropped", StringComparison.Ordinal));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Do it all at once"));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Split_maps_multi_part_chain_statuses_and_disables_whole_override_after_part_one()
    {
        const string goal = "Build a three-part feature";
        var goalId = GoalSplitting.GoalId(goal);
        var row = new JsonObject
        {
            ["id"] = "alpha",
            ["goal"] = goal,
            ["megaTask"] = new JsonObject { ["id"] = "mt-part-2", ["taskId"] = "task-part-2", ["status"] = "READY_FOR_APPROVAL" },
            ["subTasks"] = new JsonArray(new JsonObject { ["status"] = "PENDING" }),
            ["goalSize"] = new JsonObject
            {
                ["verdict"] = "too-big",
                ["goalId"] = goalId,
                ["taskId"] = "task-parent",
                ["parts"] = new JsonArray(
                    new JsonObject { ["id"] = goalId + "-p1", ["title"] = "Part one", ["branch"] = "feat/p1", ["status"] = "merged" },
                    new JsonObject { ["id"] = goalId + "-p2", ["title"] = "Part two", ["branch"] = "feat/p2", ["status"] = "suggested" },
                    new JsonObject { ["id"] = goalId + "-p3", ["title"] = "Part three", ["branch"] = "feat/p3", ["status"] = "suggested" })
            },
            ["goalSplit"] = new JsonObject
            {
                ["goalId"] = goalId,
                ["partId"] = goalId + "-p2",
                ["partNumber"] = 2,
                ["partTaskId"] = "task-part-2",
                ["stage"] = "proposed"
            }
        };

        var part2Building = ProjectViews.Split(row)!;
        Assert.Equal("task-part-2", part2Building.TaskId);
        Assert.Equal(["merged", "building", "suggested"], part2Building.Parts.Select(p => p.Status));
        Assert.False(part2Building.CanDoWhole);

        row["goalSplit"]!["stage"] = "built";
        var part2Built = ProjectViews.Split(row)!;
        Assert.Equal(["merged", "built", "suggested"], part2Built.Parts.Select(p => p.Status));
        Assert.False(part2Built.CanDoWhole);

        row["goalSize"]!["parts"]![1]!["status"] = "merged";
        row["goalSize"]!["parts"]![2]!["status"] = "merged";
        row["goalSplit"]!["partId"] = goalId + "-p3";
        row["goalSplit"]!["partNumber"] = 3;
        row["goalSplit"]!["stage"] = "complete";
        var allMerged = ProjectViews.Split(row)!;
        Assert.Equal(["merged", "merged", "merged"], allMerged.Parts.Select(p => p.Status));
        Assert.False(allMerged.CanDoWhole);
    }

    [AvaloniaFact]
    public async Task Continuation_after_fake_merge_updates_main_window_card_and_emits_work_and_phone_alerts()
    {
        var root = Path.Combine(Path.GetTempPath(), "pw-74d-card-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            var dataDir = Path.Combine(root, "data");
            var attemptsDir = Path.Combine(dataDir, ".attempts-plan");
            var appRoot = Path.Combine(root, "app");
            var remoteDir = Path.Combine(root, "remote.git");
            var splitRepo = Path.Combine(root, "split-repo");
            var plainRepo = Path.Combine(root, "plain-repo");
            Directory.CreateDirectory(Path.Combine(appRoot, "fixtures"));
            Directory.CreateDirectory(remoteDir);
            Directory.CreateDirectory(splitRepo);
            Directory.CreateDirectory(plainRepo);

            RunGit(root, "init", "--bare", remoteDir);
            RunGit(remoteDir, "symbolic-ref", "HEAD", "refs/heads/main");
            RunGit(splitRepo, "init", "--initial-branch=main");
            RunGit(splitRepo, "config", "user.name", "Planwharf Card Test");
            RunGit(splitRepo, "config", "user.email", "card@example.invalid");
            File.WriteAllText(Path.Combine(splitRepo, "README.md"), "split\n");
            RunGit(splitRepo, "add", "README.md");
            RunGit(splitRepo, "commit", "-m", "init");
            RunGit(splitRepo, "remote", "add", "origin", remoteDir);
            RunGit(splitRepo, "push", "-u", "origin", "main");
            File.WriteAllText(Path.Combine(plainRepo, "README.md"), "plain\n");

            var modelsCatalog = new JsonObject
            {
                ["schema"] = 3,
                ["providers"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "codex",
                        ["label"] = "ChatGPT",
                        ["adapter"] = "codex",
                        ["enabled"] = true,
                        ["quotaPoolId"] = "ChatGPT",
                        ["models"] = new JsonArray(
                            new JsonObject
                            {
                                ["id"] = "luna", ["label"] = "GPT-5.6 Luna", ["cli"] = "gpt-5.6-luna",
                                ["provider"] = "codex", ["providerId"] = "codex", ["plan"] = "ChatGPT",
                                ["kind"] = "local", ["cost"] = 1, ["limit"] = 200,
                                ["enabled"] = true, ["available"] = true,
                                ["orchestratorEligible"] = true, ["workerEligible"] = true,
                                ["capabilities"] = new JsonObject { ["canOrchestrate"] = true, ["canCode"] = true, ["canUseTools"] = true, ["canResearch"] = true }
                            },
                            new JsonObject
                            {
                                ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5",
                                ["provider"] = "codex", ["providerId"] = "codex", ["plan"] = "ChatGPT",
                                ["kind"] = "default", ["cost"] = 2, ["limit"] = 100,
                                ["enabled"] = true, ["available"] = true,
                                ["orchestratorEligible"] = true, ["workerEligible"] = true,
                                ["capabilities"] = new JsonObject { ["canOrchestrate"] = true, ["canCode"] = true, ["canUseTools"] = true, ["canResearch"] = true }
                            })
                    })
            };
            File.WriteAllText(Path.Combine(appRoot, "models.json"), modelsCatalog.ToJsonString());

            var initialNotebook = new JsonObject
            {
                ["schema"] = 2,
                ["projects"] = new JsonArray(
                    new JsonObject
                    {
                        ["schema"] = 1,
                        ["project"] = new JsonObject { ["id"] = "split", ["name"] = "Split App", ["folder"] = splitRepo },
                        ["revisions"] = new JsonArray(new JsonObject
                        {
                            ["id"] = 1, ["mode"] = "manual", ["title"] = "Build split feature",
                            ["createdAt"] = "2026-12-11T00:00:00.000Z", ["direction"] = "Build the split feature",
                            ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                        }),
                        ["tasks"] = new JsonArray()
                    },
                    new JsonObject
                    {
                        ["schema"] = 1,
                        ["project"] = new JsonObject { ["id"] = "plain", ["name"] = "Plain App", ["folder"] = plainRepo },
                        ["revisions"] = new JsonArray(new JsonObject
                        {
                            ["id"] = 1, ["mode"] = "manual", ["title"] = "Small tweak",
                            ["createdAt"] = "2026-12-11T00:00:00.000Z", ["direction"] = "Small tweak",
                            ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                        }),
                        ["tasks"] = new JsonArray()
                    })
            };
            File.WriteAllText(Path.Combine(appRoot, "fixtures", "starter-notebook.json"), initialNotebook.ToJsonString());
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(dataDir, "plan.json"), initialNotebook.ToJsonString());

            Phone.SavePhoneSettings(attemptsDir, new JsonObject
            {
                ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "pw-split-card", ["serverUrl"] = "https://ntfy.sh" },
                ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "888", ["pairedUsername"] = "captain" }
            }, newToken: "tg-token-card");

            var sentTelegram = new List<string>();
            var sentNtfy = new List<string>();
            var spawned = new List<(int Pid, JsonObject Info)>();
            var livePids = new HashSet<int>();
            var nextPid = 6000;
            var merged = false;
            var part1Branch = "";

            const string tooBigJson = """
                {
                  "verdict": "too-big",
                  "why": "Touches core and UI.",
                  "areas": 4,
                  "files": 22,
                  "steps": 11,
                  "cases": 0,
                  "parts": [
                    { "title": "Build core", "detail": "Build core logic.", "files": ["src/core.cs"], "dependsOn": [] },
                    { "title": "Add UI", "detail": "Add UI panel.", "files": ["src/ui.cs"], "dependsOn": [0] }
                  ]
                }
                """;

            await using var engine = new CSharpEngineConnection(dataDir)
            {
                AppRootOverride = appRoot,
                RefreshModelsOverride = false,
                MonitorIntervalMs = 0,
                FetchPlansOverride = _ => Task.FromResult(new JsonArray()),
                RepositoryInspectorOverride = (req, _) => Task.FromResult(new JsonObject
                {
                    ["checkedAt"] = "2026-12-11T00:00:00.000Z",
                    ["folder"] = req["folder"]?.DeepClone(),
                    ["error"] = null
                }),
                AskModelOverride = new CardSplitLead(tooBigJson),
                SpawnWorkerOverride = info =>
                {
                    var pid = ++nextPid;
                    livePids.Add(pid);
                    spawned.Add((pid, (JsonObject)info.DeepClone()));
                    return new JsonObject { ["pid"] = pid };
                },
                IsProcessAliveOverride = pid => livePids.Contains(pid),
                KillWorkerOverride = pid => livePids.Remove(pid),
                RunCommandOverride = (_, args, _) =>
                {
                    var rows = merged && args.Count >= 4 && args[3] == "merged" && part1Branch.Length > 0
                        ? new JsonArray(new JsonObject
                        {
                            ["headRefName"] = part1Branch,
                            ["state"] = "MERGED",
                            ["mergedAt"] = "2026-12-11T12:00:00.000Z"
                        }).ToJsonString()
                        : "[]";
                    return Task.FromResult(new JsonObject { ["status"] = 0, ["stdout"] = rows, ["stderr"] = "" });
                },
                PhoneFetchOverride = async (req, ct) =>
                {
                    var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
                    if (req.RequestUri!.AbsolutePath.Contains("sendMessage", StringComparison.Ordinal))
                        sentTelegram.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
                    else if (req.RequestUri.Host == "ntfy.sh")
                        sentNtfy.Add(body);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"ok":true,"result":{}}""", Encoding.UTF8, "application/json")
                    };
                }
            };

            await engine.StartAsync("v1.0.0", TimeSpan.FromSeconds(5));
            await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

            Assert.Equal(200, (await engine.SendAsync("POST", "/api/orchestrator/lead", """{"id":"luna"}""")).StatusCode);
            Assert.Equal(200, (await engine.SendAsync("POST", "/api/models/roles", """{"id":"luna","roles":{"orchestrator":true,"worker":true,"verifier":false}}""")).StatusCode);
            Assert.Equal(200, (await engine.SendAsync("POST", "/api/models/roles", """{"id":"gpt-5.5","roles":{"orchestrator":false,"worker":false,"verifier":true}}""")).StatusCode);
            Assert.Equal(200, (await engine.SendAsync("POST", "/api/orchestrator/grill", """{"propose":false,"kind":"me"}""")).StatusCode);

            var planVersion = JsonNode.Parse((await engine.SendAsync("GET", "/api/plan", null)).Body)!["version"]!.GetValue<string>();
            Assert.Equal(201, (await engine.SendAsync("POST", "/api/orchestrator/start",
                new JsonObject { ["version"] = planVersion, ["projectId"] = "split", ["timing"] = "discretion" }.ToJsonString())).StatusCode);

            var proposedJson = JsonNode.Parse((await engine.SendAsync("GET", "/api/orchestrator", null)).Body)!;
            var splitProposalId = proposedJson["projects"]!.AsArray().OfType<JsonObject>()
                .Single(p => p["id"]?.GetValue<string>() == "split")["megaTaskId"]!.GetValue<string>();
            Assert.Equal(200, (await engine.SendAsync("POST", "/api/orchestrator/approve",
                new JsonObject { ["projectId"] = "split", ["megaTaskId"] = splitProposalId }.ToJsonString())).StatusCode);

            part1Branch = RunGit(splitRepo, "branch", "--show-current");
            CompleteWorker(spawned[0].Info, commitDir: splitRepo, relativeFile: Path.Combine("src", "core.cs"), fileText: "class Core {}\n");
            livePids.Remove(spawned[0].Pid);
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();

            CompleteWorker(spawned[1].Info, commitDir: null, relativeFile: null, fileText: null);
            livePids.Remove(spawned[1].Pid);
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();
            sentTelegram.Clear();
            sentNtfy.Clear();

            var alerts = new List<WorkAlert>();
            window.AlertReceived = alerts.Add;
            window.Show();

            var beforeSnap = JsonNode.Parse((await engine.SendAsync("GET", "/api/orchestrator?readOnly=1", null)).Body)!;
            window.Show(beforeSnap);
            window.UpdateLayout();
            Assert.Empty(alerts);

            string[] VisibleTexts() => window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(VisibleTexts(), text => text.Contains("Build core", StringComparison.Ordinal) && text.Contains("built", StringComparison.Ordinal));

            // Confirm part 1 merge via fake gh and push merged commit to origin/main.
            RunGit(splitRepo, "push", "origin", "HEAD:main");
            merged = true;
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();

            var afterSnap = JsonNode.Parse((await engine.SendAsync("GET", "/api/orchestrator?readOnly=1", null)).Body)!;
            var afterSplit = afterSnap["projects"]!.AsArray().OfType<JsonObject>().Single(p => p["id"]?.GetValue<string>() == "split");
            var afterPlain = afterSnap["projects"]!.AsArray().OfType<JsonObject>().Single(p => p["id"]?.GetValue<string>() == "plain");
            Assert.Null(ProjectViews.Split(afterPlain));
            Assert.Equal(["merged", "building"], ProjectViews.Split(afterSplit)!.Parts.Select(p => p.Status));

            window.Show(afterSnap);
            window.UpdateLayout();

            const string expectedMsg = "Part 1 of 2 was merged: Planwharf started part 2, Add UI.";
            var windowAlert = Assert.Single(alerts);
            Assert.False(windowAlert.Done);
            Assert.Equal(expectedMsg, windowAlert.Message);

            var texts = VisibleTexts();
            Assert.Contains(texts, text => text.Contains("split into 2 parts", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.Contains("Part 1: Build core", StringComparison.Ordinal) && text.Contains("merged", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.Contains("Part 2: Add UI", StringComparison.Ordinal) && text.Contains("building", StringComparison.Ordinal));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Do it all at once"));

            Assert.Single(sentTelegram);
            Assert.Single(sentNtfy);
            Assert.Contains(expectedMsg, sentTelegram[0], StringComparison.Ordinal);
            Assert.Contains(expectedMsg, sentNtfy[0], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            try { Directory.Delete(root, true); } catch { }
        }
    }

    sealed class CardSplitLead(string sizeReply) : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            var answer = (invocation.AskKey ?? "").StartsWith("size:", StringComparison.Ordinal) ? sizeReply : "ok";
            return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse(answer));
        }
    }

    static string RunGit(string workingDir, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(10000);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(" ", args)} failed ({process.ExitCode}): {stderr}");
        return stdout.Trim();
    }

    static void CompleteWorker(JsonObject info, string? commitDir, string? relativeFile, string? fileText)
    {
        if (commitDir is not null && relativeFile is not null && fileText is not null)
        {
            var fullPath = Path.Combine(commitDir, relativeFile);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, fileText);
            RunGit(commitDir, "add", relativeFile.Replace('\\', '/'));
            RunGit(commitDir, "commit", "-m", "implement part");
        }
        var model = (JsonObject)info["worker"]!;
        var resultPath = info["structuredResultPath"]!.GetValue<string>();
        var exitPath = info["exitPath"]!.GetValue<string>();
        Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(exitPath)!);
        File.WriteAllText(resultPath, new JsonObject
        {
            ["resultId"] = info["resultId"]!.GetValue<string>(),
            ["attemptId"] = info["attemptId"]!.GetValue<string>(),
            ["subTaskId"] = info["subTaskId"]!.GetValue<string>(),
            ["megaTaskId"] = info["megaTaskId"]!.GetValue<string>(),
            ["status"] = "COMPLETE",
            ["summary"] = "Implemented and checked part.",
            ["filesChanged"] = relativeFile is null ? new JsonArray() : new JsonArray(relativeFile.Replace('\\', '/')),
            ["tests"] = new JsonArray(),
            ["blockers"] = new JsonArray(),
            ["nextAction"] = "Proceed"
        }.ToJsonString());
        File.WriteAllText(exitPath, new JsonObject
        {
            ["attemptId"] = info["attemptId"]!.GetValue<string>(),
            ["provider"] = model["provider"]!.GetValue<string>(),
            ["model"] = model["cli"]!.GetValue<string>(),
            ["exitCode"] = 0
        }.ToJsonString());
    }
}
