using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// The Lead button on each model in Team: which models may lead this project.
public class LeadAllowedTests
{
    [Fact]
    public void A_model_switched_off_as_lead_is_not_in_the_lead_menu_but_the_current_lead_stays()
    {
        var state = SampleState.Working();
        foreach (var model in (System.Text.Json.Nodes.JsonArray)state["models"]!)
            if (model is System.Text.Json.Nodes.JsonObject m && (string?)m["id"] == "opus") m["leadAllowed"] = false;
        var team = TeamViews.Team(state);
        Assert.False(team.Models.Single(model => model.Id == "opus").LeadAllowed);
        Assert.True(team.Models.Single(model => model.Id == "astra").LeadAllowed, "on unless switched off");
        Assert.DoesNotContain(TeamViews.Leads(team), model => model.Id == "opus");
        var lead = team.Models.Single(model => model.Lead);
        Assert.Contains(TeamViews.Leads(team), model => model.Id == lead.Id);
    }

    [AvaloniaFact]
    public void Every_model_that_can_lead_shows_a_Lead_button_and_the_lead_cannot_switch_itself_off()
    {
        var state = SampleState.Working();
        var window = new MainWindow("v0.0.1");
        window.Show();
        try
        {
            window.Show(state);
            window.OpenSide("team");
            var buttons = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Where(button => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(button).OfType<TextBlock>().Any(text => text.Text == "Lead")).ToList();
            var team = TeamViews.Team(state);
            Assert.Equal(team.Models.Count(model => model.CanLead && !model.NotOffered && model.PlanStatus is not ("expired" or "not signed in")), buttons.Count);
            Assert.Contains(buttons, button => button.IsChecked == true && !button.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void With_every_other_lead_at_its_quota_limit_Team_says_so()
    {
        var state = SampleState.Working();
        state["leadBackups"] = new System.Text.Json.Nodes.JsonArray();
        state["leadBackupsAtLimit"] = new System.Text.Json.Nodes.JsonArray("opus");
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Show(state);
            window.OpenSide("team");
            var label = TeamViews.Team(state).Models.Single(model => model.Id == "opus").Label;
            var texts = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
            Assert.Contains($"No other model can take over as lead now: {label} reached the quota limit.", texts);
            if (Environment.GetEnvironmentVariable("PLANWHARF_LEAD_SHOT") is { Length: > 0 } shot) window.CaptureRenderedFrame()!.Save(shot);
        }
        finally { window.Close(); }
    }

    // Job 81: the model of the owner's own computer has no quota and no limit, and takes every role.
    [AvaloniaFact]
    public void A_local_model_shows_no_quota_and_the_button_to_connect_goes_away()
    {
        static List<string> Texts(Window window) => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
        var state = SampleState.Working();
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Show(state);
            window.OpenSide("team");
            window.ShowLocalState("off");
            Assert.Contains("Off", Texts(window));
            Assert.Contains("Turn on", Texts(window));
            Assert.DoesNotContain("Connect the local models", Texts(window));
            Assert.DoesNotContain("Connect Ollama's models", Texts(window));
            window.ShowLocalState("off", ollama: true);
            Assert.Contains("Connect Ollama's models", Texts(window));
            Assert.Contains("Turn on", Texts(window));
            window.ShowLocalState("missing");
            Assert.Contains("Get Magnitude", Texts(window));
            window.ShowLocalState("on");
            Assert.Contains("Connect the local models", Texts(window));

            state["models"]!.AsArray().Insert(0, System.Text.Json.Nodes.JsonNode.Parse("""
                {"id":"local:qwen","label":"hf.co/bartowski/Qwen4-35B-A3B-Instruct-Distilled-GGUF:Q3_K_M","plan":"Local","providerId":"local","provider":"local","adapter":"claude","enabled":true,"available":true,
                 "roles":{"worker":true},"roleEligibility":{"orchestrator":true,"worker":true,"verifier":true}}
                """));
            if (state["providers"] is not System.Text.Json.Nodes.JsonArray) state["providers"] = new System.Text.Json.Nodes.JsonArray();
            state["providers"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":"local","label":"Local","adapter":"claude","enabled":true,"models":[{}]}"""));
            state["updatedAt"] = "2026-12-21T10:00:00Z";
            window.Show(state);
            window.OpenSide("team");
            // Owner, 22 December 2026: a long name ran out of its card.
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var longName = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<TextBlock>().First(text => text.Text?.StartsWith("hf.co/", StringComparison.Ordinal) == true && text.FontSize == 15);
            Assert.True(longName.TextLayout.TextLines.Count > 1, "The long name stays on one line.");
            var texts = Texts(window);
            Assert.Contains("Local, on this computer, no quota", texts);
            Assert.DoesNotContain("Connect the local models", texts);
            Assert.Contains("On, ready to work", texts);
            Assert.Contains("Turn off", texts);
            Assert.DoesNotContain("Turn on", texts);
            Assert.DoesNotContain(TeamViews.Leads(TeamViews.Team(state)), model => model.Id == "local:qwen");
            state["models"]![0]!["roles"]!["orchestrator"] = true;
            Assert.Contains(TeamViews.Leads(TeamViews.Team(state)), model => model.Id == "local:qwen");
            if (Environment.GetEnvironmentVariable("PLANWHARF_LOCAL_SHOT") is { Length: > 0 } shot)
            {
                longName.BringIntoView();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame()!.Save(shot);
                Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<TextBlock>().First(text => text.Text == "Models on this computer").BringIntoView(new Avalonia.Rect(0, 0, 100, 400));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame()!.Save(shot + ".local.png");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Each_quota_window_has_its_own_bar_in_Team()
    {
        // Owner, 15 December 2026: two bars, so the 5 hours and the week read apart.
        var state = SampleState.Working();
        foreach (var model in (System.Text.Json.Nodes.JsonArray)state["models"]!)
            if (model is System.Text.Json.Nodes.JsonObject m && (string?)m["id"] == "opus")
                m["quotaWindows"] = new System.Text.Json.Nodes.JsonObject { ["fiveHour"] = 100.0, ["weekly"] = 38.0 };
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Show(state);
            window.OpenSide("team");
            var rows = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<Grid>().Where(grid => (grid.Tag as string) == "quota-window").ToList();
            var labels = rows.Select(row => row.Children.OfType<TextBlock>().First().Text).ToList();
            Assert.Contains("5h", labels);
            Assert.Contains("Week", labels);
            if (Environment.GetEnvironmentVariable("PLANWHARF_BARS_SHOT") is { Length: > 0 } shot) window.CaptureRenderedFrame()!.Save(shot);
        }
        finally { window.Close(); }
    }

    // Owner, 22 December 2026: the button names the new models of every company.
    [Fact]
    public void Looking_for_models_names_the_new_ones_and_who_did_not_answer()
    {
        static System.Text.Json.Nodes.JsonNode State(string models, string providers) => System.Text.Json.Nodes.JsonNode.Parse(
            "{\"models\":[" + models + "],\"providerModels\":{\"providers\":[" + providers + "]}}")!;
        const string old = """{"id":"claude:old","label":"Opus 5.5","available":true}""";
        var before = TeamViews.Team(State(old, ""));
        Assert.Equal("New models: Opus 5.6, GPT-6.3 Astra. They are in Team. Not checked: Grok.", TeamViews.LookResult(before, State(
            old + """,{"id":"claude:new","label":"Opus 5.6","available":true},{"id":"codex:new","label":"GPT-6.3 Astra","available":true}""",
            """{"providerId":"claude","label":"Claude","status":"current"},{"providerId":"grok","label":"Grok","status":"unread"},{"providerId":"local","label":"Local","status":"unread"}""")));
        Assert.StartsWith("No new models.", TeamViews.LookResult(before, State(old, "")));
    }
}
