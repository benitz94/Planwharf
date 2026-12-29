using System.Globalization;
using System.Linq;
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
        // Scoped sidebar keys have their English labels asserted by GoalSidebarStringsTests.
        Assert.All(english.Where(pair => !pair.Key.StartsWith("Goal sidebar: ", StringComparison.Ordinal)), pair => Assert.Equal(pair.Key, pair.Value));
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
            // Scoped sidebar keys have their English label asserted by GoalSidebarStringsTests.
            Assert.Equal(English()[key], Strings.T(key, "en"));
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

    [Fact]
    public void Check_outcome_strings_have_Italian_translations_and_format_cleanly()
    {
        var english = English();
        var italian = (Dictionary<string, string>)typeof(Strings).GetField("Italian", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

        string[] checkOutcomeKeys =
        [
            "Tests did not run",
            "Tests did not run: {0}",
            "Tests failed: {0}",
            "Tests or checks failed.",
            "Tests timed out: {0}",
            "Tests timed out.",
            "Tests were reported, but execution was not observed.",
            "Check results could not be confirmed.",
            "No runtime tests were required or run.",
            "No observed test results recorded.",
            "Tests passed, but the lead did not confirm the goal: check the result.",
            "Work finished, but the lead did not confirm the goal: check the result.",
            "Checks failed",
            "Checks timed out",
            "Finished: check the result",
            "All {0} finished, but tests did not run: check the result before you rely on it.",
            "All {0} finished, but checks failed: check the result before you rely on it.",
            "All {0} finished, but checks timed out: check the result before you rely on it.",
            "All {0} finished, but no observed checks were recorded: check the result before you rely on it.",
            "Run the required checks so observed results are recorded, or tell the lead to fix it.",
            "Tests passed and verification confirmed the goal."
        ];

        foreach (var key in checkOutcomeKeys)
        {
            Assert.True(english.ContainsKey(key), $"Missing English key '{key}'");
            Assert.True(italian.ContainsKey(key), $"Missing Italian entry for '{key}'");
            var translated = Strings.T(key, "it");
            Assert.False(string.IsNullOrWhiteSpace(translated));
            Assert.NotEqual(key, translated);
            Assert.Equal(key, Strings.T(key, "en"));

            if (key.Contains("{0}", StringComparison.Ordinal))
            {
                var enFormatted = Strings.Format(key, "dotnet test");
                Assert.Contains("dotnet test", enFormatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", enFormatted, StringComparison.Ordinal);

                var itFormatted = string.Format(Strings.Culture, translated, "dotnet test");
                Assert.Contains("dotnet test", itFormatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", itFormatted, StringComparison.Ordinal);
                Assert.Equal(1, translated.Split("{0}", StringSplitOptions.None).Length - 1);
            }
        }

        var italianTexts = checkOutcomeKeys.Select(key => italian[key]).ToArray();
        Assert.Equal(italianTexts.Length, italianTexts.Distinct(StringComparer.Ordinal).Count());
    }
}

[Collection("Localization")]
public sealed class GoalSidebarStringsTests
{
    [Theory]
    [InlineData("Goal", "Goal", "Obiettivo")]
    [InlineData("Goal sidebar: Team", "Team", "Squadra")]
    [InlineData("Goal sidebar: Progress", "Progress", "A che punto")]
    [InlineData("Goal sidebar: Build", "Build", "Costruisce")]
    [InlineData("Goal sidebar: Verify", "Verify", "Controlla")]
    [InlineData("Goal sidebar: Review", "Review", "Revisione")]
    [InlineData("Goal sidebar: Research", "Research", "Ricerca")]
    [InlineData("Goal sidebar: Done", "Done", "Fatto")]
    [InlineData("Goal sidebar: Completed", "Completed", "Completato")]
    [InlineData("Goal sidebar: Work stopped", "Work stopped", "Lavoro interrotto")]
    [InlineData("Work cancelled", "Work cancelled", "Lavoro annullato")]
    [InlineData("Waiting for approval", "Waiting for approval", "In attesa di approvazione")]
    [InlineData("Current stage", "Current stage", "Fase attuale")]
    [InlineData("Passed", "Passed", "Superato")]
    [InlineData("Failed", "Failed", "Non superato")]
    [InlineData("Unknown", "Unknown", "Sconosciuto")]
    [InlineData("In progress", "In progress", "In corso")]
    [InlineData("Not started", "Not started", "Non iniziato")]
    [InlineData("No goal recorded", "No goal recorded", "Nessun obiettivo registrato")]
    [InlineData("No conditions recorded", "No conditions recorded", "Nessuna condizione registrata")]
    [InlineData("No team assigned", "No team assigned", "Nessuna squadra assegnata")]
    [InlineData("Reading this project\u0027s team\u2026", "Reading this project\u0027s team\u2026", "Lettura della squadra del progetto\u2026")]
    public void Sidebar_labels_have_the_expected_English_and_Italian_text(string key, string english, string italian)
    {
        Assert.Equal(english, Strings.T(key, "en"));
        Assert.Equal(italian, Strings.T(key, "it"));
        if (key != english) Assert.Equal(english, Strings.T(english, "it"));
    }

    [Theory]
    [InlineData("en", "dotnet test: Failed", "Build: In progress", "Model X · Lead")]
    [InlineData("it", "dotnet test: Non superato", "Costruisce: In corso", "Model X · Lead")]
    public void Accessible_sidebar_labels_keep_recorded_text(string language, string condition, string stage, string member)
    {
        var saved = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = language;
            Assert.Equal(condition, Strings.Format("{0}: {1}", "dotnet test", Strings.T("Failed")));
            Assert.Equal(stage, Strings.Format("{0}: {1}", Strings.T("Goal sidebar: Build"), Strings.T("In progress")));
            Assert.Equal(member, Strings.Format("{0} · {1}", "Model X", Strings.T("Lead")));
        }
        finally { Strings.CurrentLanguage = saved; }
    }
}
