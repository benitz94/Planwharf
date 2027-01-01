using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Planwharf.Engine;
using Planwharf.Native.Core;
using System.Text.Json.Nodes;

namespace Planwharf.Native;

public sealed partial class MainWindow
{
    readonly StackPanel goalSidebarContent = new() { Spacing = 7, Margin = new Thickness(14, 16) };
    readonly Border goalSidebar;
    readonly ScrollViewer goalSidebarScroll;
    GoalSidebarView? displayedGoalSidebar;
    string? goalSidebarLanguage;
    IBrush? goalSidebarTextBrush;
    bool goalSidebarTeamRead, goalSidebarReady;
    Button? goalSidebarStart;
    const int LongGoal = 140;

    void RenderGoalSidebar(ProjectView? project)
    {
        var selectedProjectId = project?.Id;
        var teamRead = TeamRead;
        var view = GoalSidebarViews.Project(GoalSidebarSnapshot(selectedProjectId, teamRead), selectedProjectId);
        if (view != null)
            view = view with { Team = view.Team.Where(GoalSidebarShowsMember).ToArray() };

        // The models of the first proposal are not the crew yet, and the steps of the work before are not this one's.
        var ready = selectedProjectId != null && GettingReadyView.Read(RowOf(selectedProjectId)) is { Checking: false };
        if (view != null && ready)
            view = view with { WorkState = GoalWorkState.Proposed, Team = [.. view.Team.Where(member => member.IsLead).Select(member => member with { Roles = [GoalMemberRole.Lead] })],
                Progress = [.. view.Progress.Select(stage => stage.Kind == GoalProgressStageKind.Goal ? stage : stage with { State = GoalProgressStageState.Pending })] };

        goalSidebar.IsVisible = view != null && sideMode == null;
        overviewButton.IsVisible = view != null;
        var previous = displayedGoalSidebar;
        if (goalSidebarLanguage == Strings.CurrentLanguage && goalSidebarTeamRead == teamRead && goalSidebarReady == ready
            && ReferenceEquals(goalSidebarTextBrush, Palette.Text) && SameGoalSidebar(previous, view))
        {
            RenderGoalSidebarStart(project);
            return;
        }

        displayedGoalSidebar = view;
        goalSidebarLanguage = Strings.CurrentLanguage;
        goalSidebarTextBrush = Palette.Text;
        goalSidebarTeamRead = teamRead;
        goalSidebarReady = ready;
        goalSidebarContent.Children.Clear();
        goalSidebarStart = null;
        if (view?.ProjectId != previous?.ProjectId) goalSidebarScroll.Offset = default;
        if (view == null) return;

        var goal = Strings.T("Goal");
        AutomationProperties.SetName(goalSidebarScroll, goal);
        goalSidebarContent.Children.Add(GoalSidebarHeading("GoalSidebarGoalHeading", goal));
        var plain = view.PlainGoal.Length > 0;
        var goalText = GoalSidebarText(plain ? view.PlainGoal : view.HasGoal ? view.Goal : Strings.T("No goal recorded"),
            view.HasGoal ? Palette.Text : Palette.Muted, 15);
        if (view.HasGoal) goalText.FontWeight = FontWeight.Bold;
        AutomationProperties.SetAutomationId(goalText, "GoalSidebarGoal");
        goalSidebarContent.Children.Add(goalText);
        // The crew's own text is long and full of names of files: without a plain one its start is shown, and all of it on request.
        if (plain || view.Goal.Length > LongGoal)
        {
            if (!plain) { goalText.MaxLines = 3; goalText.TextTrimming = TextTrimming.WordEllipsis; }
            goalSidebarContent.Children.Add(Kept("goal:" + view.ProjectId, Fold(Strings.T("Full goal"), GoalSidebarText(view.Goal, Palette.Text))));
        }

        if (view.Conditions.Count == 0)
            goalSidebarContent.Children.Add(GoalSidebarText(Strings.T("No conditions recorded"), Palette.Muted));
        for (var index = 0; index < view.Conditions.Count; index++)
            goalSidebarContent.Children.Add(GoalSidebarCondition(view.Conditions[index], index));

        goalSidebarContent.Children.Add(GoalSidebarHeading("GoalSidebarTeamHeading", Strings.T("Goal sidebar: Team"), section: true));
        if (view.Team.Count == 0 && !ready)
            goalSidebarContent.Children.Add(GoalSidebarText(teamRead ? Strings.T("No team assigned")
                : Strings.T("Reading this project\u0027s team\u2026"), Palette.Muted));
        for (var index = 0; index < view.Team.Count; index++)
            goalSidebarContent.Children.Add(GoalSidebarMember(view.Team[index], index));
        if (ready) goalSidebarContent.Children.Add(GoalSidebarText(Strings.T("The lead is choosing who builds and who verifies."), Palette.Muted));

        goalSidebarContent.Children.Add(GoalSidebarHeading("GoalSidebarProgressHeading", Strings.T("Goal sidebar: Progress"), section: true));
        var workStatus = view.WorkState switch
        {
            GoalWorkState.Proposed when ready => Strings.T("Getting the crew ready"),
            GoalWorkState.Proposed => Strings.T("Waiting for approval"),
            GoalWorkState.Stopped => Strings.T("Goal sidebar: Work stopped"),
            GoalWorkState.Cancelled => Strings.T("Work cancelled"),
            GoalWorkState.Finished when view.Progress.Any(stage => stage.Kind == GoalProgressStageKind.Done
                && stage.State != GoalProgressStageState.Completed) => project is { StatusKind: "attention" } ? project.Status : Strings.T("Finished: check the result"),
            _ => null
        };
        if (workStatus != null)
        {
            var status = GoalSidebarText(workStatus, Palette.Muted);
            AutomationProperties.SetAutomationId(status, "GoalSidebarWorkStatus");
            goalSidebarContent.Children.Add(status);
        }
        foreach (var stage in view.Progress)
            goalSidebarContent.Children.Add(GoalSidebarStage(stage, view.WorkState));
        RenderGoalSidebarStart(project);
    }

