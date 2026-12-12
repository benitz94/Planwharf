using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    static readonly TimeSpan PullRequestFixTimeout = TimeSpan.FromMinutes(90);
    static readonly TimeSpan PullRequestFixPollInterval = TimeSpan.FromSeconds(3);
    readonly object _pullRequestFixLock = new();
    readonly object _pullRequestStoreLock = new();
    readonly ConcurrentDictionary<string, CancellationTokenSource> _pullRequestStopTokens = new(StringComparer.Ordinal);
    long _pullRequestFixSequence;

    /// <summary>Attaches a pull-request number to the active or newest piece of project work.</summary>
    public JsonObject RememberPullRequest(string projectId, int number, string? url = null)
    {
        if (string.IsNullOrWhiteSpace(projectId) || number <= 0)
            return PullRequestError("Pull request number required.");

        lock (_pullRequestStoreLock)
        {
            var row = EntryRow(projectId);
            var execution = Store["execution"] as JsonObject;
            var megas = (execution?["megaTasks"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Where(item => PullRequestText(item["projectId"]) == projectId)
                .ToList();
            var currentId = PullRequestText(row["megaTaskId"]);
            var mega = megas.FirstOrDefault(item => PullRequestText(item["id"]) == currentId)
                ?? megas.OrderByDescending(item => PullRequestText(item["createdAt"]), StringComparer.Ordinal).FirstOrDefault();
            if (mega is null) return PullRequestError("No work to attach.");

            mega["pullRequest"] = number;
            if (!string.IsNullOrEmpty(url)) mega["pullRequestUrl"] = url[..Math.Min(300, url.Length)];
            Persist();
            return new JsonObject { ["ok"] = true, ["megaTaskId"] = mega["id"]?.DeepClone(), ["number"] = number };
        }
    }

    /// <summary>Returns the panel's project-scoped pull-request work, history, and active fixes.</summary>
    public JsonObject PullRequestContext(string projectId)
    {
        var labels = Roster(projectId).OfType<JsonObject>()
            .Where(item => PullRequestText(item["id"]).Length > 0)
            .ToDictionary(item => PullRequestText(item["id"]), item =>
                string.IsNullOrEmpty(PullRequestText(item["label"])) ? PullRequestText(item["id"]) : PullRequestText(item["label"]),
                StringComparer.Ordinal);
        string Label(JsonNode? id)
        {
            var value = PullRequestText(id);
            return labels.TryGetValue(value, out var label) ? label : value;
        }

        var works = new JsonArray();
        var fixes = new JsonArray();
        lock (_pullRequestStoreLock)
        {
            var execution = Store["execution"] as JsonObject;
            var megas = (execution?["megaTasks"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Where(item => PullRequestText(item["projectId"]) == projectId && PullRequestInt(item["pullRequest"]) is not null)
                .ToList();
            var subtasks = (execution?["subTasks"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            foreach (var mega in megas)
            {
                var work = new JsonObject
                {
                    ["number"] = PullRequestInt(mega["pullRequest"]),
                    ["goal"] = PullRequestFirstLine(PullRequestText(mega["goal"] is null ? mega["title"] : mega["goal"])),
                    ["startedAt"] = mega["approvedAt"]?.DeepClone() ?? mega["createdAt"]?.DeepClone(),
                    ["completedAt"] = mega["completedAt"]?.DeepClone(),
                    ["lead"] = Label(mega["orchestratorModelId"]),
                    ["steps"] = new JsonArray()
                };
                var stepRows = (JsonArray)work["steps"]!;
                foreach (var sub in subtasks.Where(item => PullRequestText(item["megaTaskId"]) == PullRequestText(mega["id"])))
                    stepRows.Add((JsonNode)new JsonObject { ["title"] = PullRequestText(sub["title"]), ["model"] = Label(sub["assignedModelId"]) });
                works.Add((JsonNode)work);
            }

            foreach (var fix in (Store["pullRequestFixes"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(item => PullRequestText(item["projectId"]) == projectId))
            {
                fixes.Add((JsonNode)new JsonObject
                {
                    ["number"] = PullRequestInt(fix["number"]), ["result"] = fix["result"]?.DeepClone(),
                    ["text"] = PullRequestText(fix["text"]), ["at"] = fix["at"]?.DeepClone()
                });
            }
        }

        var fixing = new JsonArray();
        foreach (var pair in PullRequestFixes.Where(pair => pair.Key.StartsWith(projectId + "#", StringComparison.Ordinal)))
        {
            var value = pair.Value;
            var logPath = PullRequestText(value["logPath"]);
            var activity = !string.IsNullOrEmpty(logPath)
                ? OrchestratorState.ClipSummary(Activity.InterpretActivity(OrchestratorState.TailLog(logPath, 8000), null, true) ?? "")
                : "";
            fixing.Add((JsonNode)new JsonObject
            {
                ["number"] = int.TryParse(pair.Key[(projectId.Length + 1)..], out var number) ? number : null,
                ["startedAt"] = value["startedAt"]?.DeepClone(), ["text"] = PullRequestText(value["text"]),
                ["model"] = PullRequestText(value["model"]), ["stage"] = PullRequestText(value["stage"]),
                ["activity"] = activity
            });
        }

        return new JsonObject { ["works"] = works, ["fixes"] = fixes, ["fixing"] = fixing };
    }

    static JsonObject PullRequestError(string reason) => new() { ["ok"] = false, ["reason"] = reason };

    static string PullRequestText(JsonNode? value)
        => value is JsonValue json && json.TryGetValue<string>(out var text) ? text : value?.ToString() ?? "";

    static int? PullRequestInt(JsonNode? value)
    {
        if (value is not JsonValue json || json.GetValueKind() != JsonValueKind.Number) return null;
        if (json.TryGetValue<int>(out var intValue)) return intValue;
        if (json.TryGetValue<long>(out var longValue) && longValue is >= int.MinValue and <= int.MaxValue)
            return (int)longValue;
        if (json.TryGetValue<double>(out var doubleValue) && double.IsFinite(doubleValue)
            && doubleValue == Math.Truncate(doubleValue) && doubleValue is >= int.MinValue and <= int.MaxValue)
            return (int)doubleValue;
        return null;
    }

    static string PullRequestFirstLine(string value)
        => value.Split(["\r\n", "\n"], StringSplitOptions.None)[0];

    static string PullRequestClipFixNote(string? text)
    {
        var value = text ?? "";
        if (value.Length <= 300) return value;
        const string marker = "The commit is saved locally.";
        var at = value.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return value[..300];
        var tail = value[at..];
        if (tail.Length >= 300) return tail[..300];
        var headLength = 300 - tail.Length - 1;
        var head = value[..at][..Math.Min(at, Math.Max(0, headLength))];
        head = PullRequestTrimTrailingWord(head).TrimEnd();
        return head.Length > 0 ? head + "…" + tail : tail;
    }

    static string PullRequestTrimTrailingWord(string value)
    {
        var end = value.Length;
        while (end > 0 && char.IsWhiteSpace(value[end - 1])) end--;
        while (end > 0 && !char.IsWhiteSpace(value[end - 1])) end--;
        return value[..end];
    }

    void PullRequestMarkFix(string projectId, int number, string result, string text, string? worktree = null)
    {
        if (Store["pullRequestFixes"] is not JsonArray fixes)
        {
            fixes = new JsonArray();
            Store["pullRequestFixes"] = fixes;
        }
        var row = fixes.OfType<JsonObject>().FirstOrDefault(item => PullRequestText(item["projectId"]) == projectId && PullRequestInt(item["number"]) == number);
        if (row is null)
        {
            row = new JsonObject { ["projectId"] = projectId, ["number"] = number };
            fixes.Add((JsonNode)row);
        }
        row["result"] = result;
        row["text"] = PullRequestClipFixNote(text) + (worktree is null ? "" : $"\nLocal worktree: {worktree}");
        row["worktree"] = worktree;
        row["at"] = Now();
    }

    /// <summary>Formats the failing check details and log excerpts passed to a PR fix worker.</summary>
    public string FailingChecksWork(int number, JsonObject fix)
    {
        ArgumentNullException.ThrowIfNull(fix);
        var here = OperatingSystem.IsWindows() ? "Windows"
            : OperatingSystem.IsMacOS() ? "macOS"
            : OperatingSystem.IsLinux() ? "Linux"
            : Environment.OSVersion.Platform.ToString();
        var failing = (fix["failing"] as JsonArray ?? []).Select(PullRequestText);
        var parts = new List<string> { $"These checks fail on the pull request: {string.Join(", ", failing)}." };
        foreach (var log in (fix["logs"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var name = PullRequestText(log["name"]);
            var jobId = PullRequestText(log["jobId"]);
            var excerpt = PullRequestText(log["excerpt"]);
            if (!string.IsNullOrEmpty(excerpt))
            {
                parts.Add($"Planwharf read the log of {name}. The lines that name the failure:\n```\n{excerpt}\n```\nThe whole log: `gh run view --job {jobId} --log-failed`.");
            }
            else if (!string.IsNullOrEmpty(jobId))
            {
                parts.Add($"Planwharf could not read the log of {name}: try `gh run view --job {jobId} --log-failed`.");
            }
            else
            {
                parts.Add($"{name} is not a GitHub Actions job: read it with `gh pr checks {number}`.");
            }
        }
        parts.Add($"Reproduce each failure on this computer ({here}), fix the cause (not the test, unless the test is wrong), and commit. A check that runs on another operating system can fail for a reason that does not show here, for example a temporary path compared before it is resolved (on macOS /var is a link to /private/var): find the cause in the code and the log, fix it, and say in your answer which check you could not run here.");
        return string.Join("\n\n", parts);
    }

    /// <summary>Starts a background pull-request fix for the project and pull-request number.</summary>
    public async Task<JsonObject> FixPullRequestAsync(string? projectId, int number)
    {
        if (string.IsNullOrEmpty(Dir) || Options.SpawnWorker is null)
            return PullRequestError("Background fixes need the engine data folder.");
        if (number <= 0)
            return PullRequestError("Pull request number required.");
        if (!IsValidPullRequestProjectId(projectId))
            return PullRequestError("Unusual project id.");

        var key = projectId! + "#" + number.ToString(CultureInfo.InvariantCulture);
        var prefix = projectId + "#";
        var stopCts = new CancellationTokenSource();
        lock (_pullRequestFixLock)
        {
            if (PullRequestFixes.ContainsKey(key))
            {
                stopCts.Dispose();
                return new JsonObject { ["ok"] = true, ["started"] = false, ["reason"] = $"#{number} is already being fixed." };
            }
            if (PullRequestFixes.Keys.Any(other => other.StartsWith(prefix, StringComparison.Ordinal)))
            {
                stopCts.Dispose();
                return PullRequestError("A fix is already running.");
            }
            PullRequestFixes[key] = new JsonObject
            {
                ["startedAt"] = Now(),
                ["text"] = "",
                ["stage"] = "Merging the base branch and reading the failing checks."
            };
            _pullRequestStopTokens[key] = stopCts;
        }

        var modeAtStart = SavingModeOf(projectId);
        NotebookProject? item;
        try
        {
            var plan = await Options.ReadPlan!(CancellationToken.None).ConfigureAwait(false);
            item = (plan.Projects ?? []).FirstOrDefault(entry => entry.Id == projectId);
        }
        catch
        {
            CleanupPullRequestFixRegistration(key, stopCts);
            throw;
        }

        if (string.IsNullOrEmpty(item?.Folder))
        {
            CleanupPullRequestFixRegistration(key, stopCts);
            return PullRequestError("Project folder required.");
        }

        var validProjectId = projectId!;
        var projectFolder = item.Folder;
        var fixId = CreatePullRequestFixId();
        var megaTaskId = "pr-" + number.ToString(CultureInfo.InvariantCulture);
        var worktree = Path.Combine(Dir, "worktrees", validProjectId, megaTaskId, fixId);

        _ = Task.Run(() => WithTeamAsync(validProjectId, async () =>
        {
            await RunPullRequestFixAsync(validProjectId, projectFolder, number, key, fixId, megaTaskId, worktree, modeAtStart, stopCts).ConfigureAwait(false);
            return true;
        }));

        return new JsonObject { ["ok"] = true, ["started"] = true };
    }

    /// <summary>Requests an in-flight background pull-request fix to stop and terminates its worker if running.</summary>
    public JsonObject StopPullRequestFix(string? projectId, int number)
    {
        var key = (projectId ?? "") + "#" + number.ToString(CultureInfo.InvariantCulture);
        int? pid;
        lock (_pullRequestFixLock)
        {
            if (!PullRequestFixes.TryGetValue(key, out var entry))
                return PullRequestError($"No fix of #{number} is running.");
            var updated = (JsonObject)entry.DeepClone();
            updated["stopRequested"] = true;
            updated["stage"] = "Stopping.";
            PullRequestFixes[key] = updated;
            pid = PullRequestInt(updated["pid"]);
        }

        if (_pullRequestStopTokens.TryGetValue(key, out var cts))
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        if (pid is int workerPid && workerPid != 0 && Options.KillWorker is not null)
        {
            try { Options.KillWorker(workerPid); } catch { /* the wait notices the stop anyway */ }
        }
        return new JsonObject { ["ok"] = true };
    }

    async Task RunPullRequestFixAsync(
        string projectId,
        string projectFolder,
        int number,
        string key,
        string fixId,
        string megaTaskId,
        string worktree,
        string modeAtStart,
        CancellationTokenSource stopCts)
    {
        var pr = CreatePrCheck(stopCts.Token);
        var keepLocal = false;
        var prepared = false;
        string? publicationOutcome = null;
        var stoppedText = $"Pull request #{number}: you stopped the fix. Nothing was pushed.";

        JsonObject NoteKept(JsonObject result)
        {
            if (result["kept"]?.GetValueKind() == JsonValueKind.True) keepLocal = true;
            if (result["outcome"] is JsonValue outcome) publicationOutcome = outcome.ToString();
            return result;
        }

        void Say(string type, string text)
        {
            lock (_pullRequestStoreLock)
            {
                Bridge.Event(projectId, type, text, new JsonObject { ["pullRequest"] = number });
                Persist();
            }
        }

        void Done(string type, string text)
        {
            lock (_pullRequestStoreLock)
            {
                var outcome = publicationOutcome ?? (type == "PR_FIX_COMPLETED" ? "fixed" : "failed");
                if (Stopped() && outcome != "published") outcome = "stopped";
                PullRequestMarkFix(projectId, number, outcome, text, keepLocal ? worktree : null);
                Bridge.Event(projectId, type, text, new JsonObject { ["pullRequest"] = number });
                Persist();
            }
        }

        bool Stopped()
        {
            lock (_pullRequestFixLock)
            {
                return PullRequestFixes.TryGetValue(key, out var entry)
                    && entry["stopRequested"]?.GetValueKind() == JsonValueKind.True;
            }
        }

        try
        {
            if (Stopped())
            {
                Done("PR_FIX_FAILED", stoppedText);
                return;
            }
            prepared = true;
            var fix = NoteKept(await pr.PrepareFix(projectFolder, number, worktree).ConfigureAwait(false));
            if (fix["ok"]?.GetValueKind() != JsonValueKind.True)
            {
                Done("PR_FIX_FAILED", $"Pull request #{number} was not fixed: {PullRequestText(fix["reason"])}");
                return;
            }
            if (Stopped())
            {
                Done("PR_FIX_FAILED", stoppedText);
                return;
            }

            var rerunNote = "";
            if (fix["notRun"] is JsonArray { Count: > 0 } notRun)
            {
                var again = await pr.RerunNotRun(projectFolder, notRun).ConfigureAwait(false);
                var names = string.Join(", ", notRun.OfType<JsonObject>().Select(check => PullRequestText(check["name"])));
                var rerunCount = PullRequestInt(again["rerun"]) ?? 0;
                rerunNote = rerunCount > 0
                    ? $"Ran again {(notRun.Count == 1 ? "the check" : "the checks")} GitHub had cancelled (no free machine, not a fault in the code): {names}."
                    : $"GitHub cancelled {names} (not a fault in the code), and running {(notRun.Count == 1 ? "it" : "them")} again was refused: use Re-run failed jobs on GitHub.";
                Say("PR_FIX_STARTED", $"Pull request #{number}: {rerunNote}");
            }

            var conflicts = fix["conflicts"] as JsonArray ?? [];
            var failing = fix["failing"] as JsonArray ?? [];
            if (conflicts.Count == 0 && failing.Count == 0)
            {
                if (Stopped())
                {
                    Done("PR_FIX_FAILED", stoppedText);
                    return;
                }
                var cleanResult = NoteKept(await pr.FinishFix(projectFolder, worktree, fix, number).ConfigureAwait(false));
                var cleanOk = cleanResult["ok"]?.GetValueKind() == JsonValueKind.True;
                var cleanChanged = cleanResult["changed"]?.GetValueKind() == JsonValueKind.True;
                if (Stopped() && (!cleanOk || !cleanChanged))
                {
                    keepLocal = true;
                    Done("PR_FIX_FAILED", stoppedText + $" Local worktree: {worktree}");
                    return;
                }
                if (cleanOk && !cleanChanged && rerunNote.Length > 0)
                {
                    Done("PR_FIX_COMPLETED", $"Pull request #{number}: {rerunNote} Nothing in the code needed changing.");
                    return;
                }
                Done(cleanOk ? "PR_FIX_COMPLETED" : "PR_FIX_FAILED", cleanOk
                    ? $"Pull request #{number}: {(cleanChanged ? "merged " + PullRequestText(fix["base"]) + " and pushed to " + PullRequestText(fix["branch"]) : "nothing needed changing")}."
                    : $"Pull request #{number} was not fixed: {PullRequestText(cleanResult["reason"])}");
                return;
            }

            // Job 75a: the fix builds and tests the pull request's own worktree; its tools must be there first.
            var tools = await RunPrerequisiteCheckAsync(worktree, CancellationToken.None).ConfigureAwait(false);
            if (!tools.Ready)
            {
                keepLocal = true;
                Done("PR_FIX_FAILED", $"Pull request #{number} was not fixed: " + ProjectPrerequisites.Message(tools));
                return;
            }

            var tried = new HashSet<string>(StringComparer.Ordinal);
            JsonObject? model = null;
            JsonObject? info = null;
            int? launchedPid = null;
            JsonObject? completedWorker = null;

            for (var attempt = 0; attempt < 3; attempt++)
            {
                model = PickPullRequestFixModel(projectId, modeAtStart, tried);
                if (model is null)
                {
                    if (tried.Count > 0) keepLocal = true;
                    Done("PR_FIX_FAILED", ExplainNoPullRequestFixModel(projectId, number, modeAtStart, tried));
                    return;
                }

                var modelId = PullRequestText(model["id"]);
                var modelLabel = PullRequestModelLabel(model);
                tried.Add(modelId);

                var branch = PullRequestText(fix["branch"]);
                var started = $"{modelLabel} is fixing pull request #{number} in the background, on {branch}.";
                UpdatePullRequestFixState(key, entry =>
                {
                    if (string.IsNullOrEmpty(PullRequestText(entry["startedAt"]))) entry["startedAt"] = Now();
                    entry["text"] = started;
                    entry["model"] = modelLabel;
                    entry["stage"] = "Working on the fix.";
                });
                lock (_pullRequestStoreLock)
                {
                    PullRequestMarkFix(projectId, number, "started", started);
                    Bridge.Event(projectId, "PR_FIX_STARTED", started, new JsonObject { ["pullRequest"] = number });
                    Persist();
                }

                if (Stopped())
                {
                    Done("PR_FIX_FAILED", stoppedText);
                    return;
                }

                info = BuildPullRequestWorkerInfo(projectId, projectFolder, worktree, megaTaskId, fixId, attempt, number, fix, model);
                var launched = Options.SpawnWorker!(info);
                launchedPid = PullRequestInt(launched?["pid"]);
                var hasPid = Execution.Truthy(launched?["pid"]) && launchedPid is > 0;
                UpdatePullRequestFixState(key, entry =>
                {
                    entry["logPath"] = info["logPath"]?.DeepClone();
                    entry["pid"] = hasPid ? launchedPid : null;
                });
                if (!hasPid)
                {
                    Done("PR_FIX_FAILED", $"Pull request #{number} was not fixed: {modelLabel} did not start.");
                    return;
                }
                // Stop pressed while the model was starting had no process to end yet: end it now.
                if (Stopped() && Options.KillWorker is not null)
                {
                    try { Options.KillWorker(launchedPid!.Value); } catch { /* the wait notices the stop anyway */ }
                }

                var waitOutcome = await WaitForPullRequestWorkerAsync(PullRequestText(info["exitPath"]), launchedPid!.Value, Stopped, stopCts.Token).ConfigureAwait(false);

                if (waitOutcome == "stopped" || Stopped())
                {
                    keepLocal = true;
                    Done("PR_FIX_FAILED", stoppedText);
                    return;
                }
                if (waitOutcome == "timeout")
                {
                    if (Options.KillWorker is not null)
                        try { Options.KillWorker(launchedPid.Value); } catch { /* report the timeout */ }
                    keepLocal = true;
                    Done("PR_FIX_FAILED", $"Pull request #{number} was not fixed: {modelLabel} did not finish in time. Nothing was pushed. Local worktree: {worktree}");
                    return;
                }

                var refused = ReadPullRequestRefusal(PullRequestText(info["logPath"]));
                if (string.IsNullOrEmpty(refused))
                {
                    var identity = new JsonObject
                    {
                        ["resultId"] = info["resultId"]?.DeepClone(),
                        ["attemptId"] = info["attemptId"]?.DeepClone(),
                        ["subTaskId"] = info["subTaskId"]?.DeepClone(),
                        ["megaTaskId"] = info["megaTaskId"]?.DeepClone(),
                        ["provider"] = model["provider"]?.DeepClone(),
                        ["cli"] = model["cli"]?.DeepClone()
                    };
                    completedWorker = WorkerResult.ReadValidatedResult(
                        PullRequestText(info["structuredResultPath"]), identity, PullRequestText(info["exitPath"]));
                    if (PullRequestText(completedWorker?["status"]) != "COMPLETE")
                    {
                        keepLocal = true;
                        var why = DescribePullRequestWorkerFailure(info, completedWorker);
                        Done("PR_FIX_FAILED", $"Pull request #{number} was not fixed: {modelLabel} had {why}. Nothing was pushed. Local worktree: {worktree}");
                        return;
                    }
                    break;
                }

                lock (_pullRequestStoreLock)
                {
                    CoreNoteCredits(modelId, refused);
                    ProviderRefusal.RecordRefusal(Store, modelId, refused, Now());
                    var shortReason = refused.Length > 160 ? refused[..160] : refused;
                    Bridge.Event(projectId, "PR_FIX_STARTED", $"{modelLabel} refused the work ({shortReason}); the next model takes over.",
                        new JsonObject { ["pullRequest"] = number });
                    Persist();
                }
            }

            if (completedWorker is null && !Stopped())
            {
                keepLocal = true;
                Done("PR_FIX_FAILED", ExplainNoPullRequestFixModel(projectId, number, modeAtStart, tried));
                return;
            }

            if (Stopped())
            {
                keepLocal = true;
                Done("PR_FIX_FAILED", stoppedText);
                return;
            }

            UpdatePullRequestFixState(key, entry =>
            {
                entry["stage"] = "Checking the result and pushing.";
                entry["logPath"] = null;
            });

            if (Stopped())
            {
                Done("PR_FIX_FAILED", stoppedText);
                return;
            }

            var result = NoteKept(await pr.FinishFix(projectFolder, worktree, fix, number).ConfigureAwait(false));
            var resultOk = result["ok"]?.GetValueKind() == JsonValueKind.True;
            var resultChanged = result["changed"]?.GetValueKind() == JsonValueKind.True;
            var finalLabel = PullRequestModelLabel(model!);
            if (Stopped() && (!resultOk || !resultChanged))
            {
                keepLocal = true;
                Done("PR_FIX_FAILED", stoppedText + $" Local worktree: {worktree}");
                return;
            }
            if (resultOk && !resultChanged && failing.Count > 0 && conflicts.Count == 0)
            {
                var failingList = string.Join(", ", failing.Select(PullRequestText));
                var verb = failing.Count == 1 ? "fails" : "fail";
                publicationOutcome = "failed";
                Done("PR_FIX_FAILED", $"Pull request #{number} was not fixed: {finalLabel} changed nothing, and {failingList} still {verb}.");
                return;
            }

            var reason = PullRequestText(result["reason"]);
            Done(resultOk ? "PR_FIX_COMPLETED" : "PR_FIX_FAILED", resultOk
                ? $"{finalLabel} fixed pull request #{number}: {reason}"
                : $"Pull request #{number} was not fixed by {finalLabel}: {reason} Nothing was pushed.");
        }
        catch (Exception error)
        {
            keepLocal = prepared && Directory.Exists(worktree);
            Done("PR_FIX_FAILED", $"Pull request #{number} was not fixed: {error.Message}");
        }
        finally
        {
            try
            {
                if (!keepLocal && prepared)
                {
                    try { await pr.RemoveWorktree(projectFolder, worktree).ConfigureAwait(false); } catch { /* ignore */ }
                    var copy = Path.GetFullPath(worktree);
                    var copies = Path.GetFullPath(Path.Combine(Dir!, "worktrees")) + Path.DirectorySeparatorChar;
                    if (copy.StartsWith(copies, StringComparison.OrdinalIgnoreCase) && Directory.Exists(copy))
                    {
                        try { Directory.Delete(copy, recursive: true); } catch { /* ignore */ }
                    }
                }
            }
            finally
            {
                CleanupPullRequestFixRegistration(key, stopCts);
            }
        }
    }

    PrCheck CreatePrCheck(CancellationToken stopToken)
    {
        return new PrCheck(async (folder, command, arguments) =>
        {
            // Stop is checked at the command boundary, immediately before Planwharf publishes.
            if (stopToken.IsCancellationRequested && command == "git" && arguments.FirstOrDefault() == "push")
                return new PrCommandResult(1, "", "The fix was stopped before publication.");
            if (Options.RunCommand is null)
                return await RunPullRequestCommand(folder, command, arguments).ConfigureAwait(false);
            var reply = await Options.RunCommand(command, arguments, new JsonObject { ["cwd"] = folder }).ConfigureAwait(false);
            var status = PullRequestInt(reply?["status"]) ?? PullRequestInt(reply?["exitCode"]) ?? 1;
            return new PrCommandResult(status, PullRequestText(reply?["stdout"]), PullRequestText(reply?["stderr"]));
        });
    }

    static async Task<PrCommandResult> RunPullRequestCommand(string folder, string command, string[] arguments)
    {
        var start = new ProcessStartInfo(command)
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var key in start.Environment.Keys.Cast<string>()
            .Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_CONFIG_COUNT"] = "1";
        start.Environment["GIT_CONFIG_KEY_0"] = "core.longpaths";
        start.Environment["GIT_CONFIG_VALUE_0"] = "true";
        try
        {
            using var process = new Process { StartInfo = start };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            return new PrCommandResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        { return new PrCommandResult(1, "", error.Message); }
    }

    JsonObject? PickPullRequestFixModel(string projectId, string mode, HashSet<string> tried)
    {
        var job = new JsonObject { ["type"] = "IMPLEMENTATION", ["title"] = "Implement" };
        if (mode != "normal") job["savingMode"] = mode;
        var nowMs = PullRequestNowMilliseconds();
        var roster = Roster(projectId).OfType<JsonObject>().ToList();
        var candidates = new JsonArray();
        lock (_pullRequestStoreLock)
        {
            foreach (var candidate in roster)
            {
                var id = PullRequestText(candidate["id"]);
                if (tried.Contains(id)) continue;
                if (!IsPullRequestFixModelUsable(candidate, mode, job)) continue;
                if (ProviderRefusal.ActiveRefusal(Store, id, nowMs) is not null) continue;
                candidates.Add(candidate.DeepClone());
            }
        }
        return OrchestratorTeamModels.LeadQuality(candidates).OfType<JsonObject>().FirstOrDefault();
    }

    bool IsPullRequestFixModelUsable(JsonObject model, string mode, JsonObject job)
    {
        var pool = PullRequestText(model["quotaPoolId"]);
        if (pool.Length == 0) pool = PullRequestText(model["plan"]);
        return Execution.Truthy(model["enabled"])
            && !string.IsNullOrWhiteSpace(PullRequestText(model["provider"]))
            && !string.IsNullOrWhiteSpace(PullRequestText(model["cli"]))
            && model["available"]?.GetValueKind() != JsonValueKind.False
            && model["providerEnabled"]?.GetValueKind() != JsonValueKind.False
            && model["capabilities"]?["canCode"]?.GetValueKind() != JsonValueKind.False
            && !Execution.Truthy(ModelPolicy.UsagePolicy(model, PlansLive)["blocked"])
            && !PlanUsage.PlanExhausted(PlansLive, pool)
            && !CoreIsLowQuota(model)
            && OrchestratorTeamModels.AllowedBySavingMode(mode, model)
            && ModelRoles.PermitsAssignment(model, job);
    }

    string ExplainNoPullRequestFixModel(string projectId, int number, string mode, HashSet<string> tried)
    {
        var roster = Roster(projectId).OfType<JsonObject>().ToList();
        if (tried.Count > 0)
        {
            var buildJob = new JsonObject { ["type"] = "IMPLEMENTATION", ["title"] = "Implement" };
            var nowMs = PullRequestNowMilliseconds();
            var leftOutDetails = new List<string>();
            lock (_pullRequestStoreLock)
            {
                foreach (var item in roster)
                {
                    var id = PullRequestText(item["id"]);
                    if (!Execution.Truthy(item["enabled"]) || tried.Contains(id) || !ModelRoles.PermitsAssignment(item, buildJob))
                        continue;
                    var name = PullRequestModelLabel(item);
                    var left = ModelPolicy.QuotaLeft(item, PlansLive);
                    var pool = PullRequestText(item["quotaPoolId"]);
                    if (pool.Length == 0) pool = PullRequestText(item["plan"]);
                    string why;
                    if (ProviderRefusal.ActiveRefusal(Store, id, nowMs) is not null) why = "refused earlier";
                    else if (PlanUsage.PlanExhausted(PlansLive, pool)) why = "quota spent";
                    else if (CoreIsLowQuota(item))
                        why = left is double pct && double.IsFinite(pct)
                            ? FormattableString.Invariant($"under its limit ({pct}% left)")
                            : "under its limit";
                    else if (!OrchestratorTeamModels.AllowedBySavingMode(mode, item)) why = "left out by the saving mode";
                    else if (item["available"]?.GetValueKind() == JsonValueKind.False) why = "not available";
                    else why = "not usable now";
                    leftOutDetails.Add($"{name}: {why}");
                    if (leftOutDetails.Count >= 8) break;
                }
            }

            var triedLabels = tried.Select(id =>
                roster.FirstOrDefault(item => PullRequestText(item["id"]) == id) is JsonObject found ? PullRequestModelLabel(found) : id);
            var suffix = leftOutDetails.Count > 0 ? $" ({string.Join("; ", leftOutDetails)})" : "";
            return $"Pull request #{number} was not fixed: {string.Join(", ", triedLabels)} refused the work, and no other model with the Build role can take it{suffix}. Nothing was pushed.";
        }

        if (mode == "normal")
            return $"Pull request #{number} was not fixed: no model with the Build role in this project is above its quota limit.";

        var leftOut = new JsonArray();
        foreach (var item in roster.Where(item => Execution.Truthy(item["enabled"])
            && item["available"]?.GetValueKind() != JsonValueKind.False
            && !OrchestratorTeamModels.AllowedBySavingMode(mode, item)))
        {
            leftOut.Add((JsonNode?)JsonValue.Create(PullRequestModelLabel(item)));
        }

        var underLimit = new JsonArray();
        foreach (var item in roster.Where(item => Execution.Truthy(item["enabled"])
            && OrchestratorTeamModels.AllowedBySavingMode(mode, item)
            && CoreIsLowQuota(item)))
        {
            underLimit.Add((JsonNode?)JsonValue.Create(PullRequestModelLabel(item)));
        }

        var blocked = SavingMode.BlockedReason(new JsonObject
        {
            ["mode"] = mode,
            ["title"] = $"pull request #{number}",
            ["role"] = "Build",
            ["leftOut"] = leftOut,
            ["underLimit"] = underLimit
        });
        return $"Pull request #{number} was not fixed: {blocked}";
    }

    JsonObject BuildPullRequestWorkerInfo(
        string projectId,
        string projectFolder,
        string worktree,
        string megaTaskId,
        string fixId,
        int attempt,
        int number,
        JsonObject fix,
        JsonObject model)
    {
        var work = new List<string>();
        var conflicts = fix["conflicts"] as JsonArray ?? [];
        var failing = fix["failing"] as JsonArray ?? [];
        var baseBranch = PullRequestText(fix["base"]);
        if (conflicts.Count > 0)
        {
            var conflictNames = string.Join(", ", conflicts.Select(PullRequestText));
            work.Add($"The merge of origin/{baseBranch} into this branch stopped on conflicts in: {conflictNames}. Resolve each conflict keeping what both sides meant (the branch's own work and what {baseBranch} added since), remove every conflict marker, and finish the merge with git add and git commit --no-edit.");
        }
        if (failing.Count > 0) work.Add(FailingChecksWork(number, fix));
        work.Add("Run the project's own checks before you finish. Commit on this branch; do not push, do not create branches, do not open pull requests: Planwharf pushes when you are done.");

        var attemptText = attempt.ToString(CultureInfo.InvariantCulture);
        var results = Path.Combine(Dir!, "pr-fixes", projectId, fixId, attemptText);
        Directory.CreateDirectory(results);
        var attemptId = fixId + "-" + attemptText;
        var resultId = attemptId + "-result";

        return new JsonObject
        {
            ["projectId"] = projectId,
            ["linkedFolder"] = projectFolder,
            ["folder"] = worktree,
            ["megaTaskId"] = megaTaskId,
            ["subTaskId"] = fixId,
            ["attemptId"] = attemptId,
            ["resultId"] = resultId,
            // The worktree check reads the data folder from the result path: <data>/pr-fixes/<file>.
            ["resultPath"] = Path.Combine(Dir!, "pr-fixes", attemptId + ".result"),
            ["structuredResultPath"] = Path.Combine(results, "result.json"),
            ["exitPath"] = Path.Combine(results, "exit.json"),
            ["logPath"] = Path.Combine(results, "worker.log"),
            ["worker"] = model.DeepClone(),
            ["job"] = new JsonObject
            {
                ["kind"] = "build",
                ["title"] = $"Fix pull request #{number}",
                ["detail"] = string.Join("\n\n", work)
            },
            ["slice"] = $"Fix pull request #{number}"
        };
    }

    async Task<string> WaitForPullRequestWorkerAsync(string exitPath, int pid, Func<bool> stopped, CancellationToken stopToken)
    {
        var deadline = Environment.TickCount64 + (long)PullRequestFixTimeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline && !File.Exists(exitPath) && !stopped())
        {
            if (Options.IsProcessAlive is not null && !Options.IsProcessAlive(pid)) return "ended";
            try { await Task.Delay(PullRequestFixPollInterval, stopToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        if (stopped() || stopToken.IsCancellationRequested) return "stopped";
        return File.Exists(exitPath) ? "exit" : "timeout";
    }

    static string DescribePullRequestWorkerFailure(JsonObject info, JsonObject? completed)
    {
        if (completed is not null)
            return $"worker result {PullRequestText(completed["status"])}: {PullRequestText(completed["summary"])}";

        var exitPath = PullRequestText(info["exitPath"]);
        if (!File.Exists(exitPath)) return "a missing worker exit record";
        var exit = WorkerResult.ReadJSON(exitPath) as JsonObject;
        if (exit is null) return "a malformed worker exit record";
        if (PullRequestInt(exit["exitCode"]) is int code && code != 0)
            return $"a nonzero worker exit ({code})";
        var resultPath = PullRequestText(info["structuredResultPath"]);
        if (!File.Exists(resultPath)) return "a missing structured worker result";
        if (WorkerResult.ReadJSON(resultPath) is null) return "a malformed structured worker result";
        return "an uncorrelated or invalid worker completion";
    }

    static string? ReadPullRequestRefusal(string logPath)
    {
        if (string.IsNullOrEmpty(logPath)) return null;
        var said = "";
        try
        {
            if (File.Exists(logPath))
            {
                var text = File.ReadAllText(logPath);
                said = text.Length > 20000 ? text[^20000..] : text;
            }
        }
        catch { /* no log */ }
        return ProviderRefusal.RefusalReason(said);
    }

    void UpdatePullRequestFixState(string key, Action<JsonObject> mutate)
    {
        lock (_pullRequestFixLock)
        {
            if (!PullRequestFixes.TryGetValue(key, out var current)) return;
            var updated = (JsonObject)current.DeepClone();
            mutate(updated);
            PullRequestFixes[key] = updated;
        }
    }

    void CleanupPullRequestFixRegistration(string key, CancellationTokenSource stopCts)
    {
        lock (_pullRequestFixLock)
        {
            PullRequestFixes.TryRemove(key, out _);
            if (_pullRequestStopTokens.TryGetValue(key, out var current) && ReferenceEquals(current, stopCts))
                _pullRequestStopTokens.TryRemove(key, out _);
        }
        stopCts.Dispose();
    }

    string CreatePullRequestFixId()
    {
        var seq = Interlocked.Increment(ref _pullRequestFixSequence);
        var millis = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return "fix-" + ToBase36(millis) + "-" + ToBase36(seq);
    }

    static string ToBase36(long value)
    {
        const string alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (value <= 0) return "0";
        Span<char> buffer = stackalloc char[16];
        var index = buffer.Length;
        while (value > 0)
        {
            buffer[--index] = alphabet[(int)(value % 36)];
            value /= 36;
        }
        return new string(buffer[index..]);
    }

    double PullRequestNowMilliseconds()
        => DateTimeOffset.TryParse(Now(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUnixTimeMilliseconds()
            : double.NaN;

    static string PullRequestModelLabel(JsonObject model)
    {
        var label = PullRequestText(model["label"]);
        return label.Length > 0 ? label : PullRequestText(model["id"]);
    }

    static bool IsValidPullRequestProjectId(string? projectId)
    {
        if (string.IsNullOrEmpty(projectId) || projectId.Length > 100) return false;
        foreach (var ch in projectId)
        {
            if (ch is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-'))
                return false;
        }
        return true;
    }
}
