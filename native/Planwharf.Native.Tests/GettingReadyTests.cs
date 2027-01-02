using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Native.Core;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 1 January 2027: after Let the crew do it, the lighthouse and the real steps instead of models that change a moment later.
public class GettingReadyTests
{
    internal static JsonNode Preparing(bool ready = true)
    {
        var state = SampleState.Working().AsObject();
        state["autonomy"] = JsonNode.Parse("""{ "weather": { "enabled": true } }""");
        var project = state["projects"]![0]!.AsObject();
        project["status"] = "needs_approval"; project["label"] = "Crew working"; project["dispatch"] = new JsonArray(); project["results"] = new JsonArray();
        project["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        foreach (var step in project["subTasks"]!.AsArray()) step!["status"] = "PENDING";
        state.Remove("supervisor");
        if (ready) project["gettingReady"] = new JsonObject { ["lead"] = "Grok 4.7", ["steps"] = new JsonArray(
            new JsonObject { ["step"] = "goal", ["at"] = DateTimeOffset.UtcNow.AddSeconds(-64).ToString("o"), ["seconds"] = 1, ["parts"] = 0 },
            new JsonObject { ["step"] = "size", ["at"] = DateTimeOffset.UtcNow.AddSeconds(-63).ToString("o"), ["seconds"] = 23, ["parts"] = 3 },
            new JsonObject { ["step"] = "crew", ["at"] = DateTimeOffset.UtcNow.AddSeconds(-40).ToString("o"), ["seconds"] = null, ["parts"] = 0 }) };
        return state;
    }

    internal static JsonNode Checking()
    {
        var state = SampleState.Finished(stopReason: null).AsObject();
        static JsonObject Suite(string name, int ago, int? seconds, bool passed) =>
            new() { ["name"] = name, ["at"] = DateTimeOffset.UtcNow.AddSeconds(-ago).ToString("o"), ["seconds"] = seconds, ["passed"] = passed };
        state["projects"]![0]!["gettingReady"] = new JsonObject { ["lead"] = "Grok 4.7",
            ["steps"] = new JsonArray(new JsonObject { ["step"] = "tests", ["at"] = DateTimeOffset.UtcNow.AddSeconds(-75).ToString("o"), ["seconds"] = null, ["parts"] = 0 }),
            ["suites"] = new JsonArray(Suite("node --test", 75, 8, true), Suite("Weather.Engine.Tests", 60, null, false), Suite("Weather.Window.Tests", 60, 41, false)) };
        return state;
    }

    [AvaloniaFact]
    public void After_the_last_step_the_card_says_what_is_being_checked()
    {
        var window = new MainWindow("v1") { Width = 1400, Height = 1000 };
        window.Show();
        window.Show(Checking());
        window.UpdateLayout();
        var said = Texts(Assert.Single(window.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("getting-ready")));
        Assert.Contains("Checking the work", said);
        Assert.Contains("Running the project's tests", said);
        Assert.Contains("Weather.Engine.Tests", said);
        Assert.Contains("41 s", said);
        Assert.Contains("Decide whether the goal is reached", said);
        Assert.DoesNotContain("Work finished", Texts(window));
        Assert.DoesNotContain("Planwharf is checking the result", Texts(window));
        Assert.Contains(Texts(window), text => text.StartsWith("Planwharf is working", StringComparison.Ordinal));
        window.Close();
    }

    // Owner, 2 January 2027: the same lighthouse, with another scene behind it, before the crew starts and after its last step.
    [AvaloniaFact]
    public void The_two_moments_have_another_scene_behind_the_same_lighthouse()
    {
        foreach (var (state, scene, other) in new[] { (Preparing(), "dawn", "night"), (Checking(), "night", "dawn") })
        {
            var window = new MainWindow("v1") { Width = 1400, Height = 1000 };
            window.Show();
            window.Show(state);
            window.UpdateLayout();
            var borders = window.GetVisualDescendants().OfType<Border>().ToList();
            var behind = Assert.Single(borders, border => border.Classes.Contains(scene));
            Assert.DoesNotContain(borders, border => border.Classes.Contains(other));
            Assert.Single(behind.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("working"));
            window.Close();
        }
    }

    static List<string> Texts(Control root) => [.. root.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "")];

    [AvaloniaFact]
    public void The_steps_take_the_place_of_the_first_proposal_until_the_crew_starts()
    {
        var window = new MainWindow("v1") { Width = 1400, Height = 1000 };
        window.Show();
        window.Show(Preparing());
        window.UpdateLayout();

        var card = Assert.Single(window.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("getting-ready"));
        var said = Texts(card);
        Assert.Contains("Getting the crew ready", said);
        Assert.Contains("Goal saved", said);
        Assert.Contains("Size checked: split into 3 parts", said);
        Assert.Contains("Grok 4.7 is choosing the steps and the crew", said);
        Assert.Contains("Start the crew", said);
        Assert.Contains("23 s", said);
        Assert.Empty(window.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("step")));
        Assert.Contains("The lead is choosing who builds and who verifies.", Texts(window));
        Assert.DoesNotContain("The lead proposes this work", Texts(window));

        window.Show(Preparing(ready: false));
        window.UpdateLayout();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("getting-ready"));
        Assert.Contains("The lead proposes this work", Texts(window));
        Assert.NotEmpty(window.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("step")));
        window.Close();
    }

    [Fact]
    public void A_step_that_was_jumped_over_is_left_out()
    {
        var row = JsonNode.Parse("""{ "gettingReady": { "lead": "", "steps": [ { "step": "crew", "at": "2027-01-01T20:00:00Z", "seconds": null } ] } }""")!.AsObject();
        Assert.Equal(["The lead is choosing the steps and the crew", "Start the crew"], GettingReadyView.Read(row)!.Steps.Select(step => step.Text));
        Assert.Null(GettingReadyView.Read(new JsonObject { ["gettingReady"] = null }));
    }
}
