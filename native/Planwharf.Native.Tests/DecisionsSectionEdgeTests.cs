using System.Text.Json.Nodes;
using Avalonia;
using Planwharf.Native.Core;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

// Gaps the Decisions section tests leave: colours, a bad inbox, an answer the
// person wrote, a started step, and a press when no server is connected.
public class DecisionsSectionEdgeTests
{
    public DecisionsSectionEdgeTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    static MainWindow Open(string payload)
    {
        var window = new MainWindow("v0.2.161") { Width = 1280, Height = 1100 };
        window.Show();
        window.Show(SampleState.Working());
        window.ShowDecisions(JsonNode.Parse(payload)!);
        window.OpenSide("decisions");
        window.UpdateLayout();
        return window;
    }

    static SectionCard Group(MainWindow window, string title) =>
        Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(), card => Title(card) == title);

    static string Title(SectionCard card) =>
        card.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).First(text => !string.IsNullOrEmpty(text))!;

    static IEnumerable<SectionCard> Groups(MainWindow window) =>
        window.GetVisualDescendants().OfType<SectionCard>()
            .Where(card => Title(card).StartsWith("Open ", StringComparison.Ordinal)
                || Title(card).StartsWith("Answered decisions ", StringComparison.Ordinal));

    static IEnumerable<string> Texts(Control control) =>
        control.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).Where(text => !string.IsNullOrEmpty(text))!;

    static Border HeadingTile(SectionCard card)
    {
        return Assert.Single(card.GetVisualDescendants().OfType<Border>(), border =>
            border.Width == 28 && border.Height == 28);
    }

    static void AssertTile(SectionCard card, IBrush color, IBrush soft)
    {
        var tile = HeadingTile(card);
        Assert.Same(soft, tile.Background);
        Assert.Equal(28, tile.Width);
        var strokes = tile.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().ToList();
        Assert.NotEmpty(strokes);
        Assert.All(strokes, path => Assert.Same(color, path.Stroke));
    }

    static IReadOnlyList<Border> DecisionCards(SectionCard group) =>
        group.GetVisualDescendants().OfType<Border>().Where(border => border is not SectionCard
            && border.Padding == new Thickness(12)
            && border.BorderThickness == new Thickness(1)
            && border.CornerRadius == new CornerRadius(14)).ToList();

    const string OpenOnly = """
    { "openCount": 1, "open": [
        { "id": "dec-1", "projectId": "weather", "projectName": "Weather dashboard", "workId": "MT-1", "workTitle": "Add forecast page",
          "text": "Cache weather data for 15 minutes?", "suggestion": "   ", "breaks": true, "answer": "" }
    ], "answered": [] }
    """;

    const string AnsweredOnly = """
    { "openCount": 0, "open": [], "answered": [
        { "id": "dec-old", "projectId": "weather", "projectName": "Weather dashboard", "workId": "MT-1", "workTitle": "Add forecast page",
          "text": "Use Celsius or Fahrenheit by default?", "breaks": true, "answer": "Fahrenheit",
          "answeredAt": "2026-11-23T09:01:00Z", "answeredBy": "owner", "stepStarted": false }
    ] }
    """;

    [AvaloniaFact]
    public void An_open_only_inbox_is_one_warn_card_and_the_answered_group_stays_hidden()
    {
        var window = Open(OpenOnly);
        try
        {
            var open = Group(window, "Open (1)");
            AssertTile(open, Palette.Warn, Palette.WarnSoft);
            Assert.Single(Groups(window));
            var card = Assert.Single(DecisionCards(open));
            Assert.Same(Palette.Danger, card.BorderBrush);
            Assert.Contains("Cache weather data for 15 minutes?", Texts(open));
            Assert.Contains("Could break something", Texts(open));
            Assert.DoesNotContain(Texts(open), text => text.Contains("Suggestion:", StringComparison.Ordinal));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), block => (block.Text ?? "").Contains("Answered decisions", StringComparison.Ordinal));
            Assert.Empty(open.GetVisualDescendants().OfType<Expander>());
            var body = Assert.IsType<StackPanel>(open.Child);
            Assert.Equal(2, body.Children.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void An_answered_only_inbox_keeps_the_empty_open_card_and_shows_the_list()
    {
        var window = Open(AnsweredOnly);
        try
        {
            var open = Group(window, "Open (0)");
            var answered = Group(window, "Answered decisions (1)");
            Assert.Contains("No decisions waiting", Texts(open));
            Assert.Empty(DecisionCards(open));
            AssertTile(answered, Palette.Muted, Palette.Surface2);
            var card = Assert.Single(DecisionCards(answered));
            Assert.Same(Palette.Line, card.BorderBrush);
            var question = answered.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "Use Celsius or Fahrenheit by default?");
            Assert.True(question.IsVisible);
            Assert.True(question.Bounds.Height > 0);
            Assert.Contains("Answered by you: Fahrenheit", Texts(answered));
            Assert.Contains(Texts(answered), text => text.Contains("Could break something", StringComparison.Ordinal));
            Assert.Contains("Change answer", Texts(answered));
            Assert.Contains("2026-11-23T09:01:00Z", Texts(answered));
            Assert.Empty(answered.GetVisualDescendants().OfType<Expander>());
            Assert.True(answered.Bounds.Y >= open.Bounds.Bottom + Look.SectionGap - 1,
                $"answered at {answered.Bounds.Y}, open ends at {open.Bounds.Bottom}");
            var parent = Assert.IsType<StackPanel>(open.Parent);
            var intro = parent.Children.OfType<TextBlock>().Single(block => block.Text == "Every open decision of every project and pipeline job in one place.");
            var toggle = parent.Children.OfType<StackPanel>().Single(panel => panel.Children.OfType<ToggleSwitch>().Any());
            Assert.True(intro.Bounds.Bottom <= toggle.Bounds.Y + 0.5);
            Assert.True(toggle.Bounds.Bottom <= open.Bounds.Y + 0.5);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_started_step_hides_change_answer_inside_the_section_card()
    {
        var window = Open("""
        { "openCount": "0", "open": [], "answered": [
            { "id": "dec-locked", "projectId": "weather", "projectName": "Weather dashboard", "workTitle": "Add forecast page",
              "text": "Ship the page?", "answer": "yes", "answeredBy": "Decided by Lead", "stepStarted": 1, "breaks": "false" }
        ] }
        """);
        try
        {
            var answered = Group(window, "Answered decisions (1)");
            Assert.Contains("Ship the page?", Texts(answered));
            Assert.Contains(Texts(answered), text => text.Contains("Decided by Lead", StringComparison.Ordinal));
            Assert.DoesNotContain(answered.GetVisualDescendants().OfType<TextBox>(), box => Equals(box.Watermark, "Change answer"));
            Assert.DoesNotContain("Change answer", Texts(answered));
            Assert.Empty(answered.GetVisualDescendants().OfType<Expander>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_broken_list_still_draws_the_open_card_and_skips_the_bad_rows()
    {
        var window = Open("""
        { "openCount": 2, "open": [ "nope", null, { "id": "dec-1", "projectId": "weather", "text": "Keep the cache?" } ],
          "answered": [ null, "x", 1 ] }
        """);
        try
        {
            var open = Group(window, "Open (2)");
            Assert.Contains("Keep the cache?", Texts(open));
            Assert.Contains(Texts(open), text => text.Contains("weather", StringComparison.Ordinal));
            Assert.Single(DecisionCards(open));
            Assert.Single(Groups(window));
            Assert.DoesNotContain("No decisions waiting", Texts(open));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_missing_inbox_shows_the_empty_open_card()
    {
        var window = new MainWindow("v0.2.161") { Width = 1280, Height = 800 };
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            window.ShowDecisions(null!);
            window.OpenSide("decisions");
            window.UpdateLayout();
            var open = Group(window, "Open (0)");
            Assert.Contains("No decisions waiting", Texts(open));
            Assert.Single(Groups(window));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Turning_the_card_flag_off_leaves_the_groups_already_on_screen()
    {
        var window = Open(AnsweredOnly);
        try
        {
            var open = Group(window, "Open (0)");
            var answered = Group(window, "Answered decisions (1)");
            Look.SectionCards = false;
            window.UpdateLayout();
            Assert.True(open.IsCard);
            Assert.True(answered.IsCard);
            Assert.Equal(new Thickness(Look.SectionPadding), open.Padding);
            Assert.Equal(new Thickness(1), open.BorderThickness);
            Assert.Contains("Use Celsius or Fahrenheit by default?", Texts(answered));
        }
        finally { Look.SectionCards = true; window.Close(); }
    }

    [AvaloniaFact]
    public void Yes_without_a_server_leaves_the_decision_and_the_buttons()
    {
        var window = Open(OpenOnly);
        try
        {
            var open = Group(window, "Open (1)");
            var buttons = open.GetVisualDescendants().OfType<Button>().ToList();
            foreach (var label in new[] { "Yes", "No", "Let the lead decide", "Send" })
            {
                var button = buttons.Single(item => item.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == label));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(button.IsEnabled, label);
            }
            window.UpdateLayout();
            Assert.Contains("Cache weather data for 15 minutes?", Texts(Group(window, "Open (1)")));
            Assert.Single(Groups(window));
        }
        finally { window.Close(); }
    }
}

// Error, recovery and overlap: a failed save, a second press while the first
// is still going, a late inbox, and the auto switch.
public class DecisionsSectionRecoveryTests
{
    public DecisionsSectionRecoveryTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    const string OneOpen = """
    { "openCount": 1, "open": [
        { "id": "dec-1", "projectId": "weather", "projectName": "Weather dashboard", "workId": "MT-1", "workTitle": "Add forecast page",
          "text": "Cache weather data for 15 minutes?", "suggestion": "15 minutes", "breaks": false, "answer": "" }
    ], "answered": [] }
    """;

    const string OneAnswered = """
    { "openCount": 0, "open": [], "answered": [
        { "id": "dec-1", "projectId": "weather", "projectName": "Weather dashboard", "workId": "MT-1", "workTitle": "Add forecast page",
          "text": "Cache weather data for 15 minutes?", "answer": "yes", "answeredBy": "owner", "stepStarted": false }
    ] }
    """;

    const string TwoOpen = """
    { "openCount": 2, "open": [
        { "id": "dec-1", "projectId": "weather", "projectName": "Weather dashboard", "workId": "MT-1", "workTitle": "Add forecast page",
          "text": "First question?", "breaks": false, "answer": "" },
        { "id": "dec-2", "projectId": "weather", "projectName": "Weather dashboard", "workId": "MT-1", "workTitle": "Add forecast page",
          "text": "Second question?", "breaks": false, "answer": "" }
    ], "answered": [] }
    """;

    const string BothAnswered = """
    { "openCount": 0, "open": [], "answered": [
        { "id": "dec-1", "projectId": "weather", "projectName": "Weather dashboard", "workTitle": "Add forecast page",
          "text": "First question?", "answer": "yes", "answeredBy": "owner", "stepStarted": false },
        { "id": "dec-2", "projectId": "weather", "projectName": "Weather dashboard", "workTitle": "Add forecast page",
          "text": "Second question?", "answer": "yes", "answeredBy": "owner", "stepStarted": false }
    ] }
    """;

    const string SecondStillOpen = """
    { "openCount": 1, "open": [
        { "id": "dec-2", "projectId": "weather", "projectName": "Weather dashboard", "workTitle": "Add forecast page",
          "text": "Second question?", "breaks": false, "answer": "" }
    ], "answered": [
        { "id": "dec-1", "projectId": "weather", "projectName": "Weather dashboard", "workTitle": "Add forecast page",
          "text": "First question?", "answer": "yes", "answeredBy": "owner", "stepStarted": false }
    ] }
    """;

    sealed class DecisionsServer : IEngineConnection
    {
        public readonly List<(string Method, string Path, string? Body)> Calls = new();
        public readonly string Snapshot = SampleState.Working().ToJsonString();
        public string Inbox = OneOpen;
        public Func<string, string, string?, Task<EngineReply>>? Next;
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Calls.Add((method, path, jsonBody));
            if (path.StartsWith("/api/orchestrator", StringComparison.Ordinal))
                return Task.FromResult(new EngineReply(200, Snapshot));
            if (Next != null) return Next(method, path, jsonBody);
            if (path == "/api/decisions") return Task.FromResult(new EngineReply(200, Inbox));
            return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        }
    }

    static int Posts(DecisionsServer server, string path) =>
        server.Calls.Count(call => call.Method == "POST" && call.Path == path);

    static async Task<(MainWindow Window, DecisionsServer Server)> Connect(string payload)
    {
        var server = new DecisionsServer { Inbox = payload };
        var window = new MainWindow("v0.2.161") { Width = 1280, Height = 1100 };
        window.Show();
        window.Show(SampleState.Working());
        window.Connect(new PlanwharfApi(server));
        var ready = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < ready && !server.Calls.Any(call => call.Path.StartsWith("/api/orchestrator", StringComparison.Ordinal)))
            await Task.Delay(20);
        await Task.Delay(50);
        window.ShowDecisions(JsonNode.Parse(payload)!);
        window.OpenSide("decisions");
        window.UpdateLayout();
        return (window, server);
    }

    static async Task WaitFor(MainWindow window, string text)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (window.GetVisualDescendants().OfType<TextBlock>().Any(block => (block.Text ?? "").Contains(text, StringComparison.Ordinal)))
                return;
            await Task.Delay(20);
        }
        var seen = string.Join(" | ", window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).Where(item => !string.IsNullOrEmpty(item)).Take(40));
        throw new Xunit.Sdk.XunitException("never saw " + text + " saw " + seen);
    }

    static async Task Until(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (done()) return;
            await Task.Delay(20);
        }
        throw new Xunit.Sdk.XunitException("timed out");
    }

    static Button Labelled(Control root, string label) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == label));

    static List<Button> LabelledAll(Control root, string label) =>
        root.GetVisualDescendants().OfType<Button>().Where(button => button.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == label)).ToList();

    [AvaloniaFact]
    public async Task A_failed_answer_stays_on_screen_and_the_next_press_moves_it()
    {
        var (window, server) = await Connect(OneOpen);
        var fail = true;
        server.Next = (_, path, _) =>
        {
            if (path == "/api/decisions/answer" && fail)
                return Task.FromResult(new EngineReply(400, "{\"error\":\"The decision could not be saved.\"}"));
            if (path == "/api/decisions") return Task.FromResult(new EngineReply(200, server.Inbox));
            return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        };
        try
        {
            var yes = Labelled(window, "Yes");
            yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(window, "The decision could not be saved.");
            Assert.True(yes.IsEnabled);
            Assert.Contains("Cache weather data for 15 minutes?", Texts(Group(window, "Open (1)")));
            Assert.Equal(1, Posts(server, "/api/decisions/answer"));

            fail = false;
            server.Inbox = OneAnswered;
            yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(window, "Answered decisions (1)");
            var open = Group(window, "Open (0)");
            var answered = Group(window, "Answered decisions (1)");
            Assert.Contains("No decisions waiting", Texts(open));
            Assert.Contains("Cache weather data for 15 minutes?", Texts(answered));
            Assert.Contains("Answered by you: yes", Texts(answered));
            Assert.True(open.IsCard);
            Assert.True(answered.IsCard);
            Assert.Equal(2, Posts(server, "/api/decisions/answer"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_blank_answer_is_not_sent_and_a_typed_one_is_trimmed()
    {
        var (window, server) = await Connect(OneOpen);
        try
        {
            var open = Group(window, "Open (1)");
            var box = open.GetVisualDescendants().OfType<TextBox>().Single(item => Equals(item.Watermark, "Or write your answer"));
            var send = Labelled(open, "Send");
            box.Text = "  \t ";
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(80);
            Assert.Equal(0, Posts(server, "/api/decisions/answer"));
            Assert.True(send.IsEnabled);

            box.Text = "  keep both  ";
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Posts(server, "/api/decisions/answer") == 1);
            Assert.Contains("\"answer\":\"keep both\"", server.Calls.Last(call => call.Path == "/api/decisions/answer").Body);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_failed_change_keeps_the_typed_text_and_the_old_answer()
    {
        var (window, server) = await Connect(OneAnswered);
        server.Next = (_, path, _) => Task.FromResult(path == "/api/decisions/answer"
            ? new EngineReply(400, "{\"error\":\"The new answer could not be saved.\"}")
            : new EngineReply(200, "{\"ok\":true}"));
        try
        {
            var box = window.GetVisualDescendants().OfType<TextBox>().Single(item => Equals(item.Watermark, "Change answer"));
            var send = Labelled(Group(window, "Answered decisions (1)"), "Send");
            box.Text = "   ";
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(80);
            Assert.Equal(0, Posts(server, "/api/decisions/answer"));

            box.Text = "Fahrenheit";
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(window, "The new answer could not be saved.");
            Assert.True(send.IsEnabled);
            Assert.Equal("Fahrenheit", box.Text);
            Assert.Contains("Answered by you: yes", Texts(Group(window, "Answered decisions (1)")));
            Assert.Equal(1, Posts(server, "/api/decisions/answer"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Letting_the_lead_decide_shows_the_error_and_the_buttons_work_again()
    {
        var (window, server) = await Connect(OneOpen);
        server.Next = (_, path, _) => Task.FromResult(path == "/api/decisions/delegate"
            ? new EngineReply(503, "{\"error\":\"The lead could not take this decision.\"}")
            : new EngineReply(200, "{\"ok\":true}"));
        try
        {
            var lead = Labelled(window, "Let the lead decide");
            lead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(window, "The lead could not take this decision.");
            Assert.True(lead.IsEnabled);
            Assert.True(Labelled(window, "Yes").IsEnabled);
            Assert.Contains("Cache weather data for 15 minutes?", Texts(Group(window, "Open (1)")));
            Assert.Equal(1, Posts(server, "/api/decisions/delegate"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_second_press_while_the_first_answer_is_in_flight_is_ignored()
    {
        var (window, server) = await Connect(OneOpen);
        var gate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Next = (_, path, _) => path == "/api/decisions/answer"
            ? gate.Task
            : Task.FromResult(path == "/api/decisions" ? new EngineReply(200, OneAnswered) : new EngineReply(200, "{\"ok\":true}"));
        try
        {
            var yes = Labelled(window, "Yes");
            yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Posts(server, "/api/decisions/answer") == 1);
            Assert.False(yes.IsEnabled);
            yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Labelled(window, "No").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(80);
            Assert.Equal(1, Posts(server, "/api/decisions/answer"));
            gate.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await WaitFor(window, "Answered decisions (1)");
            Assert.Equal(1, Posts(server, "/api/decisions/answer"));
        }
        finally { gate.TrySetResult(new EngineReply(200, "{\"ok\":true}")); window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_second_change_while_the_first_is_in_flight_is_ignored()
    {
        var (window, server) = await Connect(OneAnswered);
        var gate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Next = (_, path, _) => path == "/api/decisions/answer" ? gate.Task : Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        try
        {
            var answered = Group(window, "Answered decisions (1)");
            var box = answered.GetVisualDescendants().OfType<TextBox>().Single(item => Equals(item.Watermark, "Change answer"));
            var send = Labelled(answered, "Send");
            box.Text = "no";
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Posts(server, "/api/decisions/answer") == 1);
            Assert.False(send.IsEnabled);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(80);
            Assert.Equal(1, Posts(server, "/api/decisions/answer"));
            Assert.Contains("\"answer\":\"no\"", server.Calls.Single(call => call.Path == "/api/decisions/answer").Body);
        }
        finally { gate.TrySetResult(new EngineReply(200, "{\"ok\":true}")); window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_late_inbox_does_not_put_an_answered_decision_back()
    {
        var (window, server) = await Connect(TwoOpen);
        var answers = new List<TaskCompletionSource<EngineReply>>();
        var loads = new List<TaskCompletionSource<EngineReply>>();
        server.Next = (_, path, _) =>
        {
            if (path == "/api/decisions/answer")
            {
                var gate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
                answers.Add(gate);
                return gate.Task;
            }
            if (path == "/api/decisions")
            {
                var gate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
                loads.Add(gate);
                return gate.Task;
            }
            return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        };
        try
        {
            var yes = LabelledAll(window, "Yes");
            Assert.Equal(2, yes.Count);
            yes[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => answers.Count == 1);
            yes[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => answers.Count == 2);
            answers[0].SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => loads.Count == 1);
            answers[1].SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => loads.Count == 2);
            loads[1].SetResult(new EngineReply(200, BothAnswered));
            await WaitFor(window, "Open (0)");
            loads[0].SetResult(new EngineReply(200, SecondStillOpen));
            await Task.Delay(100);
            window.UpdateLayout();
            var open = Group(window, "Open (0)");
            Assert.DoesNotContain("Second question?", Texts(open));
            Assert.Contains("Second question?", Texts(Group(window, "Answered decisions (2)")));
        }
        finally
        {
            foreach (var gate in answers) gate.TrySetResult(new EngineReply(200, "{\"ok\":true}"));
            foreach (var gate in loads) gate.TrySetResult(new EngineReply(200, BothAnswered));
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_failed_reload_keeps_the_decision_and_lets_the_person_press_again()
    {
        var (window, server) = await Connect(OneOpen);
        server.Next = (_, path, _) => Task.FromResult(path == "/api/decisions"
            ? new EngineReply(500, "")
            : new EngineReply(200, "{\"ok\":true}"));
        try
        {
            var yes = Labelled(window, "Yes");
            yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => server.Calls.Any(call => call.Path == "/api/decisions"));
            await Task.Delay(80);
            Assert.True(yes.IsEnabled);
            Assert.Contains("Cache weather data for 15 minutes?", Texts(Group(window, "Open (1)")));
            Assert.Equal(1, Posts(server, "/api/decisions/answer"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_failed_switch_shows_the_error_and_leaves_the_groups()
    {
        var (window, server) = await Connect(OneOpen);
        server.Next = (_, path, _) => Task.FromResult(path == "/api/decisions/auto"
            ? new EngineReply(500, "{\"error\":\"Could not save the switch.\"}")
            : new EngineReply(200, "{\"ok\":true}"));
        try
        {
            var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(item => Equals(item.OnContent, "Let the lead decide new decisions"));
            Assert.False(toggle.IsChecked);
            toggle.IsChecked = true;
            await WaitFor(window, "Could not save the switch.");
            Assert.True(toggle.IsChecked);
            Assert.Contains("Cache weather data for 15 minutes?", Texts(Group(window, "Open (1)")));
            Assert.Equal(1, Posts(server, "/api/decisions/auto"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_switch_flipped_again_while_saving_sends_the_later_choice_last()
    {
        var (window, server) = await Connect(OneOpen);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var autos = 0;
        server.Next = async (_, path, _) =>
        {
            if (path == "/api/decisions/auto")
            {
                if (autos++ == 0) await first.Task;
                return new EngineReply(200, "{\"ok\":true}");
            }
            return new EngineReply(200, "{\"ok\":true}");
        };
        try
        {
            var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(item => Equals(item.OnContent, "Let the lead decide new decisions"));
            toggle.IsChecked = true;
            await Until(() => Posts(server, "/api/decisions/auto") == 1);
            toggle.IsChecked = false;
            await Task.Delay(80);
            Assert.Equal(1, Posts(server, "/api/decisions/auto"));
            first.SetResult();
            await Until(() => Posts(server, "/api/decisions/auto") == 2);
            Assert.Contains("\"enabled\":false", server.Calls.Last(call => call.Path == "/api/decisions/auto").Body);
            Assert.Contains("Cache weather data for 15 minutes?", Texts(Group(window, "Open (1)")));
        }
        finally { first.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_second_delegate_while_the_first_is_in_flight_is_ignored()
    {
        var (window, server) = await Connect(OneOpen);
        var gate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Next = (_, path, _) => path == "/api/decisions/delegate"
            ? gate.Task
            : Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        try
        {
            var lead = Labelled(window, "Let the lead decide");
            lead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Posts(server, "/api/decisions/delegate") == 1);
            Assert.False(lead.IsEnabled);
            Assert.False(Labelled(window, "Yes").IsEnabled);
            lead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Labelled(window, "Yes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(80);
            Assert.Equal(1, Posts(server, "/api/decisions/delegate"));
            Assert.Equal(0, Posts(server, "/api/decisions/answer"));
        }
        finally { gate.TrySetResult(new EngineReply(200, "{\"ok\":true}")); window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_failed_reload_after_a_change_lets_the_person_send_again()
    {
        var (window, server) = await Connect(OneAnswered);
        server.Next = (_, path, _) => Task.FromResult(path == "/api/decisions"
            ? new EngineReply(500, "")
            : new EngineReply(200, "{\"ok\":true}"));
        try
        {
            var answered = Group(window, "Answered decisions (1)");
            var box = answered.GetVisualDescendants().OfType<TextBox>().Single(item => Equals(item.Watermark, "Change answer"));
            var send = Labelled(answered, "Send");
            box.Text = "no";
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => server.Calls.Any(call => call.Path == "/api/decisions"));
            await Task.Delay(80);
            Assert.True(send.IsEnabled);
            Assert.Equal("no", box.Text);
            Assert.Contains("Answered by you: yes", Texts(answered));
            Assert.Equal(1, Posts(server, "/api/decisions/answer"));
        }
        finally { window.Close(); }
    }

    static SectionCard Group(MainWindow window, string title) =>
        Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(), card =>
            card.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).FirstOrDefault(text => !string.IsNullOrEmpty(text)) == title);

    static IEnumerable<string> Texts(Control control) =>
        control.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).Where(text => !string.IsNullOrEmpty(text))!;
}
