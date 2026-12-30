using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

// Job 78b: every Settings block except Phone sits in job 78a's shared section card.
public class SettingsSectionTests
{
    public SettingsSectionTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    static MainWindow Open(JsonNode? autoSwitch = null, JsonNode? programs = null, JsonNode? updates = null, JsonNode? phone = null, JsonNode? applicationSettings = null, Action<JsonNode>? prepare = null)
    {
        var window = new MainWindow("v0.2.161") { Width = 1280, Height = 1100 };
        window.Show();
        var state = SampleState.Working();
        prepare?.Invoke(state);
        window.Show(state);
        window.OpenSide("settings");
        window.ShowSettings(autoSwitch ?? new JsonObject(), programs ?? new JsonArray(), updates ?? new JsonObject(), phone ?? new JsonObject(), applicationSettings);
        window.UpdateLayout();
        return window;
    }

    static SectionCard Card(MainWindow window, string title) =>
        Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(), card => Describe(card.Children[0]).First() == title);

    // What each part of the card says, top to bottom.
    static IEnumerable<string> Describe(Control control) => control switch
    {
        TextBlock block => [block.Text ?? ""],
        ToggleSwitch toggle => [$"switch: {toggle.OnContent}"],
        ToggleButton chip => Describe((Control)chip.Content!).Select(text => "chip: " + text),
        TextBox box => [$"box: {box.Watermark}"],
        NumericUpDown number => [$"number: {number.Value?.ToString(System.Globalization.CultureInfo.InvariantCulture)}"],
        Button button => button.Content is Control content
            ? Describe(content).Select(text => "button: " + text)
            : [$"button: {button.Content}"],
        Panel panel => panel.Children.OfType<Control>().SelectMany(Describe),
        Border border when border.Child is Control child => Describe(child),
        _ => [],
    };

    static string[] Contents(SectionCard card) => card.Children.SelectMany(Describe).ToArray();

    static void AssertCard(SectionCard card)
    {
        // Updates stand out with a box in the main colour (owner, 19 December 2026); every other section has a line above.
        if (Describe(card.Children[0]).First() != "Updates") { PanelSection.AssertLook(card); return; }
        Assert.True(card.IsCard);
        Assert.Same(Palette.Card, card.Background);
        Assert.Same(Palette.Accent, card.BorderBrush);
        Assert.Equal(new Thickness(2), card.BorderThickness);
        Assert.Equal(new Thickness(16), card.Padding);
        Assert.Equal(new Thickness(0, 0, 0, 16), card.Margin);
        Assert.Equal(new CornerRadius(Look.SectionRadius), card.CornerRadius);
    }

    static string FolderWatermark(bool website) => OperatingSystem.IsWindows()
        ? (website ? @"box: C:\Projects\my-website" : @"box: C:\Projects")
        : (website ? "box: ~/Projects/my-website" : "box: ~/Projects");

    static string[] ThisProject =>
    [
        "This project",
        "Folder on your computer for Weather dashboard.",
        FolderWatermark(website: true),
        "button: Browse…",
        "GitHub repository (optional)",
        "box: https://github.com/you/my-website",
        "button: Save",
    ];

    static string[] NewProjects =>
    [
        "New projects",
        "Default folder for new projects. When you leave the folder empty on a new project, Planwharf creates it here.",
        FolderWatermark(website: false),
        "button: Browse…",
        "button: Save",
        "switch: Keep the work plan in git",
    ];

    [AvaloniaFact]
    public void This_project_and_New_projects_are_section_cards()
    {
        var window = Open();
        try
        {
            var project = Card(window, "This project");
            var projects = Card(window, "New projects");
            AssertCard(project);
            AssertCard(projects);
            Assert.Equal(ThisProject, Contents(project));
            Assert.Equal(NewProjects, Contents(projects));
            // The title is not repeated outside its card.
            Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "This project");
            Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "New projects");
        }
        finally { window.Close(); }
    }

    static string[] LookContents(bool dark) =>
    [
        "Look",
        "Alerts when work is done or needs you",
        "switch: Notification",
        "switch: Flash",
        "switch: Sound",
        "chip: Light",
        "chip: Dark",
        "Text size", "chip: Small", "chip: Normal size", "chip: Large", "chip: Very large",
        "Ctrl with + or − does the same, and Ctrl with 0 goes back. To make a column wider or narrower, drag its edge with the mouse.",
        "Main colour",
        "chip: Green", "chip: Blue", "chip: Purple", "chip: Teal", "chip: Orange", "chip: Pink", "chip: Red", "chip: Gold",
        .. dark ? new[] { "Text colour", "chip: White", "chip: Silver", "chip: Cream", "chip: Yellow", "chip: Amber", "chip: Peach", "chip: Coral", "chip: Pink", "chip: Lavender", "chip: Sky", "chip: Turquoise", "chip: Mint", "chip: Lime" } : [],
    ];

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Look_is_one_section_card_and_keeps_the_dark_text_colours(bool dark)
    {
        Palette.Apply(dark, null);
        var window = Open();
        try
        {
            var card = Card(window, "Look");
            AssertCard(card);
            Assert.Equal(LookContents(dark), Contents(card));
            Assert.Equal(dark, Contents(card).Contains("Text colour"));
        }
        finally { window.Close(); Palette.Apply(true, null); }
    }

    static readonly string[] Tools =
    [
        "Tools",
        "switch: MCP servers",
        "Lets models use external MCP tools configured on your machine.",
        "switch: Browser",
        "Allows models to open and inspect web pages in Chrome.",
        "switch: Hooks",
        "Runs custom commands before or after a model acts.",
        "switch: Memory",
        "Keeps notes between sessions so models remember past context.",
    ];

    static readonly string[] Approvals =
    [
        "Approvals",
        "Choose whether the lead asks for your approval before starting work.",
        "switch: Let the lead start approved work by itself",
        "switch: Let the lead decide new decisions by default",
    ];

    static readonly string[] Quit =
    [
        "Quit",
        "Unfinished work is saved and can be resumed next time.",
        "button: Quit Planwharf",
        "Planwharf v0.2.161, native app.",
    ];

    static string[] UpdatesAvailable =>
    [
        "Updates",
        "Planwharf 0.2.200 is available (you have 0.2.161).",
        "button: Update now",
        "button: Check again",
        "button: Release page",
    ];

    static JsonNode AvailableUpdates() => JsonNode.Parse("""
        { "state": "current", "available": true, "currentVersion": "0.2.161", "latestVersion": "0.2.200", "releaseUrl": "https://github.com/sample/planwharf/releases" }
        """)!;

    [AvaloniaFact]
    public void Tools_Approvals_Updates_and_Quit_keep_their_contents_in_one_card_each()
    {
        var window = Open(updates: AvailableUpdates());
        try
        {
            foreach (var (title, expected) in new[] { ("Tools", Tools), ("Approvals", Approvals), ("Updates", UpdatesAvailable), ("Quit", Quit) })
            {
                var card = Card(window, title);
                AssertCard(card);
                Assert.Equal(expected, Contents(card));
                if (title == "Approvals")
                {
                    var approvalsFold = card.GetVisualAncestors().First(control => control.GetType().Name == "FoldBox");
                    approvalsFold.GetType().GetProperty("IsExpanded")!.SetValue(approvalsFold, true);
                    window.UpdateLayout();
                    var labels = card.GetVisualDescendants().OfType<TextBlock>().Where(block => (block.Text ?? "").StartsWith("Let the lead")).ToList();
                    Assert.Equal(4, labels.Count); // each switch shows the on label and the off label
                    foreach (var block in labels)
                    {
                        var end = block.TranslatePoint(new Point(block.Bounds.Width, block.Bounds.Height), card)!.Value;
                        Assert.True(end.X <= card.Bounds.Width - 1, $"{block.Text} ends at {end.X}, card is {card.Bounds.Width}");
                        Assert.True(end.Y <= card.Bounds.Height + .5, $"{block.Text} ends at {end.Y}, card is {card.Bounds.Height}");
                    }
                }
                Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == title);
            }
            // The advanced fold stays a fold. Its blocks are cards inside it.
            var advanced = window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "Advanced settings");
            Assert.Empty(advanced.GetVisualAncestors().OfType<SectionCard>());
            var fold = advanced.GetVisualAncestors().First(control => control.GetType().Name == "FoldBox");
            Assert.Contains(Card(window, "Tools"), fold.GetVisualDescendants().OfType<SectionCard>());
            Assert.Contains(Card(window, "Approvals"), fold.GetVisualDescendants().OfType<SectionCard>());
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Model_switch_stays_in_its_card_and_hides_the_limits_when_it_is_off(bool enabled)
    {
        var window = Open(autoSwitch: JsonNode.Parse($$"""{ "enabled": {{(enabled ? "true" : "false")}}, "fiveHourPercent": 25, "weeklyPercent": 15 }"""));
        try
        {
            var card = Card(window, "Model switch");
            AssertCard(card);
            var expected = new List<string>
            {
                "Model switch",
                "Switches to another model automatically when quota runs low.",
                "switch: Switch model automatically",
            };
            if (enabled) expected.AddRange(["5 hours", "number: 25", "Week", "number: 15", "% left", "button: Save"]);
            Assert.Equal(expected, Contents(card));
            Assert.Equal(enabled, card.GetVisualDescendants().OfType<NumericUpDown>().Any());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_saved_GitHub_link_stays_inside_This_project()
    {
        var window = Open(prepare: state => state["projects"]![0]!["github"] = "https://github.com/sample/weather");
        try
        {
            var card = Card(window, "This project");
            Assert.Equal([.. ThisProject, "button: Open on GitHub"], Contents(card));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Project_blocks_stay_absent_when_no_project_is_open()
    {
        var window = Open(prepare: state => state["projects"] = new JsonArray());
        try
        {
            var titles = window.GetVisualDescendants().OfType<SectionCard>().Select(card => Describe(card.Children[0]).First()).ToArray();
            Assert.DoesNotContain("This project", titles);
            Assert.DoesNotContain("Tools", titles);
            Assert.DoesNotContain("Start over", titles);
            Assert.DoesNotContain("Remove project", titles);
            Assert.Contains("New projects", titles);
            Assert.Contains("Quit", titles);
            Assert.Contains("Approvals", titles);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Skills_stay_in_their_card_when_a_program_has_some()
    {
        var programs = JsonNode.Parse("""
            [ { "cli": "claude", "label": "Claude Code", "skillsFolder": "/home/sample/.claude/skills", "instructions": "/home/sample/.claude/CLAUDE.md", "settingsExist": true,
                "skills": [ { "name": "release-notes", "description": "Writes release notes from the git log.", "source": "yours" } ] } ]
            """);
        var window = Open(programs: programs);
        try
        {
            var contents = Contents(Card(window, "Skills and instructions"));
            Assert.Equal(
            [
                "Skills and instructions",
                "Skills are instructions a model reads when it needs them. The team uses the ones you have in each program. Add or change them there; Planwharf only shows and opens them.",
            ], contents.Take(2).ToArray());
            Assert.Contains("button: Claude Code (1 skill)", contents);
            Assert.Contains("release-notes", contents);
            Assert.Contains("Writes release notes from the git log.", contents);
            Assert.Contains("button: Open skills folder", contents);
            Assert.Contains("button: Edit instructions", contents);
            Assert.Contains("button: Open settings file", contents);
            Assert.Equal("button: Read again", contents[^1]);
            Assert.Empty(window.GetVisualDescendants().OfType<SectionCard>().Where(card => Describe(card.Children[0]).First() == "Skills and instructions").Skip(1));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public void Converted_blocks_stay_in_English_when_the_phone_language_changes(string language)
    {
        // These blocks do not take a language. Italian is the phone language, and only Phone reads it.
        var phone = new JsonObject { ["language"] = language };
        var window = Open(phone: phone, updates: AvailableUpdates());
        try
        {
            Assert.Equal(Quit, Contents(Card(window, "Quit")));
            Assert.Equal(Approvals, Contents(Card(window, "Approvals")));
            Assert.Equal(UpdatesAvailable, Contents(Card(window, "Updates")));
            Assert.Equal(language == "it" ? "Salva e verifica la connessione" : "Save and check connection",
                window.GetVisualDescendants().OfType<Button>().Select(button => button.Content).OfType<TextBlock>().Single(block => block.Text is "Save and check connection" or "Salva e verifica la connessione").Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_plain_look_keeps_the_same_contents_without_a_card()
    {
        Look.SectionCards = false;
        try
        {
            var window = Open(updates: AvailableUpdates());
            try
            {
                foreach (var (title, expected) in new[] { ("This project", ThisProject), ("New projects", NewProjects), ("Tools", Tools), ("Approvals", Approvals), ("Updates", UpdatesAvailable), ("Quit", Quit) })
                {
                    var plain = Card(window, title);
                    Assert.False(plain.IsCard);
                    Assert.Equal(new Thickness(0), plain.BorderThickness);
                    Assert.Equal(new Thickness(0), plain.Padding);
                    Assert.Equal(expected, Contents(plain));
                }
                var look = Card(window, "Look");
                Assert.False(look.IsCard);
                Assert.Equal(LookContents(true), Contents(look));
            }
            finally { window.Close(); }
        }
        finally { Look.SectionCards = true; }
    }

    [AvaloniaFact]
    public void Settings_has_a_fresh_before_and_after_screenshot()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "look-sections");
        Directory.CreateDirectory(dir);
        try
        {
            var before = Shoot(cards: false, Path.Combine(dir, "settings-before.png"));
            var after = Shoot(cards: true, Path.Combine(dir, "settings-after.png"));
            Assert.True(before.Length > 10_000 && after.Length > 10_000);
            Assert.False(before.AsSpan().SequenceEqual(after));
        }
        finally { Look.SectionCards = true; }
    }

    // One picture of the settings column, as tall as its content, so the closed folds are open and the whole panel is in the frame.
    static byte[] Shoot(bool cards, string path)
    {
        Look.SectionCards = cards;
        var programs = JsonNode.Parse("""
            [ { "cli": "claude", "label": "Claude Code", "skillsFolder": "/home/sample/.claude/skills", "instructions": "/home/sample/.claude/CLAUDE.md", "settingsExist": true,
                "skills": [ { "name": "release-notes", "description": "Writes release notes from the git log.", "source": "yours" } ] } ]
            """);
        var window = Open(
            autoSwitch: JsonNode.Parse("""{ "enabled": true, "fiveHourPercent": 25, "weeklyPercent": 15 }"""),
            programs: programs,
            updates: AvailableUpdates(),
            phone: JsonNode.Parse("""{"ntfy":{"topic":"sample-alerts"},"telegram":{"startCode":"pw-test"}}"""),
            prepare: state =>
            {
                state["projectTools"] = JsonNode.Parse("""{ "weather": { "mcp": true, "browser": true, "hooks": true, "memory": true } }""");
                state["projects"]![0]!["github"] = "https://github.com/sample/weather";
            });
        try
        {
            foreach (var fold in window.GetVisualDescendants().Where(control => control.GetType().Name == "FoldBox"))
                fold.GetType().GetProperty("IsExpanded")!.SetValue(fold, true);
            window.UpdateLayout();
            var tools = Card(window, "Tools");
            Assert.True(tools.GetVisualDescendants().OfType<ToggleSwitch>().Single(item => Equals(item.OnContent, "MCP servers")).IsChecked);
            Assert.NotNull(Card(window, "Model switch"));
            Assert.NotNull(Card(window, "Skills and instructions"));
            var scroll = tools.GetVisualAncestors().OfType<ScrollViewer>().First();
            var content = (Control)scroll.Content!;
            var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(content.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(content.Bounds.Height)));
            Assert.True(size.Height > 1500, $"settings column is only {size.Height}px tall");
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(content);
            bitmap.Save(path);
            return File.ReadAllBytes(path);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void The_saved_Settings_pictures_are_a_before_and_an_after()
    {
        var dir = Path.Combine(LookSectionTests.RepoRoot(), "docs", "design", "new-look", "sections");
        var png = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        var before = File.ReadAllBytes(Path.Combine(dir, "settings-before.png"));
        var after = File.ReadAllBytes(Path.Combine(dir, "settings-after.png"));
        Assert.True(before.Length > 10_000 && after.Length > 10_000);
        Assert.Equal(png, before.Take(8).ToArray());
        Assert.Equal(png, after.Take(8).ToArray());
        Assert.False(before.AsSpan().SequenceEqual(after));
    }
}
