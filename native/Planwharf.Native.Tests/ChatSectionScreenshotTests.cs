using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Native.Tests;

// Job 78d's genuine pre-change evidence. The four cards below are rendered by
// the current chat controls, not by Look.Section and not by a flag pretending to
// restore an older renderer. The saved files are handoff inputs for the after
// capture and independent verification workers.
public sealed class ChatSectionScreenshotTests
{
    static readonly (string Name, Func<JsonNode> State, string Heading, string[] Words, bool Repository)[] Cards =
    [
        ("chat-welcome", ChatSectionFixtures.Welcome, "Welcome aboard, captain", ["Welcome aboard, captain", "New project"], false),
        ("chat-start", ChatSectionFixtures.Start, "Weather dashboard", ["Weather dashboard", "Write below what you want built."], false),
        ("chat-work", ChatSectionFixtures.Work, "Work finished", ["Work finished", "Built the 7-day forecast page and charts."], true),
        ("chat-decision", ChatSectionFixtures.ThreadDecision, "The lead proposes this work", ["The lead proposes this work", "Lead asks for your decision", "Celsius"], false)
    ];

    [AvaloniaFact]
    public void Captures_fresh_78d_after_chat_cards_without_replacing_baselines()
    {
        Look.SectionCards = true;
        Palette.Apply(true, null);
        var directory = Path.Combine(LookSectionTests.RepoRoot(), "docs", "design", "new-look", "sections");
        Directory.CreateDirectory(directory);

        try
        {
            foreach (var card in Cards)
            {
                var before = Path.Combine(directory, card.Name + "-before.png");
                Assert.True(File.Exists(before), $"Missing genuine baseline: {before}");
                Assert.True(new FileInfo(before).Length > 10_000, before);
                Capture(card, directory);
            }
        }
        finally
        {
            Look.SectionCards = true;
            Palette.Apply(true, null);
        }
    }

    static void Capture((string Name, Func<JsonNode> State, string Heading, string[] Words, bool Repository) card, string directory)
    {
        var window = new MainWindow("v0.2.161")
        {
            Width = ChatSectionFixtures.Width,
            Height = ChatSectionFixtures.Height
        };
        window.Show();
        try
        {
            window.Show(card.State());
            if (card.Repository)
                window.ShowRepo("weather", "MT-1", ChatSectionFixtures.Repository());
            window.UpdateLayout();

            var texts = window.GetVisualDescendants().OfType<TextBlock>()
                .Select(block => block.Text ?? string.Concat(block.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text) ?? []))
                .Where(text => text.Length > 0)
                .ToArray();
            foreach (var word in card.Words)
                Assert.True(texts.Any(text => text.Contains(word, StringComparison.Ordinal)), $"{card.Name}: missing '{word}'");

            var section = Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(), item =>
                item.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == card.Heading));
            Assert.True(section.IsCard);
            Assert.Equal(new Thickness(Look.SectionPadding), section.Padding);
            Assert.Equal(new Thickness(1), section.BorderThickness);
            Assert.Equal(new CornerRadius(Look.SectionRadius), section.CornerRadius);
            Assert.Equal(Look.SectionSpacing, Assert.IsType<StackPanel>(section.Child).Spacing);
            Assert.True(section.Bounds.Width > 0 && section.Bounds.Height > 0);
            if (card.Name == "chat-decision")
            {
                var decision = Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(), item =>
                    item.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "Should the forecast page show temperatures in Celsius by default?"));
                Assert.Same(section.Parent, decision.Parent);
                Assert.DoesNotContain(section.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Lead asks for your decision");
                Assert.Equal(Palette.Warn, decision.BorderBrush);
                Assert.Equal(Palette.WarnSoft, decision.Background);
            }
            foreach (var control in section.GetVisualDescendants().OfType<Control>()
                .Where(control => control is Button or ComboBox or TextBox && control.IsEffectivelyVisible))
            {
                var location = control.TranslatePoint(default, section);
                Assert.NotNull(location);
                Assert.InRange(location!.Value.X, 0, section.Bounds.Width + 1);
                Assert.InRange(location.Value.X + control.Bounds.Width, 0, section.Bounds.Width + 1);
            }

            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            // The pictures in docs change only when asked: a test run must not leave changed files in the project.
            if (Environment.GetEnvironmentVariable("PLANWHARF_CAPTURE_DOCS") != "1") directory = Path.Combine(AppContext.BaseDirectory, "docs-shots");
            Directory.CreateDirectory(directory);
            var output = Path.Combine(directory, card.Name + "-after.png");
            frame!.Save(output);
            Assert.True(new FileInfo(output).Length > 10_000, output);
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, File.ReadAllBytes(output).Take(8).ToArray());
        }
        finally
        {
            window.Close();
        }
    }
}
