using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    // Phone questions do not enter AskAsync's order parser or apply lead actions.
    // The chosen project's exact lead is used; quota routing must not silently replace it.
    public async Task<string?> ReplyToPhoneAsync(string projectId, string question, string language,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 4096 || _options.AskModel is null) return null;
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        // Use the state view directly: catalog enrichment can auto-switch a shared lead.
        var project = WithTeamState(() => _state.Snapshot(plan, projectId).Projects.FirstOrDefault(p => p.Id == projectId));
        if (project is null) return null;

        var lead = WithTeamState(() =>
        {
            var context = RosterContext(projectId);
            var roster = OrchestratorTeamModels.BuildRoster(context);
            var team = (Store["projectTeams"] as JsonObject)?[projectId] as JsonObject;
            var id = Text((team ?? Store)["orchestratorId"]);
            var selected = roster.OfType<JsonObject>().FirstOrDefault(m => Text(m["id"]) == id);
            return OrchestratorTeamModels.CanOrchestrate(selected) && selected!["leadAllowed"]?.ToString() != "false"
                ? selected!.DeepClone().AsObject() : null;
        });
        if (lead is null) return null;

        static string Safe(string value) => Phone.SanitizeText(value[..Math.Min(value.Length, 500)]);
        var state = new JsonObject
        {
            ["project"] = new JsonObject
            {
                ["id"] = projectId, ["name"] = Phone.SanitizeText(project.Name),
                ["goal"] = Safe(project.Goal), ["status"] = Safe(project.Status),
                ["step"] = Safe(project.Step), ["doing"] = Safe(project.Doing),
                ["lead"] = Safe(project.OrchestratorLabel)
            },
            ["language"] = PhoneVoice.LanguageOrDefault(language)
        };
        var spoken = await _options.AskModel.AskModelAsync(new OrchestratorLeadQuestions.LeadAskInvocation(
            Question: question, Model: new OrchestratorLeadQuestions.Model(lead), ProjectId: projectId,
            AskKey: "phone:" + projectId, Folder: null, Github: null, State: state,
            AllowActions: false, ChatMode: "talk", Purpose: "phone"), cancellationToken).ConfigureAwait(false);
        // Actions are deliberately ignored, including when a provider returns them with an answer.
        return string.IsNullOrEmpty(spoken.Failure) ? spoken.Answer : null;
    }
}
