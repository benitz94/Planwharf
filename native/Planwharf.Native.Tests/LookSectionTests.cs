using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

public class LookSectionTests
{
    public LookSectionTests() => Look.SectionCards = true;

    static IEnumerable<TextBlock> Texts(Control control)
    {
        if (control is TextBlock block) yield return block;
        if (control is Panel panel)
            foreach (var child in panel.Children.OfType<Control>())
                foreach (var text in Texts(child)) yield return text;
        if (control is Decorator decorator && decorator.Child is Control body)
            foreach (var text in Texts(body)) yield return text;
    }

    static bool IsExplanation(TextBlock block) => block.FontSize == 14 && ReferenceEquals(block.Foreground, Palette.Muted);

    [AvaloniaFact]
    public void A_section_is_a_card_with_its_title_and_one_explanation()
    {
        var section = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Team", "Who works on this project.");
        Assert.True(section.IsCard);
        Assert.Equal(new Thickness(Look.SectionPadding), section.Padding);
        Assert.Equal(new Thickness(1), section.BorderThickness);
        Assert.Equal(new CornerRadius(Look.SectionRadius), section.CornerRadius);
        Assert.Equal(new Thickness(0, 0, 0, Look.SectionGap), section.Margin);
        Assert.Same(Palette.Card, section.Background);
        Assert.Same(Palette.Line, section.BorderBrush);
        var texts = Texts(section).Select(block => block.Text).ToList();
        Assert.Contains("Team", texts);
        Assert.Contains("Who works on this project.", texts);
        Assert.Equal(1, Texts(section).Count(IsExplanation));
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("")]
    public void A_missing_explanation_adds_no_explanation_line(string? explain)
    {
        var section = Look.Section("file", Palette.Build, Palette.BuildSoft, "Files", explain);
        Assert.Contains("Files", Texts(section).Select(block => block.Text));
        Assert.DoesNotContain(Texts(section), IsExplanation);
    }

    [AvaloniaFact]
    public void Callers_still_add_the_section_contents()
    {
        var section = Look.Section("progress", Palette.Build, Palette.BuildSoft, "Steps");
        section.Children.Add(new TextBlock { Text = "Opus built the page" });
        Assert.Contains("Opus built the page", Texts(section).Select(block => block.Text));
        Assert.Contains("Steps", Texts(section).Select(block => block.Text));
    }

    [AvaloniaFact]
    public void Two_sections_share_padding_border_and_gap()
    {
        var first = Look.Section("lead", Palette.Lead, Palette.LeadSoft, "Lead", "Talks with you.");
        var second = Look.Section("usage", Palette.Accent, Palette.AccentSoft, "Quota");
        Assert.Equal(first.Padding, second.Padding);
        Assert.Equal(first.BorderThickness, second.BorderThickness);
        Assert.Equal(first.CornerRadius, second.CornerRadius);
        Assert.Equal(first.Margin, second.Margin);
        Assert.Same(first.Background, second.Background);
    }

    [AvaloniaFact]
    public void The_plain_look_is_only_for_the_before_screenshot()
    {
        var built = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Team", "Already open.");
        Look.SectionCards = false;
        try
        {
            Assert.True(built.IsCard);
            Assert.Equal(new Thickness(1), built.BorderThickness);
            var plain = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Team", "Already open.");
            Assert.False(plain.IsCard);
            Assert.Equal(new Thickness(0), plain.BorderThickness);
            Assert.Equal(new Thickness(0), plain.Padding);
            Assert.Equal(new Thickness(0, 0, 0, Look.PlainSectionGap), plain.Margin);
            Assert.Contains("Already open.", Texts(plain).Select(block => block.Text));
        }
        finally { Look.SectionCards = true; }
    }

    [AvaloniaFact]
    public void Sections_built_one_after_another_are_all_cards()
    {
        var cards = Enumerable.Range(0, 8).Select(i => Look.Section("team", Palette.Accent, Palette.AccentSoft, "Part " + i, i % 2 == 0 ? "One line." : null)).ToList();
        Assert.All(cards, card => Assert.True(card.IsCard));
        Assert.All(cards, card => Assert.Equal(new Thickness(Look.SectionPadding), card.Padding));
    }

    [Fact]
    public void The_sheet_splits_the_job_into_four_parts()
    {
        var root = RepoRoot();
        var sheet = File.ReadAllText(Path.Combine(root, "native", "porting", "jobs", "78-look-sections.md"));
        foreach (var part in new[] { "78a", "78b", "78c", "78d", "Look.Section", "SectionCards" })
            Assert.Contains(part, sheet);
        var plan = File.ReadAllText(Path.Combine(root, "docs", "NEXT-WORK.md"));
        Assert.Contains("Done (#319)", plan);
        Assert.Contains("feat/look-sections-settings", plan);
        Assert.Contains("feat/look-sections-decisions", plan);
        Assert.Contains("feat/look-sections-chat", plan);
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docs", "NEXT-WORK.md"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not find the project folder from the test output.");
    }
}

