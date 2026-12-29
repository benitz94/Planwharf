using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 22 December 2026: "Steps and results" closed by itself, because the conversation is drawn again at every change.
public sealed class ThreadFoldsTests
{
    static Button Head(MainWindow window, string text) => window.GetLogicalDescendants().OfType<TextBlock>().First(block => block.Text == text)
        .GetLogicalAncestors().OfType<Button>().First();
    static bool IsOpen(MainWindow window, string text) => Head(window, text).GetLogicalDescendants().OfType<TextBlock>().Any(block => block.Text == "▼");
    static IEnumerable<string> Texts(Control root) => root.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).OfType<string>();
    static Button? FindButton(Control root, string label) => root.GetVisualDescendants().OfType<Button>()
        .FirstOrDefault(button => Texts(button).Contains(label));
    static SectionCard? FindCard(MainWindow window, string heading) => window.GetVisualDescendants().OfType<SectionCard>()
        .FirstOrDefault(card => Texts(card).FirstOrDefault() == heading);

    [AvaloniaTheory]
    [InlineData(true, "Steps and results", false)]
    [InlineData(false, "Instructions", false)]
    [InlineData(false, "What GPT-6 Astra is doing", true)]
    [InlineData(false, "How the lead got there", false)]
    public void A_section_stays_as_the_owner_left_it(bool finished, string section, bool openAtFirst)
    {
        var oldLanguage = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var state = finished ? SampleState.Finished() : SampleState.Working();
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Show(state); Dispatcher.UIThread.RunJobs();
            Assert.Equal(openAtFirst, IsOpen(window, section));
            var before = Head(window, section);
            before.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // Since Job 80c the goal lives in the goal sidebar: a goal-only change keeps the
            // conversation controls as they are.
            var goalOnly = state.DeepClone();
            goalOnly["projects"]![0]!["goal"] = "Another goal";
            window.Show(goalOnly); Dispatcher.UIThread.RunJobs();
            Assert.Same(before, Head(window, section));
            Assert.Equal(!openAtFirst, IsOpen(window, section));

            // The work itself changes, so the conversation is drawn again.
            var next = goalOnly.DeepClone();
            next["projects"]![0]!["megaTask"]!["title"] = "Another job title";
            window.Show(next); Dispatcher.UIThread.RunJobs();
            Assert.NotSame(before, Head(window, section));
            Assert.Equal(!openAtFirst, IsOpen(window, section));
        }
        finally { window.Close(); Strings.CurrentLanguage = oldLanguage; }
    }

    [AvaloniaFact]
    public void Goal_only_update_preserves_controls_drafts_focus_crew_expansion_and_scroll()
    {
        var oldLanguage = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var state = SampleState.DecisionThread();
        var window = new MainWindow("v0.0.1") { Width = 1360, Height = 700 };
        window.Show();
        try
        {
            window.Show(state);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var crewToggle = window.GetVisualDescendants().OfType<Button>()
                .First(button => Equals(button.Tag, "crew:weather:e1"));
            crewToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("close", Texts(crewToggle).First());

            var decisionCard = FindCard(window, "Which unit should the forecast charts use?")!;
            var decisionDraftBox = decisionCard.GetVisualDescendants().OfType<TextBox>().Single();
            decisionDraftBox.Text = "Keep Celsius for now";

            var composer = window.GetVisualDescendants().OfType<TextBox>()
                .First(box => box.Watermark == "Write to the lead\u2026");
            composer.Text = "Unsent composer note";

            var threadScroll = decisionCard.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(threadScroll.Extent.Height > threadScroll.Viewport.Height);
            var targetOffset = new Vector(0, Math.Max(40, threadScroll.Extent.Height - threadScroll.Viewport.Height - 160));
            threadScroll.Offset = targetOffset;
            decisionDraftBox.Focus();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var offsetBefore = threadScroll.Offset;
            Assert.True(offsetBefore.Y > 0);
            Assert.Same(decisionDraftBox, window.FocusManager?.GetFocusedElement());

            var goalOnly = state.DeepClone();
            goalOnly["projects"]![0]!["goal"] = "Updated sidebar-only goal text";
            window.Show(goalOnly);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var crewToggleAfter = window.GetVisualDescendants().OfType<Button>()
                .First(button => Equals(button.Tag, "crew:weather:e1"));
            Assert.Same(crewToggle, crewToggleAfter);
            Assert.Contains("close", Texts(crewToggleAfter).First());
            Assert.Same(decisionCard, FindCard(window, "Which unit should the forecast charts use?"));
            Assert.Equal("Keep Celsius for now", decisionDraftBox.Text);
            Assert.Equal("Unsent composer note", composer.Text);
            Assert.Same(decisionDraftBox, window.FocusManager?.GetFocusedElement());
            Assert.Equal(offsetBefore, threadScroll.Offset);
        }
        finally { window.Close(); Strings.CurrentLanguage = oldLanguage; }
    }

    [AvaloniaFact]
    public void Start_card_redraws_when_recorded_goal_or_readiness_changes()
    {
        var oldLanguage = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var state = SampleState.Working();
        state["autonomy"]!["weather"]!["enabled"] = false;
        state["asks"] = new JsonArray();
        state["projects"]![0]!["status"] = "idle";
        state["projects"]![0]!["megaTask"] = null;
        state["projects"]![0]!["subTasks"] = new JsonArray();
        state["projects"]![0]!["results"] = new JsonArray();
        state["projects"]![0]!["goal"] = "First goal";
        state["projects"]![0]!["goalStarted"] = false;
        state["execution"]!["timeline"] = new JsonArray();

        var window = new MainWindow("v0.0.1") { Width = 1360, Height = 900 };
        window.Show();
        try
        {
            window.Show(state); Dispatcher.UIThread.RunJobs();
            var initialCard = FindCard(window, "Weather dashboard")!;
            Assert.Contains("First goal", Texts(initialCard));
            Assert.Contains("Everything is ready. Press Let the crew do it below, or tell the lead more first.", Texts(initialCard));

            var equalLengthGoal = state.DeepClone();
            equalLengthGoal["projects"]![0]!["goal"] = "Second goa";
            window.Show(equalLengthGoal); Dispatcher.UIThread.RunJobs();
            var renamedCard = FindCard(window, "Weather dashboard")!;
            Assert.NotSame(initialCard, renamedCard);
            Assert.Contains("Second goa", Texts(renamedCard));

            var started = equalLengthGoal.DeepClone();
            started["projects"]![0]!["goalStarted"] = true;
            window.Show(started); Dispatcher.UIThread.RunJobs();
            var notReadyCard = FindCard(window, "Weather dashboard")!;
            Assert.NotSame(renamedCard, notReadyCard);
            Assert.Contains("Before the crew can start:", Texts(notReadyCard));

            var renamedProject = started.DeepClone();
            renamedProject["projects"]![0]!["name"] = "Forecast dashboard";
            window.Show(renamedProject); Dispatcher.UIThread.RunJobs();
            var updatedCard = FindCard(window, "Forecast dashboard");
            Assert.NotNull(updatedCard);
            Assert.Contains("Second goa", Texts(updatedCard));
            Assert.Contains("Before the crew can start:", Texts(updatedCard));
        }
        finally { window.Close(); Strings.CurrentLanguage = oldLanguage; }
    }

    [AvaloniaFact]
    public void Use_my_message_as_the_goal_follows_goal_suggestion_pending_and_work_history()
    {
        var oldLanguage = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        JsonNode BaseState()
        {
            var s = SampleState.Working();
            s["autonomy"]!["weather"]!["enabled"] = false;
            s["projects"]![0]!["status"] = "complete";
            s["projects"]![0]!["megaTask"]!["status"] = "COMPLETE";
            s["projects"]![0]!["megaTask"]!["approvedAt"] = "2026-11-11T15:00:00Z";
            s["projects"]![0]!["megaTask"]!["completedAt"] = "2026-11-11T15:10:00Z";
            s["projects"]![0]!["goal"] = "Something else";
            s["projects"]![0]!["goalStarted"] = true;
            s["asks"] = JsonNode.Parse("""
            [ { "at": "2026-11-11T15:40:00Z", "projectId": "weather", "orchestratorId": "grok",
                "question": "Build a compact weather widget",
                "answer": "Sure, tell me when you want to start." } ]
            """);
            return s;
        }

        var window = new MainWindow("v0.0.1") { Width = 1360, Height = 900 };
        window.Show();
        try
        {
            var state = BaseState();
            window.Show(state); Dispatcher.UIThread.RunJobs();
            var initialButton = FindButton(window, "Use my message as the goal");
            Assert.NotNull(initialButton);

            // Goal changes to another unrelated value: offer stays unchanged, so thread controls are preserved.
            var otherGoal = state.DeepClone();
            otherGoal["projects"]![0]!["goal"] = "Another different goal";
            window.Show(otherGoal); Dispatcher.UIThread.RunJobs();
            Assert.Same(initialButton, FindButton(window, "Use my message as the goal"));

            // Goal now matches the trimmed user message: offer disappears.
            var matchingGoal = state.DeepClone();
            matchingGoal["projects"]![0]!["goal"] = "Build a compact weather widget";
            window.Show(matchingGoal); Dispatcher.UIThread.RunJobs();
            Assert.Null(FindButton(window, "Use my message as the goal"));

            // Goal stops matching again: offer returns.
            window.Show(state); Dispatcher.UIThread.RunJobs();
            Assert.NotNull(FindButton(window, "Use my message as the goal"));

            // Message written at or before last work started: already acted on, so not offered.
            var alreadyActed = state.DeepClone();
            alreadyActed["projects"]![0]!["megaTask"]!["approvedAt"] = "2026-11-11T15:40:00Z";
            window.Show(alreadyActed); Dispatcher.UIThread.RunJobs();
            Assert.Null(FindButton(window, "Use my message as the goal"));

            // Lead suggested a next goal: offer disappears.
            var withSuggestion = state.DeepClone();
            withSuggestion["asks"]![0]!["answer"] = "Good idea.\n\nSuggested next goal: Build a compact weather widget today.";
            window.Show(withSuggestion); Dispatcher.UIThread.RunJobs();
            Assert.Null(FindButton(window, "Use my message as the goal"));

            // Whitespace-only message does not offer an empty goal.
            var blankMessage = state.DeepClone();
            blankMessage["asks"]![0]!["question"] = "   ";
            window.Show(blankMessage); Dispatcher.UIThread.RunJobs();
            Assert.Null(FindButton(window, "Use my message as the goal"));

            // Pending lead reply hides the offer until the reply completes.
            window.Show(state); Dispatcher.UIThread.RunJobs();
            Assert.NotNull(FindButton(window, "Use my message as the goal"));
            var pendingField = typeof(MainWindow).GetField("pendingByProject", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var pending = (Dictionary<string, (string Text, DateTimeOffset Since)>)pendingField.GetValue(window)!;
            pending["weather"] = ("Waiting for reply", DateTimeOffset.UtcNow);
            try
            {
                window.Show(state); Dispatcher.UIThread.RunJobs();
                Assert.Null(FindButton(window, "Use my message as the goal"));
            }
            finally { pending.Remove("weather"); }
        }
        finally { window.Close(); Strings.CurrentLanguage = oldLanguage; }
    }

    [AvaloniaFact]
    public void Language_and_decision_changes_still_redraw_thread()
    {
        var oldLanguage = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var state = SampleState.DecisionThread();
        var window = new MainWindow("v0.0.1") { Width = 1360, Height = 900 };
        window.Show();
        try
        {
            window.Show(state); Dispatcher.UIThread.RunJobs();
            var enCard = FindCard(window, "Which unit should the forecast charts use?")!;
            Assert.Contains("Lead asks for your decision", Texts(enCard));

            Strings.CurrentLanguage = "it";
            window.Show(state.DeepClone()); Dispatcher.UIThread.RunJobs();
            var itCard = FindCard(window, "Which unit should the forecast charts use?")!;
            Assert.NotSame(enCard, itCard);
            Assert.Contains("Il lead chiede una tua decisione", Texts(itCard));

            Strings.CurrentLanguage = "en";
            var changedDecision = state.DeepClone();
            changedDecision["projects"]![0]!["openDecisions"]![0]!["text"] = "Which scale should the forecast charts use?";
            window.Show(changedDecision); Dispatcher.UIThread.RunJobs();
            var updatedCard = FindCard(window, "Which scale should the forecast charts use?")!;
            Assert.NotSame(itCard, updatedCard);
            Assert.Contains("Which scale should the forecast charts use?", Texts(updatedCard));
        }
        finally { window.Close(); Strings.CurrentLanguage = oldLanguage; }
    }
}
