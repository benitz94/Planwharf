using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class ChatCrewDecisionCoexistenceTests
{
    const string DecisionId = "forecast-units";
    const string Question = "Use metric defaults?";
    const string OtherQuestion = "Keep the cache?";
    const string NotesQuestion = "Use metric defaults for notes?";

    [AvaloniaTheory]
    [InlineData("RUNNING", "Crew at work", false)]
    [InlineData("RUNNING", "Crew at work", true)]
    [InlineData("STOPPED", "Work stopped", false)]
    [InlineData("STOPPED", "Work stopped", true)]
    [InlineData("READY_FOR_APPROVAL", "The lead proposes this work", false)]
    [InlineData("READY_FOR_APPROVAL", "The lead proposes this work", true)]
    [InlineData("CHECKING", "Planwharf is checking the result", false)]
    [InlineData("CHECKING", "Planwharf is checking the result", true)]
    [InlineData("COMPLETE", "Work finished", false)]
    [InlineData("COMPLETE", "Work finished", true)]
    public async Task Existing_work_card_answers_refresh_with_crew_groups(string status, string heading, bool expanded)
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var connection = new DecisionConnection(WithDecisions(status));
        var window = new MainWindow("synthetic 80a decisions") { Width = 960, Height = 1080 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(connection));
            await Until(() => FindCard(window, Question) != null);
            window.UpdateLayout();

            var groups = ChatCrewTests.Groups(window);
            var group = groups[0];
            var workCard = FindWorkCard(window, heading);
            var card = AssertInlineDecision(window, Question, workCard, groups);
            var otherCard = AssertInlineDecision(window, OtherQuestion, workCard, groups);
            Assert.NotSame(card, otherCard);
            Assert.Equal(2, Labels(window).Count(text => text == "Lead asks for your decision"));
            Assert.DoesNotContain(Question, Labels(workCard));
            Assert.DoesNotContain(OtherQuestion, Labels(workCard));
            Assert.DoesNotContain("Lead asks for your decision", Labels(workCard));
            Assert.False(ChatCrewTests.VisibleText(window, "Built forecast"));

            if (expanded) ChatCrewTests.Click(group);
            window.UpdateLayout();
            Assert.Equal(expanded, ChatCrewTests.VisibleText(window, "Built forecast"));
            Assert.Same(card, FindCard(window, Question));
            var scroll = Assert.IsType<ScrollViewer>(card.GetVisualAncestors().OfType<ScrollViewer>().First());
            var answer = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            var buttons = new[] { "Yes", "No", "Accept suggestion", "Let the lead decide", "Send" }
                .Select(label => Assert.Single(card.GetVisualDescendants().OfType<Button>(), b => Labels(b).Contains(label)))
                .ToArray();
            Assert.All(buttons.Cast<Control>().Append(answer), control =>
            {
                control.BringIntoView();
                window.UpdateLayout();
                Assert.True(control.IsEffectivelyVisible && control.IsEnabled && control.Focusable);
                var point = control.TranslatePoint(default, scroll)!.Value;
                Assert.InRange(point.X, 0, scroll.Bounds.Width - control.Bounds.Width + 1);
                Assert.InRange(point.Y, -1, scroll.Bounds.Height - control.Bounds.Height + 1);
                Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0);
            });
            var button = expanded ? buttons[4] : buttons[0];
            var expected = expanded ? "Celsius" : "yes";
            answer.Text = " Celsius ";
            button.BringIntoView();
            Assert.True(button.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);

            await Until(() => FindCard(window, Question) == null);
            window.UpdateLayout();
            Assert.Equal(("weather", DecisionId, expected), Assert.Single(connection.Answers));
            Assert.True(connection.RefreshAfterAnswer);
            Assert.Equal(expanded, ChatCrewTests.VisibleText(window, "Built forecast"));
            Assert.Equal(2, ChatCrewTests.Groups(window).Length);
            var remaining = AssertInlineDecision(window, OtherQuestion, FindWorkCard(window, heading), ChatCrewTests.Groups(window));
            Assert.True(remaining.IsEffectivelyVisible);
            Assert.Equal(1, Labels(window).Count(text => text == "Lead asks for your decision"));
            Assert.Equal(DecisionId, connection.State["projects"]![1]!["openDecisions"]![0]!["id"]!.GetValue<string>());
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Running_work_and_crew_groups_coexist_with_the_existing_decisions_inbox(bool expanded)
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var connection = new DecisionConnection(WithDecisions("RUNNING"));
        var window = new MainWindow("synthetic 80a decisions") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(connection));
            await Until(() => ChatCrewTests.Groups(window).Length == 2);
            var groups = ChatCrewTests.Groups(window);
            var workCard = FindWorkCard(window, "Crew at work");
            Assert.Contains(Labels(window), t => t.StartsWith("Crew at work", StringComparison.Ordinal));
            AssertInlineDecision(window, Question, workCard, groups);
            AssertInlineDecision(window, OtherQuestion, workCard, groups);
            Assert.Equal(2, Labels(window).Count(text => text == "Lead asks for your decision"));
            Assert.DoesNotContain(Question, Labels(workCard));
            Assert.DoesNotContain(OtherQuestion, Labels(workCard));
            Assert.DoesNotContain("Lead asks for your decision", Labels(workCard));

            window.OpenSide("decisions");
            await Until(() => ChatCrewTests.VisibleText(window, NotesQuestion));
            var group = ChatCrewTests.Groups(window)[0];
            if (expanded) ChatCrewTests.Click(group);
            window.UpdateLayout();
            Assert.Equal(expanded, ChatCrewTests.VisibleText(window, "Built forecast"));

            var question = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == NotesQuestion);
            var card = question.GetVisualAncestors().OfType<Border>().First();
            var no = Assert.Single(card.GetVisualDescendants().OfType<Button>(), b => Labels(b).Contains("No"));
            Assert.True(no.IsEffectivelyVisible && no.IsEnabled && no.Focusable);
            Assert.True(no.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);

            await Until(() => !ChatCrewTests.VisibleText(window, NotesQuestion));
            Assert.Equal(("notes", DecisionId, "no"), Assert.Single(connection.Answers));
            Assert.True(connection.RefreshAfterAnswer);
            Assert.True(connection.InboxRefreshAfterAnswer);
            AssertInlineDecision(window, Question, FindWorkCard(window, "Crew at work"), ChatCrewTests.Groups(window));
            AssertInlineDecision(window, OtherQuestion, FindWorkCard(window, "Crew at work"), ChatCrewTests.Groups(window));
            Assert.True(ChatCrewTests.VisibleText(window, Question));
            Assert.Equal(expanded, ChatCrewTests.VisibleText(window, "Built forecast"));
            Assert.Equal(2, ChatCrewTests.Groups(window).Length);
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    static JsonNode WithDecisions(string status)
    {
        var state = SampleState.CrewConversation();
        var project = state["projects"]![0]!;
        project["megaTask"]!["status"] = status == "CHECKING" ? "COMPLETE" : status;
        project["status"] = status switch
        {
            "STOPPED" => "stopped",
            "READY_FOR_APPROVAL" => "needs_approval",
            "RUNNING" => "running",
            _ => "complete"
        };
        state["autonomy"]!["weather"]!["enabled"] = status is "CHECKING" or "COMPLETE" or "RUNNING";
        if (status != "COMPLETE") state["autonomy"]!["weather"]!["stopReason"] = null;
        if (status is "STOPPED" or "READY_FOR_APPROVAL") project["subTasks"]![1]!["status"] = "PENDING";
        if (status == "RUNNING") project["subTasks"]![1]!["status"] = "RUNNING";
        project["openDecisions"] = new JsonArray(
            new JsonObject { ["id"] = DecisionId, ["projectId"] = "weather", ["text"] = Question, ["suggestion"] = "Keep Celsius." },
            new JsonObject { ["id"] = "forecast-cache", ["projectId"] = "weather", ["text"] = OtherQuestion });
        state["projects"]![1]!["openDecisions"] = new JsonArray(
            new JsonObject { ["id"] = DecisionId, ["projectId"] = "notes", ["text"] = NotesQuestion });
        return state;
    }

    static IEnumerable<string> Labels(Control root) => root.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible).Select(t => t.Text).OfType<string>();

    static SectionCard? FindCard(MainWindow window, string heading) =>
        window.GetVisualDescendants().OfType<SectionCard>().SingleOrDefault(card => Labels(card).FirstOrDefault() == heading);

    static SectionCard FindWorkCard(MainWindow window, string heading) =>
        Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(),
            card => Labels(card).FirstOrDefault()?.StartsWith(heading, StringComparison.Ordinal) == true);

    static SectionCard AssertInlineDecision(MainWindow window, string question, SectionCard workCard, Button[] groups)
    {
        var card = Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(),
            item => Labels(item).FirstOrDefault() == question);
        Assert.Same(workCard.Parent, card.Parent);
        Assert.Empty(card.GetVisualAncestors().OfType<SectionCard>());
        foreach (var group in groups)
            Assert.DoesNotContain(card.GetVisualAncestors(), ancestor => Equals((ancestor as Control)?.Tag, group.Tag));
        Assert.Contains("Lead asks for your decision", Labels(card));
        Assert.Same(Palette.Warn, card.BorderBrush);
        Assert.Same(Palette.WarnSoft, card.Background);
        Assert.True(card.IsEffectivelyVisible);
        return card;
    }

    static async Task Until(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(ready(), "The expected chat state did not render.");
    }

    sealed class DecisionConnection(JsonNode state) : IEngineConnection
    {
        public JsonNode State { get; } = state;
        public List<(string Project, string Decision, string Answer)> Answers { get; } = [];
        public bool RefreshAfterAnswer { get; private set; }
        public bool InboxRefreshAfterAnswer { get; private set; }

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            if (method == "GET" && path.StartsWith("/api/orchestrator?", StringComparison.Ordinal))
            {
                RefreshAfterAnswer |= Answers.Count > 0;
                return Task.FromResult(new EngineReply(200, State.ToJsonString()));
            }
            if (method == "GET" && path == "/api/decisions")
            {
                InboxRefreshAfterAnswer |= Answers.Count > 0;
                var open = new JsonArray();
                foreach (var project in State["projects"]!.AsArray())
                    foreach (var decision in project!["openDecisions"]!.AsArray())
                    {
                        var entry = decision!.DeepClone();
                        entry["projectId"] = project["id"]!.DeepClone();
                        entry["projectName"] = project["name"]!.DeepClone();
                        open.Add(entry);
                    }
                return Task.FromResult(new EngineReply(200, new JsonObject { ["open"] = open }.ToJsonString()));
            }
            if (method == "POST" && path == "/api/decisions/answer")
            {
                var body = JsonNode.Parse(jsonBody!)!;
                var projectId = body["projectId"]!.GetValue<string>();
                var decisionId = body["decisionId"]!.GetValue<string>();
                Answers.Add((projectId, decisionId, body["answer"]!.GetValue<string>()));
                var project = State["projects"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == projectId)!;
                var decisions = project["openDecisions"]!.AsArray();
                decisions.Remove(decisions.Single(d => d!["id"]!.GetValue<string>() == decisionId));
            }
            return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        }
    }
}
