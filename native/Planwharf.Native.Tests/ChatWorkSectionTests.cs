using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Interactivity;
using Planwharf.Native.Core;
using Avalonia.Input;
using Avalonia.Headless;
using System.Reflection;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

public class ChatWorkSectionTests
{
    static MainWindow Open(JsonNode state, bool dark = true)
    {
        Look.SectionCards = true;
        Palette.Apply(dark, null);
        var window = new MainWindow("78d synthetic tests") { Width = 1360, Height = 1100 };
        window.Show();
        window.Show(state);
        window.UpdateLayout();
        return window;
    }

    static IEnumerable<string> Texts(Control root) => root.GetVisualDescendants()
        .OfType<TextBlock>().Select(block => block.Text).OfType<string>();

    static SectionCard Card(MainWindow window, string heading) => Assert.Single(
        window.GetVisualDescendants().OfType<SectionCard>(), card => Texts(card).FirstOrDefault() == heading);

    static Button Button(Control root, string label) => Assert.Single(root.GetVisualDescendants()
        .OfType<Button>(), button => Texts(button).Contains(label));

    static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    static void AssertSection(SectionCard card, IBrush tone, IBrush soft)
    {
        Assert.True(card.IsCard);
        Assert.Equal(new Thickness(16), card.Padding);
        Assert.Equal(new Thickness(1), card.BorderThickness);
        Assert.Equal(new CornerRadius(14), card.CornerRadius);
        Assert.Same(Palette.Card, card.Background);
        Assert.Same(Palette.Line, card.BorderBrush);
        var body = Assert.IsType<StackPanel>(card.Child);
        Assert.Equal(8, body.Spacing);
        var tile = body.Children[0].GetVisualDescendants().OfType<Border>().First();
        Assert.Same(soft, tile.Background);
        var strokes = tile.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().ToList();
        Assert.NotEmpty(strokes);
        Assert.All(strokes, path => Assert.Same(tone, path.Stroke));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Finished_work_keeps_summary_checks_and_closed_details_in_both_themes(bool dark)
    {
        var window = Open(ChatSectionFixtures.Work(), dark);
        try
        {
            var card = Card(window, "Work finished");
            AssertSection(card, Palette.Good, Palette.GoodSoft);
            Assert.Contains("Built the 7-day forecast page and charts.", Texts(card));
            Assert.Contains("Tests passed and verification confirmed the goal.", Texts(card));
            var detailText = card.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Text == "Opus built the forecast page and charts.");
            Assert.False(detailText.IsEffectivelyVisible);
            Press(Button(card, "Steps and results"));
            window.UpdateLayout();
            Assert.True(detailText.IsEffectivelyVisible);
            Assert.Contains("Opus built the forecast page and charts.", Texts(card));
            Assert.Contains("Checks the whole work and runs the tests.", Texts(card));
        }
        finally { window.Close(); Palette.Apply(true, null); }
    }

    static JsonNode State(string status)
    {
        var state = SampleState.Working();
        state["asks"] = new JsonArray();
        state["execution"] = new JsonObject { ["timeline"] = new JsonArray() };
        state.AsObject().Remove("supervisor");
        var project = state["projects"]![0]!;
        project["folder"] = Path.Combine(Path.GetTempPath(), "synthetic-weather");
        project["megaTask"]!["status"] = status == "CHECKING" ? "COMPLETE" : status;
        if (status != "RUNNING") project.AsObject().Remove("dispatch");
        if (status is "COMPLETE" or "CHECKING") project["subTasks"]![1]!["status"] = "COMPLETE";
        if (status == "COMPLETE") state["autonomy"]!["weather"]!["stopReason"] = "GOAL_REACHED";
        if (status is "STOPPED" or "READY_FOR_APPROVAL")
        {
            state["autonomy"]!["weather"]!["enabled"] = false;
            project["status"] = status == "STOPPED" ? "stopped" : "needs_approval";
        }
        return state;
    }

