using Planwharf.Engine;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Native.Core;

public sealed record ProjectStatusView(string Text, string Kind);
public abstract record ThreadItem(DateTimeOffset At);
public sealed record AskItem(DateTimeOffset At, string Question, string Answer, string Who, string Elapsed, bool Failed, string Thinking, string ToolRequest) : ThreadItem(At) { public string ModelId { get; init; } = ""; }
public sealed record EventItem(DateTimeOffset At, string Kind, string Text, int Count = 1) : ThreadItem(At);
public sealed record CrewActivityEntry(DateTimeOffset At, string EventId, string EventType, string Kind, string Speaker, string Provider, string Text, int Count = 1);
public sealed record CrewGroupItem(DateTimeOffset At, string GroupKey, IReadOnlyList<CrewActivityEntry> Entries) : ThreadItem(At);
public record ChatDecisionItem(DateTimeOffset At, string Id, string ProjectId, string Text, string Suggestion, bool Breaks, IReadOnlyList<string> Choices) : ThreadItem(At);
public sealed record DecisionThreadItem(DateTimeOffset At, string DecisionId, string ProjectId, string Text, string Suggestion, bool Breaks, IReadOnlyList<string> Choices)
    : ChatDecisionItem(At, DecisionId, ProjectId, Text, Suggestion, Breaks, Choices);
public enum CommandKind { None, StopNow, StopIn, OpenPanel, Bench }
public sealed record LocalCommand(CommandKind Kind, int Minutes = 0, string Panel = "", string Model = "");

