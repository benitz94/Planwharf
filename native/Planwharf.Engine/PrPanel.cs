// Port of engine/pr-panel.cjs.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public sealed record BranchPullRequestStatus(string State = "UNKNOWN", string? MergedAt = null)
{
    public bool Merged => State == "MERGED";
    public bool ClosedWithoutMerge => State == "CLOSED";
    public bool Readable => State != "UNKNOWN";
}

/// <summary>The Pull requests panel reads GitHub through the user's own <c>gh</c>. Planwharf keeps no token.</summary>
public static class PrPanel
{
    public const int Page = 30;
    public const int WindowDays = 30;
    const long DayMs = 24L * 60 * 60 * 1000;
    const string Fields = "number,title,headRefName,state,createdAt,updatedAt,mergedAt,closedAt,mergeable,statusCheckRollup,url,author,body";
    public const string Install = "GitHub CLI (gh) is not installed. Install it from https://cli.github.com/ and sign in with gh auth login. The rest of Planwharf keeps working.";
    // The same reds as a pull request check, except a run somebody cancelled.
    static readonly HashSet<string> FailedRun = new(StringComparer.Ordinal) { "failure", "timed_out", "action_required", "startup_failure", "error" };
    static readonly Regex MissingGhText = new(@"ENOENT|not recognized as an internal or external command|is not recognized|No such file or directory|spawn gh", RegexOptions.IgnoreCase | RegexOptions.ECMAScript);
    static readonly Regex OpenedByPlanwharf = new(@"Opened by Planwharf", RegexOptions.IgnoreCase | RegexOptions.ECMAScript);
    static readonly string[] PanelStates = ["open", "merged", "closed"];
    static readonly string[] PanelAuthors = ["planwharf", "others", "all"];