    void RenderGoalSidebarStart(ProjectView? project)
    {
        if (project == null || !StartEligibility(project).Available)
        {
            if (goalSidebarStart != null) goalSidebarContent.Children.Remove(goalSidebarStart);
            goalSidebarStart = null;
            return;
        }
        if (goalSidebarStart == null)
        {
            var label = Strings.T("Put it in the factory");
            var button = Look.Button(label);
            button.Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.MinHeight = 44;
            button.Margin = new Thickness(0, 6, 0, 0);
            AutomationProperties.SetAutomationId(button, "GoalSidebarStart");
            AutomationProperties.SetName(button, label);
            button.Click += async (_, _) => await StartFromGoalSidebarAsync(button, project.Id);
            goalSidebarStart = button;
            goalSidebarContent.Children.Add(button);
        }
        goalSidebarStart.IsEnabled = !busy;
    }

    async Task<bool> StartFromGoalSidebarAsync(Button button, string requestedProject)
    {
        if (button != goalSidebarStart || !goalSidebar.IsVisible) return false;
        return await ActAsync(requestedProject, CrewAction.LetTheCrewDoIt) && projectId == requestedProject && !closed;
    }

    JsonNode? GoalSidebarSnapshot(string? selectedProjectId, bool teamRead)
    {
        if (selectedProjectId == null || snapshot is not JsonObject state || Str(state["teamProjectId"]).Length == 0
            || RowOf(selectedProjectId) is not { } row) return snapshot;

        // The API projects the scoped lead ID into every row. At a project switch the row may
        // still bear the old lead, even when UseKeptTeam has restored the new project's team fields.
        var lead = teamRead ? state["orchestratorId"] : null;
        if (Str(lead) == Str(row["orchestratorId"])) return state;
        var copy = (JsonObject)state.DeepClone();
        var selected = ((JsonArray)copy["projects"]!).OfType<JsonObject>().First(project => Str(project["id"]) == selectedProjectId);
        selected["orchestratorId"] = lead?.DeepClone();
        return copy;
    }

