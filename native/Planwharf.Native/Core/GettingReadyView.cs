using Planwharf.Engine;
using System.Text.Json.Nodes;

namespace Planwharf.Native.Core;

public enum ReadyState { Done, Now, Next, Failed }

// Inner: one of the suites under the step that runs the tests.
public sealed record ReadyStepView(string Text, ReadyState State, int? Seconds = null, DateTimeOffset? Since = null)
{
    public bool Inner { get; init; }
}

// What happens between "Let the crew do it" and the start of the crew, or after its last step (Checking). Only steps that the engine reported are done or
// under way; those that it jumped over are left out.
public sealed record GettingReadyView(IReadOnlyList<ReadyStepView> Steps, string Lead, bool Checking = false)
{
    static readonly string[] Order = ["goal", "size", "crew", "start"], AfterWork = ["tests", "judge"];

    public string Signature => string.Join("|", Steps.Select(step => step.Text + step.State + step.Seconds));

    // Who works now, for the list of projects.
    public DateTimeOffset? Since => Steps.FirstOrDefault(step => step.State == ReadyState.Now)?.Since;

    // Planwharf runs the tests itself; the rest is the lead's.
    public string Who { get; init; } = Lead;

    public static GettingReadyView? Read(JsonObject? row)
    {
        static string S(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
        static int? I(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
        if (row?["gettingReady"] is not JsonObject ready) return null;
        var all = (ready["steps"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var checking = all.Count > 0 && AfterWork.Contains(S(all[^1]["step"]));
        var order = checking ? AfterWork : Order;
        var told = all.Where(step => order.Contains(S(step["step"]))).ToList();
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
                ("tests", false) => Strings.T("Running the project\u0027s tests"),
                ("tests", true) => Strings.T("Tests finished"),
                ("judge", _) => Strings.Format("{0} is deciding whether the goal is reached", lead),
                _ => Strings.T("Starting the crew")
            };
            steps.Add(new(text, seconds != null ? ReadyState.Done : ReadyState.Now, seconds, since));
            if (S(step["step"]) != "tests") continue;
            foreach (var suite in (ready["suites"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var took = I(suite["seconds"]);
                var passed = suite["passed"] is JsonValue flag && flag.TryGetValue<bool>(out var yes) && yes;
                steps.Add(new(S(suite["name"]), took == null ? ReadyState.Now : passed ? ReadyState.Done : ReadyState.Failed, took,
                    DateTimeOffset.TryParse(S(suite["at"]), out var began) ? began : null) { Inner = true });
            }
        }
        foreach (var next in order.Skip(Array.IndexOf(order, S(told[^1]["step"])) + 1))
            steps.Add(new(Strings.T(next switch { "size" => "Check the size of the work", "crew" => "Choose the steps and the crew", "judge" => "Decide whether the goal is reached", _ => "Start the crew" }), ReadyState.Next));
        return new(steps, lead, checking) { Who = checking && S(told[^1]["step"]) == "tests" ? "Planwharf" : lead };
    }
}
