using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// From "Let the crew do it" until the crew starts. The first proposal names models that the lead nearly always replaces a
// moment later, so the window shows these steps instead (owner, 1 January 2027: "they almost never match").
// The same after the last worker, while Planwharf runs the tests and the lead judges the work: "you cannot tell what happens".
// Kept in memory only: after a restart nothing is being prepared.
public sealed partial class Orchestrator
{
    sealed class GettingReady
    {
        public readonly List<(string Step, DateTimeOffset At, int? Seconds, int Parts)> Steps = [];
        public readonly List<(string Name, DateTimeOffset At, int? Seconds, bool Passed)> Suites = [];
        public string Lead = "";

        public void End(int parts = 0)
        {
            if (Steps.Count == 0 || Steps[^1] is not { Seconds: null } open) return;
            Steps[^1] = open with { Seconds = (int)Math.Max(0, (DateTimeOffset.UtcNow - open.At).TotalSeconds), Parts = parts };
        }
    }

    readonly ConcurrentDictionary<string, GettingReady> _gettingReady = new(StringComparer.Ordinal);

    // "goal", "size", "crew" or "start"; "tests" or "judge" once the crew has finished. The step before it has ended.
    void ReadyStep(string projectId, string step, int partsBefore = 0)
    {
        var ready = _gettingReady.GetOrAdd(projectId, _ => new());
        var lead = LeadModel();
        lock (ready)
        {
            ready.End(partsBefore);
            ready.Lead = Text(lead?["label"]) is { Length: > 0 } label ? label : Text(lead?["id"]);
            ready.Steps.Add((step, DateTimeOffset.UtcNow, null, 0));
        }
    }

    // A suite of the project's tests begins, or ends with its result. Several run side by side.
    void ReadySuite(string projectId, string label, ProjectChecks.CheckResult? result)
    {
        if (!_gettingReady.TryGetValue(projectId, out var ready)) return;
        var name = label.Split(' ')[^1] is var last && last.EndsWith("proj", StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(last) : label;
        lock (ready)
        {
            var at = ready.Suites.FindLastIndex(suite => suite.Name == name);
            if (result is null)
            {
                // The second run of a suite that failed takes the place of the first.
                if (at >= 0) ready.Suites[at] = (name, DateTimeOffset.UtcNow, null, false);
                else ready.Suites.Add((name, DateTimeOffset.UtcNow, null, false));
            }
            else if (at >= 0) ready.Suites[at] = ready.Suites[at] with { Seconds = (int)result.Seconds, Passed = result is { ExitCode: 0, TimedOut: false } };
        }
    }

    // How many parts the size check left: 1 when the goal fits, 0 when nobody could judge it or a part goes on.
    int ReadyParts(string projectId, bool split)
    {
        var size = EntryRow(projectId)["goalSize"] as JsonObject;
        return split ? (size?["parts"] as JsonArray)?.Count ?? 0 : Text(size?["verdict"]) == GoalSplitting.Fits ? 1 : 0;
    }

    void ReadyOver(string projectId) => _gettingReady.TryRemove(projectId, out _);

    // Between the start and the approval the next look may come before the proposal is there.
    bool ReadyStillWaits(string projectId)
    {
        if (!_gettingReady.TryGetValue(projectId, out var ready)) return false;
        lock (ready) return ready.Steps.Count > 0 && DateTimeOffset.UtcNow - ready.Steps[^1].At < TimeSpan.FromMinutes(1);
    }

    readonly struct ReadyEnds(Orchestrator owner, string projectId) : IDisposable
    {
        public void Dispose() => owner.ReadyOver(projectId);
    }

    JsonObject? GettingReadyView(string projectId)
    {
        if (!_gettingReady.TryGetValue(projectId, out var ready) || (Store["autonomy"] as JsonObject)?[projectId] is not JsonObject settings
            || !Truthy(settings["enabled"]) || Truthy(settings["stopReason"])) return null;
        lock (ready)
            return new JsonObject
            {
                ["lead"] = ready.Lead,
                ["suites"] = new JsonArray([.. ready.Suites.Select(suite => (JsonNode)new JsonObject
                {
                    ["name"] = suite.Name, ["at"] = suite.At.ToString("o"), ["seconds"] = suite.Seconds, ["passed"] = suite.Passed
                })]),
                ["steps"] = new JsonArray([.. ready.Steps.Select(step => (JsonNode)new JsonObject
                {
                    ["step"] = step.Step, ["at"] = step.At.ToString("o"), ["seconds"] = step.Seconds, ["parts"] = step.Parts
                })])
            };
    }
}
