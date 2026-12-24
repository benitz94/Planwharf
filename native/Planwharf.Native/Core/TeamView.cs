using Planwharf.Engine;
using System.Text.Json.Nodes;

namespace Planwharf.Native.Core;

public sealed record TeamModel(string Id, string Label, string Provider, int? QuotaLeft, bool Available, string? UnavailableReason,
    bool Lead, bool Build, bool Verify, bool Review, bool CanLead)
{
    public bool Enabled { get; init; } = true;
    // On the bench: no role at all in this project. A model that may only lead is on the team (owner, 17 December 2026).
    public bool Bench { get; init; }
    // The lead role is on for this model in this project; with LeadAllowed it is in the lead menu and may take over.
    public bool LeadRole { get; init; }
    // Whether the owner lets this model lead the project (the Lead button); on unless switched off.
    public bool LeadAllowed { get; init; } = true;
    public bool CanBuild { get; init; } = true;
    public bool CanVerify { get; init; } = true;
    public bool CanReview { get; init; } = true;
    // Not available now, and Planwharf tries it again in a few minutes.
    public bool RetrySoon { get; init; }
    public string ProviderId { get; init; } = "";
    public string Adapter { get; init; } = "";
    public bool ProviderEnabled { get; init; } = true;
    // The user's OK to edit files and run commands without asking each time (off until given).
    public bool WorksUnasked { get; init; }
    // What is left on each quota window, the model's limit (its own, the general one, or none), and whether it is under it.
    public int? FiveHourLeft { get; init; }
    public int? WeeklyLeft { get; init; }
    public bool LowQuota { get; init; }
    public bool LimitNone { get; init; }
    public bool LimitCustom { get; init; }
    public string LimitSource { get; init; } = "general";   // model, company or general
    public string Pool { get; init; } = "";
    public int? LimitFiveHour { get; init; }
    public int? LimitWeekly { get; init; }
    // Light, default or premium; and whether the AI tools on this computer no longer offer the model.
    public string Weight { get; init; } = "default";
    public bool NotOffered { get; init; }
    public string PlanStatus { get; init; } = "unknown";
}
public sealed record ProviderView(string Id, string Label, bool Enabled, int Models)
{
    public string Adapter { get; init; } = "";
    public bool WorksUnasked { get; init; }
    // False when the last check found no program for this AI tool on this computer.
    public bool Installed { get; init; } = true;
    public string? InstallHint { get; init; }
}
public sealed record TeamView(string? LeadId, IReadOnlyList<TeamModel> Models)
{
    public IReadOnlyList<string> LeadOrder { get; init; } = [];

    public IReadOnlyList<ProviderView> Providers { get; init; } = [];
    // Who takes over as lead when its quota runs low, in order.
    public IReadOnlyList<string> LeadBackups { get; init; } = [];
    // Models that could lead but are out of quota now.
    public IReadOnlyList<string> LeadAtLimit { get; init; } = [];
}