// The chat as the chat page shows it: project status, who is working, the thread with events, news, local commands.
public static class ChatViews
{
    static string S(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    static string Id(JsonNode? node) => S(node).Trim();
    static bool B(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
    static DateTimeOffset T(string at) => DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : DateTimeOffset.MinValue;

    static Dictionary<string, string> StopLabels => new()
    {
        ["CHECKS_UNMET"] = Strings.T("A check did not pass"),
        ["GOAL_REACHED"] = Strings.T("Goal reached"), ["LEAD_UNCONFIRMED"] = Strings.T("Finished: check the result"), ["UNREADABLE_LEAD_DECISION"] = Strings.T("Finished: check the result"),
        ["MEGATASK_LIMIT"] = Strings.T("Stopped: work limit reached"), ["NO_LEAD_AVAILABLE"] = Strings.T("Stopped: no lead available"), ["LEAD_FAILED"] = Strings.T("Stopped: the lead could not answer"),
        ["START_UNAVAILABLE"] = Strings.T("Stopped: could not start"), ["START_FAILED"] = Strings.T("Stopped: could not start"), ["NOTHING_STARTED"] = Strings.T("Stopped: no work started"),
        ["APPROVAL_REFUSED"] = Strings.T("Stopped: work not approved"), ["AUTONOMY_ERROR"] = Strings.T("Stopped: error"), ["REVIEW_LOOP"] = Strings.T("Stopped: finished work sent back twice"), ["NO_PROGRESS"] = Strings.T("Stopped: no progress twice"), ["NEEDS_OWNER"] = Strings.T("Waiting for your answer"), ["TIME_LIMIT"] = Strings.T("Stopped: time limit reached")
    };

    static string CheckAttentionText(CheckOutcomeView checks) => checks.State switch
    {
        CheckOutcomes.DidNotRun => Strings.T("Tests did not run"),
        CheckOutcomes.Failed => Strings.T("Checks failed"),
        CheckOutcomes.TimedOut => Strings.T("Checks timed out"),
        _ => checks.HasUnmet ? Strings.T("A check is not confirmed") : Strings.T("Finished: check the result")
    };

    public static ProjectStatusView Status(JsonNode snapshot, JsonObject row)
    {
        var auto = snapshot["autonomy"]?[S(row["id"])];
        var stop = S(auto?["stopReason"]);
        var checks = ProjectViews.ResolveCheckOutcomes(row);
        if (B(auto?["enabled"]) && stop == "GOAL_REACHED")
            return !checks.IsLegacy && !checks.HasUnmet
                ? new(Strings.T("Goal reached"), "done")
                : new(CheckAttentionText(checks), "attention");
        // A finished part is not a fault: green, and it says what it waits for (owner, 31 December 2026).
        if (B(auto?["enabled"]) && stop == "GOAL_PART_BUILT")
            return checks.IsLegacy || checks.HasUnmet ? new(CheckAttentionText(checks), "attention")
                : new(row["goalSplit"]?["partNumber"] is JsonValue part ? Strings.Format("Part {0} done: waiting for merge", part.ToString()) : Strings.T("Part built: waiting for merge"), "done");
        // One state on the whole screen: it said "Stopped: checks unmet" beside "Finished" (owner, 30 December 2026).
        if (B(auto?["enabled"]) && checks.HasUnmet && stop is "CHECKS_UNMET" or "LEAD_UNCONFIRMED" or "UNREADABLE_LEAD_DECISION") return new(CheckAttentionText(checks), "attention");
        if (B(auto?["enabled"]) && stop.Length > 0) return new(StopLabels.GetValueOrDefault(stop.Split(':')[0], Strings.T("Stopped: ") + stop.Split(':')[0].Replace('_', ' ').ToLowerInvariant()), "attention");
        if (B(auto?["enabled"])) return new(Strings.T("Crew working"), "running");
        var status = S(row["status"]) is { Length: > 0 } s ? s : "idle";
        if (Regex.IsMatch(status, "running|watching|dispatch")) return new(Strings.T("Working"), "running");
        if (Regex.IsMatch(status, "blocked|failed|needs|relink|checkpoint")) return new(S(row["label"]) is { Length: > 0 } label ? label : Strings.T("Needs you"), "attention");
        if (status.Contains("complete"))
            return !checks.IsLegacy && !checks.HasUnmet
                ? new(Strings.T("Done"), "done")
                : new(CheckAttentionText(checks), "attention");
        return new(Strings.T("Ready"), "");
    }

    // Who works on a project right now: a live crew process. The lead answering is added by the window.
    public static (string Who, DateTimeOffset? Since)? Working(JsonObject row, Func<string, string> modelLabel)
    {
        var part = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(item => B(item["alive"]));
        if (part == null) return null;
        var who = modelLabel(S(part["modelId"])) is { Length: > 0 } label ? label : S(part["label"]) is { Length: > 0 } l ? l : S(row["workerLabel"]) is { Length: > 0 } w ? w : Strings.T("The crew");
        return (who, S(part["startedAt"]) is { Length: > 0 } at ? T(at) : null);
    }

    public static string WorkingText(string who, DateTimeOffset? since, DateTimeOffset now) =>
        Strings.Format("{0} is working{1}", who, (since is { } start ? ", " + (WorkDetails.Duration((now - start).TotalMilliseconds) is { Length: > 0 } d ? d : "1 s") : ""));

    // "About 25 minutes left (ends around 17:40) · rough". Empty when the engine has no estimate.
    public static string TimeLeft(JsonNode? node, TimeZoneInfo? zone = null)
    {
        if (node is not JsonObject obj) return "";
        double? minutes = null;
        if (obj["minutes"] is JsonValue value)
        {
            if (value.TryGetValue<double>(out var number) && double.IsFinite(number)) minutes = number;
            else if (value.TryGetValue<int>(out var whole)) minutes = whole;
            else if (value.TryGetValue<string>(out var text) && double.TryParse(text, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)) minutes = parsed;
        }
        if (minutes is not { } left) return "";
        var rounded = (int)Math.Round(left);
        if (rounded < 0) return "";
        var about = rounded == 1 ? Strings.T("About 1 minute left") : Strings.Format("About {0} minutes left", rounded);
        var ends = PanelViews.Clock(S(obj["endsAt"]), zone);
        var when = ends.Length > 0 ? Strings.Format(" (ends around {0})", ends) : "";
        var sure = S(obj["sure"]);
        var confidence = sure.Length > 0 ? ", " + Strings.T(sure) : "";
        var longer = obj["longerThanUsual"] is JsonValue flag && flag.TryGetValue<bool>(out var on) && on;
        return longer ? Strings.T("Longer than usual, ") + char.ToLowerInvariant(about[0]) + about[1..] + when + confidence : about + when + confidence;
    }

    static readonly Regex Shown = new("QUOTA_STOPPED|STEP_NOT_SAVED|COMMAND_STOPPED|LEAD_SWITCHED|PLAN_REVISION|MEGATASK_(PROPOSED|APPROVED|ASSIGNED|COMPLETED|FAILED|STOPPED|BLOCKED)|SUBTASK_(STARTED|COMPLETED|FAILED|BLOCKED|REASSIGNED)|CHECKPOINT|GOAL|AUTONOMY");
    static readonly Regex News = new("QUOTA_STOPPED|LEAD_SWITCHED|SUBTASK_(COMPLETED|FAILED|BLOCKED)|MEGATASK_(PROPOSED|COMPLETED|FAILED|BLOCKED|STOPPED)|GOAL|AUTONOMY");

    static IEnumerable<JsonObject> Rows(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();
    static bool CrewEventType(string type) => type is "SUBTASK_STARTED" or "SUBTASK_COMPLETED" or "SUBTASK_FAILED" or "SUBTASK_BLOCKED" or "SUBTASK_REASSIGNED";
    sealed record CrewEvent(CrewActivityEntry Entry, int TimelineIndex, int Segment) : ThreadItem(Entry.At);

    static string ProviderName(string provider, JsonNode snapshot) => provider switch
    {
        "codex" or "openai" or "chatgpt" => "ChatGPT",
        "claude" or "anthropic" or "claude code" => "Claude",
        "antigravity" or "gemini" or "google" => "Gemini",
        "grok" or "xai" => "Grok",
        _ => S(Rows(snapshot["providers"]).FirstOrDefault(p => S(p["id"]).Trim().ToLowerInvariant() == provider)?["label"]).Trim()
    };

    // Only saved result/attempt links describe a historical actor. Assignments describe today's crew.
    static (string Speaker, string Provider) CrewActor(JsonNode snapshot, string projectId, JsonObject e, Func<string, string> modelLabel)
    {
        var scopeProjectId = projectId.Trim();
        var reference = e["reference"] as JsonObject;
        var megaId = Id(reference?["megaTaskId"]);
        var subId = Id(reference?["subTaskId"]);
        var megas = Rows(snapshot["execution"]?["megaTasks"]).ToArray();
        if (megaId.Length > 0 && megas.Any(m => Id(m["id"]) == megaId && Id(m["projectId"]) is { Length: > 0 } owner && owner != scopeProjectId))
            return (Strings.T("Crew member"), "");
        var projectMegaIds = megas.Where(m => Id(m["projectId"]) == scopeProjectId).Select(m => Id(m["id"])).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        bool InScope(JsonObject record)
        {
            var linkedMega = Id(record["megaTaskId"]);
            var linkedSub = Id(record["subTaskId"]);
            return (Id(record["projectId"]) is not { Length: > 0 } p || p == scopeProjectId)
                && (megaId.Length == 0 || linkedMega.Length == 0 || megaId == linkedMega)
                && (subId.Length == 0 || linkedSub.Length == 0 || subId == linkedSub)
                && (linkedMega.Length == 0 || projectMegaIds.Count == 0 || projectMegaIds.Contains(linkedMega))
                && (linkedMega.Length == 0 || !megas.Any(m => Id(m["id"]) == linkedMega && Id(m["projectId"]) is { Length: > 0 } owner && owner != scopeProjectId));
        }
        var results = Rows(snapshot["execution"]?["results"]).Where(InScope).ToArray();
        var resultId = Id(reference?["resultId"]);
        var attemptId = Id(reference?["attemptId"]);
        var linked = resultId.Length > 0 ? results.Where(r => Id(r["resultId"]) == resultId).ToArray() : [];
        if (linked.Length == 0 && attemptId.Length > 0)
            linked = results.Where(r => Id(r["attemptId"]) == attemptId).ToArray();
        var dispatch = false;
        if (linked.Length == 0 && attemptId.Length > 0)
        {
            linked = Rows(snapshot["projects"]).Where(p => Id(p["id"]) == scopeProjectId)
                .SelectMany(p => Rows(p["dispatch"])).Where(d => Id(d["attemptId"]) == attemptId && InScope(d)).ToArray();
            dispatch = true;
        }
        (string Model, string Provider, string Label) Identity(JsonObject record)
        {
            var id = S(record[dispatch ? "modelId" : "assignedModelId"]).Trim();
            var provider = S(record["provider"]).Trim();
            if (provider.Length == 0 && id.Length > 0)
            {
                var model = Rows(snapshot["models"]).FirstOrDefault(m => S(m["id"]).Trim() == id);
                provider = S(model?["providerId"]).Trim();
                if (provider.Length == 0) provider = S(model?["provider"]).Trim();
            }
            return (id, provider.ToLowerInvariant(), dispatch ? S(record["label"]).Trim() : "");
        }
        var identities = linked.Select(Identity).Distinct().ToArray();
        if (identities.Length > 1) return (Strings.T("Crew member"), "");
        var actor = identities.Length == 1 ? identities[0] : (Model: "", Provider: S(reference?["provider"]).Trim().ToLowerInvariant(), Label: "");
        var providerName = actor.Provider.Length > 0 ? ProviderName(actor.Provider, snapshot) : "";
        // Keep unknown providers neutral; never infer a provider from a model ID or summary prose.
        var providerId = providerName.Length > 0 || actor.Provider == "api" ? actor.Provider : "";
        var label = actor.Model.Length > 0 ? modelLabel(actor.Model).Trim() : "";
        var speaker = label.Length > 0 ? label : actor.Model.Length > 0 ? actor.Model : actor.Label.Length > 0 ? actor.Label
            : providerName.Length > 0 ? providerName : Strings.T("Crew member");
        return (speaker, providerId);
    }

    // Plain words: no internal states, no repeated titles, no long verify prefix.
    public static (string Kind, string Text) Event(string type, string summary)
    {
        var text = Regex.Replace(summary, @"\s+", " ").Trim();
        text = Regex.Replace(text, @"Verify the work independently against the job:?\s*", Strings.T("Check: "), RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"^(.+?): Finished \1\.?$", Strings.T("Step done: $1"));
        text = Regex.Replace(text, @"\.\s*(COMMITTED|COMPLETE|COMPLETED)\.?$", ".");
        text = Regex.Replace(text, @": (\d+) proposed slice\(s\)\.?$", match => Strings.Format(": proposed in {0} step{1}.", match.Groups[1].Value, Strings.CurrentLanguage == "en" && match.Groups[1].Value != "1" ? "s" : ""));
        text = Regex.Replace(text, "^Completed (.+)$", Strings.T("Finished: $1"));
        text = Regex.Replace(text, "^Approved (.+)$", Strings.T("You approved: $1"));
        if (Regex.IsMatch(type, "COMPLETED|REACHED|APPROVED")) return ("good", text);
        if (Regex.IsMatch(type, "FAILED|BLOCKED|STOPPED|REFUS")) return ("bad", text);
        if (type.Contains("STARTED")) return ("start", text);
        if (type.Contains("PLAN_REVISION")) return ("plan", Regex.Replace(text, @"^Living Plan R\d+:?\s*", "") is { Length: > 0 } plan ? Strings.T("Plan updated: ") + plan : Strings.T("Plan updated."));
        if (Regex.IsMatch(type, "PROPOSED|ASSIGNED|PLAN|SWITCHED")) return ("plan", text);
        return ("", text);
    }

    // The conversation: messages and work events in time order (the last 60 events).
    public static IReadOnlyList<ThreadItem> Thread(JsonNode snapshot, string projectId, Func<string, string> modelLabel)
    {
        var items = new List<ThreadItem>();
        foreach (var ask in (snapshot["asks"] as JsonArray ?? []).OfType<JsonObject>().Where(ask => S(ask["projectId"]) == projectId))
        {
            var ms = ask["ms"] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : (double?)null;
            var who = modelLabel(S(ask["orchestratorId"])) is { Length: > 0 } label ? label : Strings.T("Lead");
            items.Add(new AskItem(T(S(ask["at"])), S(ask["question"]), S(ask["answer"]), who, ms is { } m ? Strings.Format("{0} s", Math.Max(1, Math.Round(m / 1000))) : "",
                ask["diagnostic"] is JsonObject, S(ask["thinking"]) is var thinking && thinking.Length > 4000 ? thinking[^4000..] : thinking, S(ask["toolRequest"])) { ModelId = S(ask["orchestratorId"]) });
        }
        var events = new List<ThreadItem>();
        var project = Rows(snapshot["projects"]).FirstOrDefault(item => S(item["id"]) == projectId);
        var unmetWork = project is not null && ProjectViews.ResolveCheckOutcomes(project).HasUnmet ? S(project["megaTaskId"]) is { Length: > 0 } open ? open : S(project["megaTask"]?["id"]) : "";
        var segment = 0;
        // Keep original indices: dropping an older event from the window must not rename an ID-less anchor.
        var timeline = (snapshot["execution"]?["timeline"] as JsonArray ?? []).Select((node, index) => (Event: node as JsonObject, Index: index))
            .Where(item => item.Event != null && S(item.Event["projectId"]) == projectId && Shown.IsMatch(S(item.Event["type"])))
            .Select(item => (Event: item.Event!, item.Index)).TakeLast(60);
        foreach (var (e, index) in timeline)
        {
            var type = S(e["type"]);
            var (kind, text) = Event(type, S(e["summary"]));
            if (type == "MEGATASK_COMPLETED" && unmetWork.Length > 0 && S(e["reference"]?["megaTaskId"]) == unmetWork)
                (kind, text) = ("", Strings.Format("Built, but a check did not pass: {0}", Regex.Replace(text, "^" + Regex.Escape(Strings.T("Finished: $1").Replace("$1", "")), "")));
            if (!CrewEventType(type)) segment++;
            if (text.Length == 0) continue;
            var at = T(S(e["createdAt"]));
            if (CrewEventType(type))
            {
                var (speaker, provider) = CrewActor(snapshot, projectId, e, modelLabel);
                events.Add(new CrewEvent(new CrewActivityEntry(at, Id(e["id"]), type, kind, speaker, provider, text), index, segment));
            }
            // Preserve the existing collapse of consecutive operational notices.
            else if (events.LastOrDefault() is EventItem previous && previous.Kind == kind && previous.Text == text)
                events[^1] = previous with { Count = previous.Count + 1, At = at };
            else
                events.Add(new EventItem(at, kind, text));
        }
        items.AddRange(events);
        var row = Rows(snapshot["projects"]).FirstOrDefault(p => S(p["id"]) == projectId);
        foreach (var decision in S((row?["megaTask"] as JsonObject)?["status"]) == "CANCELLED" ? [] : Rows(row?["openDecisions"]))
        {
            if (S(decision["projectId"]) is { Length: > 0 } owner && owner != projectId) continue;
            if (S(decision["answer"]).Trim().Length > 0) continue;
            var view = ProjectViews.OpenDecision(decision);
            if (string.IsNullOrWhiteSpace(view.Id) || string.IsNullOrWhiteSpace(view.Text)) continue;
            items.Add(new DecisionThreadItem(
                view.At ?? DateTimeOffset.MinValue,
                view.Id,
                projectId,
                view.Text,
                view.Suggestion,
                view.Breaks,
                view.Choices));
        }
        var megas = Rows(snapshot["execution"]?["megaTasks"]).Where(m => S(m["projectId"]) == projectId);
        if (row?["megaTask"] is JsonObject mega) megas = megas.Prepend(mega);
        var finished = megas.Where(m => S(m["status"]) == "COMPLETE").Select(m => T(S(m["completedAt"])))
            .Where(at => at != DateTimeOffset.MinValue).ToArray();
        var thread = new List<ThreadItem>();
        var entries = new List<CrewActivityEntry>();
        string groupKey = "";
        CrewEvent? last = null;
        void Flush()
        {
            if (entries.Count > 0) thread.Add(new CrewGroupItem(entries[0].At, groupKey, entries.ToArray()));
            entries.Clear();
            last = null;
        }
        // Stable ordering puts asks first at equal timestamps, then preserves recorded timeline order.
        // Undated decisions follow the entire recorded thread, retaining their recorded order.
        foreach (var item in items.OrderBy(item => item is ChatDecisionItem && item.At == DateTimeOffset.MinValue ? 1 : 0).ThenBy(item => item.At))
        {
            if (item is not CrewEvent crew)
            {
                Flush();
                thread.Add(item);
                continue;
            }
            if (last != null && (last.Segment != crew.Segment || finished.Any(at => last.At <= at && crew.At > at))) Flush();
            if (entries.Count == 0)
                groupKey = crew.Entry.EventId.Length > 0 ? $"crew:{projectId}:{crew.Entry.EventId}"
                    : $"crew:{projectId}:{crew.At.ToUnixTimeMilliseconds()}:{crew.Entry.EventType}:{crew.TimelineIndex}";
            var entry = crew.Entry;
            if (entries.LastOrDefault() is { } previous && (previous.Kind, previous.Speaker, previous.Provider, previous.Text) == (entry.Kind, entry.Speaker, entry.Provider, entry.Text))
                entries[^1] = previous with { Count = previous.Count + 1, At = entry.At };
            else
                entries.Add(entry);
            last = crew;
        }
        Flush();
        return thread;
    }

    // The time of the latest news on a project: finished or failed steps, proposals, goals, replies.
    public static DateTimeOffset LastNews(JsonNode snapshot, string projectId)
    {
        var latest = DateTimeOffset.MinValue;
        foreach (var e in (snapshot["execution"]?["timeline"] as JsonArray ?? []).OfType<JsonObject>().Where(e => S(e["projectId"]) == projectId && News.IsMatch(S(e["type"]))))
            if (T(S(e["createdAt"])) > latest) latest = T(S(e["createdAt"]));
        foreach (var ask in (snapshot["asks"] as JsonArray ?? []).OfType<JsonObject>().Where(ask => S(ask["projectId"]) == projectId))
            if (T(S(ask["at"])) > latest) latest = T(S(ask["at"]));
        return latest;
    }

    static readonly Regex StopLater = new(@"^(?:stop|fermati|fermatevi|ferma(?:ti)?(?: tutto)?|stop the crew)\s+(?:in|tra|fra)\s+(\d{1,3})\s*(?:m|min|mins|minute|minutes|minuto|minuti)?\b");
    static readonly Regex StopNow = new(@"^(?:stop|stop now|stop the crew|stop work|fermati|fermatevi|fermati (?:adesso|ora|subito)|fermatevi (?:adesso|ora|subito)|ferma tutto|basta)$");
    static readonly (string Panel, Regex Words)[] PanelWords =
    [
        ("team", new(@"^(open |show |apri |mostra |vedi )?(the |la |il |i )?(team|crew|squadra|bench|panchina)$")),
        ("usage", new(@"^(open |show |apri |mostra |vedi )?(the |i |l')?(usage|quota|tokens?|consumi|utilizzo)$")),
        ("progress", new(@"^(open |show |apri |mostra |vedi )?(the |l')?(progress|status|avanzamento|stato)$")),
        ("files", new(@"^(open |show |apri |mostra |vedi )?(the |i |le )?(files?|changes|changed files|file cambiati|modifiche)$")),
        ("settings", new(@"^(open |show |apri |mostra |vedi )?(the |le )?(settings|options|impostazioni|opzioni)$")),
        ("pulls", new(@"^(open |show |apri |mostra |vedi )?(the |le |i )?(pull requests?|prs?|richieste)$"))
    ];
    static readonly Regex BenchWords = new(@"^(?:bench|put|metti)\s+(.+?)(?:\s+(?:on the bench|in panchina))?$");

    // Short orders Planwharf handles itself, as in the chat page: stopping, opening a panel, benching a model.
    public static LocalCommand Command(string text)
    {
        var clean = Regex.Replace(text.Trim().ToLowerInvariant(), @"[.!?]+$", "");
        if (StopLater.Match(clean) is { Success: true } later)
        {
            var minutes = int.Parse(later.Groups[1].Value, CultureInfo.InvariantCulture);
            return minutes < 1 ? new LocalCommand(CommandKind.StopNow) : new LocalCommand(CommandKind.StopIn, minutes);
        }
        if (StopNow.IsMatch(clean)) return new LocalCommand(CommandKind.StopNow);
        if (clean.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 7) return new LocalCommand(CommandKind.None);
        foreach (var (panel, words) in PanelWords) if (words.IsMatch(clean)) return new LocalCommand(CommandKind.OpenPanel, Panel: panel);
        if (BenchWords.Match(clean) is { Success: true } bench && (clean.StartsWith("bench ") || Regex.IsMatch(clean, "(on the bench|in panchina)$")))
            return new LocalCommand(CommandKind.Bench, Model: Regex.Replace(bench.Groups[1].Value, "^(the |il |la )", ""));
        return new LocalCommand(CommandKind.None);
    }
}