    static bool GoalSidebarShowsMember(GoalTeamMemberView member) => member.Label.Length > 0
        && (member.IsAssigned || member.IsLead && member.Label != OrchestratorState.OrchestratorDefaultName);

    static bool SameGoalSidebar(GoalSidebarView? previous, GoalSidebarView? current)
    {
        if (previous == null || current == null) return previous == current;
        // The projection returns new lists every time. Compare their contents before changing visuals.
        return previous.ProjectId == current.ProjectId && previous.Goal == current.Goal && previous.PlainGoal == current.PlainGoal && previous.HasGoal == current.HasGoal
            && previous.WorkState == current.WorkState
            && previous.Conditions.Select(condition => (condition.Label, condition.Outcome))
                .SequenceEqual(current.Conditions.Select(condition => (condition.Label, condition.Outcome)))
            && previous.Progress.Select(stage => (stage.Kind, stage.State))
                .SequenceEqual(current.Progress.Select(stage => (stage.Kind, stage.State)))
            && previous.Team.Count == current.Team.Count && previous.Team.Zip(current.Team).All(pair =>
                pair.First.Label == pair.Second.Label && pair.First.ProviderId == pair.Second.ProviderId
                && pair.First.ProviderLabel == pair.Second.ProviderLabel && pair.First.Roles.SequenceEqual(pair.Second.Roles));
    }

