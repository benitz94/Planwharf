using Planwharf.Engine;
using Avalonia.Media;

namespace Planwharf.Native;

// The chat page's colours (chat.css), in its light and its dark theme: one name per colour there.
// Apply() picks a theme before the window is built; the window is built again when the user changes it.
public static class Palette
{
    public static bool Dark { get; private set; } = true;
    public static IBrush Background { get; private set; } = null!;   // --bg
    public static IBrush Panel { get; private set; } = null!;        // --surface (side bars)
    public static IBrush Card { get; private set; } = null!;         // --surface (cards, bubbles)
    public static IBrush Surface2 { get; private set; } = null!;     // --surface-2 (hover, quiet tiles)
    public static IBrush Line { get; private set; } = null!;         // --line
    public static IBrush Text { get; private set; } = null!;         // --text (or the chosen text colour)
    public static IBrush Muted { get; private set; } = null!;        // --muted
    public static IBrush Accent { get; private set; } = null!;       // --accent
    public static IBrush AccentHover { get; private set; } = null!;
    public static IBrush AccentText { get; private set; } = null!;   // --accent-text
    public static IBrush AccentSoft { get; private set; } = null!;   // --accent-soft
    public static IBrush UserBubble => Surface2;
    public static IBrush Good { get; private set; } = null!;         // done, passed, operational
    public static IBrush GoodSoft { get; private set; } = null!;
    public static IBrush Warn { get; private set; } = null!;
    public static IBrush WarnSoft { get; private set; } = null!;
    public static IBrush Danger { get; private set; } = null!;       // --bad
    public static IBrush DangerSoft { get; private set; } = null!;
    public static IBrush DangerHover { get; private set; } = null!;
    public static IBrush Lead { get; private set; } = null!;
    public static IBrush LeadSoft { get; private set; } = null!;
    public static IBrush Build { get; private set; } = null!;
    public static IBrush BuildSoft { get; private set; } = null!;
    public static IBrush Verify { get; private set; } = null!;
    public static IBrush VerifySoft { get; private set; } = null!;
    public static IBrush Review { get; private set; } = null!;
    public static IBrush ReviewSoft { get; private set; } = null!;
    public static IBrush Watch { get; private set; } = null!;
    public static IBrush WatchSoft { get; private set; } = null!;

    // The text colours offered in the dark theme, as the chat page's (INKS in chat-ui.js).
    public static (string Key, string Label, string Colour)[] Inks =>
    [
        ("white", Strings.T("White"), "#ecefeb"), ("silver", Strings.T("Silver"), "#c9ced6"), ("cream", Strings.T("Cream"), "#f3e6c8"), ("yellow", Strings.T("Yellow"), "#fff3a3"),
        ("amber", Strings.T("Amber"), "#ffd38a"), ("peach", Strings.T("Peach"), "#ffcfb0"), ("coral", Strings.T("Coral"), "#ff9e8a"), ("pink", Strings.T("Pink"), "#ffc4dd"),
        ("lavender", Strings.T("Lavender"), "#dccfff"), ("sky", Strings.T("Sky"), "#bcdcff"), ("turquoise", Strings.T("Turquoise"), "#99f6e4"), ("mint", Strings.T("Mint"), "#b4f0d2"), ("lime", Strings.T("Lime"), "#d9f99d"),
    ];

    // The main colour of Planwharf (buttons, the open project, chips, links): purple, as the factory view,
    // unless the user picks another. Each has a bright shade for the dark theme and a deep one for the light theme.
    public static (string Key, string Label, string Dark, string Light)[] Accents =>
    [
        ("green", Strings.T("Green"), "#5fcf98", "#1f7a52"), ("blue", Strings.T("Blue"), "#7fa9f5", "#2563c9"), ("purple", Strings.T("Purple"), "#b197fc", "#6d4fd8"),
        ("teal", Strings.T("Teal"), "#5fcbd6", "#0b8794"), ("orange", Strings.T("Orange"), "#f2a560", "#c2600f"), ("pink", Strings.T("Pink"), "#f08bbd", "#c0367a"),
        ("red", Strings.T("Red"), "#f08a8a", "#b42525"), ("gold", Strings.T("Gold"), "#e8c55a", "#946c00"),
    ];

    static Palette() => Apply(true, null);