public class LookSectionShotTests
{
    const string Pulls = """
    { "ok": true, "state": "open", "author": "all", "more": false,
      "summary": { "merged": 4, "medianMergeMs": 172800000, "neededFix": 1, "failedChecks": [ { "name": "build", "count": 3 } ] },
      "items": [ { "number": 12, "title": "Add the chart", "branch": "feat/chart", "state": "open",
        "openedAt": "2026-11-20T09:00:00Z", "updatedAt": "2026-11-21T08:00:00Z", "byPlanwharf": true,
        "checks": [ { "name": "build", "state": "red" } ] } ] }
    """;

    static readonly (string Panel, string Title)[] Panels =
    [
        ("team", "Lead"),
        ("progress", "Now"),
        ("usage", "Quota left"),
        ("files", "Not yet saved in Git"),
        ("pulls", "Last 30 days"),
    ];

    [AvaloniaFact]
    public void Each_panel_has_a_before_and_an_after_screenshot()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "look-sections");
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var (panel, title) in Panels)
            {
                var before = Shoot(panel, title, cards: false, dir);
                var after = Shoot(panel, title, cards: true, dir);
                Assert.True(new FileInfo(before.Path).Length > 10_000, panel + " before");
                Assert.True(new FileInfo(after.Path).Length > 10_000, panel + " after");
                Assert.True(after.CardPixels > before.CardPixels + 2_000, $"{panel}: card pixels before {before.CardPixels}, after {after.CardPixels}, format {after.Format}");
                Assert.NotEqual(before.SideHash, after.SideHash);
                Assert.True(before.Sections > 0 && after.Sections > 0, panel);
            }
        }
        finally { Look.SectionCards = true; }
    }

    readonly record struct Shot(string Path, int CardPixels, int Sections, ulong SideHash, string Format);

    static Shot Shoot(string panel, string title, bool cards, string dir)
    {
        Look.SectionCards = cards;
        var window = new MainWindow("v0.2.161") { Width = 1360, Height = 1000 };
        window.Show();
        try
        {
            var state = SampleState.Working();
            state["plans"] = JsonNode.Parse("""[ { "id": "max", "label": "Claude Max", "readable": true, "leftPct": 71, "windows": [ { "name": "5-hour", "leftPct": 71 }, { "name": "weekly", "leftPct": 18 } ] }, { "id": "grok", "label": "SuperGrok", "readable": false, "reason": "Grok does not report quota." } ]""");
            state["aiUsage"]!["workers"] = JsonNode.Parse("""[ { "model": "Opus 5.5", "calls": 2, "durationMs": 540000, "outputTokens": 21400 } ]""");
            window.Show(state);
            window.ShowRepo("weather", "MT-1", JsonNode.Parse("""{ "local": { "exists": true, "git": true, "branch": "main", "changes": [" M src/forecast.js", "?? src/forecast.test.js"] } }""")!);
            window.OpenSide(panel);
            if (panel == "pulls") window.ShowPullRequests(JsonNode.Parse(Pulls)!);
            window.UpdateLayout();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToList();
            Assert.Contains(title, texts);
            var sections = window.GetVisualDescendants().OfType<SectionCard>().ToList();
            Assert.NotEmpty(sections);
            Assert.All(sections, section =>
            {
                Assert.Equal(cards, section.IsCard);
                Assert.Equal(cards ? new Thickness(1) : new Thickness(0), section.BorderThickness);
                Assert.Equal(cards ? new Thickness(Look.SectionPadding) : new Thickness(0), section.Padding);
            });
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var name = $"{panel}-{(cards ? "after" : "before")}.png";
            var path = Path.Combine(dir, name);
            frame!.Save(path);
            var (pixels, hash, format) = SideCardPixels(frame);
            return new Shot(path, pixels, sections.Count, hash, format);
        }
        finally { window.Close(); }
    }

    static (int Pixels, ulong Hash, string Format) SideCardPixels(Bitmap frame)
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
            var side = Math.Max(1, size.Width * 380 / 1360);
            var x0 = size.Width - side;
            var count = 0;
            ulong hash = 14695981039346656037UL;
            for (var y = 0; y < size.Height; y++)
            {
                var row = y * stride;
                for (var x = x0; x < size.Width; x++)
                {
                    var i = row + x * 4;
                    hash = (hash ^ raw[i]) * 1099511628211UL;
                    hash = (hash ^ raw[i + 1]) * 1099511628211UL;
                    hash = (hash ^ raw[i + 2]) * 1099511628211UL;
                    var r = bgra ? raw[i + 2] : raw[i];
                    var g = raw[i + 1];
                    var b = bgra ? raw[i] : raw[i + 2];
                    if (r == card.R && g == card.G && b == card.B) count++;
                }
            }
            return (count, hash, format + " " + size.Width + "x" + size.Height);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