    [AvaloniaTheory]
    [InlineData("RUNNING", "Crew at work", true)]
    [InlineData("RUNNING", "Crew at work", false)]
    [InlineData("STOPPED", "Work stopped", true)]
    [InlineData("STOPPED", "Work stopped", false)]
    [InlineData("READY_FOR_APPROVAL", "The lead proposes this work", true)]
    [InlineData("READY_FOR_APPROVAL", "The lead proposes this work", false)]
    [InlineData("CHECKING", "Planwharf is checking the result", true)]
    [InlineData("CHECKING", "Planwharf is checking the result", false)]
    public void Work_states_keep_their_cues_steps_and_controls(string status, string heading, bool dark)
    {
        var window = Open(State(status), dark);
        try
        {
            var card = Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(),
                item => Texts(item).FirstOrDefault()?.StartsWith(heading, StringComparison.Ordinal) == true);
            var tone = status == "STOPPED" ? Palette.Warn : status == "RUNNING" ? Palette.Accent : Palette.Lead;
            var soft = status == "STOPPED" ? Palette.WarnSoft : status == "RUNNING" ? Palette.AccentSoft : Palette.LeadSoft;
            AssertSection(card, tone, soft);
            if (status == "CHECKING")
            {
                Assert.DoesNotContain("Work finished", Texts(window));
                Assert.DoesNotContain(Texts(card), text => text.StartsWith("Push ", StringComparison.Ordinal));
                Assert.DoesNotContain("Open project folder", Texts(card));
                Press(Button(card, "Steps and results"));
            }
            else
            {
                Assert.NotEmpty(card.GetVisualDescendants().OfType<ComboBox>());
                if (status == "READY_FOR_APPROVAL") Assert.NotNull(Button(window, "Approve and start"));
                else Assert.Contains(Texts(card), text => text.EndsWith("of 2 steps done", StringComparison.Ordinal));
            }
            window.UpdateLayout();
            Assert.Contains("Opus built the forecast page and charts.", Texts(card));
        }
        finally { window.Close(); Palette.Apply(true, null); }
    }

    static JsonNode Decisions(string status = "READY_FOR_APPROVAL")
    {
        var state = State(status);
        state["projects"]![0]!["openDecisions"] = new JsonArray(
            new JsonObject { ["id"] = "first", ["text"] = "Use metric defaults?", ["suggestion"] = "Keep Celsius." },
            new JsonObject { ["id"] = "second", ["text"] = "Keep the cache?", ["suggestion"] = "Cache for fifteen minutes to limit repeated requests while keeping the forecast fresh." });
        return state;
    }

    [AvaloniaTheory]
    [InlineData("READY_FOR_APPROVAL")]
    [InlineData("STOPPED")]
    [InlineData("COMPLETE")]
    [InlineData("CHECKING")]
    public void Multiple_decisions_remain_nested_visible_and_sixteen_pixels_apart(string status)
    {
        var window = Open(Decisions(status));
        try
        {
            var first = Card(window, "Use metric defaults?");
            var second = Card(window, "Keep the cache?");
            AssertSection(first, Palette.Warn, Palette.WarnSoft);
            Assert.Equal(16, second.Bounds.Top - first.Bounds.Bottom, 1);
            Assert.Same(first.Parent, second.Parent);
            Assert.Single(first.GetVisualAncestors().OfType<SectionCard>());
            Assert.True(first.IsEffectivelyVisible);
            Assert.True(second.IsEffectivelyVisible);
            foreach (var card in new[] { first, second })
                foreach (var label in new[] { "Yes", "No", "Let the lead decide", "Send" })
                    Assert.True(Button(card, label).Focusable);
            var parent = Assert.IsType<StackPanel>(first.GetVisualAncestors().OfType<SectionCard>().Single().Parent);
            var work = first.GetVisualAncestors().OfType<SectionCard>().Single();
            var next = new Border { Height = 12 };
            parent.Children.Insert(parent.Children.IndexOf(work) + 1, next);
            window.UpdateLayout();
            Assert.Equal(16, next.Bounds.Top - work.Bounds.Bottom, 1);
        }
        finally { window.Close(); }
    }

    sealed class DecisionService : IEngineConnection
    {
        public JsonNode Snapshot = Decisions();
        public readonly List<(string Method, string Path, string? Body)> Calls = new();
        public TaskCompletionSource<EngineReply>? Pending;
        public TaskCompletionSource<EngineReply>? PendingSnapshot;
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Calls.Add((method, path, jsonBody));
            if (path.StartsWith("/api/orchestrator?", StringComparison.Ordinal))
            {
                var pending = PendingSnapshot;
                PendingSnapshot = null;
                return pending?.Task ?? Task.FromResult(new EngineReply(200, Snapshot.ToJsonString()));
            }
            if (method == "POST" && path.StartsWith("/api/decisions/", StringComparison.Ordinal) && Pending != null)
                return Pending.Task;
            return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        }
    }

    static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(condition(), "The expected fake-service response did not appear.");
    }

    [AvaloniaTheory]
    [InlineData("Yes", "yes", "/api/decisions/answer")]
    [InlineData("No", "no", "/api/decisions/answer")]
    [InlineData("Send", "Use Kelvin", "/api/decisions/answer")]
    [InlineData("Let the lead decide", null, "/api/decisions/delegate")]
    public async Task Answer_actions_disable_all_controls_ignore_overlap_and_refresh_only_changed_decisions(
        string label, string? answer, string route)
    {
        var service = new DecisionService();
        var window = Open(service.Snapshot);
        try
        {
            window.Connect(new PlanwharfApi(service));
            await Until(() => service.Calls.Any(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)));
            var card = Card(window, "Use metric defaults?");
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            box.Text = "  Use Kelvin  ";
            service.Pending = new TaskCompletionSource<EngineReply>();
            Press(Button(card, label));
            Assert.All(card.GetVisualDescendants().OfType<Button>(), button => Assert.False(button.IsEnabled));
            Assert.False(box.IsEnabled);
            Press(Button(card, "Send"));
            Press(Button(card, "Let the lead decide"));
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal(route, post.Path);
            var body = JsonNode.Parse(post.Body!)!;
            Assert.Equal("first", body["decisionId"]!.GetValue<string>());
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
            if (answer != null) Assert.Equal(answer, body["answer"]!.GetValue<string>());
            service.Snapshot["projects"]![0]!["openDecisions"]!.AsArray().RemoveAt(0);
            service.Pending.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => !window.GetVisualDescendants().OfType<SectionCard>().Any(item => Texts(item).FirstOrDefault() == "Use metric defaults?"));
            Assert.NotNull(Card(window, "Keep the cache?"));
            Assert.Contains(service.Calls, call => call.Path.StartsWith("/api/orchestrator?readOnly=1", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Failed_save_restores_controls_and_a_blank_custom_answer_does_not_send()
    {
        var service = new DecisionService();
        var window = Open(service.Snapshot);
        try
        {
            window.Connect(new PlanwharfApi(service));
            await Until(() => service.Calls.Any(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)));
            var card = Card(window, "Use metric defaults?");
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            box.Text = " \t ";
            Press(Button(card, "Send"));
            Assert.DoesNotContain(service.Calls, call => call.Method == "POST");
            service.Pending = new TaskCompletionSource<EngineReply>();
            Press(Button(card, "Yes"));
            service.Pending.SetResult(new EngineReply(400, "{\"error\":\"Synthetic save failed\"}"));
            await Until(() => Texts(window).Contains("Synthetic save failed"));
            Assert.All(card.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            Assert.True(box.IsEnabled);
            Assert.Same(card, Card(window, "Use metric defaults?"));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Answer_saved_during_an_older_snapshot_read_still_removes_the_decision(bool olderReadFails)
    {
        var service = new DecisionService();
        var stale = service.Snapshot.ToJsonString();
        var oldRead = new TaskCompletionSource<EngineReply>();
        service.PendingSnapshot = oldRead;
        var window = Open(service.Snapshot);
        try
        {
            window.Connect(new PlanwharfApi(service));
            await Until(() => service.Calls.Any(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)));
            service.Pending = new TaskCompletionSource<EngineReply>();
            Press(Button(Card(window, "Use metric defaults?"), "Yes"));
            await Until(() => service.Calls.Any(call => call.Method == "POST"));
            service.Snapshot["projects"]![0]!["openDecisions"]!.AsArray().RemoveAt(0);
            service.Pending.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => Button(Card(window, "Use metric defaults?"), "Yes").IsEnabled);
            oldRead.SetResult(olderReadFails
                ? new EngineReply(503, "{\"error\":\"Synthetic old read failed\"}")
                : new EngineReply(200, stale));
            await Until(() => !window.GetVisualDescendants().OfType<SectionCard>()
                .Any(card => Texts(card).FirstOrDefault() == "Use metric defaults?"));
            Assert.NotNull(Card(window, "Keep the cache?"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Disconnected_answer_actions_leave_the_decision_enabled()
    {
        var window = Open(Decisions());
        try
        {
            var card = Card(window, "Use metric defaults?");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "Kelvin";
            foreach (var label in new[] { "Yes", "No", "Send", "Let the lead decide" })
            {
                Press(Button(card, label));
                Assert.True(Button(card, label).IsEnabled);
            }
            Assert.Same(card, Card(window, "Use metric defaults?"));
        }
        finally { window.Close(); }
    }

    static SectionCard DirectDecision(MainWindow window, string text, string suggestion) =>
        Assert.IsType<SectionCard>(typeof(MainWindow).GetMethod("DecisionCard", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, new object[] { "direct", text, suggestion }));

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Direct_decisions_have_sixteen_pixel_edge_gaps_and_keyboard_answer_actions(bool dark)
    {
        var window = Open(Decisions(), dark);
        var first = DirectDecision(window, "First question?", "");
        var second = DirectDecision(window, "Second question?", "Keep Celsius.");
        var panel = new StackPanel { Spacing = 14, Children = { first, second } };
        var host = new Window { Width = 460, Height = 750, Content = panel };
        host.Show();
        try
        {
            host.UpdateLayout();
            Assert.Equal(16, second.Bounds.Top - first.Bounds.Bottom, 1);
            AssertSection(first, Palette.Warn, Palette.WarnSoft);
            Assert.DoesNotContain(Texts(first), text => text.StartsWith("Suggestion:", StringComparison.Ordinal));
            var order = new[] { Button(first, "Yes"), Button(first, "No"), Button(first, "Let the lead decide") };
            Assert.True(order[0].Focus());
            Assert.True(order[0].IsFocused);
            host.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.True(order[1].IsFocused);
            host.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.True(order[2].IsFocused);
            host.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            var box = Assert.Single(first.GetVisualDescendants().OfType<TextBox>());
            Assert.True(box.IsFocused);
            host.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.True(Button(first, "Send").IsFocused);
            var clicked = 0;
            Button(first, "Send").Click += (_, _) => clicked++;
            host.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            host.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.Equal(1, clicked);
        }
        finally { host.Close(); window.Close(); Palette.Apply(true, null); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Narrow_decisions_wrap_long_questions_and_suggestions_without_losing_controls(bool dark)
    {
        const string question = "Should the forecast page keep the existing metric defaults when the person opens a forecast from another region and has not saved a preference yet?";
        const string suggestion = "Keep the existing Celsius default and let the person choose another unit later without changing any saved preferences for the other forecast pages.";
        var window = Open(Decisions(), dark);
        var card = DirectDecision(window, question, suggestion);
        var host = new Window { Width = 460, Height = 750, Content = card };
        host.Show();
        try
        {
            host.UpdateLayout();
            var title = card.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == question);
            var explain = card.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "Suggestion: " + suggestion);
            Assert.Equal(TextWrapping.Wrap, title.TextWrapping);
            Assert.Equal(TextWrapping.Wrap, explain.TextWrapping);
            Assert.True(explain.Bounds.Height > 30);
            foreach (var block in new[] { title, explain })
            {
                var location = block.TranslatePoint(new Point(), card)!.Value;
                Assert.True(location.X + block.Bounds.Width <= card.Bounds.Width - 16,
                    $"Text extends to {location.X + block.Bounds.Width}, card width {card.Bounds.Width}.");
            }
            foreach (var label in new[] { "Yes", "No", "Let the lead decide", "Send" })
            {
                var button = Button(card, label);
                var location = button.TranslatePoint(new Point(), card)!.Value;
                Assert.True(location.X >= 16 && location.X + button.Bounds.Width <= card.Bounds.Width - 16);
                Assert.True(button.Bounds.Height > 0);
            }
        }
        finally { host.Close(); window.Close(); Palette.Apply(true, null); }
    }

    // Owner, 23 December 2026: "why is commit and push hidden?" It was inside the closed "Steps and results".
    [AvaloniaTheory]
    [InlineData(2, 0)]
    [InlineData(2, 2)]
    [InlineData(0, 2)]
    public void Finished_work_shows_what_to_commit_or_push_without_opening_anything(int uncommitted, int ahead)
    {
        var window = Open(State("COMPLETE"));
        try
        {
            window.ShowRepo("weather", "MT-1", JsonNode.Parse($$"""
                { "local": { "git": true, "uncommitted": {{uncommitted}}, "changes": [], "unpushed": {{ahead}} }, "comparison": { "ahead": {{ahead}} } }
                """)!);
            window.UpdateLayout();
            var card = window.GetVisualDescendants().OfType<SectionCard>().Single(item => Texts(item).FirstOrDefault()?.StartsWith("Work finished", StringComparison.Ordinal) == true);
            var shown = card.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToList();
            Assert.Equal(uncommitted > 0 ? 1 : 0, shown.Count(text => text == "Commit and push"));
            Assert.Equal(ahead > 0 ? 1 : 0, shown.Count(text => text == "Push 2 commits to GitHub"));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("RUNNING")]
    [InlineData("READY_FOR_APPROVAL")]
    [InlineData("STOPPED")]
    [InlineData("COMPLETE")]
    [InlineData("CHECKING")]
    public void Narrow_work_cards_keep_interactive_controls_inside_the_card(string status)
    {
        var window = Open(State(status));
        window.ShowRepo("weather", "MT-1", JsonNode.Parse("""
            { "local": { "git": true, "uncommitted": 2, "changes": [], "unpushed": 2 }, "comparison": { "ahead": 2 } }
            """)!);
        var card = window.GetVisualDescendants().OfType<SectionCard>().Single(item =>
            Texts(item).FirstOrDefault()?.StartsWith("Work ", StringComparison.Ordinal) == true ||
            Texts(item).FirstOrDefault()?.StartsWith("Crew at work", StringComparison.Ordinal) == true ||
            Texts(item).FirstOrDefault() is "The lead proposes this work" or "Planwharf is checking the result");
        Assert.IsType<StackPanel>(card.Parent).Children.Remove(card);
        var host = new Window { Width = 380, Height = 1400, Content = card };
        host.Show();
        try
        {
            if (status is "COMPLETE" or "CHECKING") Press(Button(card, "Steps and results"));
            host.UpdateLayout();
            foreach (var control in card.GetVisualDescendants().OfType<Control>()
                .Where(control => (control is Avalonia.Controls.Button or ComboBox) && control.IsEffectivelyVisible))
            {
                var location = control.TranslatePoint(new Point(), card)!.Value;
                Assert.True(location.X >= 16 && location.X + control.Bounds.Width <= card.Bounds.Width - 16,
                    $"{control.GetType().Name} at {location.X}, width {control.Bounds.Width}, card width {card.Bounds.Width}.");
            }
            if (status == "COMPLETE")
            {
                Assert.Contains("Push 2 commits to GitHub", Texts(card));
                Assert.Contains("Commit", Texts(card));
                Assert.Contains("Commit and push", Texts(card));
            }
            if (status == "CHECKING")
            {
                Assert.DoesNotContain("Push 2 commits to GitHub", Texts(card));
                Assert.DoesNotContain("Commit", Texts(card));
            }
        }
        finally { host.Close(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Reassignment_uses_only_the_fake_service_and_keeps_the_step_identity()
    {
        var service = new DecisionService { Snapshot = State("READY_FOR_APPROVAL") };
        service.Snapshot["projects"]![0]!["subTasks"]![1]!["status"] = "PENDING";
        service.Snapshot["models"]![4]!["roles"]!["verifier"] = true;
        var window = Open(service.Snapshot);
        try
        {
            window.Connect(new PlanwharfApi(service));
            await Until(() => service.Calls.Any(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)));
            var card = Card(window, "The lead proposes this work");
            var menu = Assert.Single(card.GetVisualDescendants().OfType<ComboBox>());
            Assert.True(menu.Focus());
            var choices = menu.Items.Cast<string>().ToList();
            menu.SelectedIndex = choices.FindIndex(choice => choice.StartsWith("Sonnet 5.5", StringComparison.Ordinal));
            await Until(() => service.Calls.Any(call => call.Path == "/api/orchestrator/crew"));
            var post = Assert.Single(service.Calls, call => call.Path == "/api/orchestrator/crew");
            var body = JsonNode.Parse(post.Body!)!;
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
            Assert.Equal("sonnet", body["assignments"]!["s2"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Snapshot_refresh_updates_decisions_even_when_work_and_chat_are_unchanged()
    {
        var state = Decisions();
        var window = Open(state);
        try
        {
            var fresh = state.DeepClone();
            fresh["projects"]![0]!["openDecisions"]![0]!["suggestion"] = "Use the saved local preference.";
            fresh["projects"]![0]!["openDecisions"]!.AsArray().RemoveAt(1);
            window.Show(fresh);
            window.UpdateLayout();
            Assert.Contains("Suggestion: Use the saved local preference.", Texts(Card(window, "Use metric defaults?")));
            Assert.DoesNotContain("Keep the cache?", Texts(window));
        }
        finally { window.Close(); }
    }
}
