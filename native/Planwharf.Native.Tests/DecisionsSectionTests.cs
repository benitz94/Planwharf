using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

// Job 78c: the Decisions open group and answered group sit in the shared section card.
// Each decision stays its own card. The words, buttons and answers stay as they were.
public class DecisionsSectionTests
{
    public DecisionsSectionTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    const string Payload = """
    {
      "openCount": 2,
      "open": [
        {
          "id": "dec-1", "projectId": "weather", "projectName": "Weather dashboard",
          "workId": "MT-1", "workTitle": "Add forecast page", "isPipeline": false,
          "text": "Cache weather data for 15 minutes?", "suggestion": "15 minutes",
          "breaks": true, "at": "2026-11-23T10:00:00Z", "answer": ""
        },
        {
          "id": "dec-2", "projectId": "notes", "projectName": "Recipe notes app",
          "workId": "pipe-99", "workTitle": "Sync pipeline", "isPipeline": true,
          "text": "Overwrite existing recipes on conflict?", "suggestion": "ask per file",
          "breaks": false, "at": "2026-11-23T10:05:00Z", "answer": ""
        }
      ],
      "answered": [
        {
          "id": "dec-old", "projectId": "weather", "projectName": "Weather dashboard",
          "workId": "MT-1", "workTitle": "Add forecast page", "isPipeline": false,
          "text": "Use Celsius or Fahrenheit by default?", "suggestion": "Celsius",
          "breaks": false, "at": "2026-11-23T09:00:00Z", "answer": "Celsius",
          "answeredAt": "2026-11-23T09:01:00Z", "answeredBy": "Decided by Grok 4.7",
          "autoReason": "Followed recommended suggestion: Celsius", "stepStarted": false
        }
      ]
    }
    """;

    static MainWindow Open(string? payload = Payload)
    {
        var window = new MainWindow("v0.2.161") { Width = 1280, Height = 1100 };
        window.Show();
        window.Show(SampleState.Working());
        if (payload != null) window.ShowDecisions(JsonNode.Parse(payload)!);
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

    static void AssertSection(SectionCard card)
    {
        Assert.True(card.IsCard);
        Assert.Same(Palette.Card, card.Background);
        Assert.Same(Palette.Line, card.BorderBrush);
        Assert.Equal(new Thickness(1), card.BorderThickness);
        Assert.Equal(new Thickness(Look.SectionPadding), card.Padding);
        Assert.Equal(new Thickness(0, 0, 0, Look.SectionGap), card.Margin);
        Assert.Equal(new CornerRadius(Look.SectionRadius), card.CornerRadius);
    }

    // A decision is Look.Card: its own border, not the group section around it.
    static IReadOnlyList<Border> DecisionCards(SectionCard group) =>
        group.GetVisualDescendants().OfType<Border>().Where(border => border is not SectionCard
            && border.Padding == new Thickness(12)
            && border.BorderThickness == new Thickness(1)
            && border.CornerRadius == new CornerRadius(14)).ToList();

    [AvaloniaFact]
    public void The_open_group_and_the_answered_group_are_section_cards()
    {
        var window = Open();
        try
        {
            var open = Group(window, "Open (2)");
            var answered = Group(window, "Answered decisions (1)");
            AssertSection(open);
            AssertSection(answered);
            Assert.Equal(2, DecisionCards(open).Count);
            Assert.Single(DecisionCards(answered));
            Assert.Contains("Cache weather data for 15 minutes?", Texts(open));
            Assert.Contains("Could break something", Texts(open));
            Assert.Contains("Suggestion: 15 minutes", Texts(open));
            Assert.Contains("Overwrite existing recipes on conflict?", Texts(open));
            Assert.Contains("Use Celsius or Fahrenheit by default?", Texts(answered));
            Assert.Contains(Texts(answered), text => text.Contains("Decided by Grok 4.7", StringComparison.Ordinal));
            Assert.Contains(Texts(answered), text => text.Contains("Followed recommended suggestion: Celsius", StringComparison.Ordinal));
            Assert.Contains("Change answer", Texts(answered));
            Assert.Equal(2, Groups(window).Count());
            AssertInside(open);
            AssertInside(answered);
        }
        finally { window.Close(); }
    }

    // The section is narrower than the old row. Text and buttons have to stay inside it.
    static void AssertInside(SectionCard group)
    {
        foreach (var control in group.GetVisualDescendants().OfType<Control>())
        {
            if (control.Bounds.Width <= 0 || !control.IsVisible) continue;
            var edge = control.TranslatePoint(new Point(control.Bounds.Width, 0), group);
            Assert.True(edge == null || edge.Value.X <= group.Bounds.Width + 1,
                $"{control.GetType().Name} ends at {edge?.X} in a card {group.Bounds.Width} wide");
        }
    }

    [AvaloniaFact]
    public void The_intro_and_the_auto_switch_stay_outside_the_groups()
    {
        var window = Open();
        try
        {
            var intro = window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "Every open decision of every project and pipeline job in one place.");
            Assert.Empty(intro.GetVisualAncestors().OfType<SectionCard>());
            var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(item => Equals(item.OnContent, "Let the lead decide new decisions"));
            Assert.Empty(toggle.GetVisualAncestors().OfType<SectionCard>());
            var yes = window.GetVisualDescendants().OfType<Button>().Where(button => button.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "Yes")).ToList();
            Assert.Equal(2, yes.Count);
            Assert.All(yes, button => Assert.Single(button.GetVisualAncestors().OfType<SectionCard>()));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void An_empty_inbox_still_shows_the_open_group_and_hides_answered()
    {
        var window = Open("""{ "openCount": 0, "open": [], "answered": [] }""");
        try
        {
            var open = Group(window, "Open (0)");
            AssertSection(open);
            Assert.Contains("No decisions waiting", Texts(open));
            Assert.Empty(DecisionCards(open));
            Assert.Single(Groups(window));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), block => (block.Text ?? "").Contains("Answered decisions", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_plain_look_keeps_the_same_words_without_a_card()
    {
        Look.SectionCards = false;
        try
        {
            var window = Open();
            try
            {
                var open = Group(window, "Open (2)");
                var answered = Group(window, "Answered decisions (1)");
                Assert.False(open.IsCard);
                Assert.False(answered.IsCard);
                Assert.Equal(new Thickness(0), open.Padding);
                Assert.Equal(new Thickness(0), open.BorderThickness);
                Assert.Equal(2, DecisionCards(open).Count);
                Assert.Single(DecisionCards(answered));
                Assert.Contains("Yes", Texts(open));
                Assert.Contains("Change answer", Texts(answered));
            }
            finally { window.Close(); }
        }
        finally { Look.SectionCards = true; }
    }

    static IEnumerable<string> Texts(Control control) =>
        control.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).Where(text => !string.IsNullOrEmpty(text))!;

    [AvaloniaFact]
    public void Decisions_has_a_fresh_before_and_after_screenshot()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "look-sections");
        Directory.CreateDirectory(dir);
        try
        {
            var before = Shoot(cards: false, Path.Combine(dir, "decisions-before.png"));
            var after = Shoot(cards: true, Path.Combine(dir, "decisions-after.png"));
            Assert.True(new FileInfo(before.Path).Length > 10_000, "before");
            Assert.True(new FileInfo(after.Path).Length > 10_000, "after");
            Assert.True(after.CardPixels > before.CardPixels + 2_000, $"card pixels before {before.CardPixels}, after {after.CardPixels}, format {after.Format}");
            Assert.NotEqual(before.Hash, after.Hash);
            Assert.Equal(before.Words, after.Words);
            Assert.Contains("Open (2)", after.Words);
            Assert.Contains("Answered decisions (1)", after.Words);
            Assert.Contains("Cache weather data for 15 minutes?", after.Words);
        }
        finally { Look.SectionCards = true; }
    }

