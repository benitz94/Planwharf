// Port of the chat and order surface of engine/orchestrator.js: ask, abortAsk, runOrder,
// finishCancelled, recordStopped, setMode, setChatMode, setGrillPropose, skipGrill,
// and the grill-round composition that calls the lead adapter.
//
// This part is the composition root's chat surface. It validates authorisation, owns the
// per-project ask cancellation token, commits the durable chat mutations (store.asks append,
// invocation ledger), persists through the core's Persist(), and applies lead envelope actions.
// Classification, parsing, recipient choice and envelope decoding live in
// OrchestratorOrderParsing and OrchestratorLeadQuestions and are called, not reimplemented.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    // The one-sentence multi-project abort text. The exact words of engine/orchestrator.js.
    public const string AskMessageNamesMultipleProjectsText =
        "Message names multiple projects. Select the intended recipient.";

    // ---------------------------------------------------------------------------------------------
    // Public chat and order surface. Each method is a thin composition over
    // OrchestratorOrderParsing and OrchestratorLeadQuestions; the durable state mutations and
    // persistence belong here.
    // ---------------------------------------------------------------------------------------------

    public async Task<JsonObject> AskAsync(
        string question,
        string? projectId = null,
        string? chatSessionId = null,
        string requestMode = "default",
        string? requestedGrillKind = null,
        CancellationToken cancellationToken = default)
    {
        // Enter the target project's team context so chat-mode, saving-mode and lead reflect it.
        if (!string.IsNullOrEmpty(projectId) && !string.Equals(CurrentProjectId, projectId, StringComparison.Ordinal))
            return await WithTeamAsync(projectId, () => AskAsync(question, projectId, chatSessionId, requestMode, requestedGrillKind, cancellationToken)).ConfigureAwait(false);

        if (requestedGrillKind is not null && requestedGrillKind is not ("me" or "docs"))
            return AskFail("Invalid Grill kind.");
        if (requestMode is not ("default" or "gold"))
            return AskFail("Invalid request mode.");

        var q = (question ?? string.Empty).Trim();
        if (q.Length == 0) return AskFail("empty question");
        if (System.Text.Encoding.UTF8.GetByteCount(q) > 1024 * 1024)
            return AskFail("message too long (maximum 1 MiB)");

        // The Gold model constraint: a configured, available worker is required. No substitution.
        JsonObject? goldModel = null;
        if (requestMode == "gold")
        {
            var goldId = Text(Store["goldModelId"]);
            var selected = string.IsNullOrEmpty(goldId) ? null
                : Roster().OfType<JsonObject>().FirstOrDefault(m => Text(m["id"]) == goldId);
            if (selected is null
                || selected["enabled"]?.GetValueKind() != JsonValueKind.True
                || selected["available"]?.GetValueKind() == JsonValueKind.False
                || selected["providerEnabled"]?.GetValueKind() == JsonValueKind.False
                || !ModelRoles.PermitsAssignment(selected, new JsonObject()))
                return AskFail("Choose an available Gold model with the Worker role enabled. No substitute will be used.");
            goldModel = new JsonObject
            {
                ["id"] = Text(selected["id"]),
                ["provider"] = AskProviderIdOf(selected),
                ["cli"] = Text(selected["cli"]) is { Length: > 0 } cli ? cli : null
            };
        }

        // Compute the effective recipient and the chat key once the selected project is resolved.
        var effectiveProjectId = string.IsNullOrEmpty(projectId)
            ? (Text(Store["selectedProjectId"]) is { Length: > 0 } sel ? sel : null)
            : projectId;
        var chatKey = effectiveProjectId ?? string.Empty;
        var token = NewAskToken(chatKey);
        var askedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Build the raw-JSON snapshot once from the plan. OrchestratorLeadQuestions and the
        // RouteAsk helper read it; no reflection is used.
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var snapJson = AskBuildSnapshotJson(plan, effectiveProjectId);
        var snapTyped = OrchestratorSnapshot.FromJson(snapJson);
        var conversation = AskBuildConversationHistory(effectiveProjectId, chatSessionId);

        // Routing: multi-project abort, selected-project mismatch, grill / research / order kind.
        var routing = new AskRoutingOptions(
            Conversation: conversation,
            RequestedGrillKind: requestedGrillKind,
            GoldModel: goldModel is null ? null : Text(goldModel["id"]),
            Phase2: _options.Phase2);
        var route = OrchestratorOrderParsing.RouteAsk(q, snapTyped, effectiveProjectId, routing);
        if (!route.Ok) return AskFail(route.Reason ?? "invalid order");
        if (!AskCurrent(token)) return await AskFinishCancelledAsync(chatKey).ConfigureAwait(false);

        var contextProjectId = route.Order?.ProjectId ?? route.TargetProject?.Id ?? effectiveProjectId;

        // The three disjoint paths. Order has the highest priority, then grill, then the lead
        // call or the deterministic fallback.
        string answer;
        string? orderAction = null;
        string? thinking = null;
        JsonObject? diagnostic = null;
        long? ms = null;
        var actionResults = new JsonArray();
        JsonObject? invokedLead = null;

        if (route.Order is not null)
        {
            orderAction = route.Order.Action;
            var routedOrder = route.Order is LifecycleOrder { Action: "approve" } approval
                ? approval with { MegaTaskId = snapTyped.Projects?.FirstOrDefault(p => p.Id == approval.ProjectId)?.MegaTaskId }
                : route.Order;
            answer = await AskApplyOrderAsync(routedOrder, q, goldModel, cancellationToken).ConfigureAwait(false);
        }
        else if (!string.IsNullOrEmpty(route.GrillKind) && _options.AskModel is null)
        {
            answer = "An orchestrator model connection is required for Grill me. Select an available lead and retry.";
        }
        else if (_options.AskModel is null)
        {
            // Deterministic fallback: no lead adapter → answer from state.
            var det = OrchestratorLeadQuestions.AnswerQuestion(q,
                new OrchestratorLeadQuestions.Snapshot(snapJson), route.TargetProject?.Id ?? effectiveProjectId);
            answer = det.Answer;
            ms = 0;
        }
        else
        {
            // The Node ask path refreshes repository evidence before a model sees the project.
            var contextProject = route.TargetProject?.Id ?? effectiveProjectId;
            if (!string.IsNullOrEmpty(contextProject))
                await InspectRepositoryAsync(contextProject, cancellationToken: cancellationToken).ConfigureAwait(false);
            var lead = LeadModel();
            if (lead is null)
            {
                answer = "Pick an orchestrator model first (GPT-6 Astra, Grok 4.7, …). I coordinate workers; I do not do the job.";
            }
            else
            {
                invokedLead = lead;
                var started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _thinkingByKey[chatKey] = new JsonObject
                {
                    ["question"] = q,
                    ["projectId"] = contextProjectId,
                    ["chatSessionId"] = chatSessionId,
                    ["lead"] = Text(lead["label"]),
                    ["thinking"] = "",
                    ["draft"] = "",
                    ["startedAt"] = _now(),
                    ["ms"] = 0
                };
                try
                {
                    var askRowId = route.TargetProject?.Id ?? contextProjectId;
                    var askRow = string.IsNullOrEmpty(askRowId) ? null : AskLeadRow(plan, askRowId);
                    var askGithub = Text(askRow?["github"]) is { Length: > 0 } gh ? gh : null;
                    var askState = AskLeadState(plan, askRow, conversation, q, contextProjectId, requestMode, goldModel, route.GrillKind);
                    var invocation = new OrchestratorLeadQuestions.LeadAskInvocation(
                        Question: q,
                        Model: new OrchestratorLeadQuestions.Model(lead),
                        ProjectId: contextProjectId,
                        AskKey: "chat:" + chatKey,
                        Folder: route.TargetProject is not null ? AskLookupFolder(plan, route.TargetProject.Id) : null,
                        Github: askGithub,
                        State: askState,
                        AllowActions: !string.IsNullOrEmpty(route.GrillKind) ? false : null,
                        ChatMode: ChatModeOf(contextProjectId),
                        WorkRunning: AskWorkInFlight(contextProjectId),
                        GrillKind: route.GrillKind);
                    var spoken = await _options.AskModel.AskModelAsync(invocation, cancellationToken).ConfigureAwait(false);
                    if (!AskCurrent(token)) return await AskFinishCancelledAsync(chatKey).ConfigureAwait(false);
                    RecordLeadTurnReceipt(contextProjectId, lead, spoken, "chat");
                    // A lead that needs usage credits or is out of quota hands the reply to the next lead.
                    var triedLeads = new HashSet<string>(StringComparer.Ordinal) { Text(lead["id"]) };
                    while (AskLeadRefused(spoken) is { } refusal && triedLeads.Count <= 5)
                    {
                        CoreOnRefusal(Text(lead["id"]), refusal);
                        var next = LeadModel();
                        if (next is null || !triedLeads.Add(Text(next["id"]))) break;
                        if (!string.IsNullOrEmpty(contextProjectId))
                            Note(contextProjectId, $"Planwharf switched the lead: {Text(lead["label"])} → {Text(next["label"])}. Why: {Text(lead["label"])} "
                            + (CreditsNeededPattern.IsMatch(refusal) ? "needs usage credits." : "is out of quota."));
                        lead = next;
                        invokedLead = next;
                        _thinkingByKey[chatKey]["lead"] = Text(next["label"]);
                        spoken = await _options.AskModel.AskModelAsync(invocation with { Model = new OrchestratorLeadQuestions.Model(next) }, cancellationToken).ConfigureAwait(false);
                        if (!AskCurrent(token)) return await AskFinishCancelledAsync(chatKey).ConfigureAwait(false);
                        RecordLeadTurnReceipt(contextProjectId, next, spoken, "chat-refusal-fallback");
                    }
                    // A lead whose run broke (the process died or the provider failed the turn) gets one retry, then
                    // the next usable lead answers this message. The chosen lead stays as it is.
                    if (AskLeadDied(spoken))
                    {
                        if (!string.IsNullOrEmpty(contextProjectId))
                            Note(contextProjectId, $"{Text(lead["label"])} failed to answer ({spoken.Failure}). Retrying once.");
                        spoken = await _options.AskModel.AskModelAsync(invocation with { Model = new OrchestratorLeadQuestions.Model(lead) }, cancellationToken).ConfigureAwait(false);
                        if (!AskCurrent(token)) return await AskFinishCancelledAsync(chatKey).ConfigureAwait(false);
                        RecordLeadTurnReceipt(contextProjectId, lead, spoken, "chat-retry");
                        if (AskLeadDied(spoken) && AskNextLead(triedLeads) is { } other)
                        {
                            if (!string.IsNullOrEmpty(contextProjectId))
                                Note(contextProjectId, $"{Text(other["label"])} answers this message: {Text(lead["label"])} failed to answer twice ({spoken.Failure}).");
                            lead = other;
                            invokedLead = other;
                            _thinkingByKey[chatKey]["lead"] = Text(other["label"]);
                            spoken = await _options.AskModel.AskModelAsync(invocation with { Model = new OrchestratorLeadQuestions.Model(other) }, cancellationToken).ConfigureAwait(false);
                            if (!AskCurrent(token)) return await AskFinishCancelledAsync(chatKey).ConfigureAwait(false);
                            RecordLeadTurnReceipt(contextProjectId, other, spoken, "chat-fallback");
                        }
                    }

                    thinking = string.IsNullOrEmpty(spoken.Thinking) ? null : spoken.Thinking;
                    ms = spoken.Ms ?? (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started);
                    diagnostic = spoken.Diagnostic;

                    // A failed call keeps the answer text and drops any actions. An envelope that
                    // cannot be parsed appends its own error sentence to the shown reply.
                    var envelope = !string.IsNullOrEmpty(spoken.Failure)
                        ? new OrchestratorLeadQuestions.Envelope(spoken.Answer ?? string.Empty, [])
                        : OrchestratorLeadQuestions.LeadEnvelope(spoken.Answer, spoken.Actions);
                    answer = !string.IsNullOrEmpty(envelope.Answer)
                        ? envelope.Answer!
                        : $"{Text(lead["label"])} returned no answer. The provider CLI in the project folder produced nothing.";
                    if (!string.IsNullOrEmpty(envelope.Error)) answer += "\n\n" + envelope.Error;

                    // In Talk, a goal line or an addition is removed and no actions run.
                    if (ChatModeOf(contextProjectId) == "talk") answer = AskStripTalkCues(answer);
                    // Actions: only when the envelope is well-formed and small; a malformed envelope
                    // never mutates the store, and a researchless message never dispatches research.
                    else if (envelope.Error is null && envelope.Actions.Count is > 0 and <= 3 && !route.ResearchRequested)
                    {
                        answer += "\n\nResearch was not dispatched: this message did not authorize research work.";
                        actionResults.Add((JsonNode)new JsonObject
                        {
                            ["ok"] = false,
                            ["reason"] = "No research work authorization in the current message."
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    _thinkingByKey.TryRemove(chatKey, out _);
                    throw;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (!AskCurrent(token)) return await AskFinishCancelledAsync(chatKey).ConfigureAwait(false);
                    ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started;
                    diagnostic = ProviderDiagnostics.DiagnoseProvider(lead, string.IsNullOrEmpty(error.Message) ? "CLI error" : error.Message);
                    answer = diagnostic is not null ? Text(diagnostic["message"]) : error.Message;
                }
                finally
                {
                    _thinkingByKey.TryRemove(chatKey, out _);
                }
            }
        }

        if (!AskCurrent(token)) return await AskFinishCancelledAsync(chatKey).ConfigureAwait(false);
        if (ms is null) ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - askedAtMs;

        // Durable ask entry. engine/orchestrator.js keeps store.asks as a stack (newest first).
        var finalLeadId = invokedLead is { } il ? Text(il["id"])
            : LeadModel() is { } lm ? Text(lm["id"]) : null;
        var entry = new JsonObject
        {
            ["at"] = _now(),
            ["question"] = q,
            ["answer"] = answer,
            ["diagnostic"] = diagnostic?.DeepClone(),
            ["thinking"] = thinking,
            ["ms"] = ms,
            ["projectId"] = string.IsNullOrEmpty(contextProjectId) ? null : contextProjectId,
            ["sessionId"] = _sessionId,
            ["chatSessionId"] = chatSessionId,
            ["requestMode"] = requestMode,
            ["goldModel"] = goldModel?.DeepClone(),
            ["grillKind"] = route.GrillKind,
            ["orchestratorId"] = string.IsNullOrEmpty(finalLeadId) ? null : finalLeadId,
            ["order"] = orderAction
        };
        if (actionResults.Count > 0) entry["actionResults"] = actionResults;
        AskAppend(entry);
        Persist();

        return new JsonObject
        {
            ["ok"] = true,
            ["question"] = q,
            ["answer"] = answer,
            ["thinking"] = thinking,
            ["ms"] = ms,
            ["projectId"] = entry["projectId"]?.DeepClone(),
            ["at"] = entry["at"]?.DeepClone(),
            ["orchestratorId"] = entry["orchestratorId"]?.DeepClone(),
            ["asks"] = (Store["asks"] ?? new JsonArray()).DeepClone(),
            ["order"] = orderAction,
            ["actionResults"] = actionResults.DeepClone()
        };
    }

    // abortAsk of engine/orchestrator.js. Without a project every chat reply in flight stops;
    // autonomy and lead decisions on other projects keep going.
    public Task<JsonObject> AbortAskAsync(string? projectId = null)
    {
        var keys = string.IsNullOrEmpty(projectId)
            ? _thinkingByKey.Keys.ToList()
            : [projectId];
        var aborted = false;
        foreach (var chatKey in keys)
        {
            // A fresh token makes a reply in flight stale, so it cannot commit its answer.
            NewAskToken(chatKey);
            _thinkingByKey.TryRemove(chatKey, out var live);
            _options.AbortAsk?.Invoke("chat:" + chatKey);
            if (live is not null)
            {
                aborted = true;
                AskRecordStopped(live);
            }
        }
        return Task.FromResult(new JsonObject
        {
            ["ok"] = true,
            ["aborted"] = aborted,
            ["asks"] = (Store["asks"] ?? new JsonArray()).DeepClone()
        });
    }

    // setMode of engine/orchestrator.js: a project-scope setting of auto / manual approval.
    public Task<JsonObject> SetModeAsync(string mode)
    {
        Store["mode"] = mode == "auto" ? "auto" : "manual";
        Persist();
        return Task.FromResult(new JsonObject
        {
            ["ok"] = true,
            ["mode"] = Text(Store["mode"])
        });
    }

    // setChatMode of engine/orchestrator.js. Only a known chat mode is accepted and the project
    // must exist; a changed approval mode is also committed.
    public async Task<JsonObject> SetChatModeAsync(string projectId, string mode, string? approval = null,
        CancellationToken cancellationToken = default)
    {
        var next = AskNormalizeChatMode(mode);
        if (next is null) return AskFail("Unknown chat mode.");
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        if (!(plan.Projects ?? []).Any(p => string.Equals(p.Id, projectId, StringComparison.Ordinal)))
            return AskFail("project not found");
        if (Store["chatModes"] is not JsonObject modes) { modes = new JsonObject(); Store["chatModes"] = modes; }
        modes[projectId] = next;
        if (approval == "manual") Store["mode"] = "manual";
        if (approval == "auto") Store["mode"] = "auto";
        Note(projectId, "Chat mode is now " + AskChatModeLabel(next) + ".");
        Persist();
        return new JsonObject
        {
            ["ok"] = true,
            ["chatMode"] = next
        };
    }

    // setGrillPropose of engine/orchestrator.js. kind is honoured only when enabled.
    public Task<JsonObject> SetGrillProposeAsync(bool enabled, string? kind = null)
    {
        Store["grillPropose"] = enabled;
        if (!enabled) Store["grillKind"] = "off";
        else if (kind is "docs" or "me") Store["grillKind"] = kind;
        else if (Text(Store["grillKind"]) is "off" or "") Store["grillKind"] = "me";
        Persist();
        return Task.FromResult(new JsonObject
        {
            ["ok"] = true,
            ["grillPropose"] = enabled,
            ["grillKind"] = Text(Store["grillKind"])
        });
    }

    // skipGrill of engine/orchestrator.js. The row is marked skipped and already asked so the
    // auto-start flow does not propose grill again.
    public async Task<JsonObject> SkipGrillAsync(string projectId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return AskFail("project not found");
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        if (!(plan.Projects ?? []).Any(p => string.Equals(p.Id, projectId, StringComparison.Ordinal)))
            return AskFail("project not found");
        var row = EntryRow(projectId);
        row["grillSkipped"] = true;
        row["grillAsked"] = true;
        Note(projectId, "Skipped grill proposal for this project.");
        Persist();
        return new JsonObject { ["ok"] = true };
    }

    // composeGrillRound of engine/orchestrator.js: a lead-provided question list, with the
    // deterministic Plan.GrillFrontier fallback.
    public ValueTask<IReadOnlyList<string>> ComposeGrillRoundAsync(
        JsonObject item,
        JsonObject? facts,
        string kind,
        CancellationToken cancellationToken = default)
    {
        return OrchestratorLeadQuestions.ComposeGrillRoundAsync(
            new OrchestratorLeadQuestions.Item(item),
            facts is null ? null : new OrchestratorLeadQuestions.Facts(facts),
            kind,
            _options.AskModel,
            new OrchestratorLeadQuestions.LeadServices
            {
                LeadModel = () => LeadModel() is { } lead ? new OrchestratorLeadQuestions.Model(lead) : null,
                Roster = [.. RosterRows().Select(row => new OrchestratorLeadQuestions.Model(row))],
                Plans = PlansLive,
                Now = _now
            },
            cancellationToken);
    }

    public Task<JsonObject> FinishCancelledAsync(string? chatKey = null)
        => AskFinishCancelledAsync(chatKey);

    // ---------------------------------------------------------------------------------------------
    // Helpers private to this part. An "Ask" prefix keeps them distinct from the core's members.
    // ---------------------------------------------------------------------------------------------

    // The refusal text when the lead's reply failed because it needs usage credits or is out of quota.
    static string? AskLeadRefused(OrchestratorLeadQuestions.LeadSpokenResponse spoken)
    {
        if (string.IsNullOrEmpty(spoken.Failure)) return null;
        var text = !string.IsNullOrEmpty(spoken.Answer) ? spoken.Answer! : spoken.Error ?? "";
        if (CreditsNeededPattern.IsMatch(text)) return text;
        if (Text(spoken.Diagnostic?["code"]) == "PROVIDER_USAGE_LIMIT")
            return Text(spoken.Diagnostic?["message"]) is { Length: > 0 } message ? message : text.Length > 0 ? text : "quota limit";
        return null;
    }

    static bool AskLeadDied(OrchestratorLeadQuestions.LeadSpokenResponse spoken) =>
        spoken.Failure == "process" || (spoken.Failure == "provider" && Text(spoken.Diagnostic?["code"]) == "PROVIDER_EXECUTION_FAILED");

    // The best usable lead not tried yet for this message, or null.
    JsonObject? AskNextLead(HashSet<string> tried)
    {
        var candidates = new JsonArray(RosterRows()
            .Where(item => !tried.Contains(Text(item["id"])) && LeadUsable(item, PlansLive) && !CoreIsLowQuota(item))
            .Select(item => (JsonNode)item.DeepClone()).ToArray());
        var top = Text(OrchestratorTeamModels.LeadRanking(candidates, PlansLive).OfType<JsonObject>().FirstOrDefault()?["id"]);
        var next = string.IsNullOrEmpty(top) ? null : RosterRows().FirstOrDefault(item => Text(item["id"]) == top);
        if (next is not null) tried.Add(top);
        return next;
    }

    static JsonObject AskFail(string reason) => new() { ["ok"] = false, ["reason"] = reason };

    static readonly string[] AskVisibleChatModes = ["talk", "plan"];
    static string? AskNormalizeChatMode(string? value)
    {
        var mode = (value ?? string.Empty).Trim().ToLowerInvariant();
        return AskVisibleChatModes.Contains(mode) ? mode : null;
    }
    // Work the lead can add to: running, waiting for approval, or stopped at a checkpoint (paused, or a failed
    // step). Without it the lead always suggested a new goal, which cannot start beside stopped work, and the
    // Add to this work button never showed (owner, 18 December 2026).
    public bool AskWorkInFlight(string? projectId)
    {
        if (string.IsNullOrEmpty(projectId)) return false;
        var row = EntryRow(projectId);
        if ((row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().Any(part => Truthy(part["alive"]))) return true;
        var megaId = Text(row["megaTaskId"]);
        if (megaId.Length == 0) return false;
        var mega = (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(item => Text(item["id"]) == megaId && Text(item["projectId"]) == projectId);
        return Text(mega?["status"]) switch
        {
            "RUNNING" or "READY_FOR_APPROVAL" or "PAUSED" => true,
            "FAILED" => Text(mega!["currentCheckpointId"]).Length > 0,
            _ => false
        };
    }

    static string AskChatModeLabel(string mode) => mode switch { "talk" => "Talk", _ => "Plan" };

    static readonly Regex AskSuggestedGoalRegex = new(@"^\s*\**Suggested next goal:\**\s*(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    static readonly Regex AskAdditionRegex = new(@"^\s*\**Addition to this work:\**\s*(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    static readonly Regex AskStripSuggestedRegex = new(@"^\s*\**Suggested next goal:\**\s*.+(?:\r?\n)?",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    static readonly Regex AskStripAdditionRegex = new(@"^\s*\**Addition to this work:\**\s*.+(?:\r?\n)?",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    static readonly Regex AskCollapseBlanksRegex = new(@"\n{3,}", RegexOptions.CultureInvariant);

    static string AskStripTalkCues(string answer)
    {
        if (string.IsNullOrEmpty(answer)) return answer;
        var text = answer;
        if (AskSuggestedGoalRegex.IsMatch(text))
            text = AskCollapseBlanksRegex.Replace(AskStripSuggestedRegex.Replace(text, string.Empty), "\n\n").Trim();
        if (AskAdditionRegex.IsMatch(text))
            text = AskCollapseBlanksRegex.Replace(AskStripAdditionRegex.Replace(text, string.Empty), "\n\n").Trim();
        return text;
    }

    static string? AskProviderIdOf(JsonObject model)
    {
        if (Text(model["providerId"]) is { Length: > 0 } provider) return provider;
        if (Text(model["provider"]) is { Length: > 0 } fallback) return fallback;
        return null;
    }

    static string? AskLookupFolder(NotebookPlan plan, string projectId)
        => (plan.Projects ?? []).FirstOrDefault(p => string.Equals(p.Id, projectId, StringComparison.Ordinal))?.Folder;

    // A deterministic, minimal snapshot JsonObject: enough for RouteAsk, the fast-path answer and
    // the lead invocation state. The lead builds its own larger context inside its adapter.
    JsonObject AskBuildSnapshotJson(NotebookPlan plan, string? focusProjectId)
    {
        var projects = new JsonArray();
        foreach (var project in plan.Projects ?? [])
        {
            var row = EntryRow(project.Id);
            var megaTaskId = Text(row["megaTaskId"]);
            var entry = new JsonObject
            {
                ["id"] = project.Id,
                ["name"] = project.Name,
                ["folder"] = project.Folder,
                ["status"] = Text(row["status"]) is { Length: > 0 } st ? st : "idle",
                ["chatMode"] = ChatModeOf(project.Id),
                ["savingMode"] = SavingModeOf(project.Id),
                ["megaTaskId"] = string.IsNullOrEmpty(megaTaskId) ? null : megaTaskId
            };
            projects.Add((JsonNode)entry);
        }
        var leadNow = LeadModel();
        var orchestratorId = leadNow is null ? null : Text(leadNow["id"]);
        var orchestratorLabel = string.IsNullOrEmpty(focusProjectId)
            ? (leadNow is null ? OrchestratorState.OrchestratorDefaultName : Text(leadNow["label"]))
            : ProjectLeadLabel(focusProjectId);
        return new JsonObject
        {
            ["orchestratorLabel"] = orchestratorLabel,
            ["orchestratorId"] = string.IsNullOrEmpty(orchestratorId) ? null : orchestratorId,
            ["mode"] = Text(Store["mode"]) is { Length: > 0 } m ? m : "manual",
            ["selectedProjectId"] = Text(Store["selectedProjectId"]) is { Length: > 0 } sel ? sel : null,
            ["grillPropose"] = Store["grillPropose"]?.GetValueKind() != JsonValueKind.False,
            ["grillKind"] = Text(Store["grillKind"]) is { Length: > 0 } gk ? gk : "me",
            ["goldModelId"] = Text(Store["goldModelId"]) is { Length: > 0 } gid ? gid : null,
            ["projects"] = projects,
            ["chatModes"] = Store["chatModes"]?.DeepClone() ?? new JsonObject(),
            ["savingModes"] = Store["savingModes"]?.DeepClone() ?? new JsonObject()
        };
    }

    // The project row the lead reads: the durable row plus the notebook's name, folder and GitHub link.
    JsonObject? AskLeadRow(NotebookPlan plan, string projectId)
    {
        var project = (plan.Projects ?? []).FirstOrDefault(p => string.Equals(p.Id, projectId, StringComparison.Ordinal));
        if (project is null) return null;
        var row = EntryRow(project.Id).DeepClone() as JsonObject ?? new JsonObject();
        row["id"] = project.Id;
        row["name"] = project.Name;
        row["folder"] = project.Folder;
        row["github"] = string.IsNullOrEmpty(project.Github) ? null : project.Github;
        if (string.IsNullOrEmpty(Text(row["status"]))) row["status"] = "idle";
        row["savingMode"] = SavingModeOf(project.Id);
        return row;
    }

    // engine/orchestrator.js ask: the briefing, recent chat and current request the lead reads in every turn.
    public JsonObject AskLeadState(NotebookPlan plan, JsonObject? row, IReadOnlyList<TurnHistory> conversation,
        string question, string? contextProjectId, string requestMode, JsonObject? goldModel, string? grillKind)
    {
        var projects = new JsonArray();
        foreach (var project in plan.Projects ?? [])
            if (AskLeadRow(plan, project.Id) is { } item) projects.Add((JsonNode)item);
        var snapshot = new JsonObject
        {
            ["projects"] = projects,
            ["execution"] = Store["execution"]?.DeepClone() ?? new JsonObject(),
            ["plans"] = _plansLive.DeepClone(),
            ["fleet"] = new JsonArray(RosterRows(Text(row?["id"]) is { Length: > 0 } rid ? rid : null).Select(m => (JsonNode)m.DeepClone()).ToArray())
        };
        var rowId = Text(row?["id"]) is { Length: > 0 } id ? id : null;
        var packed = OrchestratorLeadQuestions.PackState(new OrchestratorLeadQuestions.Snapshot(snapshot),
            row is null ? null : new OrchestratorLeadQuestions.Project(row), _state.StateFile);
        var baseline = rowId is null ? null : Store["briefingBaselines"]?[rowId];
        var compacted = Briefing.CompactState(packed, baseline);
        var turns = new JsonArray(conversation.Select(turn => (JsonNode)new JsonObject
        {
            ["question"] = turn.Question,
            ["answer"] = turn.Answer
        }).ToArray());
        var history = Briefing.RecentContext(turns);
        compacted["history"] = history;
        compacted["contextArchive"] = !string.IsNullOrEmpty(contextProjectId) ? null : _state.StateFile;
        compacted["earlierTurns"] = Math.Max(0, conversation.Count - history.Count);
        compacted["currentRequest"] = new JsonObject
        {
            ["projectId"] = rowId,
            ["text"] = question,
            ["taskId"] = null,
            ["requestMode"] = requestMode,
            ["goldModel"] = goldModel?.DeepClone(),
            ["grillKind"] = grillKind
        };
        return OrchestratorLeadQuestions.AttachWorkPlanFile(
            OrchestratorLeadQuestions.LinkedFolder(Text(row?["folder"])), compacted);
    }

    IReadOnlyList<TurnHistory> AskBuildConversationHistory(string? contextProjectId, string? chatSessionId)
    {
        if (Store["asks"] is not JsonArray asks) return [];
        var list = new List<TurnHistory>();
        foreach (var node in asks.OfType<JsonObject>())
        {
            var itemProj = Text(node["projectId"]);
            var itemChat = Text(node["chatSessionId"]);
            var projectOk = string.IsNullOrEmpty(contextProjectId) || string.Equals(itemProj, contextProjectId, StringComparison.Ordinal);
            var chatOk = string.IsNullOrEmpty(chatSessionId)
                || (string.Equals(itemChat, chatSessionId, StringComparison.Ordinal)
                    && (!string.IsNullOrEmpty(contextProjectId) || string.IsNullOrEmpty(itemProj)));
            if (!projectOk || !chatOk) continue;
            list.Add(new TurnHistory(
                Question: Text(node["question"]),
                Answer: Text(node["answer"]),
                ProjectId: string.IsNullOrEmpty(itemProj) ? null : itemProj,
                ChatSessionId: string.IsNullOrEmpty(itemChat) ? null : itemChat,
                GrillKind: Text(node["grillKind"]) is { Length: > 0 } gk ? gk : null));
        }
        return list;
    }

    void AskAppend(JsonObject entry)
    {
        if (Store["asks"] is not JsonArray existing) { existing = new JsonArray(); Store["asks"] = existing; }
        // Newest first, exactly as engine/orchestrator.js keeps store.asks.
        var next = new JsonArray { (JsonNode)entry };
        foreach (var earlier in existing)
        {
            if (earlier is null) continue;
            next.Add(earlier.DeepClone());
        }
        Store["asks"] = next;
    }

    Task<JsonObject> AskFinishCancelledAsync(string? chatKey)
    {
        if (chatKey is not null) _thinkingByKey.TryRemove(chatKey, out _);
        return Task.FromResult(new JsonObject
        {
            ["ok"] = true,
            ["cancelled"] = true,
            ["asks"] = (Store["asks"] ?? new JsonArray()).DeepClone()
        });
    }

    // recordStopped of engine/orchestrator.js: a chat reply that was cancelled is written to the
    // store so the user sees "Stopped." in the history and nothing is lost.
    void AskRecordStopped(JsonObject live)
    {
        var question = Text(live["question"]);
        if (string.IsNullOrEmpty(question)) return;
        long? elapsed = null;
        if (live["ms"] is JsonValue val && val.TryGetValue<double>(out var msValue) && double.IsFinite(msValue))
            elapsed = (long)msValue;
        else if (Text(live["startedAt"]) is { Length: > 0 } startedText
                 && DateTimeOffset.TryParse(startedText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var started))
            elapsed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started.ToUnixTimeMilliseconds();
        var lead = LeadModel();
        var entry = new JsonObject
        {
            ["at"] = _now(),
            ["question"] = question,
            ["answer"] = "Stopped.",
            ["thinking"] = live["thinking"]?.DeepClone(),
            ["ms"] = elapsed,
            ["projectId"] = live["projectId"]?.DeepClone(),
            ["chatSessionId"] = live["chatSessionId"]?.DeepClone(),
            ["sessionId"] = _sessionId,
            ["orchestratorId"] = lead is null ? null : Text(lead["id"]),
            ["order"] = "abort"
        };
        AskAppend(entry);
        Persist();
    }

    // Order application. The composition root commits the durable change for commands the chat
    // surface owns; the rest are delegated to the relevant part when it is loaded. An unimplemented
    // branch returns the exact English error text of engine/orchestrator.js.
    async Task<string> AskApplyOrderAsync(ParsedOrder order, string q, JsonObject? goldModel, CancellationToken cancellationToken)
    {
        var who = string.IsNullOrEmpty(order.ProjectId)
            ? (LeadModel() is { } lead ? Text(lead["label"]) : OrchestratorState.OrchestratorDefaultName)
            : ProjectLeadLabel(order.ProjectId!);
        if (order is RejectOrder reject && reject.Mode == "pipeline")
            return $"{who}: Pipeline is not available.";
        switch (order.Action)
        {
            case "mode":
            {
                var chat = order is ChatModeOrder cm ? cm : null;
                if (chat is not null && !string.IsNullOrEmpty(chat.ChatMode) && !string.IsNullOrEmpty(order.ProjectId))
                {
                    var approval = chat.Mode is "auto" or "manual" ? chat.Mode : null;
                    var applied = await SetChatModeAsync(order.ProjectId, chat.ChatMode, approval, cancellationToken).ConfigureAwait(false);
                    if (!Truthy(applied["ok"])) return $"{who}: could not mode: {Text(applied["reason"])}.";
                    return $"{who}: mode is now {AskChatModeLabel(chat.ChatMode)}.";
                }
                var modeText = chat?.Mode == "auto" ? "auto" : "manual";
                await SetModeAsync(modeText).ConfigureAwait(false);
                return $"{who}: mode is now {AskChatModeLabel(chat?.ChatMode ?? (modeText == "auto" ? "auto" : "plan"))}.";
            }
            case "endGrill":
                return "Grill session ended. Use Grill me to begin a new conversation.";
            case "grillPropose":
                // A parse of grill-propose is not supplied by OrchestratorOrderParsing today; the
                // branch exists so a later part (the web/API surface) can pass one through. The
                // native host is where the real toggle will live.
                return $"{who}: grill proposal not changed.";
            case "saving-mode":
            {
                if (order is not SavingModeOrder saving || string.IsNullOrEmpty(saving.ProjectId))
                    return $"{who}: could not saving-mode: project not found.";
                var saved = await SetSavingModeAsync(saving.ProjectId, saving.SavingMode, cancellationToken).ConfigureAwait(false);
                if (!Truthy(saved["ok"])) return $"{who}: could not saving-mode: {Text(saved["reason"])}.";
                return $"{who}: saving mode is now {ModelRouting.SavingModeLabel(saving.SavingMode)}.";
            }
            case "model":
            {
                if (order is not ModelToggleOrder model) return $"{who}: could not change model.";
                var toggled = await SetModelEnabledAsync(model.Id, model.Enabled).ConfigureAwait(false);
                if (!Truthy(toggled["ok"])) return $"{who}: could not change model: {Text(toggled["reason"])}.";
                return $"{who}: {model.Label} is now {(model.Enabled ? "on" : "off")}.";
            }
            case "lead":
            {
                if (order is not LeadSelectOrder leadOrder) return $"{who}: could not change lead.";
                var leadSet = await SetOrchestratorAsync(leadOrder.Id).ConfigureAwait(false);
                if (!Truthy(leadSet["ok"])) return $"{who}: could not change lead: {Text(leadSet["reason"])}.";
                return $"{who}: lead is now {leadOrder.Label}.";
            }
            case "quota":
                await RefreshPlansAsync(force: false, cancellationToken).ConfigureAwait(false);
                return $"{who}: provider usage refreshed.";
            case "state":
                await TickAsync(order.ProjectId, cancellationToken).ConfigureAwait(false);
                return $"{who}: state refreshed.";
            case "skip":
            {
                if (string.IsNullOrEmpty(order.ProjectId)) return $"{who}: could not skip: project not found.";
                var skipped = await SkipGrillAsync(order.ProjectId, cancellationToken).ConfigureAwait(false);
                if (!Truthy(skipped["ok"])) return $"{who}: could not skip: {Text(skipped["reason"])}.";
                return $"{who}: grill skipped.";
            }
            case "watching":
                await TickAsync(order.ProjectId, cancellationToken).ConfigureAwait(false);
                return $"{who}: watching.";
            case "stop":
            case "resume":
            case "approve":
            case "start":
            {
                if (string.IsNullOrEmpty(order.ProjectId)) return $"{who}: could not {order.Action}: project not found.";
                var projectId = order.ProjectId!;
                OrchestratorWorkResult work = order.Action switch
                {
                    "stop" => await StopAsync(projectId, cancellationToken: cancellationToken).ConfigureAwait(false),
                    "resume" => await ResumeAsync(projectId, cancellationToken: cancellationToken).ConfigureAwait(false),
                    "approve" => await ApproveAsync(projectId, (order as LifecycleOrder)?.MegaTaskId, cancellationToken: cancellationToken).ConfigureAwait(false),
                    _ => await StartAutoTaskAsync(projectId, goldModel: order.GoldModel, cancellationToken: cancellationToken).ConfigureAwait(false)
                };
                if (!work.Ok) return $"{who}: could not {order.Action}: {work.Reason}.";
                var target = order is LifecycleOrder { Name: { Length: > 0 } name } ? name : projectId;
                return $"{who}: {order.Action} on {target}.";
            }
            default:
                return $"{who}: unknown order.";
        }
    }

    // Public runOrder surface used by the host and by tests. Classification already happened;
    // this commits the durable change and returns the same shape as engine/orchestrator.js.
    public async Task<JsonObject> RunOrderAsync(ParsedOrder? order, CancellationToken cancellationToken = default)
    {
        if (order is null || string.IsNullOrEmpty(order.Action))
            return AskFail("invalid order");
        if (order is RejectOrder)
            return AskFail("Pipeline is not available.");
        if (order.Action is "model")
        {
            if (order is not ModelToggleOrder model) return AskFail("invalid order");
            return await SetModelEnabledAsync(model.Id, model.Enabled).ConfigureAwait(false);
        }
        if (order.Action is "lead")
        {
            if (order is not LeadSelectOrder lead) return AskFail("invalid order");
            return await SetOrchestratorAsync(lead.Id).ConfigureAwait(false);
        }
        if (order.Action is "saving-mode")
        {
            if (order is not SavingModeOrder saving || string.IsNullOrEmpty(saving.ProjectId))
                return AskFail("project not found");
            return await SetSavingModeAsync(saving.ProjectId, saving.SavingMode, cancellationToken).ConfigureAwait(false);
        }
        if (order.Action is "mode")
        {
            if (order is ChatModeOrder chat && !string.IsNullOrEmpty(chat.ChatMode) && !string.IsNullOrEmpty(chat.ProjectId))
            {
                var approval = chat.Mode is "auto" or "manual" ? chat.Mode : null;
                return await SetChatModeAsync(chat.ProjectId, chat.ChatMode, approval, cancellationToken).ConfigureAwait(false);
            }
            return await SetModeAsync(order is ChatModeOrder cm && cm.Mode == "auto" ? "auto" : "manual").ConfigureAwait(false);
        }
        if (order.Action is "grillPropose")
            return await SetGrillProposeAsync(true).ConfigureAwait(false);
        if (order.Action is "quota")
        {
            await RefreshPlansAsync(force: false, cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true };
        }
        if (order.Action is "state" or "endGrill" or "watching")
            return new JsonObject { ["ok"] = true };
        if (string.IsNullOrEmpty(order.ProjectId)) return AskFail("project not found");
        if (order.Action is "stop")
        {
            var stopped = await StopAsync(order.ProjectId, cancellationToken: cancellationToken).ConfigureAwait(false);
            return WorkResultJson(stopped);
        }
        if (order.Action is "resume")
        {
            var resumed = await ResumeAsync(order.ProjectId, cancellationToken: cancellationToken).ConfigureAwait(false);
            return WorkResultJson(resumed);
        }
        if (order.Action is "approve")
        {
            var approved = await ApproveAsync(order.ProjectId, (order as LifecycleOrder)?.MegaTaskId, cancellationToken: cancellationToken).ConfigureAwait(false);
            return WorkResultJson(approved);
        }
        if (order.Action is "skip")
            return await SkipGrillAsync(order.ProjectId, cancellationToken).ConfigureAwait(false);
        if (order.Action is "start")
        {
            var started = await StartAutoTaskAsync(order.ProjectId, goldModel: order.GoldModel, cancellationToken: cancellationToken).ConfigureAwait(false);
            return WorkResultJson(started);
        }
        return AskFail("unknown order");
    }

    static JsonObject WorkResultJson(OrchestratorWorkResult result)
    {
        var json = new JsonObject { ["ok"] = result.Ok };
        if (!string.IsNullOrEmpty(result.Reason)) json["reason"] = result.Reason;
        if (!string.IsNullOrEmpty(result.MegaTaskId)) json["megaTaskId"] = result.MegaTaskId;
        if (result.Details is not null) json["details"] = result.Details.DeepClone();
        if (result.SubTask is not null) json["subTask"] = result.SubTask.DeepClone();
        if (result.Snapshot is not null) json["phase"] = result.Details?["phase"]?.DeepClone();
        foreach (var pair in result.Details ?? [])
            if (!json.ContainsKey(pair.Key)) json[pair.Key] = pair.Value?.DeepClone();
        return json;
    }
}
