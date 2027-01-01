using Planwharf.Engine;
using System.Text.Json.Nodes;

namespace Planwharf.Native.Core;

public enum ReadyState { Done, Now, Next }

public sealed record ReadyStepView(string Text, ReadyState State, int? Seconds = null, DateTimeOffset? Since = null);

// What happens between "Let the crew do it" and the start of the crew. Only steps that the engine reported are done or
// under way; those that it jumped over are left out.
public sealed record GettingReadyView(IReadOnlyList<ReadyStepView> Steps, string Lead)
{
    static readonly string[] Order = ["goal", "size", "crew", "start"];

    public string Signature => string.Join("|", Steps.Select(step => step.Text + step.State + step.Seconds));

    // Who works now, for the list of projects.
    public DateTimeOffset? Since => Steps.FirstOrDefault(step => step.State == ReadyState.Now)?.Since;

    public static GettingReadyView? Read(JsonObject? row)
    {
        static string S(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
        static int? I(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
        if (row?["gettingReady"] is not JsonObject ready) return null;
        var told = (ready["steps"] as JsonArray ?? []).OfType<JsonObject>().Where(step => Order.Contains(S(step["step"]))).ToList();
        if (told.Count == 0) return null;
        var lead = S(ready["lead"]) is { Length: > 0 } name ? name : Strings.T("The lead");
        var steps = new List<ReadyStepView>();
        foreach (var step in told)
        {
            var seconds = I(step["seconds"]);
            var parts = I(step["parts"]) ?? 0;
            var since = DateTimeOffset.TryParse(S(step["at"]), out var at) ? at : (DateTimeOffset?)null;
            var text = (S(step["step"]), seconds != null) switch
            {
                ("goal", false) => Strings.T("Saving the goal"),
                ("goal", true) => Strings.T("Goal saved"),
                ("size", false) => Strings.T("Checking the size of the work"),
                ("size", true) => parts > 1 ? Strings.Format("Size checked: split into {0} parts", parts)
                    : Strings.T(parts == 1 ? "Size checked: one piece of work" : "Size checked"),
                ("crew", false) => Strings.Format("{0} is choosing the steps and the crew", lead),
                ("crew", true) => Strings.T("Steps and crew chosen"),
                _ => Strings.T("Starting the crew")
            };
            steps.Add(new(text, seconds != null ? ReadyState.Done : ReadyState.Now, seconds, since));
        }
        foreach (var next in Order.Skip(Array.IndexOf(Order, S(told[^1]["step"])) + 1))
            steps.Add(new(Strings.T(next switch { "size" => "Check the size of the work", "crew" => "Choose the steps and the crew", _ => "Start the crew" }), ReadyState.Next));
        return new(steps, lead);
    }
}
