using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;
using Xunit.Abstractions;

namespace Planwharf.Native.Tests;

public class ChatDecisionScreenshotTests
{
    readonly ITestOutputHelper output;

    public ChatDecisionScreenshotTests(ITestOutputHelper output)
    {
        this.output = output;
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    static IEnumerable<string> Texts(Control root) => root.GetVisualDescendants()
        .OfType<TextBlock>().Select(block => block.Text).OfType<string>();

    static SectionCard Card(MainWindow window, string heading) =>
        window.GetVisualDescendants().OfType<SectionCard>()
            .Single(card => Texts(card).FirstOrDefault() == heading);

    static Button Button(Control root, string label) =>
        root.GetVisualDescendants().OfType<Button>()
            .Single(button => Texts(button).Contains(label));

    static void ScrollToBottom(MainWindow window)
    {
        foreach (var scroll in window.GetVisualDescendants().OfType<ScrollViewer>())
            scroll.Offset = new Vector(scroll.Offset.X, scroll.Extent.Height);
        window.UpdateLayout();
    }

    static async Task<ScrollViewer> ScrollToDecisions(MainWindow window, string heading)
    {
        // The window moves the thread too, a moment after it draws it (to the end, or back where it was). On a busy
        // computer that came after this scroll, so scroll again until the card stays at the top.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var first = Card(window, heading);
            var scroll = first.GetVisualAncestors().OfType<ScrollViewer>().First();
            var position = first.TranslatePoint(default, scroll);
            Assert.NotNull(position);
            // Put the first card at the top of the thread viewport, preserving room for later cards.
            scroll.Offset = new Vector(scroll.Offset.X, scroll.Offset.Y + position.Value.Y - 2);
            window.UpdateLayout();
            await Task.Delay(50); // Render the selected offset before capturing the frame.
            window.UpdateLayout();
            if ((Card(window, heading).TranslatePoint(default, scroll) is { } now && Math.Abs(now.Y - 2) <= 1) || DateTime.UtcNow > deadline) return scroll;
        }
    }

    static void AssertInsideViewport(Control control, ScrollViewer scroll)
    {
        var point = control.TranslatePoint(default, scroll);
        Assert.NotNull(point);
        Assert.True(point.Value.X >= -0.5 && point.Value.Y >= -0.5 &&
            point.Value.X + control.Bounds.Width <= scroll.Viewport.Width + 0.5 &&
            point.Value.Y + control.Bounds.Height <= scroll.Viewport.Height + 0.5,
            $"{control.GetType().Name} at {point} with size {control.Bounds.Size} is outside viewport {scroll.Viewport}");
    }