// The project's team as the chat page shows it: the lead, and who can build, verify or review, with quota left.
public static class TeamViews
{
    static string S(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    static bool B(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    // What a new look at every company found: the new models by name, and who did not answer.
    public static string LookResult(TeamView before, JsonNode after)
    {
        var known = before.Models.Where(model => !model.NotOffered).Select(model => model.Id).ToHashSet();
        var fresh = Team(after).Models.Where(model => !model.NotOffered && !known.Contains(model.Id)).Select(model => model.Label).Distinct().ToList();
        var said = fresh.Count > 0 ? Strings.Format("New models: {0}. They are in Team.", string.Join(", ", fresh))
            : Strings.T("No new models. A model that just came out may need the latest version of its AI tool.");
        var silent = (after["providerModels"]?["providers"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(row => S(row["status"]) == "unread" && !LocalModels.IsProvider(S(row["providerId"]))).Select(row => S(row["label"]) is { Length: > 0 } label ? label : S(row["providerId"])).ToList();
        return silent.Count > 0 ? said + " " + Strings.Format("Not checked: {0}.", string.Join(", ", silent)) : said;
    }

    public static int? QuotaLeft(JsonNode snapshot, JsonObject model)
    {
        var pool = S(model["quotaPoolId"]) is { Length: > 0 } id ? id : S(model["plan"]);
        var plan = (snapshot["plans"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(item => S(item["id"]) == pool);
        if (plan == null || !B(plan["readable"])) return null;
        return plan["leftPct"] is JsonValue left && left.TryGetValue<double>(out var value) ? (int)Math.Round(value) : null;
    }

    public static TeamView Team(JsonNode snapshot)
    {
        var lead = S(snapshot["selectedOrchestratorId"]) is { Length: > 0 } id ? id : S(snapshot["orchestratorId"]) is { Length: > 0 } current ? current : null;
        // Every model, as the chat page lists them: on the team, or on the bench.
        bool Eligible(JsonObject model, string role) => model["roleEligibility"]?[role] is not JsonValue value || !value.TryGetValue<bool>(out var ok) || ok;
        var models = (snapshot["models"] as JsonArray ?? []).OfType<JsonObject>().Select(model =>
        {
            var roles = model["roles"];
            var label = S(model["label"]) is { Length: > 0 } text ? text : S(model["id"]);
            return new TeamModel(S(model["id"]), label, S(model["plan"]) is { Length: > 0 } plan ? plan : S(model["provider"]), QuotaLeft(snapshot, model),
                model["available"] is not JsonValue available || !available.TryGetValue<bool>(out var ok) || ok, S(model["unavailableReason"]) is { Length: > 0 } why ? why : null,
                S(model["id"]) == lead, B(roles?["worker"]), B(roles?["verifier"]), false, Eligible(model, "orchestrator"))
            {
                Enabled = model["enabled"] is not JsonValue enabled || !enabled.TryGetValue<bool>(out var on) || on,
                LeadAllowed = model["leadAllowed"] is not JsonValue leadAllowed || !leadAllowed.TryGetValue<bool>(out var mayLead) || mayLead,
                LeadRole = B(roles?["orchestrator"]),
                // On the bench with none of lead, Build and Verify. Review is not a role. Lead counts only while the
                // model is allowed to lead: the Lead button switches both.
                Bench = S(model["id"]) != lead && !B(roles?["worker"]) && !B(roles?["verifier"])
                    && !(B(roles?["orchestrator"]) && (model["leadAllowed"] is not JsonValue la || !la.TryGetValue<bool>(out var allowedLead) || allowedLead)),
                CanBuild = Eligible(model, "worker"), CanVerify = Eligible(model, "verifier"), CanReview = false,
                RetrySoon = model["unavailableAt"] != null,
                ProviderId = S(model["providerId"]) is { Length: > 0 } providerId ? providerId : S(model["provider"]),
                Adapter = S(model["adapter"]) is { Length: > 0 } adapter ? adapter : S(model["provider"]),
                ProviderEnabled = model["providerEnabled"] is not JsonValue pe || !pe.TryGetValue<bool>(out var providerOn) || providerOn,
                WorksUnasked = B(model["alwaysApprove"]),
                FiveHourLeft = Pct(model["quotaWindows"]?["fiveHour"]), WeeklyLeft = Pct(model["quotaWindows"]?["weekly"]),
                LowQuota = B(model["lowQuota"]),
                LimitNone = B(model["quotaLimit"]?["none"]), LimitCustom = B(model["quotaLimit"]?["custom"]),
                LimitSource = S(model["quotaLimit"]?["source"]) is { Length: > 0 } source ? source : B(model["quotaLimit"]?["custom"]) ? "model" : "general", Pool = S(model["quotaLimit"]?["pool"]) is { Length: > 0 } pool ? pool : S(model["quotaPoolId"]) is { Length: > 0 } quotaPool ? quotaPool : S(model["plan"]),
                LimitFiveHour = Pct(model["quotaLimit"]?["fiveHourPercent"]), LimitWeekly = Pct(model["quotaLimit"]?["weeklyPercent"]),
                Weight = S(model["weight"]) is { Length: > 0 } weight ? weight : "default",
                NotOffered = B(model["catalogExcluded"]) || B(model["neverUsable"])
                , PlanStatus = S(model["planStatus"]) is { Length: > 0 } status ? status : "unknown"
            };
        }).ToList();
        var providers = (snapshot["providers"] as JsonArray ?? []).OfType<JsonObject>().Select(provider => new ProviderView(S(provider["id"]),
            S(provider["label"]) is { Length: > 0 } label ? label : S(provider["id"]), provider["enabled"] is not JsonValue e || !e.TryGetValue<bool>(out var on) || on,
            (provider["models"] as JsonArray)?.Count ?? 0)
            {
                WorksUnasked = B(provider["policy"]?["alwaysApprove"]),
                Adapter = S(provider["adapter"]),
                Installed = provider["installed"] is not JsonValue installed || !installed.TryGetValue<bool>(out var found) || found,
                InstallHint = S(provider["installHint"]) is { Length: > 0 } hint ? hint : null
            }).ToList();
        var backups = (snapshot["leadBackups"] as JsonArray ?? []).Select(id => S(id)).Where(id => id.Length > 0)
            .Select(id => models.FirstOrDefault(model => model.Id == id)?.Label ?? id).ToList();
        // Every model that can lead now, best first (the lead menu follows it).
        var order = (snapshot["leadOrder"] as JsonArray ?? []).Select(id => S(id)).Where(id => id.Length > 0).ToList();
        var atLimit = (snapshot["leadBackupsAtLimit"] as JsonArray ?? []).Select(id => S(id)).Where(id => id.Length > 0)
            .Select(id => models.FirstOrDefault(model => model.Id == id)?.Label ?? id).ToList();
        return new TeamView(lead, models) { Providers = providers, LeadBackups = backups, LeadOrder = order, LeadAtLimit = atLimit };
    }

    // The lead menu: the lead and the models with Lead on, best first. With none of them, and in the first welcome
    // (everyone), every model that can lead.
    public static List<TeamModel> Leads(TeamView team, bool everyone = false)
    {
        int Rank(TeamModel model) { var at = team.LeadOrder.ToList().IndexOf(model.Id); return at < 0 ? int.MaxValue : at; }
        var able = team.Models.Where(model => model.CanLead && (model.LeadAllowed || model.Lead) && model.Available && model.PlanStatus is not ("expired" or "not signed in")).ToList();
        var chosen = able.Where(model => model.Lead || model.LeadRole).ToList();
        return (chosen.Count > 0 && !everyone ? chosen : able).Select((model, i) => (model, i)).OrderBy(x => Rank(x.model)).ThenBy(x => x.i).Select(x => x.model).ToList();
    }

    static int? Pct(JsonNode? node) => node is JsonValue value && value.TryGetValue<double>(out var number) ? (int)Math.Round(number) : null;

    // The role a step needs, and the models of the team that have it (as the web step menu).
    public static IReadOnlyList<TeamModel> ModelsFor(TeamView team, string role) => team.Models.Where(model => model.Available && model.Enabled && model.PlanStatus is not ("expired" or "not signed in") && role switch
    {
        "Verify" => model.Verify || model.Build,
        _ => model.Build
    }).ToList();

    // Claude Code, Grok and Antigravity cannot build without working unasked; Codex works inside its sandbox.
    static readonly string[] NeedsOk = ["claude", "grok", "antigravity"];

    // The AI tools that need the user's OK before the crew (or, for Antigravity, the lead) can work.
    public static IReadOnlyList<ProviderView> ToolsNeedingOk(TeamView team, bool forLead = false)
    {
        var models = forLead ? team.Models.Where(model => model.Id == team.LeadId)
            : team.Models.Where(model => model.Enabled && model.Available && model.ProviderEnabled && (model.Build || model.Verify));
        return models.Where(model => !model.WorksUnasked && (forLead ? model.Adapter == "antigravity" : NeedsOk.Contains(model.Adapter)))
            .Select(model => model.ProviderId).Distinct()
            .Select(id => team.Providers.FirstOrDefault(provider => provider.Id == id) ?? new ProviderView(id, id, true, 0)).ToList();
    }

    public static string OkQuestion(IReadOnlyList<ProviderView> tools)
    {
        var names = tools.Select(tool => tool.Label).ToList();
        var list = names.Count < 2 ? string.Join("", names) : string.Join(", ", names.Take(names.Count - 1)) + Strings.T(" and ") + names[^1];
        var one = names.Count == 1;
        return Strings.Format("{0} will work in the project folder without asking each time: {1} files and {2} commands, such as tests and installs, with network access. Without this {3} cannot build.\n\nYou can change this at any time in Team, under AI tools.", list, (one ? Strings.T("it edits") : Strings.T("they edit")), (one ? Strings.T("runs") : Strings.T("run")), (one ? Strings.T("it") : Strings.T("they")));
    }

    public static string NoGoalText => Strings.T("Talk with the lead about what to build: it suggests a goal, then press Let the crew do it.");

    // What is missing before the crew can start, in the chat page's order. A goal is ready when the
    // project has one or the lead just suggested one.
    public static IReadOnlyList<string> Missing(JsonNode snapshot, string? projectId, bool goalReady = true)
    {
        var missing = new List<string>();
        var team = Team(snapshot);
        var row = (snapshot["projects"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(item => S(item["id"]) == projectId);
        var lead = team.Models.FirstOrDefault(model => model.Id == team.LeadId);
        if (team.LeadId == null || lead?.PlanStatus is "expired" or "not signed in") missing.Add(Strings.T("Choose a lead in Team."));
        if (!team.Models.Any(model => model.Build && model.Available && model.Enabled && model.PlanStatus is not ("expired" or "not signed in"))) missing.Add(Strings.T("Give at least one model the Build role in Team."));
        if (row != null && S(row["folder"]).Length == 0) missing.Add(Strings.T("Set the project folder in Settings."));
        if (row != null && !goalReady) missing.Add(GoalStarted(row) ? NextGoalText : NoGoalText);
        return missing;
    }

    public static bool HasGoal(JsonObject? row) => S(row?["goal"]).Trim() is { Length: > 0 } goal && goal != PlanwharfApi.NoGoal;
    // The crew already worked on this goal: it is not a plan ready to start.
    public static bool GoalStarted(JsonObject? row) => B(row?["goalStarted"]);
    // Only a plan ready and not yet worked on starts the crew: a goal the lead just suggested, or one saved and not started.
    // A suggestion written before the last work started is not offered again.
    public static bool SuggestionIsCurrent(DateTimeOffset? suggestedAt, string? workStartedAt)
    {
        if (suggestedAt == null || string.IsNullOrEmpty(workStartedAt)) return true;
        return DateTimeOffset.TryParse(workStartedAt, out var started) && suggestedAt > started;
    }

    public static bool GoalReady(JsonObject? row, string? nextGoal, DateTimeOffset? suggestedAt = null, string? workStartedAt = null)
    {
        if (nextGoal != null && !SuggestionIsCurrent(suggestedAt, workStartedAt)) nextGoal = null;
        return nextGoal != null || HasGoal(row) && !GoalStarted(row);
    }
    public static string NextGoalText => Strings.T("Tell the lead what to build next: when it suggests a goal, Let the crew do it turns on.");
}