    readonly record struct Shot(string Path, int CardPixels, ulong Hash, string Format, string[] Words);

    static Shot Shoot(bool cards, string path)
    {
        Look.SectionCards = cards;
        var window = Open();
        try
        {
            var open = Group(window, "Open (2)");
            var answered = Group(window, "Answered decisions (1)");
            Assert.Equal(cards, open.IsCard);
            Assert.Equal(cards, answered.IsCard);
            Assert.Equal(2, DecisionCards(open).Count);
            Assert.Single(DecisionCards(answered));
            var words = Texts(open).Concat(Texts(answered)).ToArray();
            var scroll = open.GetVisualAncestors().OfType<ScrollViewer>().First();
            var content = (Control)scroll.Content!;
            window.UpdateLayout();
            var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(content.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(content.Bounds.Height)));
            Assert.True(size.Height > 400, $"decisions column is only {size.Height}px tall");
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(content);
            bitmap.Save(path);
            var (pixels, hash, format) = CardPixels(bitmap);
            return new Shot(path, pixels, hash, format, words);
        }
        finally { window.Close(); }
    }

    static (int Pixels, ulong Hash, string Format) CardPixels(Bitmap frame)
    {
        var size = frame.PixelSize;
        var stride = size.Width * 4;
        var bytes = stride * size.Height;
        var buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            frame.CopyPixels(new PixelRect(0, 0, size.Width, size.Height), buffer, bytes, stride);
            var raw = new byte[bytes];
            Marshal.Copy(buffer, raw, 0, bytes);
            var card = Palette.ColorOf(Palette.Card);
            var format = frame.Format?.ToString() ?? "";
            var bgra = format.Contains("Bgra", StringComparison.OrdinalIgnoreCase) || format.Length == 0;
            var count = 0;
            ulong hash = 14695981039346656037UL;
            for (var i = 0; i < raw.Length; i += 4)
            {
                hash = (hash ^ raw[i]) * 1099511628211UL;
                hash = (hash ^ raw[i + 1]) * 1099511628211UL;
                hash = (hash ^ raw[i + 2]) * 1099511628211UL;
                var r = bgra ? raw[i + 2] : raw[i];
                var g = raw[i + 1];
                var b = bgra ? raw[i] : raw[i + 2];
                if (r == card.R && g == card.G && b == card.B) count++;
            }
            return (count, hash, format + " " + size.Width + "x" + size.Height);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [Fact]
    public void The_saved_Decisions_pictures_are_a_before_and_an_after()
    {
        var dir = Path.Combine(LookSectionTests.RepoRoot(), "docs", "design", "new-look", "sections");
        var png = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        var before = File.ReadAllBytes(Path.Combine(dir, "decisions-before.png"));
        var after = File.ReadAllBytes(Path.Combine(dir, "decisions-after.png"));
        Assert.True(before.Length > 10_000 && after.Length > 10_000);
        Assert.Equal(png, before.Take(8).ToArray());
        Assert.Equal(png, after.Take(8).ToArray());
        Assert.False(before.AsSpan().SequenceEqual(after));
    }
}