    static Border GoalSidebarCondition(GoalConditionView condition, int index)
    {
        var (glyph, status, color, background) = condition.Outcome switch
        {
            GoalConditionOutcome.Passed => ("✓", Strings.T("Passed"), Palette.Good, Palette.GoodSoft),
            GoalConditionOutcome.Failed => ("✗", Strings.T("Failed"), Palette.Danger, Palette.DangerSoft),
            _ => ("?", Strings.T("Unknown"), Palette.Warn, Palette.WarnSoft)
        };
        var id = $"GoalSidebarCondition{index}";
        var description = Strings.Format("{0}: {1}", condition.Label, status);
        var label = GoalSidebarText(condition.Label, Palette.Text, automationName: description);
        AutomationProperties.SetAutomationId(label, id + "Label");
        var row = new Border
        {
            Background = background, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 5),
            Child = GoalSidebarMarkedRow(GoalSidebarGlyph(id, glyph, color), label)
        };
        AutomationProperties.SetAutomationId(row, id);
        AutomationProperties.SetName(row, description);
        ToolTip.SetTip(row, status);
        return row;
    }

    static Grid GoalSidebarMember(GoalTeamMemberView member, int index)
    {
        var id = $"GoalSidebarMember{index}";
        var roles = string.Join(", ", member.Roles.Select(role => role switch
        {
            GoalMemberRole.Lead => Strings.T("Lead"),
            GoalMemberRole.Build => Strings.T("Goal sidebar: Build"),
            GoalMemberRole.Verify => Strings.T("Goal sidebar: Verify"),
            GoalMemberRole.Review => Strings.T("Goal sidebar: Review"),
            GoalMemberRole.Research => Strings.T("Goal sidebar: Research"),
            _ => ""
        }));
        var text = roles.Length == 0 ? member.Label : Strings.Format("{0}, {1}", member.Label, roles);
        var description = member.ProviderLabel.Length == 0 ? text : Strings.Format("{0}, {1}", text, member.ProviderLabel);
        var label = GoalSidebarText(text, Palette.Text, automationName: description);
        AutomationProperties.SetAutomationId(label, id + "Label");
        var dot = Look.Dot(Look.ProviderColour(member.ProviderId));
        dot.Margin = new Thickness(0, 4, 0, 0);
        dot.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
        AutomationProperties.SetAutomationId(dot, id + "Provider");
        var row = GoalSidebarMarkedRow(dot, label);
        AutomationProperties.SetAutomationId(row, id);
        return row;
    }

    static Grid GoalSidebarStage(GoalProgressStageView stage, GoalWorkState workState)
    {
        var title = stage.Kind switch
        {
            GoalProgressStageKind.Goal => Strings.T("Goal"),
            GoalProgressStageKind.Build => Strings.T("Goal sidebar: Build"),
            GoalProgressStageKind.Verify => Strings.T("Goal sidebar: Verify"),
            GoalProgressStageKind.Review => Strings.T("Goal sidebar: Review"),
            GoalProgressStageKind.Research => Strings.T("Goal sidebar: Research"),
            _ => Strings.T("Goal sidebar: Done")
        };
        var (glyph, status, color) = stage.State switch
        {
            GoalProgressStageState.Completed => ("✓", Strings.T("Goal sidebar: Completed"), Palette.Good),
            GoalProgressStageState.Current => ("●", workState == GoalWorkState.Active
                ? Strings.T("In progress") : Strings.T("Current stage"), Palette.Accent),
            _ => ("○", Strings.T("Not started"), Palette.Muted)
        };
        var id = $"GoalSidebarStage{stage.Kind}";
        var description = Strings.Format("{0}: {1}", title, status);
        var label = GoalSidebarText(title, stage.State == GoalProgressStageState.Pending ? Palette.Muted : Palette.Text,
            automationName: description);
        if (stage.State == GoalProgressStageState.Current) label.FontWeight = FontWeight.SemiBold;
        AutomationProperties.SetAutomationId(label, id + "Label");
        var row = GoalSidebarMarkedRow(GoalSidebarGlyph(id, glyph, color), label);
        AutomationProperties.SetAutomationId(row, id);
        AutomationProperties.SetName(row, description);
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var caption = GoalSidebarText(status, Palette.Muted, 13);
        caption.Margin = new Thickness(6, 0, 0, 0);
        caption.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAccessibilityView(caption, AccessibilityView.Raw);
        AutomationProperties.SetAutomationId(caption, id + "Status");
        Grid.SetColumn(caption, 2);
        row.Children.Add(caption);
        return row;
    }

    static TextBlock GoalSidebarGlyph(string rowId, string glyph, IBrush color)
    {
        var mark = GoalSidebarText(glyph, color);
        mark.FontWeight = FontWeight.SemiBold;
        AutomationProperties.SetAutomationId(mark, rowId + "Glyph");
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        return mark;
    }

    static Grid GoalSidebarMarkedRow(Control mark, TextBlock label)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*"), Children = { mark, label } };
        Grid.SetColumn(label, 1);
        return row;
    }

    static TextBlock GoalSidebarHeading(string id, string text, bool section = false)
    {
        var heading = GoalSidebarText(text, Palette.Muted, 13);
        heading.FontWeight = FontWeight.SemiBold;
        if (section) heading.Margin = new Thickness(0, 7, 0, 0);
        AutomationProperties.SetHeadingLevel(heading, 2);
        AutomationProperties.SetAutomationId(heading, id);
        return heading;
    }

    static TextBlock GoalSidebarText(string text, IBrush foreground, double size = 13, string? automationName = null)
    {
        TextBlock label = automationName == null ? new TextBlock() : new GoalSidebarNamedText();
        label.Text = text;
        label.Foreground = foreground;
        label.FontSize = size;
        label.TextWrapping = TextWrapping.Wrap;
        if (automationName != null) AutomationProperties.SetName(label, automationName);
        return label;
    }

    // Avalonia's TextBlock peer uses the visual text as its name. These labels also announce the nearby mark.
    sealed class GoalSidebarNamedText : TextBlock
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new NamedTextPeer(this);

        sealed class NamedTextPeer(GoalSidebarNamedText owner) : ControlAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
            protected override string GetNameCore() => AutomationProperties.GetName(owner) ?? owner.Text ?? "";
        }
    }
}
