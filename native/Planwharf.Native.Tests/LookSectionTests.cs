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
    public LookSectionTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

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

    [AvaloniaFact]
    public void The_card_uses_the_stated_sizes_and_the_dark_colour()
    {
        Assert.True(Palette.Dark);
        Assert.Equal(Color.Parse("#1d1a28"), Palette.ColorOf(Palette.Card));
        var section = Look.Section("usage", Palette.Accent, Palette.AccentSoft, "Quota", "One sentence.");
        Assert.Equal(16, Look.SectionPadding);
        Assert.Equal(8, Look.SectionSpacing);
        Assert.Equal(16, Look.SectionGap);
        Assert.Equal(8, Look.SectionRadius);
        Assert.Equal(new Thickness(16), section.Padding);
        Assert.Equal(new Thickness(1), section.BorderThickness);
        Assert.Equal(new CornerRadius(8), section.CornerRadius);
        Assert.Equal(new Thickness(0, 0, 0, 16), section.Margin);
        Assert.Same(Palette.Line, section.BorderBrush);
        var body = Assert.IsType<StackPanel>(section.Child);
        Assert.Equal(8, body.Spacing);
        var explanation = Assert.Single(Texts(section), IsExplanation);
        Assert.Equal("One sentence.", explanation.Text);
        Assert.Equal(TextWrapping.Wrap, explanation.TextWrapping);
        Assert.Equal(FontWeight.Normal, explanation.FontWeight);
        Assert.Equal(14, explanation.FontSize);
    }

    [AvaloniaTheory]
    [InlineData(" ")]
    [InlineData("   ")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\t")]
    [InlineData(" \n\t ")]
    public void A_blank_explanation_adds_no_explanation_line(string explain)
    {
        var section = Look.Section("file", Palette.Build, Palette.BuildSoft, "Files", explain);
        Assert.Contains("Files", Texts(section).Select(block => block.Text));
        Assert.DoesNotContain(Texts(section), IsExplanation);
        Assert.Equal(new Thickness(16), section.Padding);
    }

    [AvaloniaFact]
    public void Spaces_around_a_sentence_stay_in_the_one_explanation()
    {
        var section = Look.Section("lead", Palette.Lead, Palette.LeadSoft, "Lead", "  Talks with you.  ");
        var explanation = Assert.Single(Texts(section), IsExplanation);
        Assert.Equal("  Talks with you.  ", explanation.Text);
        Assert.Equal(FontWeight.Normal, explanation.FontWeight);
    }

    [AvaloniaFact]
    public void A_line_break_stays_inside_the_one_explanation_block()
    {
        var section = Look.Section("lead", Palette.Lead, Palette.LeadSoft, "Lead", "Talks with you.\nPicks who does what.");
        var explanation = Assert.Single(Texts(section), IsExplanation);
        Assert.Equal("Talks with you.\nPicks who does what.", explanation.Text);
        Assert.NotEqual(FontWeight.Bold, explanation.FontWeight);
    }

    [AvaloniaFact]
    public void Added_contents_stay_after_the_title_and_the_explanation()
    {
        var section = Look.Section("file", Palette.Build, Palette.BuildSoft, "Files", "Changed files.");
        section.Children.Add(new TextBlock { Text = "src/forecast.js" });
        Assert.Equal(new[] { "Files", "Changed files.", "src/forecast.js" }, Texts(section).Select(block => block.Text).ToArray());
        Assert.Equal(8, Assert.IsType<StackPanel>(section.Child).Spacing);
    }

    [AvaloniaFact]
    public void Adding_a_row_after_the_flag_changes_keeps_the_card_that_was_built()
    {
        var built = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Team", "Already open.");
        Look.SectionCards = false;
        try
        {
            built.Children.Add(new TextBlock { Text = "added later" });
            Assert.True(built.IsCard);
            Assert.Equal(new Thickness(16), built.Padding);
            Assert.Equal(new Thickness(1), built.BorderThickness);
            Assert.Equal(new[] { "Team", "Already open.", "added later" }, Texts(built).Select(block => block.Text).ToArray());
            var plain = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Next");
            plain.Children.Add(new TextBlock { Text = "plain row" });
            Assert.False(plain.IsCard);
            Assert.Equal(new Thickness(0), plain.Padding);
            Assert.Contains("plain row", Texts(plain).Select(block => block.Text));
        }
        finally { Look.SectionCards = true; }
    }

    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("not-a-real-icon")]
    public void An_unknown_icon_still_builds_a_card_the_caller_can_fill(string icon)
    {
        var section = Look.Section(icon, Palette.Build, Palette.BuildSoft, "Files", "Kept.");
        Assert.True(section.IsCard);
        section.Children.Add(new TextBlock { Text = "src/a.js" });
        Assert.Equal(new[] { "Files", "Kept.", "src/a.js" }, Texts(section).Select(block => block.Text).ToArray());
        Assert.True(Look.SectionCards);
    }

    [AvaloniaFact]
    public void A_missing_icon_name_fails_once_and_the_next_section_still_builds()
    {
        Assert.True(Look.SectionCards);
        Assert.ThrowsAny<Exception>(() => Look.Section(null!, Palette.Accent, Palette.AccentSoft, "Team", "Still here."));
        Assert.True(Look.SectionCards);
        var section = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Team", "Still here.");
        Assert.True(section.IsCard);
        Assert.Equal(new Thickness(16), section.Padding);
        Assert.Contains("Still here.", Texts(section).Select(block => block.Text));
    }

    [AvaloniaFact]
    public void Missing_colours_still_build_a_card()
    {
        var section = Look.Section("team", null!, null!, "Team", "Ok.");
        Assert.True(section.IsCard);
        Assert.Same(Palette.Card, section.Background);
        Assert.Same(Palette.Line, section.BorderBrush);
        Assert.Contains("Ok.", Texts(section).Select(block => block.Text));
    }

    [AvaloniaFact]
    public void A_missing_title_still_builds_a_card()
    {
        var section = Look.Section("team", Palette.Accent, Palette.AccentSoft, null!);
        Assert.True(section.IsCard);
        Assert.DoesNotContain(Texts(section), IsExplanation);
        section.Children.Add(new TextBlock { Text = "row" });
        Assert.Contains("row", Texts(section).Select(block => block.Text));
    }

    [AvaloniaFact]
    public void A_rejected_row_leaves_the_title_and_the_explanation()
    {
        var section = Look.Section("progress", Palette.Build, Palette.BuildSoft, "Steps", "What is running.");
        Assert.ThrowsAny<Exception>(() => section.Children.Add(null!));
        Assert.Equal(new[] { "Steps", "What is running." }, Texts(section).Select(block => block.Text).ToArray());
        Assert.Equal(new Thickness(16), section.Padding);
        section.Children.Add(new TextBlock { Text = "Build the page" });
        Assert.Contains("Build the page", Texts(section).Select(block => block.Text));
    }

    [AvaloniaFact]
    public void Two_cards_keep_a_16_pixel_gap_between_their_edges()
    {
        var first = Look.Section("team", Palette.Accent, Palette.AccentSoft, "One", "First.");
        var second = Look.Section("usage", Palette.Accent, Palette.AccentSoft, "Two");
        var window = new Window { Width = 360, Height = 500, Content = new StackPanel { Width = 320, Children = { first, second } } };
        window.Show();
        try
        {
            window.UpdateLayout();
            Assert.InRange(second.Bounds.Top - first.Bounds.Bottom, 15.5, 16.5);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_explanation_wraps_when_the_panel_is_narrow()
    {
        var section = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Team", "Who works on this project when the side panel is too narrow for one line.");
        var window = new Window { Width = 180, Height = 320, Content = section };
        window.Show();
        try
        {
            window.UpdateLayout();
            var explanation = Assert.Single(Texts(section), IsExplanation);
            Assert.Equal(TextWrapping.Wrap, explanation.TextWrapping);
            Assert.True(explanation.Bounds.Height > explanation.FontSize * 1.5, $"height {explanation.Bounds.Height}");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Sections_stay_consistent_when_the_flag_flips_while_they_are_built()
    {
        var held = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Held", "Stays a card.");
        var stop = 0;
        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var threads = Enumerable.Range(0, 4).Select(n => new Thread(() =>
        {
            try
            {
                var spin = n;
                while (Volatile.Read(ref stop) == 0)
                    Look.SectionCards = spin++ % 2 == 0;
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToList();
        var built = new List<SectionCard>();
        try
        {
            foreach (var thread in threads) thread.Start();
            for (var i = 0; i < 40; i++)
                built.Add(Look.Section("team", Palette.Accent, Palette.AccentSoft, "Part " + i, i % 2 == 0 ? null : "Line " + i));
        }
        finally
        {
            Volatile.Write(ref stop, 1);
            foreach (var thread in threads) Assert.True(thread.Join(TimeSpan.FromSeconds(5)), "flag thread");
            Look.SectionCards = true;
        }
        Assert.Empty(errors);
        Assert.Equal(40, built.Count);
        Assert.True(held.IsCard);
        Assert.Equal(new Thickness(16), held.Padding);
        Assert.Equal(new Thickness(1), held.BorderThickness);
        Assert.All(built, AssertConsistent);
        var recovered = Look.Section("usage", Palette.Accent, Palette.AccentSoft, "After", "Back.");
        Assert.True(recovered.IsCard);
        Assert.Equal(new Thickness(16), recovered.Padding);
    }

    [AvaloniaFact]
    public void A_card_keeps_its_colours_when_the_theme_changes()
    {
        Palette.Apply(true, null);
        var held = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Team", "Already open.");
        var darkCard = held.Background;
        var darkLine = held.BorderBrush;
        Assert.Equal(Color.Parse("#1d1a28"), Palette.ColorOf(darkCard!));
        Palette.Apply(false, null);
        try
        {
            Assert.Same(darkCard, held.Background);
            Assert.Same(darkLine, held.BorderBrush);
            Assert.True(held.IsCard);
            Assert.Equal(new Thickness(16), held.Padding);
            Assert.Contains("Already open.", Texts(held).Select(block => block.Text));
            var fresh = Look.Section("team", Palette.Accent, Palette.AccentSoft, "Team", "In the light.");
            Assert.True(fresh.IsCard);
            Assert.Equal(Color.Parse("#ffffff"), Palette.ColorOf(fresh.Background!));
            Assert.Equal(new Thickness(16), fresh.Padding);
            Assert.Equal(new Thickness(1), fresh.BorderThickness);
            Assert.Contains("In the light.", Texts(fresh).Select(block => block.Text));
        }
        finally { Palette.Apply(true, null); }
    }

    [AvaloniaTheory]
    [InlineData(1, 2)]
    [InlineData(0, 3)]
    [InlineData(4, 4)]
    public void Each_step_of_a_work_is_one_block_filled_when_done(int done, int total)
    {
        var blocks = Assert.IsType<Grid>(Look.Cargo(done, total)).Children.OfType<Border>().ToList();
        Assert.Equal(total, blocks.Count);
        Assert.Equal(done, blocks.Count(block => ReferenceEquals(block.Background, Palette.Accent)));
    }

    [AvaloniaFact]
    public void A_work_with_no_steps_or_with_very_many_keeps_the_bar()
    {
        Assert.IsNotType<Grid>(Look.Cargo(0, 0));
        Assert.IsNotType<Grid>(Look.Cargo(3, 40));
    }

    // A letter the bundled font lacks would come from whatever the computer has, or show as an empty box.
    [AvaloniaTheory]
    [InlineData(FontWeight.Normal)]
    [InlineData(FontWeight.SemiBold)]
    [InlineData(FontWeight.Bold)]
    public void The_letters_of_the_app_are_bundled_with_it(FontWeight weight)
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(Look.Type, FontStyle.Normal, weight), out var letters));
        Assert.StartsWith("Barlow", letters.FamilyName, StringComparison.Ordinal);
        foreach (var letter in "Aaz09àèéìòùç°€…–−’·") Assert.True(letters.TryGetGlyph(letter, out _), letter.ToString());
    }

    static void AssertConsistent(SectionCard card)
    {
        if (card.IsCard)
        {
            Assert.Equal(new Thickness(16), card.Padding);
            Assert.Equal(new Thickness(1), card.BorderThickness);
            Assert.Equal(new CornerRadius(8), card.CornerRadius);
            Assert.Equal(new Thickness(0, 0, 0, 16), card.Margin);
            Assert.Same(Palette.Card, card.Background);
            Assert.Same(Palette.Line, card.BorderBrush);
        }
        else
        {
            Assert.Equal(new Thickness(0), card.Padding);
            Assert.Equal(new Thickness(0), card.BorderThickness);
            Assert.Equal(new Thickness(0, 0, 0, 14), card.Margin);
            Assert.Same(Brushes.Transparent, card.Background);
            Assert.Same(Brushes.Transparent, card.BorderBrush);
        }
    }

    [Fact]
    public void The_saved_panel_pictures_are_a_before_and_an_after_for_each_panel()
    {
        var dir = Path.Combine(RepoRoot(), "docs", "design", "new-look", "sections");
        var png = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        foreach (var panel in new[] { "team", "progress", "usage", "files", "pulls" })
        {
            var before = File.ReadAllBytes(Path.Combine(dir, panel + "-before.png"));
            var after = File.ReadAllBytes(Path.Combine(dir, panel + "-after.png"));
            Assert.True(before.Length > 10_000 && after.Length > 10_000, panel);
            Assert.Equal(png, before.Take(8).ToArray());
            Assert.Equal(png, after.Take(8).ToArray());
            Assert.False(before.AsSpan().SequenceEqual(after), panel);
        }
    }

    internal static string RepoRoot()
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
        Palette.Apply(true, null);
        var dir = Path.Combine(AppContext.BaseDirectory, "look-sections");
        var copies = Path.Combine(LookSectionTests.RepoRoot(), "docs", "design", "new-look", "sections");
        var written = Directory.GetFiles(copies, "*.png").ToDictionary(path => path, File.GetLastWriteTimeUtc);
        Directory.CreateDirectory(dir);
        Assert.NotEqual(Path.GetFullPath(copies), Path.GetFullPath(dir));
        try
        {
            foreach (var (panel, title) in Panels)
            {
                var before = Shoot(panel, title, cards: false, dir);
                var after = Shoot(panel, title, cards: true, dir);
                Assert.True(new FileInfo(before.Path).Length > 10_000, panel + " before");
                Assert.True(new FileInfo(after.Path).Length > 10_000, panel + " after");
                Assert.True(Math.Abs(after.CardPixels - before.CardPixels) < 2_000, $"{panel}: card pixels before {before.CardPixels}, after {after.CardPixels}, format {after.Format}");
                Assert.NotEqual(before.SideHash, after.SideHash);
                Assert.True(before.Sections > 0 && after.Sections > 0, panel);
                Assert.Equal(before.Words, after.Words);
            }
        }
        finally { Look.SectionCards = true; Palette.Apply(true, null); }
        foreach (var (path, at) in written)
            Assert.Equal(at, File.GetLastWriteTimeUtc(path));
    }

    readonly record struct Shot(string Path, int CardPixels, int Sections, ulong SideHash, string Format, string[] Words);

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
            var sections = window.GetVisualDescendants().OfType<SectionCard>()
                .Where(section => WordsOf(section).Contains(title))
                .ToList();
            Assert.NotEmpty(sections);
            Assert.All(sections, section =>
            {
                Assert.Equal(cards, section.IsCard);
                if (cards) { PanelSection.AssertLook(section); return; }
                Assert.Equal(new Thickness(0), section.BorderThickness);
                Assert.Equal(new Thickness(0), section.Padding);
            });
            if (panel == "pulls")
            {
                Assert.Single(sections);
                Assert.Contains("Last 30 days", WordsOf(sections[0]));
                var chart = window.GetVisualDescendants().OfType<TextBlock>().Single(block => (block.Text ?? "").Contains("Add the chart", StringComparison.Ordinal));
                Assert.Empty(chart.GetVisualAncestors().OfType<SectionCard>());
                var open = window.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "Open");
                Assert.Empty(open.GetVisualAncestors().OfType<SectionCard>());
            }
            var words = sections.SelectMany(WordsOf).ToArray();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var name = $"{panel}-{(cards ? "after" : "before")}.png";
            var path = Path.Combine(dir, name);
            frame!.Save(path);
            var (pixels, hash, format) = SideCardPixels(frame);
            return new Shot(path, pixels, sections.Count, hash, format, words);
        }
        finally { window.Close(); }
    }

    static IEnumerable<string> WordsOf(Control control)
    {
        foreach (var block in control.GetVisualDescendants().OfType<TextBlock>())
        {
            if (!string.IsNullOrEmpty(block.Text)) yield return block.Text;
            else if (block.Inlines is { Count: > 0 })
            {
                var text = string.Concat(block.Inlines.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text));
                if (text.Length > 0) yield return text;
            }
        }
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
