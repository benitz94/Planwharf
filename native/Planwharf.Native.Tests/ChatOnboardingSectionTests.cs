using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class ChatOnboardingSectionTests
{
    static MainWindow Open(JsonNode state, double width = 1360, bool dark = true)
    {
        Look.SectionCards = true;
        Palette.Apply(dark, null);
        var window = new MainWindow("v0.2.161") { Width = width, Height = 1100 };
        window.Show();
        window.Show(state);
        window.UpdateLayout();
        return window;
    }

    static IEnumerable<string> Words(Control control) => control.GetVisualDescendants()
        .OfType<TextBlock>().Select(block => block.Text).Where(text => !string.IsNullOrEmpty(text))!;

    static SectionCard Card(MainWindow window, string title) => Assert.Single(
        window.GetVisualDescendants().OfType<SectionCard>(), card => Words(card).Contains(title));

    static void CheckSection(SectionCard card)
    {
        Assert.True(card.IsCard);
        Assert.Same(Palette.Card, card.Background);
        Assert.Same(Palette.Line, card.BorderBrush);
        Assert.Equal(new Thickness(1), card.BorderThickness);
        Assert.Equal(new Thickness(Look.SectionPadding), card.Padding);
        Assert.Equal(new CornerRadius(Look.SectionRadius), card.CornerRadius);
        Assert.Equal(Look.SectionGap - 14, card.Margin.Bottom);
        Assert.Equal(8, ((StackPanel)card.Child!).Spacing);
    }

    [AvaloniaFact]
    public void Welcome_keeps_onboarding_words_and_actions_in_a_section()
    {
        var window = Open(ChatSectionFixtures.Welcome());
        try
        {
            var card = Card(window, "Welcome aboard, captain");
            CheckSection(card);
            Assert.Contains(Words(card), text => text.Contains("Planwharf runs a team of AI models for you.", StringComparison.Ordinal));
            Assert.Contains("Choose your lead.", Words(card));
            Assert.Contains("Create a project: a name and a folder.", Words(card));
            Assert.Contains(Words(card), text => text.Contains("Talk with the lead about what to build.", StringComparison.Ordinal));
            var lead = Assert.Single(card.GetVisualDescendants().OfType<ComboBox>());
            Assert.Equal(2, lead.ItemCount);
            Assert.True(lead.Focusable);
            var create = Assert.Single(card.GetVisualDescendants().OfType<Button>(),
                button => Words(button).Contains("New project"));
            Assert.True(create.IsEnabled);
            Assert.True(create.Focusable);
        }
        finally { window.Close(); Palette.Apply(true, null); }
    }

    [AvaloniaFact]
    public void Start_preserves_plan_folder_and_missing_shortcuts()
    {
        var state = ChatSectionFixtures.Start();
        var window = Open(state);
        try
        {
            var card = Card(window, "Weather dashboard");
            CheckSection(card);
            Assert.Contains(Words(card), text => text.Contains("Write below what you want built.", StringComparison.Ordinal));
            Assert.Contains("Folder: " + state["projects"]![0]!["folder"]!.GetValue<string>(), Words(card));
            Assert.Contains("Before the crew can start:", Words(card));
            var buttons = card.GetVisualDescendants().OfType<Button>().ToList();
            Assert.Contains(buttons, button => Words(button).Contains("Write what to build"));
            Assert.All(buttons, button => Assert.True(button.Focusable));
        }
        finally { window.Close(); Palette.Apply(true, null); }
    }

    [AvaloniaFact]
    public void Missing_lead_builder_folder_and_goal_keep_all_four_shortcuts()
    {
        var state = ChatSectionFixtures.Start();
        state["orchestratorId"] = null;
        foreach (var model in state["models"]!.AsArray())
            model!["roles"] = new JsonObject();
        state["projects"]![0]!["folder"] = "";
        var window = Open(state);
        try
        {
            var card = Card(window, "Weather dashboard");
            var labels = card.GetVisualDescendants().OfType<Button>()
                .SelectMany(Words).ToArray();
            Assert.Contains("Choose the lead", labels);
            Assert.Contains("Pick a builder", labels);
            Assert.Contains("Set the folder", labels);
            Assert.Contains("Write what to build", labels);
            Assert.Equal(4, card.GetVisualDescendants().OfType<Button>().Count());
            Assert.All(card.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.Focusable));
            Assert.Contains(Words(card), text => text.Contains("Folder: not set", StringComparison.Ordinal));
            Assert.Equal(2, window.GetVisualDescendants().OfType<SectionCard>().Count());
        }
        finally { window.Close(); Palette.Apply(true, null); }
    }

    [AvaloniaFact]
    public void Ready_goal_and_talk_mode_keep_their_distinct_messages()
    {
        var ready = ChatSectionFixtures.Start();
        ready["projects"]![0]!["goal"] = "Build a forecast page with seven daily charts.";
        var readyWindow = Open(ready);
        try
        {
            var card = Card(readyWindow, "Weather dashboard");
            Assert.Contains("Build a forecast page with seven daily charts.", Words(card));
            Assert.Contains(Words(card), text => text.Contains("Everything is ready.", StringComparison.Ordinal));
            Assert.DoesNotContain("Before the crew can start:", Words(card));
        }
        finally { readyWindow.Close(); }

        var talk = ChatSectionFixtures.Start();
        talk["projects"]![0]!["chatMode"] = "talk";
        var talkWindow = Open(talk);
        try
        {
            var card = Card(talkWindow, "Weather dashboard");
            Assert.Contains("Write below. This is a conversation with the lead. Nothing starts.", Words(card));
            Assert.DoesNotContain(Words(card), text => text.Contains("Write below what you want built.", StringComparison.Ordinal));
            Assert.Contains("Write what to build", card.GetVisualDescendants().OfType<Button>().SelectMany(Words));
        }
        finally { talkWindow.Close(); Palette.Apply(true, null); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Narrow_chat_keeps_both_cards_with_a_sixteen_pixel_edge_gap(bool dark)
    {
        var state = ChatSectionFixtures.Start();
        state["orchestratorId"] = null;
        state["projects"]![0]!["goal"] = "Build a forecast page with a daily weather chart that clearly shows temperatures, rainfall, and wind for every day of the week.";
        var window = Open(state, width: 760, dark: dark);
        try
        {
            var welcome = Card(window, "Welcome aboard, captain");
            var start = Card(window, "Weather dashboard");
            CheckSection(welcome);
            CheckSection(start);
            var origin = start.TranslatePoint(new Point(0, 0), welcome);
            Assert.NotNull(origin);
            var edgeGap = origin.Value.Y - welcome.Bounds.Height;
            Assert.InRange(edgeGap, Look.SectionGap - 1, Look.SectionGap + 1);
            Assert.True(start.Bounds.Width <= 780);
            var explanation = start.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Text?.StartsWith("Build a forecast page with a daily weather chart", StringComparison.Ordinal) == true);
            Assert.Equal(TextWrapping.Wrap, explanation.TextWrapping);
            Assert.True(explanation.Bounds.Height > 22, $"explanation height: {explanation.Bounds.Height}");
            Assert.True(welcome.GetVisualDescendants().OfType<ComboBox>().Single().Bounds.Width <= welcome.Bounds.Width);
        }
        finally { window.Close(); Palette.Apply(true, null); }
    }

    [AvaloniaFact]
    public async Task Choosing_a_lead_uses_the_fake_engine_without_dispatching_work()
    {
        var state = ChatSectionFixtures.Welcome();
        var engine = new RecordingEngine(state);
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(engine));
            var lead = Card(window, "Welcome aboard, captain")
                .GetVisualDescendants().OfType<ComboBox>().Single();
            lead.SelectedIndex = 0;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (engine.Requests.Count < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.Contains(engine.Requests, request => request.Method == "POST"
                && request.Path == "/api/models/roles"
                && request.Body?.Contains("\"orchestrator\":true", StringComparison.Ordinal) == true);
            Assert.Contains(engine.Requests, request => request.Method == "POST"
                && request.Path == "/api/orchestrator/lead"
                && request.Body?.Contains("\"id\":\"grok\"", StringComparison.Ordinal) == true);
            Assert.DoesNotContain(engine.Requests, request => request.Path.Contains("/approve", StringComparison.Ordinal)
                || request.Path.Contains("/ask", StringComparison.Ordinal));
        }
        finally { window.Close(); Palette.Apply(true, null); await engine.DisposeAsync(); }
    }

    [AvaloniaFact]
    public void Long_project_title_wraps_inside_a_narrow_section()
    {
        const string title = "Weather dashboard with a detailed seven day forecast and separate rainfall, temperature, and wind charts";
        var state = ChatSectionFixtures.Start();
        state["projects"]![0]!["name"] = title;
        var window = Open(state, width: 760);
        try
        {
            var card = Card(window, title);
            var heading = card.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Text == title);
            Assert.Equal(TextWrapping.Wrap, heading.TextWrapping);
            var right = heading.TranslatePoint(new Point(heading.Bounds.Width, 0), card);
            Assert.NotNull(right);
            Assert.True(right.Value.X <= card.Bounds.Width - Look.SectionPadding + 1,
                $"heading ends at {right.Value.X} in a {card.Bounds.Width}px card");
            Assert.True(heading.Bounds.Height > 22);
        }
        finally { window.Close(); Palette.Apply(true, null); }
    }

    sealed class RecordingEngine(JsonNode snapshot) : IEngineConnection
    {
        readonly List<(string Method, string Path, string? Body)> requests = [];

        public IReadOnlyList<(string Method, string Path, string? Body)> Requests
        {
            get { lock (requests) return requests.ToArray(); }
        }

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            lock (requests) requests.Add((method, path, jsonBody));
            return Task.FromResult(new EngineReply(200, method == "GET" ? snapshot.ToJsonString() : "{}"));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