    public static async Task<BranchPullRequestStatus> ReadBranchPullRequestAsync(
        string? folder, string branch, PrCommand? run = null)
    {
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(branch)) return new();
        var command = run ?? SpawnRun;
        var reads = await Task.WhenAll(new[] { "merged", "closed", "open" }.Select(state =>
            ReadGh(command, folder, ["pr", "list", "--state", state, "--limit", "200", "--json", "headRefName,state,mergedAt"])));
        var rows = new List<JsonObject>();
        foreach (var read in reads)
        {
            var parsed = ParseJson(read, "");
            if (Missing(read) || !parsed.Ok) return new();
            // The panel tolerates non-array JSON; merge evidence must be stricter.
            if (string.IsNullOrWhiteSpace(read.Stdout) || JsonNode.Parse(read.Stdout) is not JsonArray) return new();
            rows.AddRange(parsed.Rows.OfType<JsonObject>().Where(row => Text(row["headRefName"]) == branch));
        }
        foreach (var row in rows)
            if (Text(row["state"]).Equals("MERGED", StringComparison.OrdinalIgnoreCase)
                && Stamp(row["mergedAt"]) is { Iso: { } mergedAt })
                return new("MERGED", mergedAt);
        // A reopened replacement pull request on the same branch means the owner is still working: keep waiting.
        if (rows.Any(row => Text(row["state"]).Equals("OPEN", StringComparison.OrdinalIgnoreCase))) return new("OPEN");
        return new(rows.Any(row => Text(row["state"]).Equals("CLOSED", StringComparison.OrdinalIgnoreCase)
            && Text(row["mergedAt"]).Length == 0) ? "CLOSED" : "MISSING");
    }

    /// <summary>
    /// Open pull requests, merged and closed history, and the last 30 days, from one fakeable <c>gh</c>.
    /// <paramref name="now"/> is Unix milliseconds. <paramref name="run"/> defaults to a <c>spawnRun</c> that strips <c>GIT_*</c>.
    /// </summary>
    public static async Task<JsonObject> PullRequestPanelAsync(
        string? folder, PrCommand? run = null, long? now = null, string? state = null, string? author = null,
        int? offset = null, JsonNode? works = null, JsonNode? fixes = null, JsonNode? fixing = null)
    {
        var command = run ?? SpawnRun;
        var moment = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var wantedState = state is not null && PanelStates.Contains(state, StringComparer.Ordinal) ? state : "open";
        var wantedAuthor = author is not null && PanelAuthors.Contains(author, StringComparer.Ordinal) ? author : "all";
        var start = offset is >= 0 ? offset.Value : 0;
        var liveFixes = LiveFixes(fixing);
        if (string.IsNullOrEmpty(folder))
            return new JsonObject { ["ok"] = false, ["reason"] = "This project has no folder yet. Set it in Settings." };

        // Newest first. The summary is the last 30 days, so the first read has to reach past one page.
        // 200 is the window the history pages share.
        var openRaw = ReadGh(command, folder, ["pr", "list", "--state", "open", "--limit", "100", "--json", Fields]);
        var mergedRaw = ReadGh(command, folder, ["pr", "list", "--state", "merged", "--limit", "200", "--json", Fields]);
        var closedRaw = ReadGh(command, folder, ["pr", "list", "--state", "closed", "--limit", "200", "--json", Fields]);
        var runsRaw = ReadGh(command, folder, ["run", "list", "--limit", "200", "--json", "name,conclusion,createdAt"]);
        await Task.WhenAll(openRaw, mergedRaw, closedRaw, runsRaw);
        var opened = await openRaw;
        var merged = await mergedRaw;
        var closed = await closedRaw;
        var runs = await runsRaw;
        if (Missing(opened) || Missing(merged) || Missing(closed))
            return new JsonObject { ["ok"] = false, ["missing"] = true, ["reason"] = Install };

        var openRows = ParseJson(opened, "Pull request list was not readable.");
        if (!openRows.Ok) return Fail(openRows.Reason);
        var mergedRows = ParseJson(merged, "Pull request list was not readable.");
        var closedRows = ParseJson(closed, "Pull request list was not readable.");
        // The summary is on every view. A failed merged read must not show up as zero merges.
        if (!mergedRows.Ok) return Fail(mergedRows.Reason);
        if (wantedState == "closed" && !closedRows.Ok) return Fail(closedRows.Reason);
        return Compose(openRows.Rows, mergedRows.Rows, closedRows.Ok ? closedRows.Rows : [], runs, moment, wantedState, wantedAuthor, start, works, fixes, liveFixes);
    }

    // Check runs use conclusion. Older commit statuses (ci/circleci and the like) use state.
    public static string CheckState(JsonNode? check)
    {
        var row = check as JsonObject;
        var conclusion = Text(Truthy(row?["conclusion"]) ? row?["conclusion"] : row?["state"]).ToUpperInvariant();
        var status = Text(row?["status"]).ToUpperInvariant();
        if (conclusion is "SUCCESS" or "NEUTRAL" or "SKIPPED") return "green";
        // Cancelled or never started (GitHub had no free machine): not a fault in the code, it needs to run again.
        if (conclusion is "CANCELLED" or "STARTUP_FAILURE") return "cancelled";
        if (conclusion is "FAILURE" or "TIMED_OUT" or "ACTION_REQUIRED" or "ERROR") return "red";
        if (status is "IN_PROGRESS" or "QUEUED" or "PENDING" or "WAITING" or "REQUESTED" or "EXPECTED"
            || conclusion is "PENDING" or "EXPECTED" || conclusion.Length == 0) return "running";
        return "running";
    }

    static async Task<PrCommandResult> ReadGh(PrCommand run, string folder, string[] args)
    {
        try { return await run(folder, "gh", args); }
        catch (Exception error)
        {
            var message = error.Message;
            return new PrCommandResult(1, "", string.IsNullOrEmpty(message) ? "Could not read pull requests." : message);
        }
    }

    // Git and gh run with discrete arguments. A worker's GIT_* overrides must not leak into this read.
    public static async Task<PrCommandResult> SpawnRun(string folder, string command, string[] arguments)
    {
        var start = new ProcessStartInfo(command)
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        if (command is "gh" or "git")
        {
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["GIT_CONFIG_COUNT"] = "1";
            start.Environment["GIT_CONFIG_KEY_0"] = "core.longpaths";
            start.Environment["GIT_CONFIG_VALUE_0"] = "true";
        }
        try
        {
            using var process = new Process { StartInfo = start };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new PrCommandResult(process.ExitCode, await stdout, await stderr);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            var stderr = error.Message ?? "";
            // child_process records ENOENT as `missing`. The Windows message does not match that detector.
            if (error is System.ComponentModel.Win32Exception win && win.NativeErrorCode is 2 or 3 && !MissingGhText.IsMatch(stderr))
                stderr = stderr.Length == 0 ? "ENOENT" : stderr + " ENOENT";
            return new PrCommandResult(1, "", stderr);
        }
    }

    static bool Missing(PrCommandResult? result) => result is not null && MissingGhText.IsMatch(result.Stderr ?? "");

    static string FirstLine(PrCommandResult? result)
    {
        if (result is null) return "";
        var stderr = result.Stderr ?? "";
        var text = stderr.Length > 0 ? stderr : (result.Stdout ?? "");
        foreach (var line in Regex.Split(text.Trim(), "\r?\n", RegexOptions.ECMAScript))
            if (line.Length > 0) return line;
        return "";
    }

    sealed class Parsed(bool ok, string reason, JsonArray rows)
    {
        public bool Ok { get; } = ok;
        public string Reason { get; } = reason;
        public JsonArray Rows { get; } = rows;
    }

    static Parsed ParseJson(PrCommandResult? result, string label)
    {
        if (result is null || result.Status != 0)
        {
            var reason = FirstLine(result);
            return new Parsed(false, reason.Length > 0 ? reason : label, []);
        }
        try
        {
            var stdout = result.Stdout ?? "";
            var node = JsonNode.Parse(stdout.Length > 0 ? stdout : "[]");
            return new Parsed(true, "", node as JsonArray ?? []);
        }
        catch { return new Parsed(false, label, []); }
    }

    static JsonObject Fail(string reason) => new()
    {
        ["ok"] = false,
        ["reason"] = reason.Length > 0 ? reason : "Could not read pull requests."
    };

    static JsonNode JsonNull() => JsonNode.Parse("null")!;
    static JsonNode JsonNumber(long number) => number is >= int.MinValue and <= int.MaxValue ? JsonValue.Create((int)number)! : JsonValue.Create(number)!;

    static bool Truthy(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() == JsonValueKind.Null) return node is JsonArray or JsonObject;
        if (value.TryGetValue<string>(out var text)) return text.Length > 0;
        if (value.TryGetValue<bool>(out var flag)) return flag;
        if (value.TryGetValue<int>(out var small)) return small != 0;
        if (value.TryGetValue<double>(out var number)) return number != 0 && !double.IsNaN(number);
        if (value.TryGetValue<long>(out var whole)) return whole != 0;
        return true;
    }

    static string Text(JsonNode? node)
    {
        if (!Truthy(node) || node is not JsonValue value) return "";
        if (value.TryGetValue<string>(out var text)) return text;
        if (value.TryGetValue<bool>(out var flag)) return flag ? "true" : "false";
        if (value.TryGetValue<int>(out var small)) return small.ToString(CultureInfo.InvariantCulture);
        if (value.TryGetValue<long>(out var whole) && (!value.TryGetValue<double>(out var wide) || wide == whole))
            return whole.ToString(CultureInfo.InvariantCulture);
        if (value.TryGetValue<double>(out var number))
        {
            if (double.IsNaN(number)) return "NaN";
            if (double.IsPositiveInfinity(number)) return "Infinity";
            if (double.IsNegativeInfinity(number)) return "-Infinity";
            return number.ToString("R", CultureInfo.InvariantCulture);
        }
        return "";
    }

    static bool TryInteger(JsonNode? node, out long number)
    {
        number = 0;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue<int>(out var small)) { number = small; return true; }
        if (value.TryGetValue<long>(out number)) return true;
        if (value.TryGetValue<double>(out var wide) && double.IsFinite(wide) && Math.Abs(wide) <= 9007199254740991d && wide == Math.Truncate(wide))
        { number = (long)wide; return true; }
        return false;
    }

    static bool TryTime(string text, out long ms)
    {
        ms = 0;
        if (text.Length == 0 || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var parsed))
            return false;
        ms = parsed.ToUnixTimeMilliseconds();
        return true;
    }

    static string FormatTime(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    readonly struct Stamped(string? iso, long ms)
    {
        public string? Iso { get; } = iso;
        public long Ms { get; } = ms;
    }

    static Stamped Stamp(JsonNode? node)
    {
        var text = node is JsonValue value && value.TryGetValue<string>(out var raw) ? raw : "";
        return text.Length > 0 && TryTime(text, out var ms) ? new Stamped(FormatTime(ms), ms) : new Stamped(null, 0);
    }

    sealed class Row
    {
        public long Number;
        public string Title = "", Branch = "", Url = "", State = "open", Body = "";
        public string? OpenedAt, UpdatedAt, MergedAt, ClosedAt;
        public bool Conflicts;
        public JsonArray Checks = [];
        public long? DurationMs;
    }

    static string KindOf(JsonObject pr)
    {
        var state = Text(pr["state"]).ToUpperInvariant();
        if (Truthy(pr["mergedAt"]) || state == "MERGED") return "merged";
        if (Truthy(pr["closedAt"]) || state == "CLOSED") return "closed";
        return "open";
    }

    static JsonArray ChecksOf(JsonObject pr)
    {
        var result = new JsonArray();
        if (pr["statusCheckRollup"] is not JsonArray rollup) return result;
        foreach (var check in rollup)
        {
            if (check is not JsonObject item) continue;
            var name = Truthy(item["name"]) ? Text(item["name"]) : Text(item["context"]);
            if (name.Length == 0) continue;
            result.Add((JsonNode)new JsonObject { ["name"] = name, ["state"] = CheckState(item) });
        }
        return result;
    }

    static Row Normalize(JsonObject pr)
    {
        var opened = Stamp(pr["createdAt"]);
        var merged = Stamp(pr["mergedAt"]);
        return new Row
        {
            Number = TryInteger(pr["number"], out var number) ? number : 0,
            Title = Text(pr["title"]), Branch = Text(pr["headRefName"]), Url = Text(pr["url"]), State = KindOf(pr),
            OpenedAt = opened.Iso, UpdatedAt = Stamp(pr["updatedAt"]).Iso, MergedAt = merged.Iso, ClosedAt = Stamp(pr["closedAt"]).Iso,
            Conflicts = pr["mergeable"] is JsonValue merge && merge.TryGetValue<string>(out var mergeable) && mergeable == "CONFLICTING",
            Checks = ChecksOf(pr), Body = Text(pr["body"]),
            DurationMs = opened.Iso is not null && merged.Iso is not null ? Math.Max(0, merged.Ms - opened.Ms) : null
        };
    }

    static bool ByPlanwharf(Row pr, JsonNode? works)
    {
        if (works is JsonArray array)
            foreach (var work in array)
                if (work is JsonObject obj && TryInteger(obj["number"], out var number) && number == pr.Number) return true;
        return pr.Body.Length > 0 && OpenedByPlanwharf.IsMatch(pr.Body);
    }

    static JsonNode WorkFor(Row pr, JsonNode? works)
    {
        if (works is not JsonArray array) return JsonNull();
        foreach (var item in array)
        {
            if (item is not JsonObject work || !TryInteger(work["number"], out var number) || number != pr.Number) continue;
            var steps = new JsonArray();
            if (work["steps"] is JsonArray list)
                foreach (var step in list)
                {
                    var row = step as JsonObject;
                    steps.Add((JsonNode)new JsonObject { ["title"] = Text(row?["title"]), ["model"] = Text(row?["model"]) });
                }
            return new JsonObject
            {
                ["goal"] = Text(work["goal"]),
                ["startedAt"] = Truthy(work["startedAt"]) ? work["startedAt"]!.DeepClone() : JsonNull(),
                ["completedAt"] = Truthy(work["completedAt"]) ? work["completedAt"]!.DeepClone() : JsonNull(),
                ["lead"] = Text(work["lead"]), ["steps"] = steps
            };
        }
        return JsonNull();
    }

    static List<JsonObject> LiveFixes(JsonNode? fixing)
    {
        var list = new List<JsonObject>();
        if (fixing is not JsonArray array) return list;
        foreach (var item in array)
        {
            if (TryInteger(item, out var bare)) { list.Add(new JsonObject { ["number"] = JsonNumber(bare) }); continue; }
            if (item is not JsonObject obj || !TryInteger(obj["number"], out var number)) continue;
            list.Add(new JsonObject
            {
                ["number"] = JsonNumber(number), ["startedAt"] = obj["startedAt"]?.DeepClone(), ["text"] = obj["text"]?.DeepClone(),
                ["model"] = obj["model"]?.DeepClone(), ["stage"] = obj["stage"]?.DeepClone(), ["activity"] = obj["activity"]?.DeepClone()
            });
        }
        return list;
    }

    static JsonObject? FindNumber(JsonNode? node, long number)
    {
        if (node is not JsonArray array) return null;
        foreach (var item in array)
            if (item is JsonObject obj && TryInteger(obj["number"], out var value) && value == number) return obj;
        return null;
    }

    static JsonNode When(string? text) => text is null ? JsonNull() : JsonValue.Create(text)!;

    static JsonObject Decorate(Row pr, JsonNode? works, JsonNode? fixes, List<JsonObject> fixing)
    {
        var own = ByPlanwharf(pr, works);
        var fix = FindNumber(fixes, pr.Number);
        JsonObject? live = null;
        foreach (var item in fixing)
            if (TryInteger(item["number"], out var number) && number == pr.Number) { live = item; break; }
        var red = pr.Checks.OfType<JsonObject>().Any(check => Text(check["state"]) is "red" or "cancelled");
        var result = fix is null ? "" : Text(fix["result"]);
        // Keep publication distinct from a successful run that had nothing to publish.
        // Older notebooks used "fixed" for a pushed fix; retain that interpretation.
        var outcome = result switch
        {
            "published" or "fixed" => "published",
            "no-change" or "no_change" => "no-change",
            "stopped" => "stopped",
            "push-refused" or "push_refused" or "refused" => "push-refused",
            "failed" or "worker-failed" or "worker_failed" => "failed",
            _ => ""
        };
        var fixText = live is not null && Truthy(live["text"]) ? Text(live["text"]) : fix is not null && Truthy(fix["text"]) ? Text(fix["text"]) : "";
        return new JsonObject
        {
            ["number"] = JsonNumber(pr.Number), ["title"] = pr.Title, ["branch"] = pr.Branch, ["url"] = pr.Url, ["state"] = pr.State,
            ["openedAt"] = When(pr.OpenedAt), ["updatedAt"] = When(pr.UpdatedAt), ["mergedAt"] = When(pr.MergedAt), ["closedAt"] = When(pr.ClosedAt),
            ["conflicts"] = pr.Conflicts, ["checks"] = pr.Checks,
            ["durationMs"] = pr.DurationMs is long duration ? JsonNumber(duration) : JsonNull(),
            ["byPlanwharf"] = own, ["work"] = own ? WorkFor(pr, works) : JsonNull(),
            ["fixed"] = fix is not null && outcome == "published", ["neededFix"] = fix is not null,
            ["fixStatus"] = live is not null ? JsonValue.Create("running") : outcome.Length > 0 ? JsonValue.Create(outcome) : JsonNull(),
            ["fixText"] = fixText,
            ["fixProgress"] = live is null ? JsonNull() : new JsonObject
            {
                ["model"] = Text(live["model"]), ["stage"] = Text(live["stage"]), ["activity"] = Text(live["activity"]),
                ["startedAt"] = Truthy(live["startedAt"]) ? live["startedAt"]!.DeepClone() : JsonNull()
            },
            ["canFix"] = pr.State == "open" && (pr.Conflicts || red) && live is null
        };
    }

    static bool InWindow(JsonNode? at, long now)
    {
        var text = at is JsonValue value && value.TryGetValue<string>(out var raw) ? raw : "";
        return text.Length > 0 && TryTime(text, out var time) && time <= now && time >= now - WindowDays * DayMs;
    }

    static long Newest(JsonObject pr)
    {
        foreach (var key in new[] { "mergedAt", "closedAt", "updatedAt", "openedAt" })
        {
            if (!Truthy(pr[key])) continue;
            return TryTime(Text(pr[key]), out var time) ? time : 0;
        }
        return 0;
    }

    static JsonNode Median(List<long> values)
    {
        if (values.Count == 0) return JsonNull();
        values.Sort();
        var mid = values.Count / 2;
        if (values.Count % 2 == 1) return JsonNumber(values[mid]);
        return JsonNumber((long)Math.Round(((double)values[mid - 1] + values[mid]) / 2d, MidpointRounding.AwayFromZero));
    }

    static JsonArray FailedChecks(PrCommandResult runs, long now)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var parsed = !Missing(runs) && runs.Status == 0 ? ParseJson(runs, "") : new Parsed(false, "", []);
        foreach (var run in parsed.Ok ? parsed.Rows : [])
        {
            if (run is not JsonObject obj) continue;
            var name = Text(obj["name"]).Trim();
            if (!FailedRun.Contains(Text(obj["conclusion"]).ToLowerInvariant()) || name.Length == 0 || !InWindow(obj["createdAt"], now)) continue;
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }
        var failed = new JsonArray();
        // Ordinal name order matches localeCompare for these ASCII names on every machine.
        foreach (var pair in counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(5))
            failed.Add((JsonNode)new JsonObject { ["name"] = pair.Key, ["count"] = pair.Value });
        return failed;
    }

    static JsonObject Compose(JsonArray open, JsonArray merged, JsonArray closed, PrCommandResult runs, long now,
        string state, string author, int offset, JsonNode? works, JsonNode? fixes, List<JsonObject> fixing)
    {
        var seen = new HashSet<long>();
        var rows = new List<Row>();
        foreach (var source in new[] { open, merged, closed })
            foreach (var item in source)
                if (item is JsonObject pr && TryInteger(pr["number"], out var number) && seen.Add(number)) rows.Add(Normalize(pr));
        var decorated = rows.Select(row => Decorate(row, works, fixes, fixing)).ToList();
        var mergedWindow = decorated.Where(pr => Text(pr["state"]) == "merged" && InWindow(pr["mergedAt"], now)).ToList();
        var durations = new List<long>();
        var needed = 0;
        foreach (var pr in mergedWindow)
        {
            if (pr["neededFix"] is JsonValue flag && flag.TryGetValue<bool>(out var yes) && yes) needed++;
            if (TryInteger(pr["durationMs"], out var duration)) durations.Add(duration);
        }
        var summary = new JsonObject
        {
            ["days"] = WindowDays, ["merged"] = mergedWindow.Count, ["medianMergeMs"] = Median(durations),
            ["neededFix"] = needed, ["failedChecks"] = FailedChecks(runs, now)
        };
        var wanted = new List<JsonObject>();
        foreach (var pr in decorated)
        {
            if (Text(pr["state"]) != state) continue;
            var own = pr["byPlanwharf"] is JsonValue flag && flag.TryGetValue<bool>(out var yes) && yes;
            if (author == "planwharf" && !own || author == "others" && own) continue;
            wanted.Add(pr);
        }
        wanted.Sort((a, b) =>
        {
            var byTime = Newest(b).CompareTo(Newest(a));
            if (byTime != 0) return byTime;
            TryInteger(b["number"], out var right);
            TryInteger(a["number"], out var left);
            return right.CompareTo(left);
        });
        var items = new JsonArray();
        for (var index = offset; index < wanted.Count && index < offset + Page; index++) items.Add((JsonNode)wanted[index]);
        var shown = new JsonArray();
        foreach (var item in fixing)
            shown.Add((JsonNode)new JsonObject
            {
                ["number"] = JsonNumber(TryInteger(item["number"], out var number) ? number : 0),
                ["startedAt"] = Truthy(item["startedAt"]) ? item["startedAt"]!.DeepClone() : JsonNull(),
                ["text"] = Truthy(item["text"]) ? item["text"]!.DeepClone() : JsonValue.Create("")!
            });
        return new JsonObject
        {
            ["ok"] = true, ["state"] = state, ["author"] = author, ["offset"] = offset, ["page"] = Page, ["summary"] = summary,
            ["items"] = items, ["more"] = wanted.Count > offset + Page, ["fixing"] = shown
        };
    }
}
