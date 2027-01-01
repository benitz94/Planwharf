// Port of engine/orchestrator.js autonomy, decisions and supervisor surface.
// setAutonomy, stopAutonomy, askLeadDecision, projectFiles, planByLead, assignByLead,
// runAutonomyStep, continueAfterStop, autonomyTick, reviewSnapshot, supervisorRequest,
// answerDecision, resumeAfterStall, delegateDecision, setDecisionAuto, setDefaultDecisionAuto,
// decisionsInbox.
using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    // A project still running its last step is skipped: its next tick picks up without interference.
    // The time each project's automatic step began. One that does not end is written to the diary: on 28 December 2026
    // the owner's project did nothing for 39 minutes after Let the crew do it, and no record said where it was.
    readonly ConcurrentDictionary<string, long> _autonomyBusy = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, string> _autonomyAt = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, string> _autonomyTold = new(StringComparer.Ordinal);
    public static long AutonomySlowMs { get; set; } = 120_000;

    // The last line of each kind, by "project:kind": the diary gets a line only when it changes.
    public IReadOnlyDictionary<string, string> AutonomyDiary => _autonomyTold;

    void AutonomyTell(string projectId, string kind, string text)
    {
        var key = projectId + ":" + kind;
        if (_autonomyTold.TryGetValue(key, out var told) && told == text) return;
        _autonomyTold[key] = text;
        Diary.Log($"automatic work of {projectId}: {text}");
    }

    // The supervisor instance is created lazily on first use; the review callback calls the lead adapter.
    Supervisor? _supervisor;
    readonly object _supervisorLock = new();

    public JsonObject ObserveSupervisor(JsonObject snapshot) => AutonomySupervisor().Observe(snapshot);

    Supervisor AutonomySupervisor()
    {
        if (_supervisor is not null) return _supervisor;
        lock (_supervisorLock)
        {
            if (_supervisor is not null) return _supervisor;
            _supervisor = new Supervisor(_dir, review: input => AutonomyReviewSnapshotAsync(input).AsTask(), now: _now);
        }
        return _supervisor;
    }

    // autonomyActive: settings.enabled && settings.sessionId === sessionId && store.mode === 'auto'
    public bool AutonomyActive(string projectId)
    {
        var settings = (Store["autonomy"] as JsonObject)?[projectId] as JsonObject;
        return Truthy(settings?["enabled"]) && Text(settings?["sessionId"]) == _sessionId
            && Text(Store["mode"]) == "auto";
    }

    // setAutonomy: validates project exists, sets or clears settings, notes and persists.
    public async Task<JsonObject> SetAutonomyAsync(string projectId, bool enabled, CancellationToken cancellationToken = default)
    {
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var item = (plan.Projects ?? []).FirstOrDefault(item => item.Id == projectId);
        if (item is null)
            return new JsonObject { ["ok"] = false, ["reason"] = "project not found" };
        if (Store["autonomy"] is not JsonObject autonomy) { autonomy = new JsonObject(); Store["autonomy"] = autonomy; }
        autonomy[projectId] = enabled ? Autonomy.CreateSettings(_sessionId, _now()) : new JsonObject { ["enabled"] = false };
        if (enabled)
        {
            GoalSplitUnpause(projectId);
            // The owner's press on work that has failed: it starts again once.
            if (FailedWork(projectId, Text(EntryRow(projectId)["megaTaskId"])) is { } failed)
                ((JsonObject)autonomy[projectId]!)["startAgain"] = Text(failed["id"]);
            if (GoalSplitRecord(projectId) is { } split && Text(split["stage"]) != "complete"
                && Text(EntryRow(projectId)["goalSize"]?["override"]) != "whole"
                && GoalSplitting.GoalId(GoalSizeGoal(item)) == Text(split["goalId"]))
                ((JsonObject)autonomy[projectId]!)["started"] = true;
        }
        else GoalSplitPause(projectId, "OWNER_STOPPED", "The owner stopped the split chain. Continue when ready.");
        Note(projectId, enabled ? "Project autonomy enabled for this session." : "Project autonomy disabled.");
        Persist();
        var snapshot = await TickAsync(projectId, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["ok"] = true, ["snapshot"] = AutonomySnapshotJson(plan, projectId) };
    }

    // stopAutonomy: sets stopReason on the settings, notes the reason, persists.
    void AutonomyStop(string projectId, JsonObject settings, string reason)
    {
        settings["stopReason"] = reason;
        if (reason is not ("GOAL_PART_BUILT" or "GOAL_REACHED") && !Truthy(GoalSplitRecord(projectId)?["chainPaused"]))
            GoalSplitPause(projectId, reason, "The split chain paused: " + reason);
        Note(projectId, "Project autonomy stopped: " + reason);
        Persist();
    }

    // ==================== autonomyTick ====================

    public async Task AutonomyTickAsync(CancellationToken cancellationToken = default)
    {
        if (IsShuttingDown) return;
        var autonomy = Store["autonomy"] as JsonObject;
        if (autonomy is null || !autonomy.Any(pair => Truthy((pair.Value as JsonObject)?["enabled"]))) return;
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        State.Snapshot(plan);
        var snapshotData = AutonomySnapshotJson(plan);
        var steps = new List<Task>();
        foreach (var row in (snapshotData["projects"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var projectId = Text(row["id"]);
            if (string.IsNullOrEmpty(projectId)) continue;
            var settings = (Store["autonomy"] as JsonObject)?[projectId] as JsonObject;
            if (!Truthy(settings?["enabled"]) || Truthy(settings?["preparing"])) continue;
            if (!_autonomyBusy.TryAdd(projectId, Environment.TickCount64))
            {
                if (_autonomyBusy.TryGetValue(projectId, out var since) && Environment.TickCount64 - since >= AutonomySlowMs)
                    AutonomyTell(projectId, "slow", "not finished for a long time, at: " + _autonomyAt.GetValueOrDefault(projectId, "?"));
                continue;
            }
            _autonomyAt[projectId] = "waiting for another order of this project";
            steps.Add(AutonomyRunOneProjectAsync(projectId, row, snapshotData, cancellationToken));
        }
        await Task.WhenAll(steps).ConfigureAwait(false);
    }

    async Task AutonomyRunOneProjectAsync(string projectId, JsonObject row, JsonObject snapshotData, CancellationToken cancellationToken)
    {
        try
        {
            await WithTeamAsync(projectId, async () =>
            {
                await AutonomyRunStepAsync(projectId, row, snapshotData, cancellationToken).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
            var settings = (Store["autonomy"] as JsonObject)?[projectId] as JsonObject;
            if (settings is not null && Truthy(settings["errors"]))
            {
                settings["errors"] = 0;
                Persist();
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var settings = (Store["autonomy"] as JsonObject)?[projectId] as JsonObject;
            if (settings is null) return;
            var errors = (int?)AutonomyNum(settings["errors"]) ?? 0;
            errors++;
            settings["errors"] = errors;
            if (errors >= 3) AutonomyStop(projectId, settings, "AUTONOMY_ERROR: " + error.Message);
            else { Note(projectId, "Planwharf met an error and tries again: " + error.Message); Persist(); }
        }
        finally { _autonomyBusy.TryRemove(projectId, out _); }
    }

    // ==================== runAutonomyStep ====================

    Task AutonomyRunStepAsync(string projectId, JsonObject row, JsonObject snapshotData, CancellationToken cancellationToken)
    {
        if (_goalSizeBusy.ContainsKey(projectId) || _wholeGoalBusy.ContainsKey(projectId))
        {
            AutonomyTell(projectId, "step", "not now: the size or the whole goal of this project is being decided");
            return Task.CompletedTask;
        }
        // The monitor starts this and the tick of the split parts together. That one was always first at a project with a
        // finished part, and the step skipped its turn each time: Let the crew do it did nothing (owner, 28 December 2026).
        // It waits now, and then looks at the project as that tick left it.
        var waits = _goalSplitBusy.ContainsKey(projectId);
        return WithProjectGateAsync(projectId, async () =>
        {
            if (waits)
            {
                snapshotData = AutonomySnapshotJson(await _options.ReadPlan!(cancellationToken).ConfigureAwait(false));
                if ((snapshotData["projects"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(p => Text(p["id"]) == projectId) is not { } fresh) return;
                row = fresh;
            }
            await AutonomyRunStepCoreAsync(projectId, row, snapshotData, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    async Task AutonomyRunStepCoreAsync(string projectId, JsonObject row, JsonObject snapshotData, CancellationToken cancellationToken)
    {
        var settings = (Store["autonomy"] as JsonObject)?[projectId] as JsonObject;
        if (settings is null || !Truthy(settings["enabled"])) return;
        _autonomyAt[projectId] = "looking at the split parts";
        var supervisorEntry = (snapshotData["supervisor"]?["projects"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(e => Text(e["projectId"]) == projectId);
        var alerts = supervisorEntry?["alerts"] as JsonArray ?? new JsonArray();
        var nowMs = AutonomyParseTimeMs(_now());
        await GoalSplitRunOwnTestsAsync(projectId, cancellationToken).ConfigureAwait(false);
        GoalSplitTrackBuilt(projectId);
        if (await GoalSplitFixAsync(projectId, cancellationToken).ConfigureAwait(false)) return;
        if (GoalSplitRecord(projectId) is { } transition && !Truthy(transition["chainPaused"])
            && (Text(transition["stage"]) == "merged" || (int?)transition["partNumber"] >= 2
                && (Text(transition["stage"]) is "preparing" or "prepared" or "tasked"
                    || (Text(transition["stage"]) == "proposed" && !GoalSplitPartStarted(transition)))))
        {
            await GoalSplitContinueProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
            return;
        }
        var step = Autonomy.NextStep(Text(Store["mode"]), _sessionId, settings, row, alerts, nowMs);
        _autonomyAt[projectId] = "next step " + Text(step["type"]);
        AutonomyTell(projectId, "step", "next step: " + Text(step["type"]) + (Text(step["reason"]) is { Length: > 0 } why ? ", " + why : ""));
        if (Text(step["type"]) is not ("start" or "approve") && !(Text(step["reason"]) == "idle" && ReadyStillWaits(projectId))) ReadyOver(projectId);
        if (Text(step["type"]) == "none")
        {
            if (Text(settings["stopReason"]) == "GOAL_PART_BUILT" && Truthy(settings["enabled"]))
                await GoalSplitContinueProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
            else if (Text(step["reason"]) == "idle")
                await AutonomyStartFailedAgainAsync(projectId, settings, row, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (GoalSplitRecord(projectId) is { } paused && Truthy(paused["chainPaused"])) return;
        // Finished parts wait for merge evidence instead of evaluating the original goal as reached.
        if (Text(step["type"]) is "evaluate" or "continue" && GoalSplitForMega(projectId, Text(step["megaTaskId"])) is { } part
            && Text(Bridge.Target(projectId, Text(step["megaTaskId"]))["status"]) == "COMPLETE")
        {
            if (Text(part["stage"]) == "complete")
            {
                var splitMegaId = Text(step["megaTaskId"]);
                var splitOutcomes = AutonomyMegaCheckOutcomes(projectId, splitMegaId);
                if (CheckOutcomes.HasUnmetRequiredChecks(splitOutcomes))
                {
                    var summary = CheckOutcomes.FormatUnmetSummary(splitOutcomes)
                        ?? "Required checks have not passed with an observed exit code 0.";
                    Note(projectId, "Completion blocked because required checks are unmet: " + summary);
                    AutonomyStop(projectId, settings, "CHECKS_UNMET");
                    return;
                }
                AutonomyStop(projectId, settings, "GOAL_REACHED");
                return;
            }
            var built = Text(part["stage"]) == "built";
            Note(projectId, built
                ? $"Part {part["partNumber"]?.ToString()} of the split goal is built at {Text(part["commit"])}. Planwharf stops here until this part is merged."
                : $"Part {part["partNumber"]?.ToString()} of the split goal finished without a recorded commit. Planwharf stops here; nothing else starts.");
            AutonomyStop(projectId, settings, built ? "GOAL_PART_BUILT" : "GOAL_PART_NOT_BUILT");
            return;
        }
        if (Text(step["type"]) == "limit") { AutonomyStop(projectId, settings, Text(step["reason"])); return; }
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var item = (plan.Projects ?? []).FirstOrDefault(p => p.Id == projectId);
        if (item is null) return;
        if (EntryRow(projectId)["goalSize"] is JsonObject pending && Text(pending["override"]) == "whole"
            && Text(pending["wholeStage"]) != "ready" && Text(pending["goalId"]) == GoalSplitting.GoalId(GoalSizeGoal(item))
            && item.Tasks?.Any(task => task.Status == "running" &&
                (task.Id == Text(pending["wholeSourceTaskId"]) || task.Id == Text(pending["wholeTaskId"]))) == true)
            return;
        var itemJson = AutonomyItemJson(item);
        var approveStep = Text(step["type"]) == "approve";
        var approveTask = approveStep ? item.Tasks?.FirstOrDefault(task => task.Status == "running") : null;
        var approveMega = approveStep && approveTask?.ExecutionVersion == 2 ? Bridge.Find(projectId, approveTask.Id) : null;
        var researchApproval = approveStep
            && (Text(approveTask?.Raw?["kind"]) == "research"
                || approveMega?["detached"]?.GetValueKind() == System.Text.Json.JsonValueKind.True);
        if ((Text(step["type"]) == "start" || (approveStep && !researchApproval))
            && !(await CheckProjectPrerequisitesAsync(projectId, item.Folder, cancellationToken, reuseRecent: true).ConfigureAwait(false)).Ready)
        {
            // Job 75a: missing or unknown tools hold autonomy without spending a start or an approval; the
            // proposal stays as it is, and the next tick after Check again goes on by itself.
            ReadyOver(projectId);
            return;
        }
        if (Text(step["type"]) == "start")
        {
            settings["started"] = true;
            Persist();
            ReadyOver(projectId);
            ReadyStep(projectId, "goal");
            if (_options.ApplyStart is null)
            {
                AutonomyStop(projectId, settings, "START_UNAVAILABLE");
                return;
            }
            // The work starts from the goal, as applyStart does in server.cjs. This sentence is context for
            // the start, not the work: it used to become the task itself (owner, 5 December 2026).
            var grillContext = "Autonomous mode: no user interview. Decide open questions yourself and report your assumptions.";
            JsonObject? started;
            try
            {
                started = await _options.ApplyStart(projectId, new JsonObject { ["timing"] = "discretion", ["grillContext"] = grillContext },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AutonomyStop(projectId, settings, "START_FAILED: " + ex.Message);
                return;
            }
            if (!Truthy(started?["ok"])) AutonomyStop(projectId, settings, "START_FAILED: " + (Text(started?["reason"]) is { Length: > 0 } r ? r : "unknown reason"));
            return;
        }
        var goal = item.Revisions?.LastOrDefault()?.Direction;
        if (Text(step["type"]) == "approve")
        {
            using var ready = new ReadyEnds(this, projectId);
            ReadyStep(projectId, "size");
            // Before the failure count, the worker split and its early returns (Gold, one builder).
            var target = await AutonomyPassesSizeGateAsync(projectId, item, settings, Text(step["megaTaskId"]), cancellationToken).ConfigureAwait(false);
            if (target is null) return;
            var currentTask = item.Tasks?.FirstOrDefault(task => task.Status == "running");
            if (WholeGoalForTask(projectId, currentTask, GoalSizeGoal(item)) is not null)
            {
                ReadyStep(projectId, "start");
                var result = await ApproveAsync(projectId, target, JsonValue.Create("autonomy-setting"), cancellationToken).ConfigureAwait(false);
                if (!result.Ok) AutonomyStop(projectId, settings, "APPROVAL_REFUSED: " + result.Reason);
                return;
            }
            var checkpointReason = Text((row["checkpoint"] as JsonObject)?["reason"]);
            var failed = checkpointReason == "worker failure" || checkpointReason == "blocked worker";
            if (failed)
            {
                var failedCount = (int?)(AutonomyNum(settings["failed"])) ?? 0;
                failedCount++;
                settings["failed"] = failedCount;
                if (failedCount >= 3)
                {
                    Persist();
                    Note(projectId, "Stopped. The same work failed three times. Planwharf will not keep retrying it.");
                    AutonomyStop(projectId, settings, "REPEATED_FAILURE");
                    return;
                }
            }
            else settings["failed"] = 0;
            // After a split (74b) the target is part 1's proposal, not the cancelled one the step named.
            var megaTaskId = target;
            ReadyStep(projectId, "crew", ReadyParts(projectId, split: megaTaskId != Text(step["megaTaskId"])));
            if (!await AutonomyPlanByLeadAsync(projectId, itemJson, megaTaskId, cancellationToken).ConfigureAwait(false))
                await AutonomyAssignByLeadAsync(projectId, itemJson, megaTaskId, cancellationToken).ConfigureAwait(false);
            ReadyStep(projectId, "start");
            if (!researchApproval
                && !(await CheckProjectPrerequisitesAsync(projectId, item.Folder, cancellationToken, reuseRecent: true).ConfigureAwait(false)).Ready)
            {
                // Job 75a: a tool removed while the lead was planning still holds approval and keeps the proposal.
                return;
            }
            if (!failed)
            {
                var approved = settings["approved"] as JsonArray ?? new JsonArray();
                if (megaTaskId != Text(step["megaTaskId"])) approved.Add((JsonNode)JsonValue.Create(Text(step["megaTaskId"])));
                approved.Add((JsonNode)JsonValue.Create(megaTaskId));
                settings["approved"] = approved;
            }
            Persist();
            JsonObject? approveResult;
            try { approveResult = Bridge.Approve(projectId, megaTaskId, JsonValue.Create("autonomy-setting")); }
            catch (Exception ex) { AutonomyStop(projectId, settings, "APPROVAL_REFUSED: " + ex.Message); return; }
            if (!Truthy(approveResult?["ok"] ?? approveResult is not null)) { /* Approve returns the mega itself on success */ }
            return;
        }
        if (Text(step["type"]) == "continue")
        {
            await AutonomyContinueAfterStopAsync(projectId, itemJson, settings, snapshotData, row, Text(step["megaTaskId"]), goal, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (Text(step["type"]) == "evaluate")
        {
            var evalMegaId = Text(step["megaTaskId"]);
            var evaluated = settings["evaluated"] as JsonArray ?? new JsonArray();
            evaluated.Add((JsonNode)JsonValue.Create(evalMegaId));
            settings["evaluated"] = evaluated;
            Persist();
            using var checking = new ReadyEnds(this, projectId);
            var results = AutonomyLastResults(AutonomyResultsFor(snapshotData, evalMegaId));
            var folder = ProjectWorkspace.LinkedWorkspace(item.Folder);
            JsonObject? checks = null;
            if (folder is not null)
            {
                if (_options.RunChecks is not null || ProjectChecks.HasTests(folder)) Note(projectId, RunsTestsNow);
                ReadyStep(projectId, "tests");
                try { checks = await AutonomyRunChecksAsync(folder, cancellationToken, projectId).ConfigureAwait(false); } catch { checks = null; }
                if (checks is not null) NoteOwnRun(projectId, evalMegaId, checks);
            }
            var megaOutcomes = AutonomyMegaCheckOutcomes(projectId, evalMegaId);
            var derivedOutcomes = AutonomyMergeCheckOutcomes(megaOutcomes, checks, evalMegaId);
            if (Autonomy.CleanFinish(results, checks, derivedOutcomes))
            {
                Note(projectId, "Goal accepted without a lead call: every slice finished without blockers and the fresh test run passed.");
                AutonomyStop(projectId, settings, "GOAL_REACHED");
                return;
            }
            var (reason, settled) = WhyTheLeadJudges(results, checks, derivedOutcomes);
            Note(projectId, "The lead judges the result: " + reason);
            ReadyStep(projectId, "judge");
            var promptOptions = new JsonObject
            {
                ["name"] = item.Name,
                ["goal"] = goal ?? (JsonNode?)null,
                ["asked"] = AskedFor(itemJson),
                ["results"] = results,
                ["checks"] = checks
            };
            if (settled) promptOptions["settled"] = true;
            if (derivedOutcomes is not null) promptOptions["checkOutcomes"] = derivedOutcomes.DeepClone();
            await AutonomyAskLeadAsync(projectId, itemJson, settings, Autonomy.EvaluationPrompt(promptOptions),
                evalMegaId, cancellationToken, derivedOutcomes).ConfigureAwait(false);
            return;
        }
        // nudge
        var alert = step["alert"] as JsonObject;
        var alertKey = Text(alert?["key"]);
        var nudgedKeys = settings["nudgedKeys"] as JsonArray ?? new JsonArray();
        nudgedKeys.Add((JsonNode)JsonValue.Create(alertKey));
        settings["nudgedKeys"] = nudgedKeys;
        var nudgeTimes = settings["nudgeTimes"] as JsonArray ?? new JsonArray();
        nudgeTimes.Add((JsonNode)JsonValue.Create(_now()));
        var capped = new JsonArray(nudgeTimes.TakeLast(20).Select(n => n?.DeepClone()).ToArray());
        settings["nudgeTimes"] = capped;
        Persist();
        Note(projectId, "Supervisor nudged the lead: " + Text(alert?["title"]));
        await AutonomyAskLeadAsync(projectId, itemJson, settings, Autonomy.NudgePrompt(new JsonObject
        {
            ["name"] = item.Name, ["goal"] = goal ?? (JsonNode?)null, ["alert"] = alert?.DeepClone()
        }), null, cancellationToken).ConfigureAwait(false);
    }

    // The owner pressed Let the crew do it on work whose steps had failed. Nothing else starts such work: the screen said
    // "Crew working" for good and the log stayed empty (owner's Nakama, 31 December 2026). It goes back to the crew once.
    // Without that press the project only says that it stopped.
    JsonObject? FailedWork(string projectId, string megaId) => megaId.Length == 0 ? null : (Store["execution"]?["megaTasks"] as JsonArray ?? [])
        .OfType<JsonObject>().FirstOrDefault(mega => Text(mega["id"]) == megaId && Text(mega["projectId"]) == projectId && Text(mega["status"]) == "FAILED");

    async Task AutonomyStartFailedAgainAsync(string projectId, JsonObject settings, JsonObject row, CancellationToken cancellationToken)
    {
        var megaId = Text(row["megaTaskId"]);
        var split = GoalSplitForMega(projectId, megaId);
        if (FailedWork(projectId, megaId) is not { } mega || Truthy(split?["chainPaused"])) return;
        string? refused = null;
        if (Text(settings["startAgain"]) != megaId) refused = "a step failed";
        else if (Text(mega["currentCheckpointId"]) is not { Length: > 0 } checkpoint) refused = "no checkpoint was saved";
        else
        {
            settings.Remove("startAgain");
            var folder = Text(split?["folder"]);
            if (split is not null) WorkReturnToBranch(projectId, folder);
            var here = split is null ? "" : GoalSplitPlanFile().CurrentBranch(folder);
            // In a git folder no name means a commit checked out by hand.
            if (split is not null && here != Text(split["branch"]) && (here.Length > 0 || GoalSplitPlanFile().IsGit(folder)))
                refused = Strings.Format("the folder is on the branch {0}, not on {1}", here.Length > 0 ? here : "(none)", Text(split["branch"]));
            else
            {
                var resumed = await ResumeAsync(projectId, new JsonObject { ["megaTaskId"] = megaId, ["checkpointId"] = checkpoint, ["confirmChanges"] = true }, cancellationToken).ConfigureAwait(false);
                if (resumed.Ok) mega.Remove("fixRounds");
                else refused = resumed.Reason ?? "";
            }
        }
        if (refused is null)
        {
            Note(projectId, "The failed steps start again.");
            Persist();
            return;
        }
        Note(projectId, refused == "a step failed" ? "The work stopped because a step failed. Press Let the crew do it to start it again."
            : "The failed work could not start again: " + refused);
        AutonomyStop(projectId, settings, split is null ? "WORK_FAILED" : "GOAL_PART_FAILED");
    }

    // The MegaTask to approve, or null: do not approve now. An oversized goal that could not be split also stops
    // autonomy, so later ticks do nothing; a wait leaves the settings as they are and the next tick comes back.
    // A split goal (74b) returns part 1's proposal, approved through the same checks as any other.
    async Task<string?> AutonomyPassesSizeGateAsync(string projectId, NotebookProject item, JsonObject settings,
        string megaTaskId, CancellationToken cancellationToken)
    {
        var running = item.Tasks?.FirstOrDefault(task => task.Status == "running");
        var mega = running is null ? null : Bridge.Find(projectId, running.Id);
        // No proposal of the running task: approval behaves as before (Bridge.Approve refuses what it must).
        if (running is null || mega is null || Text(mega["id"]) != megaTaskId
            || (Text(mega["status"]) != "READY_FOR_APPROVAL" && Text(GoalSplitRecord(projectId)?["parentMegaTaskId"]) != megaTaskId))
            return megaTaskId;
        var size = await GoalSizeGateAsync(projectId, item, running, mega, cancellationToken).ConfigureAwait(false);
        // The owner may have stopped or reset autonomy, or approved by hand, while the lead was answering.
        if (!ReferenceEquals(settings, (Store["autonomy"] as JsonObject)?[projectId]) || !AutonomyActive(projectId)
            || Truthy(settings["stopReason"]))
            return null;
        if (size.Proceed)
        {
            var target = size.Replacement ?? megaTaskId;
            try { return Text(Bridge.Target(projectId, target)["status"]) == "READY_FOR_APPROVAL" ? target : null; }
            catch (InvalidOperationException) { return null; }
        }
        if (size.Message is not null) AutonomyStop(projectId, settings, size.StopReason);
        return null;
    }

    // ==================== continueAfterStop ====================

    async Task AutonomyContinueAfterStopAsync(string projectId, JsonObject item, JsonObject settings, JsonObject snapshotData,
        JsonObject row, string megaTaskId, string? goal, CancellationToken cancellationToken)
    {
        var before = new { continued = settings["continued"]?.DeepClone(), stalls = AutonomyNum(settings["stalls"]), lastStop = Text(settings["lastStop"]) };
        var continuedArr = settings["continued"] as JsonArray ?? new JsonArray();
        continuedArr.Add((JsonNode)JsonValue.Create(megaTaskId));
        var cappedContinued = new JsonArray(continuedArr.TakeLast(50).Select(n => n?.DeepClone()).ToArray());
        settings["continued"] = cappedContinued;
        var results = AutonomyResultsFor(snapshotData, megaTaskId);
        var changed = results.OfType<JsonObject>().Any(r => r["filesChanged"] is JsonArray fc && fc.Count > 0);
        var finishedOne = results.OfType<JsonObject>().Any(r => Text(r["status"]) == "COMPLETE");
        var subs = (snapshotData["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(s => Text(s["megaTaskId"]) == megaTaskId).ToList();
        var stop = string.Join(" | ", results.OfType<JsonObject>()
            .Where(r => Text(r["status"]) != "COMPLETE")
            .Select(r => Text(subs.FirstOrDefault(s => Text(s["id"]) == Text(r["subTaskId"]))?["title"]) + ": " +
                AutonomyClip(System.Text.RegularExpressions.Regex.Replace(
                    Text((r["blockers"] as JsonArray)?.FirstOrDefault() ?? r["summary"]), @"\(.*?\)", ""), 200))
            .OrderBy(x => x));
        var repeated = !string.IsNullOrEmpty(stop) && stop == Text(settings["lastStop"]);
        settings["lastStop"] = stop;
        settings["stalls"] = changed && finishedOne && !repeated ? 0 : (AutonomyNum(settings["stalls"]) ?? 0) + 1;
        Persist();
        try { await AutonomyContinueWithAsync(projectId, item, settings, results, row, megaTaskId, goal, cancellationToken).ConfigureAwait(false); }
        catch
        {
            settings["continued"] = before.continued?.DeepClone() ?? new JsonArray();
            settings["stalls"] = before.stalls is not null ? (JsonNode)JsonValue.Create((double)before.stalls) : (JsonNode?)null;
            settings["lastStop"] = before.lastStop;
            Persist();
            throw;
        }
    }

    async Task AutonomyContinueWithAsync(string projectId, JsonObject item, JsonObject settings, JsonArray results, JsonObject row,
        string megaTaskId, string? goal, CancellationToken cancellationToken)
    {
        var checkpointReason = Text((row["checkpoint"] as JsonObject)?["reason"]);
        var reason = checkpointReason == "worker failure" ? "a step failed" : "a step stopped blocked or part way";
        // What main corrected meanwhile may be what stopped the work: it is read first, and it gives a new chance.
        if (await ReadPlanSourcesAsync(projectId, item, megaTaskId).ConfigureAwait(false))
        {
            settings["stalls"] = 0; settings["failed"] = 0; settings["lastStop"] = "";
            Persist();
        }
        // A missing permission or program is not a lack of progress: no other plan or model helps, only the owner's answer.
        if (OwnerNeeds.In(results.OfType<JsonObject>()) is { Count: > 0 } needs)
        {
            AutonomyAskOwner(projectId, megaTaskId, needs);
            AutonomyStop(projectId, settings, "NEEDS_OWNER");
            return;
        }
        var stalls = (int?)(AutonomyNum(settings["stalls"])) ?? 0;
        if (stalls >= 2)
        {
            // Every blocker, not only the first: the owner saw one request of several (29 December 2026).
            var blockers = results.OfType<JsonObject>().Where(r => Text(r["status"]) != "COMPLETE")
                .SelectMany(r => (r["blockers"] as JsonArray ?? []).Select(Text)).Where(b => b.Length > 0).Distinct().ToList();
            var blocker = blockers.Count > 0 ? string.Join("\n", blockers.Select(b => (blockers.Count > 1 ? "- " : "") + AutonomyClip(b, 2000))) : null;
            blocker ??= Text(results.OfType<JsonObject>().LastOrDefault()?["summary"])
                ?? "no result was recorded";
            var decisions = Store["execution"]?["decisions"] as JsonArray;
            if (decisions is not null)
            {
                decisions.Add((JsonNode)new JsonObject
                {
                    ["id"] = "no-progress-" + megaTaskId,
                    ["kind"] = "no-progress",
                    ["projectId"] = projectId,
                    ["megaTaskId"] = megaTaskId,
                    ["breaks"] = true,
                    ["at"] = _now(),
                    ["answer"] = "",
                    ["text"] = $"The crew made no progress twice in a row (no step finished, no file changed, or the same step stopped for the same reason). Last {(blockers.Count > 1 ? "blockers:\n" : "blocker: ")}{blocker}{(blockers.Count > 1 ? "\n" : " ")}How should it continue?",
                    ["suggestion"] = "Continue: split the remaining work into smaller parts and try other models"
                });
            }
            Note(projectId, "The crew made no progress twice in a row. Planwharf stopped and asks you in Decisions how to continue.");
            AutonomyStop(projectId, settings, "NO_PROGRESS");
            return;
        }
        Note(projectId, $"The work stopped before the goal was met ({reason}). The lead names the rest and the crew continues.");
        await AutonomyAskLeadAsync(projectId, item, settings, Autonomy.ContinuePrompt(new JsonObject
        {
            ["name"] = Text(item["project"]?["name"]), ["goal"] = goal ?? (JsonNode?)null, ["asked"] = AskedFor(item), ["results"] = results, ["reason"] = reason
        }), megaTaskId, cancellationToken).ConfigureAwait(false);
    }

    void AutonomyAskOwner(string projectId, string megaTaskId, IReadOnlyList<string> needs)
    {
        if (Store["execution"]?["decisions"] is not JsonArray decisions) return;
        var decision = OwnerNeeds.Decision(projectId, megaTaskId, needs, _now());
        if (decisions.OfType<JsonObject>().Any(d => Text(d["id"]) == Text(decision["id"]))) return;
        decisions.Add((JsonNode)decision);
        Note(projectId, "The crew needs something only you can give. Planwharf stopped and asks you in Decisions: " + string.Join("; ", needs));
    }

    string OwnerAnswersFor(string projectId) =>
        OwnerNeeds.Answers(Store["execution"]?["decisions"] as JsonArray, Store["asks"] as JsonArray, projectId);

    // ==================== askLeadDecision (via OrchestratorLeadQuestions) ====================

    async Task AutonomyAskLeadAsync(string projectId, JsonObject item, JsonObject settings, string question,
        string? evalMegaTaskId, CancellationToken cancellationToken, JsonObject? checkOutcomes = null)
    {
        var rosterRows = RosterRows(projectId);
        var roster = rosterRows.Select(m => new OrchestratorLeadQuestions.Model(m)).ToList();
        var leadServices = AutonomyLeadServices(projectId);
        var req = new OrchestratorLeadQuestions.LeadDecisionRequest(
            projectId,
            new OrchestratorLeadQuestions.Item(item),
            settings,
            question,
            roster,
            evalMegaTaskId,
            IsCurrent: () => AutonomyActive(projectId),
            CheckOutcomes: checkOutcomes);
        var result = await OrchestratorLeadQuestions.AskLeadDecisionAsync(req, _options.AskModel, leadServices, cancellationToken).ConfigureAwait(false);
        // Apply effects from the result.
        AutonomyApplyDecisionEffects(projectId, settings, result);
    }

    void AutonomyApplyDecisionEffects(string projectId, JsonObject settings, OrchestratorLeadQuestions.LeadDecisionResult result)
    {
        // The stop reason was set in the returned Settings by the helper; apply it back.
        if (result.Settings is not null)
        {
            foreach (var pair in result.Settings)
            {
                // These are the fields AskLeadDecisionAsync may update: assumptions, nudgeTimes,... and stopReason
                settings[pair.Key] = pair.Value?.DeepClone();
            }
        }
        foreach (var effect in result.Effects ?? [])
        {
            switch (effect.Kind)
            {
                case "note":
                    var noteText = Text(effect.Payload["text"]);
                    if (!string.IsNullOrEmpty(noteText)) Note(effect.ProjectId ?? projectId, noteText);
                    break;
                case "stop_autonomy":
                    // already applied via Settings["stopReason"] above
                    break;
                case "review_loop":
                    if (Store["execution"]?["decisions"] is JsonArray loopDecisions)
                    {
                        var loopMega = Text(effect.Payload["megaTaskId"]);
                        loopDecisions.Add((JsonNode)new JsonObject
                        {
                            ["id"] = "review-loop-" + loopMega,
                            ["kind"] = "no-progress",
                            ["projectId"] = effect.ProjectId ?? projectId,
                            ["megaTaskId"] = loopMega,
                            ["breaks"] = true,
                            ["at"] = _now(),
                            ["answer"] = "",
                            ["text"] = Text(effect.Payload["text"]),
                            ["suggestion"] = Text(effect.Payload["suggestion"])
                        });
                    }
                    break;
                case "owner_needs":
                    AutonomyAskOwner(effect.ProjectId ?? projectId, Text(effect.Payload["megaTaskId"]), OwnerNeeds.Named(effect.Payload["needs"]));
                    break;
                case "lead_summary":
                    var megaId = Text(effect.Payload["megaTaskId"]);
                    var summary = Text(effect.Payload["summary"]);
                    if (!string.IsNullOrEmpty(megaId) && !string.IsNullOrEmpty(summary))
                    {
                        try
                        {
                            var mega = Bridge.Target(projectId, megaId);
                            if (mega is not null) mega["leadSummary"] = summary;
                        }
                        catch { /* ignore */ }
                    }
                    break;
                case "refusal":
                    var refModelId = Text(effect.Payload["modelId"]);
                    var refReason = Text(effect.Payload["reason"]);
                    if (!string.IsNullOrEmpty(refModelId) && !string.IsNullOrEmpty(refReason))
                        ProviderRefusal.RecordRefusal(Store, refModelId, refReason, _now());
                    break;
                case "credits_needed":
                    CoreNoteCredits(Text(effect.Payload["modelId"]), Text(effect.Payload["reason"]));
                    break;
                case "usage":
                    var usageModelId = Text(effect.Payload["modelId"]);
                    var cost = AutonomyNum(effect.Payload["cost"]) ?? 0;
                    if (!string.IsNullOrEmpty(usageModelId) && cost > 0)
                        StepUsage.Add(Store, usageModelId, cost, Now());
                    break;
            }
        }
        Persist();
    }

    OrchestratorLeadQuestions.LeadServices AutonomyLeadServices(string? projectId)
    {
        var rosterRows = RosterRows(projectId);
        var roster = rosterRows.Select(m => new OrchestratorLeadQuestions.Model(m)).ToList();
        return new OrchestratorLeadQuestions.LeadServices
        {
            LeadModel = () => { var lead = LeadModel(); return lead is null ? null : new OrchestratorLeadQuestions.Model(lead); },
            Roster = roster,
            Plans = _plansLive,
            Now = _now,
            NowMilliseconds = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            CanOrchestrate = model => OrchestratorTeamModels.CanOrchestrate(model.Data),
            QuotaBlocked = model => Truthy(ModelPolicy.UsagePolicy(model.Data, _plansLive)["blocked"]),
            PlanExhausted = model => PlanUsage.PlanExhausted(_plansLive, Text(model.Data["quotaPoolId"]) is { Length: > 0 } p ? p : Text(model.Data["plan"])),
            WorkFinished = (pid, megaId) =>
            {
                try { return string.Equals(Text(Bridge.Target(pid, megaId)?["status"]), "COMPLETE", StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            },
            CheckOutcomesFor = (pid, megaId) => AutonomyMegaCheckOutcomes(pid, megaId),
            AttachWorkPlan = _options.FileSystem is not null ? (folder, state) =>
            {
                try
                {
                    var cloned = (JsonObject)state.DeepClone();
                    if (string.IsNullOrEmpty(folder)) return cloned;
                    var text = _options.FileSystem.ReadText(System.IO.Path.Combine(folder, ".planwharf", "plan.md"));
                    if (string.IsNullOrEmpty(text)) return cloned;
                    cloned["workPlanPath"] = ".planwharf/plan.md";
                    cloned["workPlan"] = text.Length > 12000 ? text[..12000] : text;
                    return cloned;
                }
                catch { return (JsonObject)state.DeepClone(); }
            } : null,
            PrepareTask = _options.PrepareTask is not null ? (pid, q, isCurrent, ct) =>
                _options.PrepareTask(new OrchestratorLeadQuestions.TaskPreparationRequest(pid, q, isCurrent), ct) : null,
            PrepareTaskWithContext = _options.PrepareTask is not null ? (req, ct) =>
                _options.PrepareTask(req, ct) : null
        };
    }

    // ==================== planByLead ====================

    async Task<bool> AutonomyPlanByLeadAsync(string projectId, JsonObject item, string megaTaskId, CancellationToken cancellationToken)
    {
        JsonObject? mega;
        try { mega = Bridge.Paint(Bridge.Target(projectId, megaTaskId)); } catch { return false; }
        var lead = LeadModel();
        var subs = (mega["subTasks"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (lead is null || _options.AskModel is null || !subs.Any()) return false;
        if (subs.Any(sub => Text(sub["type"]) != "IMPLEMENTATION" || Truthy(sub["goldModel"])))
        {
            Note(projectId, "The work is not split: it has a Gold model or a step that is not a build.");
            return false;
        }
        var mode = SavingModeOf(projectId);
        bool Usable(JsonObject model) =>
            Truthy(model["enabled"]) && model["available"]?.ToJsonString() != "false" && model["providerEnabled"]?.ToJsonString() != "false"
            && model["capabilities"]?["canCode"]?.ToJsonString() != "false"
            && !Truthy(ModelPolicy.UsagePolicy(model, _plansLive)["blocked"])
            && !PlanUsage.PlanExhausted(_plansLive, Text(model["quotaPoolId"]) is { Length: > 0 } p ? p : Text(model["plan"]));
        bool InMode(JsonObject model) => OrchestratorTeamModels.AllowedBySavingMode(mode, model);
        var outcomes = RosterRows(projectId).Any(LocalModels.Is) ? StepOutcomes() : [];
        string TierName(JsonObject model) => LocalModels.Is(model) ? LocalModels.Learned(outcomes, Text(model["id"])).Tier : new[] { "premium", "default", "light" }[OrchestratorTeamModels.LeadTier(model)];
        double? QuotaLeft(JsonObject model) => AutonomyQuotaLeft(Text(model["quotaPoolId"]) is { Length: > 0 } p ? p : Text(model["plan"]));
        JsonObject Describe(JsonObject model) => new()
        {
            ["id"] = Text(model["id"]),
            ["label"] = Text(model["label"]) is { Length: > 0 } lbl ? lbl : Text(model["id"]),
            ["provider"] = Text(model["providerId"]) is { Length: > 0 } prov ? prov : Text(model["provider"]),
            ["tier"] = TierName(model),
            ["first"] = LocalModels.Is(model) && LocalModels.Learned(outcomes, Text(model["id"])).First,
            ["left"] = QuotaLeft(model) is double left ? (JsonNode)JsonValue.Create(left) : null
        };
        var allRoster = RosterRows(projectId);
        foreach (var local in allRoster.Where(model => LocalModels.Is(model) && Usable(model)))
        {
            var (tier, first) = LocalModels.Learned(outcomes, Text(local["id"]));
            if (outcomes.Any(row => Text(row["model"]) == Text(local["id"])))
                NoteOnce(projectId, $"local-level:{Text(local["id"])}:{tier}:{first}", !first ? $"{Text(local["label"])} got its small parts wrong too often: it no longer builds first."
                    : $"From its results so far, {Text(local["label"])} takes {(tier == "light" ? "the small parts" : tier == "default" ? "small and normal parts" : "parts of any size")} first, because it is free.");
        }
        // A model at or under the switch threshold is not offered unless no other is available.
        List<JsonObject> Roomy(List<JsonObject> list)
        {
            var settings = CoreAutoSwitch();
            return Truthy(settings["enabled"]) ? list.Where(m => !ModelPolicy.LowQuota(m, _plansLive, CoreLimitForNode)).ToList() : list;
        }
        var buildJob = mode == "normal" ? new JsonObject { ["type"] = "IMPLEMENTATION", ["title"] = "Implement" }
            : new JsonObject { ["type"] = "IMPLEMENTATION", ["title"] = "Implement", ["savingMode"] = mode };
        var verifyJob = mode == "normal" ? new JsonObject { ["type"] = "IMPLEMENTATION", ["title"] = OrchestratorJobBuilding.VerifySliceTitle }
            : new JsonObject { ["type"] = "IMPLEMENTATION", ["title"] = OrchestratorJobBuilding.VerifySliceTitle, ["savingMode"] = mode };
        var builders = Roomy(allRoster.Where(m => Usable(m) && InMode(m) && ModelRoles.PermitsAssignment(m, buildJob)).ToList());
        var verifiersRaw = Roomy(allRoster.Where(m => Usable(m) && InMode(m) && ModelRoles.PermitsAssignment(m, verifyJob)).ToList());
        var verifiers = AutonomyAbleToVerify(verifiersRaw);
        if (mode == "ultra-safe" && verifiers.Count > 0)
            NoteOnce(projectId, "verify-light:" + mode, ModelRouting.SavingModeLabel(mode) + " uses a light model to verify. The usual strong model for Verify gives way to this mode.");
        if (builders.Count < 2 || verifiers.Count == 0)
        {
            Note(projectId, $"The work is not split: {(builders.Count < 2 ? "fewer than two models can build now (roles, saving mode, quota limits)" : "no model can verify now")}.");
            return false;
        }
        var asks = (Store["asks"] as JsonArray ?? []).OfType<JsonObject>();
        var said = asks.FirstOrDefault(a => Text(a["projectId"]) == projectId && !Truthy(a["diagnostic"]) && Text(a["answer"])?.Trim().Length > 0)?["answer"] as JsonValue;
        var saidText = said?.TryGetValue<string>(out var sv) == true ? sv?.Trim() ?? "" : "";
        // Part 1 of a split goal (74b) is planned as its own goal, inside its own scope.
        var splitPart = GoalSplitForMega(projectId, megaTaskId);
        var partScope = (splitPart?["scope"] as JsonArray ?? []).Select(node => Text(node)).Where(path => path.Length > 0).ToList();
        var goal = splitPart is null ? AutonomyGoal(item) : Text(splitPart["partGoal"]);
        var folderPath = ProjectWorkspace.LinkedWorkspace(Text(item["project"]?["folder"]));
        var files = folderPath is not null ? AutonomyProjectFiles(folderPath) : new JsonArray();
        var documents = folderPath is not null && _options.FileSystem is not null
            ? Autonomy.ReadDocuments(folderPath, Autonomy.NamedDocuments(goal, files.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0)),
                file => { try { return PlanSourceText(projectId, folderPath, file) ?? _options.FileSystem.ReadText(file); } catch { return null; } })
            : new JsonArray();
        var builderArr = new JsonArray(builders.Select(m => (JsonNode)Describe(m)).ToArray());
        var verifierArr = new JsonArray(verifiers.Select(m => (JsonNode)Describe(m)).ToArray());
        var question = Autonomy.SplitPrompt(new JsonObject
        {
            ["name"] = Text(item["project"]?["name"]), ["goal"] = goal ?? (JsonNode?)null,
            ["builders"] = builderArr, ["verifiers"] = verifierArr,
            ["files"] = files, ["said"] = saidText, ["asked"] = AskedFor(item), ["documents"] = documents,
            ["scope"] = new JsonArray([.. partScope.Select(path => (JsonNode?)JsonValue.Create(path))])
        });
        var allowedIds = new JsonObject
        {
            ["builders"] = new JsonArray(builders.Select(m => (JsonNode)JsonValue.Create(Text(m["id"]))).ToArray()),
            ["verifiers"] = new JsonArray(verifiers.Select(m => (JsonNode)JsonValue.Create(Text(m["id"]))).ToArray())
        };
        JsonObject? split = null;
        string problem = "";
        string? reply = null;
        for (var round = 0; round < 2 && split is null; round++)
        {
            var ask = round == 0 ? question : Autonomy.CorrectReplyPrompt(question, problem, reply, ": every part needs a title, a detail, files (paths relative to the project folder, never absolute or with ..), dependsOn with indexes of earlier parts only, a size and a model.");
            if (round > 0) AutonomyTell(projectId, "again", "the lead is asked again how to split the work: " + problem);
            OrchestratorLeadQuestions.LeadSpokenResponse? spoken;
            try
            {
                spoken = await _options.AskModel!.AskModelAsync(new OrchestratorLeadQuestions.LeadAskInvocation(
                    Question: ask, Model: new OrchestratorLeadQuestions.Model(lead),
                    ProjectId: projectId, AskKey: "auto:" + projectId,
                    Folder: folderPath, Github: null,
                    State: AutonomyBuildState(item, goal), AllowActions: false), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) { problem = "the lead call failed: " + ex.Message; continue; }
            var text = spoken.Answer ?? "";
            if (!string.IsNullOrEmpty(spoken.Failure))
            {
                var refused = ProviderRefusal.RefusalReason(text);
                if (refused is not null) { ProviderRefusal.RecordRefusal(Store, Text(lead["id"]), refused, _now()); CoreNoteCredits(Text(lead["id"]), text); }
                problem = "the lead could not answer: " + spoken.Failure[..Math.Min(200, spoken.Failure.Length)];
                break;
            }
            reply = text;
            split = Autonomy.ParseSplit(text, allowedIds);
            if (split is null) problem = System.Text.RegularExpressions.Regex.IsMatch(text ?? "", @"""parts""\s*:") ? "a part broke a rule" : "no JSON object with parts";
        }
        if (split is null) { Note(projectId, $"The lead did not split the work in a usable way ({problem}); it keeps one build step."); return false; }
        var weighed = Autonomy.FitWeights(split["parts"] as JsonArray, builderArr);
        var spread = Autonomy.SpreadParts(weighed["parts"] as JsonArray, builderArr);
        var fitted = new JsonObject { ["parts"] = spread["parts"]?.DeepClone(), ["moved"] = AutonomyMergeMoved(weighed["moved"] as JsonArray, spread["moved"] as JsonArray) };
        split["parts"] = fitted["parts"]?.DeepClone();
        string LabelOf(string id) => Text(allRoster.FirstOrDefault(m => Text(m["id"]) == id)?["label"]) is { Length: > 0 } lbl ? lbl : id;
        foreach (var move in (fitted["moved"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var title = Text(move["title"]);
            var from = Text(move["from"]) is { Length: > 0 } f ? f : null;
            var to = Text(move["to"]);
            if (Truthy(move["spread"]) && from is not null) Note(projectId, $"Planwharf moved \"{title}\" from {LabelOf(from)} to {LabelOf(to)}: spreading the parts over models and companies.");
            else if (from is not null) Note(projectId, $"Planwharf moved \"{title}\" from {LabelOf(from)} to {LabelOf(to)}: {Text(move["size"])} part.");
            else Note(projectId, $"Planwharf gave \"{title}\" to {LabelOf(to)}: the lead named a model that may not build it.");
        }
        var movedArr = fitted["moved"] as JsonArray;
        if (movedArr is not null && movedArr.Count > 0)
        {
            var current = Text(split["why"]);
            split["why"] = (string.IsNullOrEmpty(current) ? "" : current + " ") +
                $"Planwharf gave lighter models the lighter parts: {string.Join(", ", movedArr.OfType<JsonObject>().Select(m => $"\"{Text(m["title"])}\" to {LabelOf(Text(m["to"]))}"))}.";
        }
        // The check of the whole uses the same title as the usual verify step.
        var check = OrchestratorJobBuilding.VerifySliceTitle;
        var parts = new List<JsonObject>();
        var splitParts = (split["parts"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var several = splitParts.Count > 1;
        for (var i = 0; i < splitParts.Count; i++)
        {
            var part = splitParts[i];
            var p = new JsonObject { ["modelId"] = Text(part["model"]), ["slice"] = Text(part["title"]), ["detail"] = Text(part["detail"]) };
            if (part["dependsOn"] is JsonArray depOn) p["dependsOn"] = depOn.DeepClone();
            if (part["size"] is not null) p["size"] = part["size"]?.DeepClone();
            if (part["line"] is not null) p["leadLine"] = part["line"]?.DeepClone();
            // A step keeps the files the lead gave it, also those that were not planned for the part of a split goal: with
            // other files than its instructions name, it would be stopped for doing its work.
            if ((several || partScope.Count > 0) && part["files"] is JsonArray scope) p["scope"] = scope.DeepClone();
            parts.Add(p);
        }
        var unplanned = partScope.Count == 0 ? [] : splitParts.SelectMany(part => (part["files"] as JsonArray ?? []).Select(node => Text(node)))
            .Where(file => !GoalSplitInside(file, partScope)).Distinct().ToList();
        if (unplanned.Count > 0)
            Note(projectId, $"Part {splitPart?["partNumber"]?.ToString() ?? "1"} also changes files that were not planned for it: {string.Join(", ", unplanned.Take(20))}.");
        parts.Add(new JsonObject
        {
            ["modelId"] = Text(split["verify"]),
            ["slice"] = check,
            ["detail"] = check,
            ["dependsOn"] = new JsonArray(Enumerable.Range(0, splitParts.Count).Select(i => (JsonNode)JsonValue.Create(i)).ToArray())
        });
        try { Bridge.Replan(projectId, megaTaskId, parts, Text(split["why"])); return true; }
        catch (Exception ex) { Note(projectId, "The lead split was refused: " + ex.Message); return false; }
    }

    // ==================== assignByLead ====================

    async Task AutonomyAssignByLeadAsync(string projectId, JsonObject item, string megaTaskId, CancellationToken cancellationToken)
    {
        List<JsonObject> subs;
        try { subs = (Bridge.Paint(Bridge.Target(projectId, megaTaskId))["subTasks"] as JsonArray ?? []).OfType<JsonObject>().ToList(); }
        catch { return; }
        var lead = LeadModel();
        if (subs.Count < 2 || lead is null || _options.AskModel is null) return;
        var mode = SavingModeOf(projectId);
        bool Usable(JsonObject model) =>
            Truthy(model["enabled"]) && model["available"]?.ToJsonString() != "false" && model["providerEnabled"]?.ToJsonString() != "false"
            && model["capabilities"]?["canCode"]?.ToJsonString() != "false"
            && !Truthy(ModelPolicy.UsagePolicy(model, _plansLive)["blocked"])
            && !PlanUsage.PlanExhausted(_plansLive, Text(model["quotaPoolId"]) is { Length: > 0 } p ? p : Text(model["plan"]));
        List<JsonObject> Roomy(List<JsonObject> list) => list.Where(m => !CoreIsLowQuota(m)).ToList();
        var allRoster = RosterRows(projectId);
        var candidates = subs.Select(sub =>
        {
            var job = mode == "normal" ? sub : new JsonObject { ["savingMode"] = mode };
            foreach (var pair in sub) job[pair.Key] = pair.Value?.DeepClone();
            if (mode != "normal") job["savingMode"] = mode;
            var list = Roomy(allRoster.Where(m => Usable(m) && OrchestratorTeamModels.AllowedBySavingMode(mode, m) && ModelRoles.PermitsAssignment(m, job)).ToList());
            return ModelRoles.AssignmentRole(sub) == "verifier" ? AutonomyAbleToVerify(list) : list;
        }).ToList();
        if (mode == "ultra-safe" && subs.Any(s => ModelRoles.AssignmentRole(s) == "verifier") && candidates.Any(c => c.Count > 0))
            NoteOnce(projectId, "verify-light:" + mode, ModelRouting.SavingModeLabel(mode) + " uses a light model to verify. The usual strong model for Verify gives way to this mode.");
        if (candidates.Any(c => c.Count == 0) || candidates.All(c => c.Count == 1)) return;
        var asks = (Store["asks"] as JsonArray ?? []).OfType<JsonObject>();
        var saidText = asks.FirstOrDefault(a => Text(a["projectId"]) == projectId && !Truthy(a["diagnostic"]) && Text(a["answer"])?.Trim().Length > 0)?["answer"] is JsonValue sv && sv.TryGetValue<string>(out var s) ? s.Trim() : "";
        var goal = AutonomyGoal(item);
        var slicesArr = new JsonArray(subs.Select(sub => (JsonNode?)JsonValue.Create(Text(sub["title"]))).ToArray());
        var candidatesArr = new JsonArray(candidates.Select(list => (JsonNode)new JsonArray(list.Select(m => (JsonNode)new JsonObject
        {
            ["id"] = Text(m["id"]),
            ["label"] = Text(m["label"]) is { Length: > 0 } lbl ? lbl : Text(m["id"]),
            ["provider"] = Text(m["providerId"]) is { Length: > 0 } prov ? prov : Text(m["provider"])
        }).ToArray())).ToArray());
        var question = Autonomy.AssignmentPrompt(new JsonObject { ["name"] = Text(item["project"]?["name"]), ["said"] = saidText, ["goal"] = goal ?? (JsonNode?)null, ["slices"] = slicesArr, ["candidates"] = candidatesArr });
        var folderPath = ProjectWorkspace.LinkedWorkspace(Text(item["project"]?["folder"]));
        OrchestratorLeadQuestions.LeadSpokenResponse? spoken;
        try
        {
            spoken = await _options.AskModel!.AskModelAsync(new OrchestratorLeadQuestions.LeadAskInvocation(
                Question: question, Model: new OrchestratorLeadQuestions.Model(lead),
                ProjectId: projectId, AskKey: "auto:" + projectId,
                Folder: folderPath, Github: null,
                State: AutonomyBuildState(item, goal), AllowActions: false), cancellationToken).ConfigureAwait(false);
        }
        catch { return; }
        if (!string.IsNullOrEmpty(spoken.Failure))
        {
            var refused = ProviderRefusal.RefusalReason(spoken.Answer ?? "");
            if (refused is not null) { ProviderRefusal.RecordRefusal(Store, Text(lead["id"]), refused, _now()); CoreNoteCredits(Text(lead["id"]), spoken.Answer ?? ""); }
            Note(projectId, "Lead crew choice failed; keeping the proposed crew.");
            return;
        }
        var allowedIds = new JsonArray(candidates.Select(list => (JsonNode)new JsonArray(list.Select(m => (JsonNode)JsonValue.Create(Text(m["id"]))).ToArray())).ToArray());
        var choice = Autonomy.ParseAssignment(spoken.Answer, subs.Count, allowedIds);
        if (choice is null) { Note(projectId, "Lead crew choice was unreadable; keeping the proposed crew."); return; }
        var modelIds = (choice["assign"] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var id) ? id : "").ToList();
        try { Bridge.Reassign(projectId, megaTaskId, modelIds, Text(choice["why"])); }
        catch (Exception ex) { Note(projectId, "Lead crew choice was refused: " + ex.Message); }
    }

    // ==================== reviewSnapshot ====================

    async ValueTask<JsonObject> AutonomyReviewSnapshotAsync(JsonObject input)
    {
        var projectId = Text(input["projectId"]);
        var modelId = Text(input["modelId"]);
        var question = Text(input["question"]);
        var facts = input["facts"] as JsonObject ?? new JsonObject();
        var history = input["history"] as JsonArray ?? new JsonArray();
        var rosterRows = RosterRows(projectId);
        var roster = rosterRows.Select(m => new OrchestratorLeadQuestions.Model(m)).ToList();
        var req = new OrchestratorLeadQuestions.SupervisorReviewRequest(projectId, modelId, question, facts, history, roster);
        var services = new OrchestratorLeadQuestions.LeadServices
        {
            Roster = roster,
            Plans = _plansLive,
            Now = _now,
            CanOrchestrate = model => OrchestratorTeamModels.CanOrchestrate(model.Data),
            QuotaBlocked = model => Truthy(ModelPolicy.UsagePolicy(model.Data, _plansLive)["blocked"]),
            PlanExhausted = model => PlanUsage.PlanExhausted(_plansLive, Text(model.Data["quotaPoolId"]) is { Length: > 0 } p ? p : Text(model.Data["plan"]))
        };
        var result = await OrchestratorLeadQuestions.ReviewSnapshotAsync(req, _options.AskModel, services).ConfigureAwait(false);
        var ret = new JsonObject { ["answer"] = result.Answer, ["provider"] = result.Provider, ["model"] = result.Model };
        return ret;
    }

    // ==================== supervisorRequest ====================

    public async Task<JsonObject> SupervisorRequestAsync(string action, JsonObject? input,
        CancellationToken cancellationToken = default)
    {
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        State.Snapshot(plan);
        var snapData = AutonomySnapshotJson(plan);
        var sup = AutonomySupervisor();
        if (action == "settings") return sup.Settings(input ?? new JsonObject(), snapData);
        if (action == "ignore")
        {
            var projectId = Text(input?["projectId"]);
            var alertId = Text(input?["alertId"]);
            sup.Ignore(projectId, alertId);
            return sup.View(snapData);
        }
        if (action == "ask")
        {
            var projectId = Text(input?["projectId"]);
            var question = Text(input?["question"]);
            await sup.Ask(snapData, projectId, question).ConfigureAwait(false);
            var refreshedPlan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
            return AutonomySnapshotJson(refreshedPlan)["supervisor"] as JsonObject ?? new JsonObject();
        }
        throw new InvalidOperationException(Strings.T("Unsupported Supervisor action."));
    }

    // ==================== answerDecision ====================

    public JsonObject AnswerDecision(string projectId, string decisionId, string answer)
    {
        if (!string.IsNullOrEmpty(decisionId) && decisionId.StartsWith("pipeline:", StringComparison.Ordinal))
        {
            var pipelineJobs = (Store["pipelineJobs"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
            return AutonomyAnswerPipelineDecision(Store["execution"] as JsonObject, projectId, decisionId, answer, pipelineJobs);
        }
        var stalled = (Store["execution"]?["decisions"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(d => Text(d["id"]) == decisionId && Text(d["projectId"]) == projectId
                && Text(d["kind"]) is "no-progress" or OwnerNeeds.Kind && !Truthy(d["answer"]));
        var answered = Bridge.AnswerDecision(projectId, decisionId, answer);
        if (stalled is not null && Truthy(answered["ok"])) AutonomyResumeAfterStall(projectId, stalled);
        return answered;
    }

    static readonly System.Text.RegularExpressions.Regex SaysAccept = new(
        @"^\W*(?:(?:yes|ok|okay|s[iì]|va bene)\b\W*)*(?:(?:(?:i|we)\s+)?accept(?:ed)?|(?:lo\s+|l['’]\s*)?accett(?:o|a|alo|iamo|ato))(?!\w)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    // Words that ask for something more, anywhere in the answer, or that make the acceptance depend on something.
    static readonly System.Text.RegularExpressions.Regex AsksMore = new(
        @"\b(?:but|however|except|unless|missing|add|fix|ma|però|tranne|eccetto|purché|manca|mancano|aggiungi|aggiungere|correggi|correggere|sistema|sistemare)\b|^[^.\n;]*\b(?:if|when|once|after|se|quando|dopo|appena)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // The app's Yes button sends "yes", under "Suggestion: Accept the work as it is". The owner may also write it: "Accetto
    // il lavoro così com'è. Non fare commit e fermati." started two more steps (27 December 2026).
    static bool AutonomyAccepts(JsonObject decision)
    {
        var answer = Text(decision["answer"]).Trim();
        if (answer.Length == 0) return false;
        return answer == Text(decision["suggestion"]) || System.Text.RegularExpressions.Regex.IsMatch(answer, @"^(?:yes|s[iì]|ok|okay|va bene)\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || (SaysAccept.IsMatch(answer) && !AsksMore.IsMatch(answer));
    }

    // ==================== resumeAfterStall ====================

    void AutonomyResumeAfterStall(string projectId, JsonObject decision)
    {
        var previous = (Store["autonomy"] as JsonObject)?[projectId] as JsonObject ?? new JsonObject();
        var autonomy = Store["autonomy"] as JsonObject ?? new JsonObject();
        Store["autonomy"] = autonomy;
        // Accepting work the lead kept sending back ends it: the goal is reached as the owner says,
        // unless derived required checks for the MegaTask/row are unmet.
        if (Text(decision["id"]).StartsWith("review-loop-", StringComparison.Ordinal) &&
            AutonomyAccepts(decision))
        {
            var megaId = Text(decision["megaTaskId"]);
            var outcomes = AutonomyMegaCheckOutcomes(projectId, string.IsNullOrEmpty(megaId) ? null : megaId);
            if (CheckOutcomes.HasUnmetRequiredChecks(outcomes))
            {
                var summary = CheckOutcomes.FormatUnmetSummary(outcomes)
                    ?? "Required checks have not passed with an observed exit code 0.";
                Note(projectId, "Cannot accept work as GOAL_REACHED because required checks are unmet: " + summary);
                var blocked = (JsonObject)previous.DeepClone();
                blocked["enabled"] = true;
                autonomy[projectId] = blocked;
                AutonomyStop(projectId, blocked, "CHECKS_UNMET");
                return;
            }
            Note(projectId, "You accepted the work as it is.");
            var accepted = (JsonObject)previous.DeepClone();
            accepted["enabled"] = true;
            accepted["stopReason"] = "GOAL_REACHED";
            autonomy[projectId] = accepted;
            Persist();
            return;
        }
        var settings = new JsonObject();
        foreach (var pair in Autonomy.CreateSettings(_sessionId, _now())) settings[pair.Key] = pair.Value?.DeepClone();
        settings["started"] = true;
        var prevContinued = previous["continued"] as JsonArray ?? new JsonArray();
        settings["continued"] = prevContinued.DeepClone();
        var prevApproved = previous["approved"] as JsonArray ?? new JsonArray();
        settings["approved"] = prevApproved.DeepClone();
        settings["preparing"] = true;
        autonomy[projectId] = settings;
        Note(projectId, "Owner answered how to continue: " + Text(decision["answer"]));
        Persist();
        var megaGoal = Text((Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(m => Text(m["id"]) == Text(decision["megaTaskId"]))?["goal"]);
        var decisionAnswer = Text(decision["answer"]);
        var taskQuestion = $"Continue the stopped work{(!string.IsNullOrEmpty(megaGoal) ? " (" + megaGoal[..Math.Min(2000, megaGoal.Length)] + ")" : "")}. {(Text(decision["kind"]) == OwnerNeeds.Kind ? "The crew had asked the owner: " + Text(decision["text"]) + "\n" : "")}The owner said: {decisionAnswer}";
        if (_options.PrepareTask is null) { settings["preparing"] = null; Persist(); return; }
        _ = Task.Run(async () =>
        {
            try
            {
                // The owner may have corrected main while the work was stopped.
                var plan = await _options.ReadPlan!(CancellationToken.None).ConfigureAwait(false);
                if ((plan.Projects ?? []).FirstOrDefault(p => p.Id == projectId) is { } project)
                    await ReadPlanSourcesAsync(projectId, AutonomyItemJson(project), Text(decision["megaTaskId"])).ConfigureAwait(false);
                var prepared = await _options.PrepareTask(new OrchestratorLeadQuestions.TaskPreparationRequest(
                    projectId, taskQuestion, () => AutonomyActive(projectId)), CancellationToken.None).ConfigureAwait(false);
                if (!Truthy(prepared?["ok"])) Note(projectId, "The work could not be prepared again: " + (Text(prepared?["reason"]) is { Length: > 0 } r ? r : "unknown reason"));
            }
            catch (Exception ex) { Note(projectId, "The work could not be prepared again: " + ex.Message); }
            finally { settings["preparing"] = null; Persist(); }
        });
    }

    // ==================== delegateDecision ====================

    public JsonObject DelegateDecision(string projectId, string decisionId)
    {
        if (!string.IsNullOrEmpty(decisionId) && decisionId.StartsWith("pipeline:", StringComparison.Ordinal))
        {
            var pipelineJobs = (Store["pipelineJobs"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
            return AutonomyDelegatePipelineDecision(Store["execution"] as JsonObject, projectId, decisionId, pipelineJobs, ProjectLeadLabel(projectId, LeadModel()));
        }
        // The lead cannot install a program or give the owner's permission.
        if ((Store["execution"]?["decisions"] as JsonArray ?? []).OfType<JsonObject>().Any(d => Text(d["id"]) == decisionId
            && Text(d["projectId"]) == projectId && Text(d["kind"]) == OwnerNeeds.Kind))
            return new JsonObject { ["ok"] = false, ["reason"] = Strings.T("Only you can answer this: it asks for a permission, or for something to install or do on this computer.") };
        return Bridge.DelegateDecision(projectId, decisionId, ProjectLeadLabel(projectId, LeadModel()));
    }

    // ==================== setDecisionAuto / setDefaultDecisionAuto ====================

    public JsonObject SetDecisionAuto(string projectId, bool enabled)
    {
        if (Store["autoDecide"] is not JsonObject autoDecide) { autoDecide = new JsonObject(); Store["autoDecide"] = autoDecide; }
        autoDecide[projectId] = enabled;
        Persist();
        return new JsonObject { ["ok"] = true, ["autoDecide"] = Store["autoDecide"]?.DeepClone() };
    }

    public JsonObject SetDefaultDecisionAuto(bool enabled)
    {
        Store["defaultAutoDecide"] = enabled;
        Persist();
        return new JsonObject { ["ok"] = true, ["defaultAutoDecide"] = Store["defaultAutoDecide"]?.DeepClone() };
    }

    // ==================== decisionsInbox ====================

    public async Task<JsonObject> DecisionsInboxAsync(CancellationToken cancellationToken = default)
    {
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var stateSnapshot = State.Snapshot(plan);
        var inbox = stateSnapshot.DecisionsInbox;
        return new JsonObject
        {
            ["open"] = new JsonArray(inbox.Open.Select(item => (JsonNode?)AutonomyDecisionJson(item)).ToArray()),
            ["answered"] = new JsonArray(inbox.Answered.Select(item => (JsonNode?)AutonomyDecisionJson(item)).ToArray()),
            ["openCount"] = inbox.OpenCount
        };
    }

    // ==================== Private helpers ====================

    JsonObject AutonomySnapshotJson(NotebookPlan plan, string? projectId = null)
    {
        var projects = new JsonArray();
        foreach (var item in plan.Projects ?? [])
        {
            if (!string.IsNullOrEmpty(projectId) && item.Id != projectId) continue;
            var row = EntryRow(item.Id).DeepClone() as JsonObject ?? new JsonObject();
            // Supervisor.ProjectFacts keys projects by top-level id; EntryRow alone may omit it.
            row["id"] = item.Id;
            if (!row.ContainsKey("name") || string.IsNullOrEmpty(Text(row["name"]))) row["name"] = item.Name;
            projects.Add((JsonNode)row);
        }

        var snapshot = new JsonObject
        {
            ["projects"] = projects,
            ["execution"] = Store["execution"]?.DeepClone() ?? new JsonObject(),
            ["models"] = _models.DeepClone(),
            ["plans"] = _plansLive.DeepClone(),
            ["mode"] = Store["mode"]?.DeepClone() ?? JsonValue.Create("manual")
        };
        snapshot["supervisor"] = AutonomySupervisor().View(snapshot);
        return snapshot;
    }

    static JsonObject AutonomyDecisionJson(DecisionRecord decision) => new()
    {
        ["id"] = decision.Id,
        ["projectId"] = decision.ProjectId,
        ["text"] = decision.Text,
        ["suggestion"] = decision.Suggestion,
        ["answer"] = decision.Answer,
        ["breaks"] = decision.Breaks
    };

    double? AutonomyQuotaLeft(string planId)
    {
        var plan = _plansLive.OfType<JsonObject>().FirstOrDefault(item => Text(item["id"]) == planId);
        return AutonomyNum(plan?["leftPct"]);
    }

    static double? AutonomyNum(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
        && double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;

    static long AutonomyParseTimeMs(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return System.DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var dto) ? dto.ToUnixTimeMilliseconds() : 0;
    }

    static string AutonomyClip(string text, int max) => text.Length <= max ? text : text[..max];

    static List<JsonObject> AutonomyAbleToVerify(List<JsonObject> list) =>
        list.Where(m => m["capabilities"]?["supervisorEligible"]?.ToJsonString() != "false" && Truthy(m["roles"]?["verifier"])).ToList();

    static JsonArray AutonomyResultsFor(JsonObject snapshotData, string megaTaskId) =>
        new((snapshotData["execution"]?["results"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(r => Text(r["megaTaskId"]) == megaTaskId).Select(r => (JsonNode?)r.DeepClone()).ToArray());

    // Only the last result of each step counts: one that was blocked, corrected and then finished still had the lead judge
    // work that was in order, for five minutes (owner, 1 January 2027).
    static JsonArray AutonomyLastResults(JsonArray results)
    {
        var rows = results.OfType<JsonObject>().ToList();
        return new JsonArray([.. rows.Where((row, index) => Text(row["subTaskId"]) is not { Length: > 0 } step
            || !rows.Skip(index + 1).Any(later => Text(later["subTaskId"]) == step)).Select(row => (JsonNode)row.DeepClone())]);
    }

    // Settled: every step finished, and the tests that Planwharf ran passed. What is left is a decision, not another review.
    static (string Why, bool Settled) WhyTheLeadJudges(JsonArray results, JsonObject? checks, JsonObject? outcomes)
    {
        var rows = results.OfType<JsonObject>().ToList();
        if (rows.Any(row => Text(row["status"]) != "COMPLETE")) return ("a step did not finish.", false);
        if (checks is null) return ("this project has no tests that can run here.", false);
        if (Truthy(checks["timedOut"]) || AutonomyNum(checks["exitCode"]) != 0) return ("a test did not pass.", false);
        if (CheckOutcomes.HasUnmetRequiredChecks(outcomes)) return ("a check is not confirmed.", false);
        if (checks["notRun"] is JsonArray { Count: > 0 }) return ("some tests cannot run on this computer.", false);
        if (rows.Any(row => row["blockers"] is JsonArray { Count: > 0 })) return ("a step finished and left something open.", false);
        // Nobody but its author looked at it: the lead is the second pair of eyes, with no short cut.
        if (rows.Count < 2) return ("one step alone did the work.", false);
        return ("the tests passed, but a worker only says that it ran some other check.", true);
    }

    static JsonObject AutonomyItemJson(NotebookProject item) => new()
    {
        ["project"] = new JsonObject { ["id"] = item.Id, ["name"] = item.Name, ["folder"] = item.Folder },
        ["revisions"] = new JsonArray((item.Revisions ?? []).Select(r => (JsonNode?)new JsonObject { ["direction"] = r.Direction }).ToArray())
    };

    string AskedFor(JsonObject item) => string.Join("\n\n", new[] { AskedInChat(item),
        PlanSources.Tell(EntryRow(Text(item["project"]?["id"]))["planSources"] as JsonObject) }.Where(part => part.Length > 0));

    string AskedInChat(JsonObject item) =>
        OwnerRequest.For(Store["asks"] as JsonArray, Text(item["project"]?["id"]), item["revisions"] as JsonArray);

    // Before a retry: reads again, from main on GitHub, the files the plan comes from. They are the ones named in the
    // goal, in the owner's words and in the steps. True when main changed one of them since the last reading.
    async Task<bool> ReadPlanSourcesAsync(string projectId, JsonObject item, string megaTaskId)
    {
        if (_options.WorkPlan is not { } workPlan || ProjectWorkspace.LinkedWorkspace(Text(item["project"]?["folder"])) is not { } folder) return false;
        var named = PlanSourceNames(projectId, item, megaTaskId);
        var found = await Task.Run(() => workPlan.ChangedOnMain(folder, named, fetch: true)).ConfigureAwait(false);
        return KeepPlanSources(projectId, found);
    }

    string PlanSourceNames(string projectId, JsonObject item, string? megaTaskId)
    {
        var execution = Store["execution"];
        var texts = new List<string> { AutonomyGoal(item) ?? "", AskedInChat(item) };
        texts.AddRange((execution?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>().Where(mega => Text(mega["id"]) == megaTaskId).Select(mega => Text(mega["goal"])));
        texts.AddRange((execution?["subTasks"] as JsonArray ?? []).OfType<JsonObject>().Where(sub => Text(sub["megaTaskId"]) == megaTaskId).Select(sub => Text(sub["detail"])));
        // The lead's next goal may not name the file again: what was found before is still looked at.
        texts.AddRange(PlanSources.Files(EntryRow(projectId)["planSources"] as JsonObject).Select(file => Text(file["path"])));
        return string.Join("\n", texts);
    }

    bool KeepPlanSources(string projectId, PlanSources.Found? found)
    {
        if (found is null) return false;
        var row = EntryRow(projectId);
        var news = PlanSources.News(row["planSources"] as JsonObject, found);
        if (PlanSources.Save(found) is { } saved) row["planSources"] = saved; else row.Remove("planSources");
        if (news.Count > 0)
            Note(projectId, $"Main changed {string.Join(", ", news)} after this work started. Planwharf read the new version: the lead plans from it and the crew follows it.");
        Persist();
        return news.Count > 0;
    }

    // The text on main of a file the plan comes from, when the copy in the folder is the old one.
    string? PlanSourceText(string projectId, string folder, string file)
    {
        if (_options.WorkPlan is not { } workPlan || EntryRow(projectId)["planSources"] is not JsonObject saved) return null;
        var path = Path.GetRelativePath(folder, file).Replace('\\', '/');
        return PlanSources.Files(saved).Any(source => Text(source["path"]) == path) ? workPlan.TextAt(folder, Text(saved["commit"]), path) : null;
    }

    static string? AutonomyGoal(JsonObject item) =>
        (item["revisions"] as JsonArray)?.OfType<JsonObject>().LastOrDefault() is JsonObject rev ? Text(rev["direction"]) : null;

    JsonObject AutonomyBuildState(JsonObject item, string? goal) =>
        new JsonObject { ["name"] = Text(item["project"]?["name"]), ["goal"] = goal ?? (JsonNode?)null, ["folder"] = Text(item["project"]?["folder"]) };

    JsonArray AutonomyProjectFiles(string folder)
    {
        // The JS code uses git ls-files, then falls back to a file walk. Here we use the injected
        // InspectFolder if present, otherwise return an empty list (no live process from engine code).
        if (_options.InspectFolder is null) return new JsonArray();
        try
        {
            var facts = _options.InspectFolder(folder);
            if (facts["names"] is JsonArray names) return (JsonArray)names.DeepClone();
        }
        catch { /* not available */ }
        return new JsonArray();
    }

    static JsonArray AutonomyMergeMoved(JsonArray? weighed, JsonArray? spread)
    {
        // fitted.moved from JS: weighed that are not in spread by title, plus spread with the from updated.
        var result = new JsonArray();
        var spreadMoved = (spread ?? new JsonArray()).OfType<JsonObject>().ToList();
        foreach (var move in (weighed ?? new JsonArray()).OfType<JsonObject>())
        {
            var title = Text(move["title"]);
            if (!spreadMoved.Any(s => Text(s["title"]) == title)) result.Add((JsonNode)move.DeepClone());
        }
        foreach (var move in spreadMoved)
        {
            var copy = (JsonObject)move.DeepClone();
            var title = Text(copy["title"]);
            var weighedFrom = (weighed ?? new JsonArray()).OfType<JsonObject>().FirstOrDefault(w => Text(w["title"]) == title)?["from"];
            if (weighedFrom is not null) copy["from"] = weighedFrom.DeepClone();
            result.Add((JsonNode)copy);
        }
        return result;
    }

    // Pipeline decision helpers (decisionsInboxModule delegates in the JavaScript).
    static JsonObject AutonomyAnswerPipelineDecision(JsonObject? execution, string projectId, string decisionId, string answer, JsonObject[] pipelineJobs)
    {
        // Minimal port: find the question in pipelineJobs and set its answer.
        // The full pipeline decisions module is out of scope for this slice; this keeps existing tests passing.
        var parts = decisionId.Split(':', 3);
        if (parts.Length < 3) return new JsonObject { ["ok"] = false, ["reason"] = "Invalid pipeline decision id." };
        var jobId = parts[1];
        var qId = parts[2];
        var job = pipelineJobs.FirstOrDefault(j => Text(j["id"]) == jobId);
        if (job is null) return new JsonObject { ["ok"] = false, ["reason"] = "Pipeline job not found." };
        var q = (job["questions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(q2 => Text(q2["id"]) == qId);
        if (q is null) return new JsonObject { ["ok"] = false, ["reason"] = "Question not found." };
        q["answer"] = answer.Trim().Length > 0 ? answer : "yes";
        return new JsonObject { ["ok"] = true };
    }

    static JsonObject AutonomyDelegatePipelineDecision(JsonObject? execution, string projectId, string decisionId, JsonObject[] pipelineJobs, string leadLabel)
    {
        var parts = decisionId.Split(':', 3);
        if (parts.Length < 3) return new JsonObject { ["ok"] = false, ["reason"] = "Invalid pipeline decision id." };
        var jobId = parts[1];
        var qId = parts[2];
        var job = pipelineJobs.FirstOrDefault(j => Text(j["id"]) == jobId);
        if (job is null) return new JsonObject { ["ok"] = false, ["reason"] = "Pipeline job not found." };
        var q = (job["questions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(q2 => Text(q2["id"]) == qId);
        if (q is null) return new JsonObject { ["ok"] = false, ["reason"] = "Question not found." };
        q["answer"] = Truthy(q["suggestion"]) ? q["suggestion"]?.DeepClone() : (JsonNode?)JsonValue.Create("yes");
        q["answeredBy"] = $"Decided by {leadLabel}";
        return new JsonObject { ["ok"] = true };
    }

    JsonObject? PaintMegaCheckOutcomes(JsonObject mega)
    {
        var megaId = Text(mega["id"]);
        var hasResults = (Store["execution"]?["results"] as JsonArray ?? []).OfType<JsonObject>()
            .Any(r => Text(r["megaTaskId"]) == megaId);
        var subs = (Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(s => Text(s["megaTaskId"]) == megaId)
            .ToList();
        var hasHistorical = subs.Any(s => s["historicalCheckEntries"] is JsonArray { Count: > 0 });
        var storedMega = mega["checkOutcomes"] as JsonObject;
        var hasEntries = storedMega?["entries"] is JsonArray { Count: > 0 };
        if (hasResults || hasHistorical || hasEntries)
        {
            Bridge.Paint(mega);
            storedMega = mega["checkOutcomes"] as JsonObject;
        }
        if (storedMega is null) return null;
        var filtered = CheckOutcomes.WithoutSupersededWorkerProcessEntries(storedMega, subs);
        return ReferenceEquals(filtered, storedMega) ? (JsonObject)storedMega.DeepClone() : filtered;
    }

    JsonObject? AutonomyMegaCheckOutcomes(string projectId, string? megaTaskId)
    {
        JsonObject? mega = null;
        if (!string.IsNullOrEmpty(megaTaskId))
        {
            try { mega = Bridge.Target(projectId, megaTaskId); }
            catch (InvalidOperationException) { mega = null; }
        }
        if (mega is not null && PaintMegaCheckOutcomes(mega) is { } painted)
            return painted;

        if (!string.IsNullOrEmpty(megaTaskId))
        {
            var row = RowFor(projectId, megaTaskId);
            var rowMegaId = Text(row["megaTaskId"]);
            if ((string.IsNullOrEmpty(rowMegaId) || rowMegaId == megaTaskId) && row["checkOutcomes"] is JsonObject rowOutcomes)
            {
                return rowOutcomes["entries"] is JsonArray { Count: > 0 }
                    ? CheckOutcomes.Recompute(rowOutcomes)
                    : (JsonObject)rowOutcomes.DeepClone();
            }
        }
        else if (EntryRow(projectId)["checkOutcomes"] is JsonObject entryOutcomes)
        {
            return entryOutcomes["entries"] is JsonArray { Count: > 0 }
                ? CheckOutcomes.Recompute(entryOutcomes)
                : (JsonObject)entryOutcomes.DeepClone();
        }
        return null;
    }

    static JsonObject? AutonomyMergeCheckOutcomes(JsonObject? megaOutcomes, JsonObject? checks, string? evalMegaId = null)
    {
        var runOutcomes = checks?["checkOutcomes"] as JsonObject
            ?? (checks is not null ? CheckOutcomes.NormalizeCheckResult(checks) : null);
        if (megaOutcomes is null && runOutcomes is null) return null;
        if (megaOutcomes is null) return (JsonObject)runOutcomes!.DeepClone();
        if (runOutcomes is null) return (JsonObject)megaOutcomes.DeepClone();

        var evalAttemptId = string.IsNullOrEmpty(evalMegaId) ? "autonomy-eval" : "autonomy-eval:" + evalMegaId;
        var entries = new List<JsonObject>();
        CollectMergeEntries(megaOutcomes, "megatask checks", entries, attemptIdOverride: null);
        CollectMergeEntries(runOutcomes, "project check", entries, attemptIdOverride: evalAttemptId);
        return CheckOutcomes.Aggregate(entries);

        static void CollectMergeEntries(JsonObject outcomes, string fallbackName, List<JsonObject> dest, string? attemptIdOverride)
        {
            void AddEntry(JsonObject rawSource)
            {
                var copy = (JsonObject)rawSource.DeepClone();
                if (!string.IsNullOrEmpty(attemptIdOverride))
                {
                    var target = copy["rawEvidence"] as JsonObject ?? copy;
                    if (string.IsNullOrWhiteSpace(Text(target["attemptId"])))
                    {
                        target["attemptId"] = attemptIdOverride;
                        if (!ReferenceEquals(target, copy)) copy["attemptId"] = attemptIdOverride;
                    }
                }
                dest.Add(copy);
            }

            if (outcomes["entries"] is JsonArray array && array.Count > 0)
            {
                foreach (var item in array.OfType<JsonObject>())
                    AddEntry(item);
                return;
            }
            if (outcomes["commands"] is JsonArray cmds && cmds.Count > 0)
            {
                foreach (var cmd in cmds.OfType<JsonObject>())
                    AddEntry(cmd);
                return;
            }
            if (CheckOutcomes.HasUnmetRequiredChecks(outcomes))
            {
                AddEntry(new JsonObject
                {
                    ["command"] = fallbackName,
                    ["status"] = Text(outcomes["outcome"]) is { Length: > 0 } state ? state : CheckOutcomes.Unknown,
                    ["provenance"] = CheckOutcomes.Reported,
                    ["required"] = true,
                    ["runtime"] = true
                });
            }
        }
    }

    const string RunsTestsNow = "Planwharf runs the project's tests now. This can take some minutes.";

    // Says how Planwharf's own run went and, when it passed, keeps it with the finished work.
    void NoteOwnRun(string projectId, string megaTaskId, JsonObject checks)
    {
        var suites = (checks["runs"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var passed = suites.Count > 0
            ? suites.Count(suite => NoteOneRun(projectId, suite, CheckOutcomes.NormalizeCheckResult(suite))) == suites.Count
            : NoteOneRun(projectId, checks, checks["checkOutcomes"] as JsonObject);
        foreach (var skipped in (checks["notRun"] as JsonArray ?? []).Select(Text)) Note(projectId, $"Planwharf could not run {skipped}.");
        var mega = (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(candidate => Text(candidate["id"]) == megaTaskId && Text(candidate["projectId"]) == projectId);
        if (mega is null) return;
        if (passed)
        {
            JsonObject Kept(JsonObject run) => new() { ["label"] = Text(run["label"]), ["exitCode"] = 0, ["timedOut"] = false };
            var own = Kept(checks);
            own["at"] = _now();
            own["attemptId"] = "autonomy-eval:" + megaTaskId;
            if (suites.Count > 0) own["runs"] = new JsonArray(suites.Select(suite => (JsonNode)Kept(suite)).ToArray());
            mega[CheckOutcomes.OwnRun] = own;
        }
        else mega.Remove(CheckOutcomes.OwnRun);
        Persist();
    }

    // True when it passed.
    bool NoteOneRun(string projectId, JsonObject checks, JsonObject? checksOutcomes)
    {
        var label = Text(checks["label"]);
        var timedOut = Truthy(checks["timedOut"]);
        var exitCode = AutonomyNum(checks["exitCode"]);
        var seconds = Text(checks["seconds"]) is { Length: > 0 } secText
            ? secText
            : AutonomyNum(checks["seconds"])?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "0";
        var outcomeState = CheckOutcomes.CanonicalState(Text(checksOutcomes?["outcome"]));
        var verdict = timedOut || outcomeState == CheckOutcomes.TimedOut
            ? "timed out"
            : exitCode == 127
                ? "did not run (exit 127)"
                : outcomeState == CheckOutcomes.DidNotRun
                    ? (exitCode.HasValue ? $"did not run (exit {(int)exitCode.Value})" : "did not run")
                    : exitCode == 0 && !CheckOutcomes.HasUnmetRequiredChecks(checksOutcomes)
                        ? "passed"
                        : exitCode.HasValue
                            ? "failed, exit " + (int)exitCode.Value
                            : CheckOutcomes.HasUnmetRequiredChecks(checksOutcomes)
                                ? "did not run"
                                : "failed";
        Note(projectId, $"Planwharf ran {label}: {verdict} in {seconds} s.");
        return verdict == "passed";
    }

    // Run checks in the project folder using the injected delegate when supplied, or ProjectChecks.RunChecks.
    public async Task<JsonObject?> AutonomyRunChecksAsync(string folder, CancellationToken cancellationToken = default, string? projectId = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(folder)) return null;
        if (_options.RunChecks is not null)
        {
            var injected = await _options.RunChecks(folder, cancellationToken).ConfigureAwait(false);
            if (injected is null) return null;
            var copy = (JsonObject)injected.DeepClone();
            copy["checkOutcomes"] = copy["checkOutcomes"] is JsonObject existing
                ? (existing["entries"] is JsonArray { Count: > 0 } ? CheckOutcomes.Recompute(existing) : (JsonObject)existing.DeepClone())
                : CheckOutcomes.NormalizeCheckResult(copy);
            return copy;
        }

        var result = await ProjectChecks.RunChecks(folder, new ProjectChecks.CheckOptions
        {
            Heard = projectId is null ? null : (label, suite) => ReadySuite(projectId, label, suite)
        }).ConfigureAwait(false);
        if (result is null) return null;
        return new JsonObject
        {
            ["label"] = result.Label,
            ["exitCode"] = result.ExitCode,
            ["timedOut"] = result.TimedOut,
            ["seconds"] = result.Seconds,
            ["output"] = result.Output,
            ["runs"] = CheckOutcomes.RunsJson(result.Runs),
            ["notRun"] = result.NotRun.Count == 0 ? null : new JsonArray(result.NotRun.Select(text => (JsonNode)text).ToArray()),
            ["checkOutcomes"] = CheckOutcomes.NormalizeCheckResult(result)
        };
    }

}