    // ink: a key of Inks or a #rrggbb colour; only the dark theme uses it. accent: a key of Accents.
    public static void Apply(bool dark, string? ink, string? accent = null)
    {
        Dark = dark;
        IBrush B(string hex) => Brush.Parse(hex);
        if (dark)
        {
            // A deep violet night, the factory's colours: purple for what runs, orange for what waits for
            // the owner, green for what is done.
            Background = B("#14121c"); Panel = B("#181622"); Card = B("#1d1a28"); Surface2 = B("#262236"); Line = B("#2c2840");
            Text = B(InkColour(ink)); Muted = B("#a9a3be");
            Accent = B("#b197fc"); AccentHover = B("#c4b0ff"); AccentText = B("#1a1030"); AccentSoft = B("#2a2140");
            Good = B("#69db7c"); GoodSoft = B("#14301f");
            Warn = B("#f5a623"); WarnSoft = B("#2e2312"); Danger = B("#f08a8a"); DangerSoft = B("#3d2222"); DangerHover = B("#4a2828");
            Lead = B("#c0aef0"); LeadSoft = B("#2a2445"); Build = B("#7fa9f5"); BuildSoft = B("#1d2a42");
            Verify = B("#f2a560"); VerifySoft = B("#3b2a1a"); Review = B("#5fcbd6"); ReviewSoft = B("#163437"); Watch = B("#f08bbd"); WatchSoft = B("#3c1f2e");
        }
        else
        {
            Background = B("#f6f5fa"); Panel = Card = B("#ffffff"); Surface2 = B("#efedf5"); Line = B("#e2dfeb");
            Text = B("#1d1a28"); Muted = B("#544e66");
            Accent = B("#6d4fd8"); AccentHover = B("#7d61e0"); AccentText = B("#ffffff"); AccentSoft = B("#eee9fd");
            Good = B("#2b7a3d"); GoodSoft = B("#e3f5e7");
            Warn = B("#9a5b00"); WarnSoft = B("#fdf0d8"); Danger = B("#b42525"); DangerSoft = B("#fbe4e4"); DangerHover = B("#f7d5d5");
            Lead = B("#5b3fc4"); LeadSoft = B("#eee9fd"); Build = B("#2563c9"); BuildSoft = B("#e4edfc");
            Verify = B("#9c4805"); VerifySoft = B("#fdeedd"); Review = B("#086973"); ReviewSoft = B("#dff3f5"); Watch = B("#c0367a"); WatchSoft = B("#fbe6f0");
        }
        // Another main colour: its shade for this theme, a soft tint of it on the background, and readable text on it.
        if (Accents.FirstOrDefault(item => item.Key == accent) is { Key: not null and not "purple" } chosen)
        {
            var main = Color.Parse(dark ? chosen.Dark : chosen.Light);
            Accent = new SolidColorBrush(main);
            AccentHover = new SolidColorBrush(Mix(main, Colors.White, dark ? 0.15 : 0.12));
            AccentSoft = new SolidColorBrush(Mix(main, ColorOf(Background), dark ? 0.78 : 0.88));
            AccentText = new SolidColorBrush(dark ? Mix(main, Colors.Black, 0.85) : Colors.White);
        }
    }

    // A colour moved part of the way towards another (0: unchanged, 1: the other).
    public static Color Mix(Color from, Color to, double amount)
    {
        byte Step(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromRgb(Step(from.R, to.R), Step(from.G, to.G), Step(from.B, to.B));
    }

    public static string InkColour(string? ink) =>
        ink is { Length: 7 } hex && hex[0] == '#' && hex[1..].All(Uri.IsHexDigit) ? hex : Inks.FirstOrDefault(item => item.Key == ink).Colour ?? Inks[0].Colour;

    public static Color ColorOf(IBrush brush) => brush is ISolidColorBrush solid ? solid.Color : Colors.Transparent;

    // Each role has its own colour, used the same way everywhere (as ROLE_LOOK in the chat page).
    public static (IBrush Color, IBrush Soft, string Icon) Role(string role) => role switch
    {
        "Build" => (Build, BuildSoft, "build"),
        "Verify" => (Verify, VerifySoft, "verify"),
        "Review" or "Research" => (Review, ReviewSoft, role == "Research" ? "research" : "review"),
        "Watch" => (Watch, WatchSoft, "watch"),
        "Lead" => (Lead, LeadSoft, "lead"),
        _ => (Muted, Surface2, "box"),
    };
}
