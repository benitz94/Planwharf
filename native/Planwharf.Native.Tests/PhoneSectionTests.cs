using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

// Job 77b: the Phone block of Settings sits in job 78a's shared section card.
public class PhoneSectionTests
{
    const string Explanation = "Alerts on your phone when work finishes or needs you, and short Telegram commands.";

    const string Waiting = """{"ntfy":{"topic":"sample-alerts"},"telegram":{"startCode":"pw-test"}}""";
    const string Paired = """{"telegram":{"enabled":true,"paired":true,"pairedChatId":"42","pairedUsername":"sample","startCode":"pw-test"}}""";

    public PhoneSectionTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    static MainWindow Open(string phone)
    {
        var window = new MainWindow("v0.2.161") { Width = 1280, Height = 1100 };
        window.Show();
        window.Show(SampleState.Working());
        window.OpenSide("settings");
        window.ShowSettings(new JsonObject(), new JsonArray(), new JsonObject(), JsonNode.Parse(phone));
        window.UpdateLayout();
        return window;
    }

    static SectionCard PhoneCard(MainWindow window) =>
        Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(), card => Describe(card.Children[0]).First() == "Phone");

    // What each part of the card says, top to bottom.
    static IEnumerable<string> Describe(Control control) => control switch
    {
        TextBlock block => [block.Text ?? ""],
        ToggleSwitch toggle => [$"switch: {toggle.OnContent}"],
        TextBox box => [$"box: {box.Watermark}"],
        Button button => Describe((Control)button.Content!).Select(text => "button: " + text),
        Panel panel => panel.Children.OfType<Control>().SelectMany(Describe),
        _ => [],
    };

    static string[] Contents(SectionCard card) => card.Children.SelectMany(Describe).ToArray();

    static string[] Expected(params string[] pairing) =>
    [
        "Phone",
        Explanation,
        "switch: ntfy alerts",
        "ntfy (no account): pick a private topic name, then install the ntfy app and subscribe to it.",
        "box: Topic name, e.g. pw-my-alerts",
        "1. Paste the bot token",
        "Create a bot with @BotFather and paste its token here.",
        "box: Bot token from @BotFather",
        "2. Turn Telegram on",
        "switch: Telegram bot",
        "3. Send this code",
        .. pairing,
        "Save and check the connection to see whether Telegram is ready.",
        "button: Save and check connection",
        "button: Send test alert",
    ];

    static readonly string[] CodeParts = ["Open your bot in Telegram and send this code to connect:\npw-test", "button: New code"];
    static readonly string[] PairedParts = ["Connected to chat 42 (@sample). Responds to /status, /stop <project>, /resume <project>.", "button: Unpair"];

    [AvaloniaFact]
    public void Phone_is_one_section_card_with_its_title_and_explanation()
    {
        var window = Open(Waiting);
        try
        {
            var card = PhoneCard(window);
            Assert.True(card.IsCard);
            Assert.Same(Palette.Card, card.Background);
            Assert.Same(Palette.Line, card.BorderBrush);
            Assert.Equal(new Thickness(1), card.BorderThickness);
            Assert.Equal(new Thickness(16), card.Padding);
            Assert.Equal(new Thickness(0, 0, 0, 16), card.Margin);
            Assert.Equal(new CornerRadius(Look.SectionRadius), card.CornerRadius);
            Assert.Equal(new[] { "Phone", Explanation }, Contents(card).Take(2).ToArray());
            // The title and the explanation are not repeated outside the card.
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToList();
            Assert.Single(texts, Explanation);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_card_holds_every_Phone_control_in_the_same_order(bool paired)
    {
        var window = Open(paired ? Paired : Waiting);
        try
        {
            var card = PhoneCard(window);
            Assert.Equal(Expected(paired ? PairedParts : CodeParts), Contents(card));
            Assert.Equal('●', card.Children.OfType<TextBox>().Last().PasswordChar);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("en", "Save and check connection")]
    [InlineData("it", "Salva e verifica la connessione")]
    public void Every_control_stays_inside_the_card(string language, string save)
    {
        var phone = JsonNode.Parse(Paired)!;
        phone["language"] = language;
        var window = Open(phone.ToJsonString());
        try
        {
            var card = PhoneCard(window);
            Assert.Contains("button: " + save, Contents(card));
            var buttons = card.GetVisualDescendants().OfType<Button>().ToList();
            Assert.True(buttons.Count >= 3);
            foreach (var button in buttons)
            {
                var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), card)!.Value.X;
                Assert.True(right <= card.Bounds.Width - Look.SectionPadding, $"{language}: button ends at {right}, card is {card.Bounds.Width} wide");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_plain_look_keeps_the_same_contents_without_a_card()
    {
        Look.SectionCards = false;
        try
        {
            var window = Open(Waiting);
            try
            {
                var plain = PhoneCard(window);
                Assert.False(plain.IsCard);
                Assert.Equal(new Thickness(0), plain.BorderThickness);
                Assert.Equal(new Thickness(0), plain.Padding);
                Assert.Equal(Expected(CodeParts), Contents(plain));
            }
            finally { window.Close(); }
        }
        finally { Look.SectionCards = true; }
    }

    [AvaloniaFact]
    public void Phone_has_a_fresh_before_and_after_screenshot()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "look-sections");
        Directory.CreateDirectory(dir);
        try
        {
            var before = Shoot(cards: false, Path.Combine(dir, "phone-before.png"));
            var after = Shoot(cards: true, Path.Combine(dir, "phone-after.png"));
            Assert.True(before.Length > 10_000 && after.Length > 10_000);
            Assert.False(before.AsSpan().SequenceEqual(after));
        }
        finally { Look.SectionCards = true; }
    }

    static byte[] Shoot(bool cards, string path)
    {
        Look.SectionCards = cards;
        var window = Open(Waiting);
        try
        {
            var card = PhoneCard(window);
            var scroll = card.GetVisualAncestors().OfType<ScrollViewer>().First();
            var point = card.TranslatePoint(new Point(), (Visual)scroll.Content!)!.Value;
            scroll.Offset = new Vector(0, point.Y - 16);
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame!.Save(path);
            return File.ReadAllBytes(path);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void The_saved_Phone_pictures_are_a_before_and_an_after()
    {
        var dir = Path.Combine(LookSectionTests.RepoRoot(), "docs", "design", "new-look", "sections");
        var png = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        var before = File.ReadAllBytes(Path.Combine(dir, "phone-before.png"));
        var after = File.ReadAllBytes(Path.Combine(dir, "phone-after.png"));
        Assert.True(before.Length > 10_000 && after.Length > 10_000);
        Assert.Equal(png, before.Take(8).ToArray());
        Assert.Equal(png, after.Take(8).ToArray());
        Assert.False(before.AsSpan().SequenceEqual(after));
    }
}
