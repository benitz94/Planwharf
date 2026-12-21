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

    // Job 81: the model of the owner's own computer has no quota, no limit and no Lead button.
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
            Assert.Contains("Connect the local models", Texts(window));

            state["models"]!.AsArray().Insert(0, System.Text.Json.Nodes.JsonNode.Parse("""
                {"id":"local:qwen","label":"Qwen4 35B","plan":"Local","providerId":"local","provider":"local","adapter":"claude","enabled":true,"available":true,
                 "roles":{"worker":true},"roleEligibility":{"orchestrator":false,"worker":true,"verifier":true}}
                """));
            if (state["providers"] is not System.Text.Json.Nodes.JsonArray) state["providers"] = new System.Text.Json.Nodes.JsonArray();
            state["providers"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":"local","label":"Local","adapter":"claude","enabled":true,"models":[{}]}"""));
            state["updatedAt"] = "2026-12-21T10:00:00Z";
            window.Show(state);
            window.OpenSide("team");
            var texts = Texts(window);
            Assert.Contains("Local \u00B7 on this computer, no quota", texts);
            Assert.DoesNotContain("Connect the local models", texts);
            Assert.DoesNotContain(TeamViews.Leads(TeamViews.Team(state)), model => model.Id == "local:qwen");
            if (Environment.GetEnvironmentVariable("PLANWHARF_LOCAL_SHOT") is { Length: > 0 } shot) window.CaptureRenderedFrame()!.Save(shot);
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
}
