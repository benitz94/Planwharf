// Port of engine/worker-result.cjs.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public static class WorkerResult
{
    static string? Text(JsonNode? node, string key) => StructuredFinal.String(StructuredFinal.Field(node, key));
    static bool Strings(JsonNode? node) => node is JsonArray a && a.All(x => StructuredFinal.String(x) is not null);

    public static JsonNode? ReadJSON(string? file)
    {
        try
        {
            if (file is null || new FileInfo(file).Length > 1024 * 1024) return null;
            var text = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            return JsonNode.Parse(text.StartsWith('\uFEFF') ? text[1..] : text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { return null; }
    }

    public static bool ValidateResult(JsonNode? result, JsonObject identity)
    {
        if (result is not JsonObject r) return false;
        foreach (var key in StructuredFinal.IdentityKeys)
            if (Text(r, key) is not { Length: > 0 } value || value != Text(identity, key)) return false;
        if (Text(r, "status") is not ("COMPLETE" or "FAILED" or "BLOCKED") ||
            Text(r, "summary") is not { } summary || StructuredFinal.Trim(summary).Length == 0 || Text(r, "nextAction") is null) return false;
        if (r.ContainsKey("createdAt") && (Text(r, "createdAt") is not { } date ||
            !DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out _))) return false;
        if (!Strings(r["filesChanged"]) || !Strings(r["blockers"]) || r["tests"] is not JsonArray tests) return false;
        if (!tests.All(t => Text(t, "command") is not null && Text(t, "status") is "PASSED" or "FAILED" or "NOT_RUN" && Text(t, "evidence") is not null)) return false;
        return !r.ContainsKey("sources") || Strings(r["sources"]);
    }

    public static JsonObject? ReadValidatedResult(string file, JsonObject identity, string exitFile)
    {
        var result = ReadJSON(file);
        var exit = ReadJSON(exitFile);
        if (!ValidateResult(result, identity) || exit is not JsonObject record || Text(exit, "attemptId") != Text(identity, "attemptId") ||
            record["exitCode"] is not JsonValue code || !code.TryGetValue<double>(out var number) || !double.IsFinite(number) || Math.Truncate(number) != number) return null;
        if (StructuredFinal.Truthy(identity["provider"]) && !JsonNode.DeepEquals(identity["provider"], record["provider"]) ||
            StructuredFinal.Truthy(identity["cli"]) && !JsonNode.DeepEquals(identity["cli"], record["model"])) return null;
        if (Text(result, "status") == "COMPLETE" && number != 0) return null;
        var copy = result!.DeepClone().AsObject();
        // The runner stamps the exit record, so a worker need not spend a call on the clock.
        if (!StructuredFinal.Truthy(copy["createdAt"]) && record.ContainsKey("createdAt")) copy["createdAt"] = record["createdAt"]?.DeepClone();
        copy["exitCode"] = record["exitCode"]!.DeepClone();
        copy["evidencePath"] = file;
        return copy;
    }

    public static string ResultContract(JsonObject opts)
    {
        if (!StructuredFinal.Truthy(opts["structuredResultPath"])) return "";
        var template = new JsonObject();
        foreach (var key in StructuredFinal.IdentityKeys)
        {
            var source = key == "attemptId" ? "attempt" : key;
            if (opts.ContainsKey(source)) template[key] = opts[source]?.DeepClone();
        }
        template["status"] = "COMPLETE | FAILED | BLOCKED";
        template["summary"] = "What actually happened";
        template["filesChanged"] = new JsonArray();
        template["tests"] = JsonNode.Parse("""[{"command":"Exact command or check","status":"PASSED | FAILED | NOT_RUN","evidence":"Observed outcome; do not invent execution"}]""");
        template["blockers"] = new JsonArray();
        template["nextAction"] = "Remaining work or recommended next step";
        var json = template.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        const string tail = "Use one status from the listed choices. Record only observed work and tests. Run each check you list as its own command, with no pipe and nothing after it, and copy that command exactly into tests: Planwharf confirms it from its exit code. Start each check only after the one before it has ended. If a command is right only when it fails, such as a refused input, start its evidence with \"Expected exit N\", where N is the exit code you saw; a run of tests must always end with 0, except one that a variable before it makes refuse to start, when you also ran the same command without the variable, on its own, and it passed. No tests means an empty array. Exit 0 alone is not completion. For research, include reportPath (the absolute report.md path), sources (URLs), and recommendedNextAction.";
        if (StructuredFinal.SupportsFinalResult(opts["model"]))
            return "Planwharf structured result contract:\nFinish by returning this object as your structured final output, with these exact identity fields. Do not write a result file; Planwharf saves it and records the time:\n" + json + "\n" + tail;
        // Antigravity stopped writing the result file after its CLI changed (owner, attempts 214 to 230, December 2026);
        // its final answer is read as the fallback, like Claude's.
        // Saved models often name only the provider (owner's attempt-231 had no adapter field), as AdapterFor allows.
        var adapterId = StructuredFinal.String(StructuredFinal.Field(opts["model"], "adapter")) ?? StructuredFinal.String(StructuredFinal.Field(opts["model"], "provider"));
        var answerCopy = adapterId == "antigravity"
            ? " Also end your final answer with the same object in a ```json block."
            : "";
        return "Planwharf structured result contract:\nWrite one UTF-8 JSON object to " + Text(opts, "structuredResultPath") + ". If a write_result tool is provided, submit the JSON through that tool instead of writing the result with write_file." + answerCopy + " Use these exact identity fields:\n" + json + "\n" + tail + " Keep the text execution evidence separate.";
    }

    // A COMPLETE result naming a nonexistent file is a false claim. A missing path is accepted only when Git tracks it,
    // or when it was there, unknown to Git, before the worker started: that is what a deletion looks like.
    public static string[] MissingClaims(JsonNode? result, string folder, IReadOnlySet<string>? before = null)
    {
        if (Text(result, "status") != "COMPLETE" || StructuredFinal.Field(result, "filesChanged") is not JsonArray files) return [];
        return files.Select(StructuredFinal.String).Where(f => f is not null && StructuredFinal.Trim(f).Length > 0)
            .Select(f => f!).Where(f => !Known(f, folder, before)).ToArray();
    }

    static bool Known(string file, string folder, IReadOnlySet<string>? before)
    {
        var full = Path.GetFullPath(file, Path.GetFullPath(folder));
        return Path.Exists(full) || before?.Contains(full) == true || Tracked(file, folder);
    }

    /// <summary>The files of a folder that Git does not know, read before a worker starts: once one is removed, nothing else says it was there.</summary>
    public static IReadOnlySet<string> UntrackedFiles(string folder)
    {
        var files = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        try
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = folder, CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = new System.Text.UTF8Encoding(false)
            };
            foreach (var arg in new[] { "ls-files", "--others", "--exclude-standard", "-z" }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000)) { process.Kill(true); return files; }
            if (!Diary.Settled("git ls-files", stdout, stderr) || process.ExitCode != 0) return files;
            var root = Path.GetFullPath(folder);
            foreach (var file in stdout.Result.Split('\0', StringSplitOptions.RemoveEmptyEntries)) files.Add(Path.GetFullPath(file, root));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { }
        return files;
    }

    static readonly System.Text.RegularExpressions.Regex Note = new(@"^(\S.*?)\s+\([^()]*\)\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // "plan.md (ignored local file)": a worker's note after the name of a file that is there. Read as part of the name, it
    // failed finished work (owner's attempt-277, 23 December 2026).
    static JsonObject WithoutNotes(JsonObject result, string folder, IReadOnlySet<string>? before)
    {
        if (Text(result, "status") != "COMPLETE" || result["filesChanged"] is not JsonArray files) return result;
        var names = files.Select(file => StructuredFinal.String(file) is { } text && Note.Match(text) is { Success: true } note
            && !Known(text, folder, before) && Known(note.Groups[1].Value, folder, before) ? JsonValue.Create(note.Groups[1].Value) : file?.DeepClone()).ToArray();
        if (JsonNode.DeepEquals(files, new JsonArray(names.Select(name => name?.DeepClone()).ToArray()))) return result;
        var copy = result.DeepClone().AsObject();
        copy["filesChanged"] = new JsonArray(names);
        return copy;
    }

    static bool Tracked(string file, string folder)
    {
        try
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = folder, CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "ls-files", "--error-unmatch", "--", file }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Task.WaitAll(stdout, stderr);
            return process.ExitCode == 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { return false; }
    }

    public static JsonObject RejectMissingClaims(JsonObject result, string folder, IReadOnlySet<string>? before = null)
    {
        result = WithoutNotes(result, folder, before);
        var missing = MissingClaims(result, folder, before);
        if (missing.Length == 0) return result;
        var copy = result.DeepClone().AsObject();
        copy["status"] = "FAILED";
        copy["blockers"]!.AsArray().Add((JsonNode?)JsonValue.Create("Planwharf found no such file: " + string.Join(", ", missing)));
        return copy;
    }

    public static bool ReportExists(JsonObject result, string folder)
    {
        if (Text(result, "reportPath") is not { Length: > 0 } report) return false;
        try
        {
            if (Path.GetFullPath(report) != Path.Combine(Path.GetFullPath(folder), "report.md")) return false;
            var info = new FileInfo(report);
            return info.Exists && (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0 && info.Length > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// Truthful check classification for a worker result. Worker COMPLETE and tests[].status PASSED are
    /// reported only; they become observed only through a stream entry with a recorded command exit code.
    /// NOT_RUN, exit 127, command-not-found, timeouts and a failing process exit outrank worker prose.
    /// The raw result, including tests[], is not modified. Pass the provider's process exit code and,
    /// optionally, ActivityEvidence.TechnicalEvidence output for the same attempt.
    /// </summary>
    public static JsonObject ClassifyChecks(JsonNode? result, int? exitCode, JsonObject? technicalEvidence = null)
    {
        var attemptId = Text(result, "attemptId");
        var evidence = new List<JsonObject>();
        // A negative signal in status, summary or blockers is its own failing check, not a pass.
        foreach (var signal in StructuredFinal.NegativeControls(result).OfType<JsonObject>())
        {
            var source = signal["source"]!.GetValue<string>();
            if (source.StartsWith("tests[", StringComparison.Ordinal)) continue;
            var state = signal["signal"]!.GetValue<string>() == CheckOutcomes.TimedOut ? "timeout" : "NOT_RUN";
            evidence.Add(Entry("(worker report " + source + ")", attemptId, state, signal["text"]?.GetValue<string>()));
        }
        if (exitCode is { } code && code != 0)
        {
            var entry = Entry("(worker process)", attemptId, code == 127 ? "NOT_RUN" : "FAILED", "exit code " + code.ToString(CultureInfo.InvariantCulture));
            entry["exitCode"] = code;
            entry["provenance"] = CheckOutcomes.Observed;
            evidence.Add(entry);
        }
        if (technicalEvidence is not null)
        {
            var context = new JsonObject();
            if (attemptId is not null) context["attemptId"] = attemptId;
            // A recorded integer exit code is the only thing that makes a stream entry observed.
            var stream = (JsonObject)technicalEvidence.DeepClone();
            foreach (var entry in (stream["entries"] as JsonArray ?? []).OfType<JsonObject>())
                if (entry["exitCode"] is JsonValue recorded && recorded.GetValueKind() == JsonValueKind.Number)
                    entry["provenance"] = CheckOutcomes.Observed;
            foreach (var command in CheckOutcomes.ExtractCommands(stream, context).OfType<JsonObject>()) evidence.Add(command);
        }
        // Retained command observations precede worker claims so an observed negative result wins
        // a same-outcome tie without allowing a reported negative control to be hidden by a pass.
        foreach (var claim in StructuredFinal.TestClaims(result).OfType<JsonObject>())
            evidence.Add(Entry(claim["command"]!.GetValue<string>(), attemptId, claim["status"]?.GetValue<string>(), claim["evidence"]?.GetValue<string>()));
        var outcome = CheckOutcomes.Aggregate(evidence);
        outcome["workerStatus"] = Text(result, "status");
        outcome["processExitCode"] = exitCode;
        return outcome;
    }

    static JsonObject Entry(string command, string? attemptId, string? status, string? evidence) => new()
    {
        ["command"] = command,
        ["attemptId"] = attemptId,
        ["status"] = status,
        ["evidence"] = evidence,
        ["provenance"] = CheckOutcomes.Reported
    };
}
