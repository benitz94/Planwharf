using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

/// <summary>Classifies command evidence without treating worker completion as execution.</summary>
public static class CheckOutcomes
{
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string DidNotRun = "did not run";
    public const string TimedOut = "timed out";
    public const string Skipped = "skipped";
    public const string Unknown = "unknown";
    public const string Observed = "observed";
    public const string Reported = "reported";
    public const int SchemaVersion = 1;
    /// <summary>Marks the evidence of the step that checks the whole work independently.</summary>
    public const string Verification = "verification";

    /// <summary>Marks the run that Planwharf made itself, in the project folder, after the work was finished.</summary>
    public const string OwnRun = "ownRun";

    // The only words that overrule exit 0 of Planwharf's own run: the shell saying that the program is not there,
    // or a line that starts with NOT_RUN.
    // Any other, such as "timed out", can be the name of a test that passed.
    static readonly Regex ProgramMissing = new(@"^(?:\S+: )(?:.*: )?(?:command )?not found\s*$|^\s*not[_ -]run\b|is not recognized as (?:an internal|the name)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    static readonly Regex NotRunSignal = new(
        @"\b(not[_ -]run|not[_ -]executed|did[_ -]not[_ -]run|command[_ -]not[_ -]found|enoent|launch[- ]fail(?:ure|ed)|spawn[- ](?:error|failed)|failed to (?:start|launch|spawn)|is not recognized as (?:an internal|the name|a name))\b|\bexit(?:ed)?(?:\s+with)?(?:[ _-]*(?:code|status))?\s*[""']?\s*[:=]?\s*127\b|:\s*not found\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Words that report a timeout. A bare "timeout" is not one: `timeout 600s node …` is the command that
    // limits a run, and tests set `timeout: 5000`. Read as a signal, it turned passing checks into "Tests timed
    // out" (AI_COMPANION_3D, 18 December 2026).
    static readonly Regex TimeoutSignal = new(
        @"\b(?:timed[ _-]?out|etimedout)\b|\btimeouts?\b[^.\n]{0,40}?\b(?:exceeded|expired|reached|elapsed)\b|\b(?:exceeded|reached|hit)\s+(?:the\s+|its\s+|a\s+)?(?:\w+\s+)?timeout\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A test that passed, in the way node, jest, dotnet, go, pytest and unittest print it, and the name that node prints first.
    static readonly Regex PassedTest = new(@"^[ \t]*(?:(?:✔|✓|√|--- PASS:|ok \d+)[ \t]|# Subtest:|Passed[ \t]+[^\s.]+\.\S).*$|^.*(?:[ \t]PASSED(?:[ \t]*\[[^\]\n]*\])?| \.\.\. ok)[ \t]*\r?$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    static readonly Regex SaysExitZero = new(@"^\s*exit(?:ed)?(?:\s+with)?(?:\s+(?:code|status))?\s*[:=]?\s*0(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string CanonicalState(string? state) => state?.Trim().ToLowerInvariant() switch
    {
        "pass" or "passed" => Passed,
        "fail" or "failed" => Failed,
        "not_run" or "not run" or "did not run" or "not executed" => DidNotRun,
        "timeout" or "timed_out" or "timed out" => TimedOut,
        "skip" or "skipped" => Skipped,
        _ => Unknown
    };

    /// <summary>Only trims surrounding whitespace: quoting, case and internal spacing can be significant.</summary>
    public static string NormalizeCommand(string? command) => (command ?? "").Trim();

    public static string? NegativeControl(string? text)
    {
        if (NotRunSignal.IsMatch(text ?? "")) return DidNotRun;
        // A status that is only the word ("timeout", "TIMEOUT") still reports one.
        return TimeoutSignal.IsMatch(text ?? "") || CanonicalState(text) == TimedOut ? TimedOut : null;
    }

    /// <summary>
    /// Input is a command record, not a provider process record. Only exitCode is a command exit;
    /// providerExitCode is deliberately ignored. Callers must establish provenance before passing it.
    /// Raw inputs are retained separately from derived fields for deterministic recomputation.
    /// </summary>
    public static JsonObject Classify(JsonObject evidence)
    {
        var raw = evidence.ContainsKey("rawEvidence")
            ? evidence["rawEvidence"] as JsonObject ?? new JsonObject { ["unparsedEvidence"] = evidence["rawEvidence"]?.DeepClone() }
            : evidence;
        var exit = Integer(raw["exitCode"]);
        var observed = Text(raw["provenance"]) == Observed &&
            (exit.HasValue || Flag(raw, "timedOut") || Flag(raw, "launchFailed"));
        // With an observed exit, only the command's own output can overrule it ("sh: tool: not found" with exit 0).
        // The worker's own words (status, summary, blockers) describe the whole step: "did not repeat the timed-out
        // node run" there made every observed passing command read as "Tests did not run" (job 77a, 13 December 2026).
        var signal = NegativeControl(string.Join("\n", (observed ? new[] { "output", "evidence" } : new[] { "status", "state", "output", "evidence", "summary", "blockers" })
            // "✔ … ignores timed-out provider results" is the name of a test that passed. With exit 0 it had good work
            // sent back twice as "Tests timed out" (owner's attempts 385 and 389, 27 December 2026).
            .Select(key => raw[key]?.ToString() ?? "").Select(text => observed && exit == 0 ? PassedTest.Replace(text, "") : text)));
        // What a command that only reads shows is the text of a file: "(not run)" in a notebook says nothing of the
        // reading itself (owner's attempt-277, 23 December 2026).
        if (observed && exit == 0 && CommandProof.OnlyLooks(Text(raw["command"]))) signal = null;
        if (observed && exit == 0 && Flag(raw, OwnRun)) signal = ProgramMissing.IsMatch(Text(raw["output"]) ?? "") ? DidNotRun : null;
        var claimed = CanonicalState(Text(raw["status"]) ?? Text(raw["state"]));
        // "Exit 0; both previously timed out cases passed" tells of a run before this one. Read as a timeout, it had the
        // same finished work checked again and again (owner's attempt-296, 23 December 2026). It is still only a
        // claim: without an observed exit it proves nothing.
        // "Expected exit 2: the guard refused and the tests did not run" says what had to happen (owner, 30 December 2026).
        if (!observed && claimed == Passed && (SaysExitZero.IsMatch(Text(raw["evidence"]) ?? "") || CommandProof.SaysExpected(Text(raw["evidence"]))) &&
            NegativeControl(string.Join("\n", new[] { "status", "state", "output", "summary", "blockers" }.Select(key => raw[key]?.ToString() ?? ""))) is null)
            signal = null;
        var outcome = exit == 127 || Flag(raw, "launchFailed") || signal == DidNotRun ? DidNotRun
            : Flag(raw, "timedOut") || signal == TimedOut ? TimedOut
            : observed && exit.HasValue ? (exit == 0 || CommandProof.OnlyDiffers(Text(raw["command"]), exit, Text(raw["output"])) ? Passed : Failed)
            : claimed;
        return new JsonObject
        {
            ["command"] = Text(raw["command"]) ?? "",
            ["normalizedCommand"] = NormalizeCommand(Text(raw["command"])),
            ["attemptId"] = Text(raw["attemptId"]),
            ["outcome"] = outcome,
            ["provenance"] = observed ? Observed : Reported,
            ["required"] = !IsFalse(raw["required"]),
            ["runtime"] = !IsFalse(raw["runtime"]),
            ["exitCode"] = exit,
            ["rawEvidence"] = CanonicalJson(raw)
        };
    }

    /// <summary>
    /// Consumes retained TechnicalEvidence entries without changing that API's legacy output.
    /// Entries without a command or output (for example file-write events) are not runtime checks.
    /// Context contains immutable references such as attemptId, resultId, evidencePath, logPath and exitPath.
    /// </summary>
    public static JsonArray ExtractCommands(JsonObject technicalEvidence, JsonObject? context = null)
    {
        var commands = new JsonArray();
        var all = (technicalEvidence["entries"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        // Plain text between commands (a worker's notes, a diff) is not a check: each block became an
        // "(unnamed check)" that never ran and stopped the crew with CHECKS_UNMET (owner, 20 December 2026).
        // With no command at all, the text stays as reported evidence so a bare "PASSED" can never pass.
        var ranCommands = all.Any(entry => !string.IsNullOrWhiteSpace(Text(entry["command"])));
        foreach (var entry in all)
        {
            if (string.IsNullOrWhiteSpace(Text(entry["command"])) && string.IsNullOrWhiteSpace(Text(entry["output"]))) continue;
            if (ranCommands && Text(entry["protocol"]) == "plain" && string.IsNullOrWhiteSpace(Text(entry["command"]))) continue;
            var raw = (JsonObject)entry.DeepClone();
            // A stream event's tool/state flags cannot replace its missing command exit code.
            if (!Integer(raw["exitCode"]).HasValue) raw["provenance"] = Reported;
            foreach (var key in new[] { "attemptId", "resultId", "evidencePath", "logPath", "exitPath" })
                if (context?[key] is { } reference) raw[key] = reference.DeepClone();
            commands.Add((JsonNode)Classify(raw));
        }
        return commands;
    }

    /// <summary>
    /// Evidence must be in chronological attempt order. IDs are opaque and are never sorted.
    /// Every entry is retained; commands contains the effective result after resolving retries.
    /// Only an observed pass can clear an earlier adverse result: of another identified attempt, or of the same one
    /// when it ran the same command again later.
    /// </summary>
    public static JsonObject Aggregate(IEnumerable<JsonObject> evidence)
    {
        var entries = evidence.Select(Classify).ToList();
        // Records saved before plain text was dropped at extraction still hold those blocks as "(unnamed check)"
        // entries (owner's job 80b, 21 December 2026): drop them wherever the same attempt ran a real command.
        var attemptsWithCommands = entries.Where(entry => !string.IsNullOrWhiteSpace(Text(entry["command"])))
            .Select(entry => Text(entry["attemptId"]) ?? "").ToHashSet(StringComparer.Ordinal);
        entries.RemoveAll(entry => string.IsNullOrWhiteSpace(Text(entry["command"])) &&
            Text(entry["rawEvidence"]?["protocol"]) == "plain" &&
            attemptsWithCommands.Contains(Text(entry["attemptId"]) ?? ""));
        PassExpectedFailures(entries);
        var supersededSynthetic = SupersededSyntheticAttempts(entries);
        var verified = VerifiedFrom(entries);
        var ownRun = entries.FindLastIndex(entry => IsObservedPass(entry) && entry["rawEvidence"] is JsonObject raw && Flag(raw, OwnRun));
        var commands = new JsonArray();
        var groups = entries.Select((entry, index) => (Entry: entry, Index: index))
            .Where(item => !IsSupersededSynthetic(item.Entry, supersededSynthetic))
            .GroupBy(item => (Command: Text(item.Entry["normalizedCommand"]) ?? "",
                Anonymous: string.IsNullOrEmpty(Text(item.Entry["normalizedCommand"])) ? item.Index : -1));
        foreach (var group in groups)
        {
            JsonObject? effective = null;
            foreach (var attempt in group.GroupBy(item => Text(item.Entry["attemptId"]) ?? "", StringComparer.Ordinal))
            {
                var candidate = AfterReruns(attempt.Select(item => item.Entry).ToList()).OrderByDescending(EvidenceRank).First();
                var identifiedRetryPass = !string.IsNullOrWhiteSpace(attempt.Key) && effective != null &&
                    !string.IsNullOrWhiteSpace(Text(effective["attemptId"])) &&
                    Text(effective["attemptId"]) != attempt.Key && IsObservedPass(candidate);
                if (effective == null || identifiedRetryPass || EvidenceRank(candidate) > EvidenceRank(effective))
                    effective = candidate;
            }
            // A failure that a later run of the same tests, or of more, settled.
            var settled = Text(effective!["outcome"]) == Failed ? SettlingRun(entries, group.Select(item => item.Index).ToList()) : null;
            // A pass that was only reported is confirmed by the command that really ran, in the same or a later
            // attempt, when the worker wrote it differently (owner's attempt-243, 21 December 2026).
            if ((settled ?? Python3Run(entries, group.Select(item => item.Index).ToList(), effective) ?? (Text(effective["outcome"]) == Passed && !IsObservedPass(effective) ? ConfirmingRun(entries, group.Last().Index) : null)) is { } confirmed)
            {
                var text = effective["command"]?.DeepClone();
                var normalized = effective["normalizedCommand"]?.DeepClone();
                effective = (JsonObject)confirmed.DeepClone();
                effective["command"] = text;
                effective["normalizedCommand"] = normalized;
            }
            var command = (JsonObject)effective.DeepClone();
            // "git merge-base …" that the worker lists without an observed exit tests nothing, so it does not hold
            // finished work back (owner's attempt-248, 21 December 2026). A failure still does.
            var onlyShown = Text(command["outcome"]) == Passed && !IsObservedPass(command) && CommandProof.OnlyShows(Text(command["command"]));
            var onlyReport = Text(command["outcome"]) == Failed && CommandProof.OnlyWritesReport(Text(command["command"]),
                Text(command["rawEvidence"]?["output"]), Text(command["attemptId"]));
            // What a builder only says it ran is no proof, and it is not needed once the independent check of the whole
            // work really ran and passed. A failure is never set aside this way.
            // The same holds for what it says did not run: "the checked-but-not-run note" in a summary.
            // Or for a summary that speaks of a timeout: it is no command, and the later check ran everything.
            var checkedLater = (Text(command["outcome"]) is Passed or DidNotRun || (Text(command["outcome"]) == TimedOut && IsSyntheticReport(command))) && Text(command["provenance"]) == Reported && group.Last().Index < verified;
            // Two workers mistyped their own "python3 -c …" on a document, wrote it again and passed; the final check then
            // passed too, and the first tries still stopped finished work (owner's attempts 335 and 344, 24 December 2026).
            // A failed test, build or program of the project still does.
            // The same when Planwharf's own run of the tests passed afterwards, or when the worker corrected its script and it
            // passed: a check of licence texts, typed with "python3 - <<'PY'", stopped work with 253 tests passed (owner,
            // 28 December 2026).
            var typedBefore = Text(command["provenance"]) == Observed &&
                Text(command["outcome"]) is Failed or DidNotRun && CommandProof.OnlyTyped(Text(command["command"])) &&
                (group.Last().Index < Math.Max(verified, ownRun) || entries.Skip(group.Last().Index + 1).Any(entry => IsObservedPass(entry) &&
                    !string.IsNullOrWhiteSpace(Text(entry["attemptId"])) && Text(entry["attemptId"]) == Text(command["attemptId"]) &&
                    CommandProof.TypedAgain(Text(entry["command"]), Text(command["command"]))));
            // Planwharf ran the project's tests itself afterwards and they passed: how a worker worded its report no longer
            // stops finished work. A check seen to fail, or that the worker says failed or did not run, still does.
            if (group.Last().Index < ownRun && !IsObservedPass(command) && OnlyWords(command))
            {
                command["setAside"] = true;
                onlyShown = true;
            }
            var forOthers = Text(command["outcome"]) == DidNotRun && Text(command["provenance"]) == Reported &&
                CommandProof.LeftForOthers(Text(command["command"]), Text(command["rawEvidence"]?["evidence"]));
            // Only looking around never makes finished work fail. Planwharf's own run of the project's checks still counts.
            var notProject = !IsObservedPass(command) && ((Text(command["outcome"]) != Skipped && CommandProof.OnlyExplores(Text(command["command"])) && !Flag(command["rawEvidence"] as JsonObject ?? [], OwnRun)) ||
                CommandProof.OnlyLooksInPlanwharf(Text(command["command"])) ||
                (Text(command["provenance"]) == Observed && (CommandProof.FoundNothing(Text(command["command"]), Integer(command["exitCode"]), Text(command["rawEvidence"]?["output"])) ||
                    CommandProof.NoSearchHere(Text(command["command"]), Integer(command["exitCode"]), Text(command["rawEvidence"]?["output"])) ||
                    (Text(command["outcome"]) == Failed && CommandProof.OnlyReadAfterCommit(Text(command["command"]), Text(command["rawEvidence"]?["output"]))) ||
                    CommandProof.NamedNoCommit(Text(command["command"]), Integer(command["exitCode"]), Text(command["rawEvidence"]?["output"])))));
            command["required"] = !notProject && !onlyShown && !onlyReport && !checkedLater && !typedBefore && !forOthers && group.Any(item => Flag(item.Entry, "required"));
            command["runtime"] = group.Any(item => Flag(item.Entry, "runtime"));
            command["evidenceIndexes"] = new JsonArray(group.Select(item => (JsonNode?)JsonValue.Create(item.Index)).ToArray());
            commands.Add((JsonNode)command);
        }
        var runtime = commands.OfType<JsonObject>().Where(command => Flag(command, "runtime")).ToList();
        var required = runtime.Where(command => Flag(command, "required")).ToList();
        var observed = runtime.Where(command => Text(command["provenance"]) == Observed).ToList();
        var reported = entries.Where(entry => Flag(entry, "runtime") && Text(entry["provenance"]) == Reported).ToList();
        return new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["outcome"] = Rollup(required),
            ["runtimeChecks"] = runtime.Count,
            ["requiredChecks"] = required.Count,
            ["testsObserved"] = observed.Count,
            ["testsReported"] = reported.Count,
            ["observed"] = Counts(observed),
            ["reported"] = Counts(reported),
            ["entries"] = new JsonArray(entries.Cast<JsonNode?>().ToArray()),
            ["commands"] = commands
        };
    }

    static readonly Regex SaysPassed = new(@"^\s*(?:pass|ok\b|success|succeeded|complete|exit(?:ed)?(?:\s+with)?(?:\s+code)?\s*[:=]?\s*0(?![\d.]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Nothing but words speak against this check, or for it: no exit code says that it failed.
    static bool OnlyWords(JsonObject command)
    {
        if (Text(command["provenance"]) == Observed) return Integer(command["exitCode"]) == 0;
        if ((Text(command["normalizedCommand"]) ?? "").StartsWith("(worker report ", StringComparison.Ordinal)) return true;
        var raw = command["rawEvidence"] as JsonObject;
        var status = Text(raw?["status"]) ?? Text(raw?["state"]);
        return string.IsNullOrWhiteSpace(status) || SaysPassed.IsMatch(status);
    }

    /// <summary>The checks that only a worker's words speak of, set aside because Planwharf's own run passed.</summary>
    public static IReadOnlyList<string> SetAside(JsonObject? checkOutcomes) =>
        checkOutcomes is null ? [] : (EffectiveOutcomes(checkOutcomes)["commands"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(command => Flag(command, "setAside")).Select(command => Text(command["command"]) ?? "").Where(text => text.Length > 0).ToList();

    // A command that had to fail, and really ended with the exit code its worker says is the right one, passed.
    static void PassExpectedFailures(List<JsonObject> entries)
    {
        foreach (var claim in entries.Where(entry => Text(entry["provenance"]) == Reported && Text(entry["outcome"]) == Passed && !string.IsNullOrWhiteSpace(Text(entry["attemptId"]))).ToList())
        {
            var said = Text(claim["rawEvidence"]?["evidence"]);
            var code = CommandProof.ExpectedFailure(Text(claim["command"]), said);
            // A test may refuse to start on purpose, when a variable turns its guard on: only if the same test, started
            // the usual way, really ran in this attempt and its last run passed (owner, 30 December 2026).
            if (code is null && CommandProof.RefusedOnPurpose(Text(claim["command"]), said) is { } refused &&
                entries.LastOrDefault(entry => Text(entry["provenance"]) == Observed && Text(entry["attemptId"]) == Text(claim["attemptId"]) &&
                    CommandProof.Relate(Text(entry["command"]), refused.Normal) == CommandProof.Relation.IsCheck) is { } normal && IsObservedPass(normal)) code = refused.Code;
            if (code is null) continue;
            // A program that refuses can say "the tests did not run": with the code it had to give, that is the right answer.
            foreach (var run in entries.Where(entry => Text(entry["provenance"]) == Observed && Text(entry["outcome"]) is Failed or DidNotRun &&
                !Flag(entry["rawEvidence"] as JsonObject ?? [], "launchFailed") && !ProgramMissing.IsMatch(ActivityEvidence.CommandOutput(Text(entry["rawEvidence"]?["output"]))) &&
                Integer(entry["exitCode"]) == code && Text(entry["attemptId"]) == Text(claim["attemptId"]) &&
                CommandProof.Relate(Text(entry["command"]), Text(claim["command"])) == CommandProof.Relation.IsCheck).ToList())
            {
                run["outcome"] = Passed;
                run["expectedExit"] = code;
            }
        }
    }

    // A check that failed and, after a fix, ran again and passed in the same attempt: its last run counts, as it already
    // does for a Claude worker. The verifier is told to fix what fails, and then its own fix read as "Tests failed"
    // (owner's attempt-255, 22 December 2026). Words alone clear nothing.
    static IEnumerable<JsonObject> AfterReruns(List<JsonObject> runs)
    {
        if (string.IsNullOrWhiteSpace(Text(runs[0]["attemptId"])) || string.IsNullOrWhiteSpace(Text(runs[0]["normalizedCommand"]))) return runs;
        var last = runs.FindLastIndex(run => Text(run["provenance"]) == Observed);
        return last >= 0 && IsObservedPass(runs[last]) ? runs.Where((run, i) => i >= last || Text(run["provenance"]) != Observed) : runs;
    }

    // The index of the first entry of the last independent check, when that check stands on its own: it really ran
    // something that tests, and nothing it ran or named is unmet. Otherwise -1.
    static int VerifiedFrom(List<JsonObject> entries)
    {
        static bool Verifies(JsonObject entry) => entry["rawEvidence"] is JsonObject raw && Flag(raw, Verification);
        var attemptId = Text(entries.LastOrDefault(Verifies)?["attemptId"]);
        if (string.IsNullOrWhiteSpace(attemptId)) return -1;
        var own = entries.Where(entry => Text(entry["attemptId"]) == attemptId).ToList();
        if (!own.Any(entry => IsObservedPass(entry) && Flag(entry, "required") && !CommandProof.OnlyLooks(Text(entry["command"])))) return -1;
        var alone = Aggregate(own.Select(entry =>
        {
            var copy = (JsonObject)entry.DeepClone();
            (copy["rawEvidence"] as JsonObject)?.Remove(Verification);
            return copy;
        }));
        return Text(alone["outcome"]) == Passed ? entries.IndexOf(own[0]) : -1;
    }

    // The verifier's new tests failed, it fixed the program, ran the whole suite and reported the first failure honestly:
    // that failure sent good work back (owner's attempt-263, 22 December 2026). Every attempt that says this check failed
    // must have really run it, and after its last failure a run that holds the same tests must have passed.
    static JsonObject? SettlingRun(List<JsonObject> entries, List<int> group)
    {
        JsonObject? settling = null;
        foreach (var attempt in group.Where(i => Text(entries[i]["outcome"]) == Failed).GroupBy(i => Text(entries[i]["attemptId"]) ?? ""))
        {
            var seen = attempt.Where(i => Text(entries[i]["provenance"]) == Observed).ToList();
            if (string.IsNullOrWhiteSpace(attempt.Key) || seen.Count == 0) return null;
            settling = entries.Skip(seen[^1] + 1).LastOrDefault(entry => IsObservedPass(entry) && !string.IsNullOrWhiteSpace(Text(entry["attemptId"])) &&
                CommandProof.Covers(Text(entry["command"]), Text(entries[seen[^1]]["command"])));
            if (settling is null) return null;
        }
        return settling;
    }

    // The run with "python3" of a check written with "python", on a computer that has no "python": in the same attempt or
    // later, and the last one of them passed. A "python" that really ran and did not pass is not answered by another one.
    static JsonObject? Python3Run(List<JsonObject> entries, List<int> group, JsonObject effective)
    {
        if (IsObservedPass(effective) || CommandProof.WithPython3(Text(effective["command"])) is not { } check) return null;
        if (group.Any(i => Text(entries[i]["provenance"]) == Observed && Text(entries[i]["outcome"]) is not (Passed or DidNotRun))) return null;
        var attemptId = Text(entries[group[^1]]["attemptId"]);
        if (string.IsNullOrWhiteSpace(attemptId)) return null;
        var last = entries.Where((entry, i) => Text(entry["provenance"]) == Observed && Text(entry["outcome"]) != DidNotRun &&
                !string.IsNullOrWhiteSpace(Text(entry["attemptId"])) && (i > group[^1] || Text(entry["attemptId"]) == attemptId))
            .Select(entry => (Entry: entry, Relation: CommandProof.Relate(CommandProof.WithPython3(Text(entry["command"])) ?? Text(entry["command"]), check)))
            .LastOrDefault(item => item.Relation != CommandProof.Relation.Unrelated);
        return last.Entry is not null && last.Relation != CommandProof.Relation.Unclear && IsObservedPass(last.Entry) ? last.Entry : null;
    }

    // The last observed run of the reported check at entries[index], if it passed.
    static JsonObject? ConfirmingRun(List<JsonObject> entries, int index)
    {
        var check = Text(entries[index]["command"]);
        var attemptId = Text(entries[index]["attemptId"]);
        if (string.IsNullOrWhiteSpace(attemptId)) return null;
        var last = entries.Where((entry, i) => Text(entry["provenance"]) == Observed && !string.IsNullOrWhiteSpace(Text(entry["attemptId"])) &&
                (i > index || Text(entry["attemptId"]) == attemptId))
            .Select(entry => (Entry: entry, Relation: CommandProof.Relate(Text(entry["command"]), check)))
            .LastOrDefault(item => item.Relation != CommandProof.Relation.Unrelated);
        return last.Entry is not null && last.Relation != CommandProof.Relation.Unclear && IsObservedPass(last.Entry) ? last.Entry : null;
    }

    static bool IsObservedPass(JsonObject entry) => Text(entry["provenance"]) == Observed && Text(entry["outcome"]) == Passed;

    static bool IsSyntheticReport(JsonObject entry) => (Text(entry["normalizedCommand"]) ?? "").StartsWith("(worker report ", StringComparison.Ordinal);

    static bool IsSyntheticAttemptEntry(JsonObject entry)
    {
        var command = Text(entry["normalizedCommand"]);
        return command == "(worker process)" ||
            (command is not null && command.StartsWith("(worker report ", StringComparison.Ordinal));
    }

    static bool IsSupersededSynthetic(JsonObject entry, HashSet<(string SubTaskId, string AttemptId)> superseded)
    {
        if (!IsSyntheticAttemptEntry(entry)) return false;
        var subTaskId = Text((entry["rawEvidence"] as JsonObject)?["subTaskId"]);
        var attemptId = Text(entry["attemptId"]);
        return !string.IsNullOrWhiteSpace(subTaskId) && !string.IsNullOrWhiteSpace(attemptId) &&
            superseded.Contains((subTaskId, attemptId));
    }

    static HashSet<(string SubTaskId, string AttemptId)> SupersededSyntheticAttempts(List<JsonObject> entries)
    {
        var superseded = new HashSet<(string SubTaskId, string AttemptId)>();
        var bySubTask = new Dictionary<string, List<(string AttemptId, List<JsonObject> Entries)>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var subTaskId = Text((entry["rawEvidence"] as JsonObject)?["subTaskId"]);
            var attemptId = Text(entry["attemptId"]);
            if (string.IsNullOrWhiteSpace(subTaskId) || string.IsNullOrWhiteSpace(attemptId)) continue;
            if (!bySubTask.TryGetValue(subTaskId, out var attempts))
            {
                attempts = [];
                bySubTask[subTaskId] = attempts;
            }
            var existing = attempts.FirstOrDefault(item => string.Equals(item.AttemptId, attemptId, StringComparison.Ordinal));
            if (existing.Entries is null)
            {
                existing = (attemptId, []);
                attempts.Add(existing);
            }
            existing.Entries.Add(entry);
        }
        foreach (var (subTaskId, attempts) in bySubTask)
        {
            var lastCleanPassIndex = -1;
            for (var i = 0; i < attempts.Count; i++)
            {
                var attemptEntries = attempts[i].Entries;
                var hasObservedPass = attemptEntries.Any(IsObservedPass);
                var hasAdverse = attemptEntries.Any(entry =>
                    Text(entry["outcome"]) is DidNotRun or TimedOut or Failed);
                if (hasObservedPass && !hasAdverse) lastCleanPassIndex = i;
            }
            for (var i = 0; i < lastCleanPassIndex; i++)
                superseded.Add((subTaskId, attempts[i].AttemptId));
        }
        return superseded;
    }

    // Adverse evidence wins within an attempt, including a reported negative control.
    static int EvidenceRank(JsonObject entry) => Text(entry["outcome"]) switch
    {
        DidNotRun => 60,
        TimedOut => 50,
        Failed => 40,
        _ when IsObservedPass(entry) => 30,
        Unknown => 20,
        Skipped => 10,
        _ => 0
    };

    static string Rollup(List<JsonObject> required)
    {
        if (required.Count == 0) return Unknown;
        foreach (var state in new[] { DidNotRun, TimedOut, Failed })
            if (required.Any(entry => Text(entry["outcome"]) == state)) return state;
        if (required.All(IsObservedPass)) return Passed;
        if (required.All(entry => Text(entry["outcome"]) == Skipped)) return Skipped;
        return Unknown;
    }

    static JsonObject Counts(List<JsonObject> entries)
    {
        var counts = new JsonObject();
        foreach (var state in new[] { Passed, Failed, DidNotRun, TimedOut, Skipped, Unknown })
            counts[state] = entries.Count(entry => Text(entry["outcome"]) == state);
        return counts;
    }

    /// <summary>
    /// Derived outcomes and counts are discarded and rebuilt from retained raw evidence.
    /// Malformed entries remain unknown checks rather than disappearing from a passing rollup.
    /// Counts in observed describe effective runtime commands; reported counts retain all claims.
    /// </summary>
    public static JsonObject Recompute(JsonObject stored) => Aggregate(
        (stored["entries"] as JsonArray ?? []).Select(entry => entry as JsonObject ??
            new JsonObject { ["unparsedEvidence"] = entry?.DeepClone() }));

    public static string Serialize(JsonObject stored) => Recompute(stored).ToJsonString();

    public static JsonObject Deserialize(string json) => Recompute(
        JsonNode.Parse(json) as JsonObject ?? throw new System.Text.Json.JsonException("Check outcomes must be an object."));

    /// <summary>
    /// Evaluates whether a derived CheckOutcomes object blocks completion.
    /// Failed, timed-out, and did-not-run checks always block; unknown blocks whenever
    /// requiredChecks is omitted or non-zero, runtimeChecks is non-zero, or entries is non-empty.
    /// Truly zero-check records (requiredChecks == 0, runtimeChecks == 0, empty entries) do not block.
    /// </summary>
    public static bool HasUnmetRequiredChecks(JsonObject? checkOutcomes)
    {
        if (checkOutcomes is null) return false;
        var effective = EffectiveOutcomes(checkOutcomes);
        var outcome = CanonicalState(Text(effective["outcome"]));
        if (outcome is Failed or TimedOut or DidNotRun) return true;
        if (UnresolvedRequiredCommands(effective).Count > 0) return true;
        if (outcome is Passed or Skipped) return false;

        var entriesCount = (effective["entries"] as JsonArray)?.Count ?? 0;
        if (entriesCount > 0) return true;

        var requiredChecks = Integer(effective["requiredChecks"]);
        if (!requiredChecks.HasValue || requiredChecks.Value != 0) return true;

        var runtimeChecks = Integer(effective["runtimeChecks"]);
        return runtimeChecks.HasValue && runtimeChecks.Value != 0;
    }

    /// <summary>
    /// Returns unresolved required runtime command records from a CheckOutcomes aggregate.
    /// Reported-only passes are treated as unresolved unless verified by an observed exit code.
    /// </summary>
    public static IReadOnlyList<JsonObject> UnresolvedRequiredCommands(JsonObject? checkOutcomes)
    {
        if (checkOutcomes is null) return [];
        var effective = EffectiveOutcomes(checkOutcomes);
        var effectiveOutcome = CanonicalState(Text(effective["outcome"]));
        if (effective["commands"] is not JsonArray commands || commands.Count == 0) return [];

        var unresolved = new List<JsonObject>();
        foreach (var cmd in commands.OfType<JsonObject>())
        {
            if (IsFalse(cmd["runtime"]) || IsFalse(cmd["required"])) continue;
            var state = CanonicalState(Text(cmd["outcome"]) ?? Text(cmd["status"]) ?? Text(cmd["state"]));
            var provenance = Text(cmd["provenance"]);
            var isUnresolved = state switch
            {
                Failed or TimedOut or DidNotRun or Unknown => true,
                Passed => provenance == Reported || (provenance != Observed && effectiveOutcome != Passed),
                Skipped => false,
                _ => true
            };
            if (isUnresolved) unresolved.Add((JsonObject)cmd.DeepClone());
        }
        return unresolved;
    }

    /// <summary>
    /// Formats a concise summary of unresolved required checks and actionable retry guidance,
    /// or null when no required checks are unmet.
    /// </summary>
    public static string? FormatUnmetSummary(JsonObject? checkOutcomes)
    {
        if (!HasUnmetRequiredChecks(checkOutcomes)) return null;
        var effective = EffectiveOutcomes(checkOutcomes!);
        var unresolved = UnresolvedRequiredCommands(effective);
        var state = EffectiveUnmetState(CanonicalState(Text(effective["outcome"])), unresolved);
        var guidance = state switch
        {
            DidNotRun => "Re-run the required check(s) where the command can launch and record an observed exit code 0.",
            TimedOut => "Re-run the timed-out check(s) until they finish with an observed exit code 0.",
            Failed => "Fix the failing check(s) and re-run until they pass with an observed exit code 0.",
            _ => "Run the required check(s) directly so an observed exit code 0 is recorded."
        };
        if (unresolved.Count == 0)
            return $"Required checks {state} (no observed passing required checks). {guidance}";

        var items = unresolved.Take(5).Select(cmd =>
        {
            var name = Text(cmd["command"]) ?? Text(cmd["normalizedCommand"]);
            if (string.IsNullOrWhiteSpace(name)) name = "(unnamed check)";
            var cmdState = CanonicalState(Text(cmd["outcome"]) ?? Text(cmd["status"]) ?? Text(cmd["state"]));
            var label = cmdState == Passed ? "reported only, unverified" : cmdState;
            return $"{name} ({label})";
        });
        var extra = unresolved.Count > 5 ? $" (+{unresolved.Count - 5} more)" : "";
        return $"Required checks {state} ({string.Join(", ", items)}{extra}). {guidance}";
    }

    /// <summary>One run of a check: in which attempt, when (null when no log says it), how it ended, and the last lines it printed.</summary>
    public sealed record CheckRun(string Attempt, string? At, int? Exit, string Outcome, string Output);

    /// <summary>Every run of a check that was really seen, in order (owner, 30 December 2026: the card said only its name).</summary>
    public static IReadOnlyList<CheckRun> Runs(JsonObject? checkOutcomes, string? command)
    {
        var found = new List<CheckRun>();
        var name = NormalizeCommand(command);
        foreach (var attempt in (checkOutcomes?["entries"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(entry => Text(entry["provenance"]) == Observed && NormalizeCommand(Text(entry["command"])) == name).GroupBy(entry => Text(entry["attemptId"]) ?? ""))
        {
            // The whole log, where it was read, already holds the runs that its end shows again.
            var all = attempt.LastOrDefault(entry => entry["rawEvidence"]?["runs"] is JsonArray);
            var rows = all is null ? attempt.Select(entry => (Raw: entry["rawEvidence"] as JsonObject ?? entry, Outcome: Text(entry["outcome"]) ?? Unknown))
                : all["rawEvidence"]!["runs"]!.AsArray().OfType<JsonObject>().Select(raw => (Raw: raw, Outcome: Integer(raw["exitCode"]) switch
                    { 0 => Passed, 127 => DidNotRun, { } code when code == Integer(all["exitCode"]) => Text(all["outcome"]) ?? Failed, _ => Failed }));
            var own = new List<CheckRun>();
            foreach (var (raw, outcome) in rows)
            {
                var run = new CheckRun(attempt.Key, Text(raw["at"]) ?? Text(raw["sourceTimestamp"]), Integer(raw["exitCode"]), outcome, ActivityEvidence.CommandOutput(Text(raw["output"])).Trim());
                var twice = all is null ? own.FindIndex(before => before.Exit == run.Exit && (before.Output.EndsWith(run.Output, StringComparison.Ordinal) || run.Output.EndsWith(before.Output, StringComparison.Ordinal))) : -1;
                if (twice < 0) own.Add(run);
                else if (own[twice].At is null) own[twice] = own[twice] with { At = run.At };
            }
            found.AddRange(own);
        }
        return found;
    }

    /// <summary>
    /// Normalizes a ProjectChecks / AutonomyRunChecks result into a CheckOutcomes aggregate,
    /// converting exitCode, timedOut, and NegativeControl signals in output into derived outcomes.
    /// </summary>
    public static JsonObject NormalizeCheckResult(ProjectChecks.CheckResult check) =>
        NormalizeCheckResult(new JsonObject
        {
            ["label"] = check.Label,
            ["exitCode"] = check.ExitCode,
            ["timedOut"] = check.TimedOut,
            ["seconds"] = check.Seconds,
            ["output"] = check.Output,
            ["runs"] = RunsJson(check.Runs)
        });

    /// <summary>The suites of a run that had more than one, each as its own check; null for a single run.</summary>
    public static JsonArray? RunsJson(IReadOnlyList<ProjectChecks.CheckResult> runs) => runs.Count == 0 ? null
        : new JsonArray(runs.Select(run => (JsonNode)new JsonObject
        {
            ["label"] = run.Label, ["exitCode"] = run.ExitCode, ["timedOut"] = run.TimedOut, ["seconds"] = run.Seconds, ["output"] = run.Output
        }).ToArray());

    /// <summary>
    /// Normalizes a check-run JsonObject (label/command, exitCode, timedOut, output) into a CheckOutcomes aggregate.
    /// </summary>
    public static JsonObject NormalizeCheckResult(JsonObject check) => Aggregate(
        (check["runs"] as JsonArray)?.OfType<JsonObject>().ToList() is { Count: > 0 } runs
            ? runs.Select(run =>
            {
                var one = (JsonObject)run.DeepClone();
                if (one["attemptId"] is null) one["attemptId"] = check["attemptId"]?.DeepClone();
                return OwnRunEvidence(one);
            }).ToList()
            : [OwnRunEvidence(check)]);

    static JsonObject OwnRunEvidence(JsonObject check)
    {
        var command = Text(check["command"]) ?? Text(check["label"]);
        if (string.IsNullOrWhiteSpace(command)) command = "project check";
        var exit = Integer(check["exitCode"]);
        var timedOut = Flag(check, "timedOut");
        var hasDeclaredState = !string.IsNullOrWhiteSpace(Text(check["status"])) || !string.IsNullOrWhiteSpace(Text(check["state"]));
        var explicitNullExit = !exit.HasValue && check.ContainsKey("exitCode") && check["exitCode"] is null;
        var launchFailed = Flag(check, "launchFailed") || (explicitNullExit && !timedOut && !hasDeclaredState);
        var raw = new JsonObject
        {
            ["command"] = command,
            ["provenance"] = exit.HasValue || timedOut || launchFailed ? Observed : Reported,
            ["exitCode"] = exit,
            ["timedOut"] = timedOut,
            ["launchFailed"] = launchFailed,
            [OwnRun] = true,
            ["required"] = !IsFalse(check["required"]),
            ["runtime"] = !IsFalse(check["runtime"])
        };
        if (Text(check["attemptId"]) is { Length: > 0 } attemptId) raw["attemptId"] = attemptId;
        if (Text(check["output"]) is { Length: > 0 } output) raw["output"] = output;
        if (Text(check["status"]) is { Length: > 0 } status) raw["status"] = status;
        if (Text(check["state"]) is { Length: > 0 } state) raw["state"] = state;
        return raw;
    }

    /// <summary>
    /// Re-aggregates a CheckOutcomes object after excluding older failed "(worker process)" wrapper entries
    /// for subtasks that have since completed on a newer attempt.
    /// </summary>
    public static JsonObject WithoutSupersededWorkerProcessEntries(JsonObject outcomes, IEnumerable<JsonObject> subTasks)
    {
        if (outcomes["entries"] is not JsonArray { Count: > 0 } entries) return outcomes;
        var filtered = WithoutSupersededWorkerProcesses(entries.OfType<JsonObject>().ToList(), subTasks);
        return filtered.Count == entries.Count ? outcomes : Aggregate(filtered);
    }

    /// <summary>The same entries without those "(worker process)" ones.</summary>
    public static List<JsonObject> WithoutSupersededWorkerProcesses(List<JsonObject> entries, IEnumerable<JsonObject> subTasks)
    {
        var latestCompleteAttempts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sub in subTasks)
        {
            if (!string.Equals(Text(sub["status"]), "COMPLETE", StringComparison.Ordinal)) continue;
            var id = Text(sub["id"]) ?? "";
            if (id.Length == 0) continue;
            var latestAttempt = (sub["attemptIds"] as JsonArray ?? [])
                .Select(Text)
                .LastOrDefault(a => !string.IsNullOrEmpty(a)) ?? "";
            if (latestAttempt.Length > 0) latestCompleteAttempts[id] = latestAttempt;
        }
        if (latestCompleteAttempts.Count == 0) return entries;
        return entries.Where(entry =>
        {
            if (!string.Equals(Text(entry["command"]), "(worker process)", StringComparison.Ordinal)) return true;
            var subId = Text(entry["subTaskId"]) ?? Text((entry["rawEvidence"] as JsonObject)?["subTaskId"]);
            var attemptId = Text(entry["attemptId"]) ?? Text((entry["rawEvidence"] as JsonObject)?["attemptId"]);
            return !(subId is { Length: > 0 }
                && attemptId is { Length: > 0 }
                && latestCompleteAttempts.TryGetValue(subId, out var latestAttempt)
                && latestAttempt.Length > 0
                && !string.Equals(latestAttempt, attemptId, StringComparison.Ordinal));
        }).ToList();
    }

    static JsonObject EffectiveOutcomes(JsonObject checkOutcomes) =>
        checkOutcomes["entries"] is JsonArray entries && entries.Count > 0
            ? Recompute(checkOutcomes)
            : checkOutcomes;

    static string EffectiveUnmetState(string outcome, IReadOnlyList<JsonObject> unresolved)
    {
        if (outcome is DidNotRun or TimedOut or Failed or Unknown) return outcome;
        var states = unresolved
            .Select(cmd => CanonicalState(Text(cmd["outcome"]) ?? Text(cmd["status"]) ?? Text(cmd["state"])))
            .ToList();
        foreach (var candidate in new[] { DidNotRun, TimedOut, Failed })
            if (states.Contains(candidate, StringComparer.Ordinal)) return candidate;
        return Unknown;
    }

    static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    // Read the JSON representation so in-memory long values and their persisted form agree.
    // Strings, fractional numbers and values outside the process exit-code range are not exits.
    static int? Integer(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.Number &&
        int.TryParse(value.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;
    static bool Flag(JsonObject obj, string key) => obj[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
    static bool IsFalse(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && !flag;

    static JsonNode? CanonicalJson(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, CanonicalJson(pair.Value)))),
        JsonArray array => new JsonArray(array.Select(CanonicalJson).ToArray()),
        _ => node?.DeepClone()
    };
}