    [AvaloniaFact]
    public async Task Decision_conversation_renders_in_both_languages_and_window_widths()
    {
        var old = Strings.CurrentLanguage;
        try
        {
            foreach (var language in new[] { "en", "it" })
            foreach (var width in new[] { 1920, 900 })
            {
                Strings.CurrentLanguage = language;
                var window = new MainWindow("test") { MinWidth = width, Width = width, Height = 1080 };
                window.Show();
                try
                {
                    window.Show(SampleState.DecisionThread());
                    window.UpdateLayout();
                    await Task.Delay(50); // Allow the thread's initial automatic scroll to settle.

                    var headings = new[]
                    {
                        "Which unit should the forecast charts use?",
                        "How long should the forecast cache last?",
                        "Which city should appear first on the home screen?"
                    };
                    var expectedHeading = language == "it" ? "Il lead chiede una tua decisione" : "Lead asks for your decision";
                    var expectedDelegate = language == "it" ? "Lascia decidere al lead" : "Let the lead decide";
                    var expectedSend = language == "it" ? "Invia" : "Send";
                    var expectedYes = language == "it" ? "Sì" : "Yes";
                    var expectedNo = "No";
                    var viewport = await ScrollToDecisions(window, headings[0]);

                    foreach (var heading in headings)
                    {
                        var card = Card(window, heading);
                        AssertInsideViewport(card, viewport);
                        Assert.Contains(expectedHeading, Texts(card));
                        Assert.NotNull(Button(card, expectedDelegate));
                        Assert.NotNull(Button(card, expectedSend));
                        AssertInsideViewport(card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == heading), viewport);
                        Assert.All(card.GetVisualDescendants().OfType<TextBox>(), box => AssertInsideViewport(box, viewport));
                        Assert.All(card.GetVisualDescendants().OfType<Button>(), button =>
                        {
                            Assert.True(button.IsEffectivelyVisible && button.Bounds.Width > 0 && button.Bounds.Height > 0);
                            Assert.NotNull(AutomationProperties.GetName(button));
                            AssertInsideViewport(button, viewport);
                            var point = button.TranslatePoint(default, window);
                            Assert.NotNull(point);
                            Assert.InRange(point.Value.X + button.Bounds.Width, 0, window.Bounds.Width + 1);
                        });
                    }

                    var optionCard = Card(window, headings[0]);
                    Assert.NotNull(Button(optionCard, "Celsius"));
                    Assert.NotNull(Button(optionCard, "Fahrenheit"));
                    Assert.NotNull(Button(optionCard, "Kelvin"));
                    Assert.NotNull(Button(optionCard, "Keep the current project setting"));
                    if (width == 900)
                    {
                        var firstOption = Button(optionCard, "Celsius").TranslatePoint(default, viewport);
                        var delegateOption = Button(optionCard, expectedDelegate).TranslatePoint(default, viewport);
                        Assert.NotNull(firstOption);
                        Assert.NotNull(delegateOption);
                        Assert.True(delegateOption.Value.Y > firstOption.Value.Y, "The narrow choice row should wrap.");
                    }
                    var acceptLabel = language == "it" ? "Accetta suggerimento" : "Accept suggestion";
                    foreach (var absent in new[] { expectedYes, expectedNo, acceptLabel })
                        Assert.DoesNotContain(optionCard.GetVisualDescendants().OfType<Button>(), b => Texts(b).Contains(absent));

                    var sugCard = Card(window, headings[1]);
                    Assert.NotNull(Button(sugCard, acceptLabel));
                    foreach (var heading in headings.Skip(1))
                    {
                        Assert.NotNull(Button(Card(window, heading), expectedYes));
                        Assert.NotNull(Button(Card(window, heading), expectedNo));
                    }

                    Capture(window, $"decisions-{language}-{width}.png", width);
                }
                finally { window.Close(); }
            }
        }
        finally { Strings.CurrentLanguage = old; }
    }

    sealed class FailingAnswerConnection(JsonNode snapshot) : IEngineConnection
    {
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? body, CancellationToken ct = default)
        {
            if (method == "POST" && path == "/api/decisions/answer")
                return Task.FromResult(new EngineReply(500, "{\"error\":\"Simulated save error\"}"));
            if (path.StartsWith("/api/orchestrator?", StringComparison.Ordinal))
                return Task.FromResult(new EngineReply(200, snapshot.ToJsonString()));
            return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        }
    }

    [AvaloniaFact]
    public async Task Failed_save_shows_inline_error_state_in_decision_box()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var state = SampleState.DecisionThread();
        var service = new FailingAnswerConnection(state);
        var window = new MainWindow("test") { MinWidth = 1920, Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Show(state);
            window.Connect(new PlanwharfApi(service));
            window.UpdateLayout();
            ScrollToBottom(window);

            var heading = "Which city should appear first on the home screen?";
            var card = Card(window, heading);
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            box.Text = "Rome first, then Milan";
            Button(card, "Send").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!Texts(window).Any(t => t.Contains("Could not save your answer. Try again.", StringComparison.Ordinal))
                && DateTime.UtcNow < deadline)
                await Task.Delay(10);

            window.UpdateLayout();
            var reopened = Card(window, heading);
            Assert.Contains(Texts(reopened), t => t.Contains("Could not save your answer. Try again.", StringComparison.Ordinal));
            Assert.Equal("Rome first, then Milan", Assert.Single(reopened.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.All(reopened.GetVisualDescendants().OfType<Button>(), b => Assert.True(b.IsEnabled));

            // Let the rebuilt thread restore its saved offset before positioning the capture.
            await Task.Delay(50);
            window.UpdateLayout();
            var viewport = await ScrollToDecisions(window, "Which unit should the forecast charts use?");
            AssertInsideViewport(Card(window, "Which unit should the forecast charts use?"), viewport);
            AssertInsideViewport(Card(window, heading), viewport);
            Capture(window, "decisions-en-1920-error.png", 1920);
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    void Capture(MainWindow window, string fileName, int width)
    {
        var first = Card(window, "Which unit should the forecast charts use?");
        var scroll = first.GetVisualAncestors().OfType<ScrollViewer>().First();
        output.WriteLine($"{fileName}: thread offset {scroll.Offset}; viewport {scroll.Viewport}; first card at {first.TranslatePoint(default, scroll)}.");
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.Equal(width, frame.PixelSize.Width);
        Assert.Equal(1080, frame.PixelSize.Height);
        if (Environment.GetEnvironmentVariable("PLANWHARF_CAPTURE_JOB80B") != "1") return;
        var directory = Path.Combine(LookSectionTests.RepoRoot(), "docs", "images", "job80b");
        Directory.CreateDirectory(directory);
        frame!.Save(Path.Combine(directory, fileName));
    }
}
