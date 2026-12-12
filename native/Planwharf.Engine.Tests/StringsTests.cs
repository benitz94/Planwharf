using System.Globalization;
using System.Reflection;
using Planwharf.Engine;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Planwharf.Engine.Tests;

[CollectionDefinition("Localization", DisableParallelization = true)]
public sealed class LocalizationCollection;

// The app is English only (owner, 25 November 2026): the catalog lists every text on screen.
[Collection("Localization")]
public sealed class StringsTests
{
    static Dictionary<string, string> English() =>
        (Dictionary<string, string>)typeof(Strings).GetField("English", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

    [Fact]
    public void The_catalog_is_English_and_complete()
    {
        var english = English();
        Assert.NotEmpty(english);
        Assert.All(english, pair => Assert.Equal(pair.Key, pair.Value));
        Assert.Equal("en", Strings.CurrentLanguage);
        Assert.Equal("Language", Strings.T("Language"));
        Assert.Equal("unknown.key", Strings.T("unknown.key"));
        Assert.Equal("", Strings.T(""));
        Assert.Throws<ArgumentNullException>(() => Strings.T(null!));
        Assert.Throws<ArgumentNullException>(() => Strings.Format(null!));
    }

    [Fact]
    public void Numbers_and_dates_are_English_whatever_the_computer_says()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");
            Assert.Equal("1.5 s", Strings.Format("{0} s", 1.5));
            Assert.Equal("Wed, Nov 18", new DateTime(2026, 11, 18).ToString("ddd, MMM d", Strings.Culture));
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    [Fact]
    public void Every_catalog_entry_formats()
    {
        foreach (var key in English().Keys)
        {
            var count = System.Text.RegularExpressions.Regex.Matches(key, @"(?<!\{)\{(\d+)").Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(-1).Max() + 1;
            var formatted = Strings.Format(key, Enumerable.Range(0, count).Select(i => (object?)("x" + i)).ToArray());
            Assert.False(string.IsNullOrEmpty(formatted) && key.Length > 0, key);
        }
    }
    [Fact]
    public void Whole_goal_contract_messages_have_explicit_Italian_translations()
    {
        var italian = (Dictionary<string, string>)typeof(Strings).GetField("Italian", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.NotEmpty(italian);
        foreach (var (key, translated) in italian)
        {
            Assert.Contains(key, English().Keys);
            Assert.NotEqual(key, translated);
            Assert.Equal(translated, Strings.T(key, "it"));
            Assert.Equal(key, Strings.T(key, "en"));
        }
        Assert.Equal("User-authored goal", Strings.T("User-authored goal", "it"));
        Assert.Equal("en", Strings.CurrentLanguage);

        string[] splitStopKeys =
        [
            "Too big for one pull request: split into {0} parts",
            "Part {0}: {1} · {2} · branch {3}",
            "Do it all at once",
            "building",
            "built",
            "merged",
            "dropped",
            "suggested",
            "Part built: waiting for merge",
            "Stopped: part pull request closed",
            "Stopped: split chain paused",
            "Stopped: split part failed",
            "The current part is built. Merge its pull request so Planwharf can start the next part.",
            "The split part pull request was closed without merging. Review it, then press Resume or Let the crew do it to continue.",
            "The split goal chain paused before the next part could start. Review the work plan and press Resume or Let the crew do it to continue.",
            "A part of the split goal failed or is blocked. Review the result before continuing the chain."
        ];
        var english = English();
        foreach (var key in splitStopKeys)
        {
            Assert.True(english.ContainsKey(key), $"Missing English key '{key}'");
            Assert.True(italian.ContainsKey(key), $"Missing Italian entry for '{key}'");
            Assert.NotEqual(key, Strings.T(key, "it"));
        }
    }

}
