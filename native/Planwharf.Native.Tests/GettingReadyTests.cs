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
