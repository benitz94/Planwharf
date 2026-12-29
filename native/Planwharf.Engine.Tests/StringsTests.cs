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
        // Scoped sidebar and Factory navigation keys have their English labels asserted by their dedicated test suites.
        Assert.All(english.Where(pair =>
            !pair.Key.StartsWith("Goal sidebar: ", StringComparison.Ordinal) &&
            !pair.Key.StartsWith("Factory navigation: ", StringComparison.Ordinal)),
            pair => Assert.Equal(pair.Key, pair.Value));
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

[Collection("Localization")]
public sealed class FactoryAndPipelineStringsTests
{
    static Dictionary<string, string> English() =>
        (Dictionary<string, string>)typeof(Strings).GetField("English", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

    static Dictionary<string, string> Italian() =>
        (Dictionary<string, string>)typeof(Strings).GetField("Italian", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

    [Theory]
    [InlineData("Factory navigation: Talk", "Talk", "Parla")]
    [InlineData("Factory navigation: Factory", "Factory", "Fabbrica")]
    [InlineData("Factory", "Factory", "Fabbrica")]
    [InlineData("Put it in the factory", "Put it in the factory", "Mettilo in fabbrica")]
    [InlineData("Loading factory\u2026", "Loading factory\u2026", "Caricamento della fabbrica\u2026")]
    [InlineData("Factory is unavailable.", "Factory is unavailable.", "La fabbrica non è disponibile.")]
    [InlineData("Loading pipeline jobs\u2026", "Loading pipeline jobs\u2026", "Caricamento delle attività in pipeline\u2026")]
    [InlineData("Pipeline jobs are unavailable.", "Pipeline jobs are unavailable.", "Le attività in pipeline non sono disponibili.")]
    [InlineData("Select an existing project.", "Select an existing project.", "Seleziona un progetto esistente.")]
    [InlineData("Request", "Request", "Richiesta")]
    [InlineData("Questions", "Questions", "Domande")]
    [InlineData("Spec and tests", "Spec and tests", "Specifica e test")]
    [InlineData("Build ⇄ Review", "Build ⇄ Review", "Costruzione ⇄ Revisione")]
    [InlineData("Checks", "Checks", "Controlli")]
    [InlineData("Pull request", "Pull request", "Pull request")]
    [InlineData("Merged", "Merged", "Integrata")]
    public void Factory_navigation_state_and_stage_keys_have_expected_translations(string key, string english, string italian)
    {
        var saved = Strings.CurrentLanguage;
        try
        {
            Assert.True(English().ContainsKey(key), $"Missing English key '{key}'");
            Assert.Equal(english, Strings.T(key, "en"));
            Assert.Equal(italian, Strings.T(key, "it"));
            if (italian != english)
            {
                Assert.True(Italian().ContainsKey(key), $"Missing Italian entry for '{key}'");
            }
            else
            {
                Assert.False(Italian().ContainsKey(key), $"Unchanged Italian entry should be omitted for '{key}'");
            }

            Strings.CurrentLanguage = "en";
            Assert.Equal(english, Strings.T(key));
            Strings.CurrentLanguage = "it";
            Assert.Equal(italian, Strings.T(key));
        }
        finally { Strings.CurrentLanguage = saved; }
    }

    [Fact]
    public void Talk_and_Plan_execution_policy_keys_stay_distinct_from_Factory_navigation()
    {
        var saved = Strings.CurrentLanguage;
        try
        {
            Assert.Equal("Talk", Strings.T("Talk", "en"));
            Assert.Equal("Talk", Strings.T("Talk", "it"));
            Assert.Equal("Plan", Strings.T("Plan", "en"));
            Assert.Equal("Plan", Strings.T("Plan", "it"));
            Assert.Equal("A conversation with the lead. Nothing starts.", Strings.T("A conversation with the lead. Nothing starts.", "en"));
            Assert.Equal("The lead shapes a goal. You press Let the crew do it.", Strings.T("The lead shapes a goal. You press Let the crew do it.", "en"));

            Assert.Equal("Talk", Strings.T("Factory navigation: Talk", "en"));
            Assert.Equal("Parla", Strings.T("Factory navigation: Talk", "it"));
            Assert.Equal("Factory", Strings.T("Factory navigation: Factory", "en"));
            Assert.Equal("Fabbrica", Strings.T("Factory navigation: Factory", "it"));

            Assert.NotEqual(Strings.T("Talk", "it"), Strings.T("Factory navigation: Talk", "it"));
            Assert.False(Italian().ContainsKey("Talk"));
            Assert.False(Italian().ContainsKey("Plan"));
            Assert.False(Italian().ContainsKey("Lead"));
            Assert.False(Italian().ContainsKey("Pipeline"));
            Assert.False(Italian().ContainsKey("{0}. {1}"));
            Assert.False(Italian().ContainsKey("Completed"));
        }
        finally { Strings.CurrentLanguage = saved; }
    }

    [Fact]
    public void Translated_PipelineView_strings_format_cleanly_with_matching_placeholders()
    {
        var saved = Strings.CurrentLanguage;
        var savedCulture = CultureInfo.CurrentCulture;
        try
        {
            string[] pipelineKeys =
            [
                "No pipeline jobs yet.",
                "No pipeline jobs yet for {0}.",
                "round {0} of {1}",
                "task {0} of {1}",
                "{0} is reviewing task {1} of {2}",
                "{0} is building task {1} of {2}",
                "Reviewing task {0} of {1}",
                "Building task {0} of {1}",
                "Checking task {0} of {1}",
                "Acceptance gate is checking task {0} of {1}",
                "Approved, waiting to build ({0})",
                "Pull request #{0} open",
                "Needs you: merge failed ({0})",
                "Needs you: {0}",
                "Where you step in: {0}",
                "Evaluating request",
                "Queued for intake",
                "Awaiting answers to questions",
                "Specifying tasks and acceptance tests",
                "Spec and tests ready for approval",
                "Approved, waiting to build",
                "Routing builder and reviewer",
                "Syncing changes with main",
                "Checks passed on local branch",
                "Opening pull request",
                "Pull request open",
                "Merging pull request into main",
                "Merged into main",
                "Job dropped",
                "Job stopped",
                "Needs you",
                "Needs you: answer author questions",
                "Needs you: approve spec and tests",
                "Needs you: merge pull request",
                "Needs you: review rounds limit reached",
                "Needs you: reviewer quota exhausted",
                "Needs you: builder quota exhausted",
                "Needs you: acceptance gate failed repeatedly",
                "How it works",
                "Hide how it works",
                "How the pipeline works",
                "Pipeline workflow",
                "Open decision",
                "Merge",
                "Retry merge",
                "Drop",
                "unknown",
                "unread",
                "time not reported",
                "tokens not reported",
                "not reported",
            ];

            var english = English();
            var italian = Italian();
            var placeholderRegex = new System.Text.RegularExpressions.Regex(@"(?<!\{)\{(\d+)\}");

            foreach (var key in pipelineKeys)
            {
                Assert.True(english.ContainsKey(key), $"Missing English key '{key}'");
                Assert.True(italian.ContainsKey(key), $"Missing Italian entry for '{key}'");

                var enPlaceholders = placeholderRegex.Matches(key).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                var itPlaceholders = placeholderRegex.Matches(italian[key]).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                Assert.Equal(enPlaceholders, itPlaceholders);

                var args = Enumerable.Range(0, enPlaceholders.Length).Select(i => (object?)$"arg{i}").ToArray();

                Strings.CurrentLanguage = "en";
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                var enFormatted = Strings.Format(key, args);
                Assert.False(string.IsNullOrWhiteSpace(enFormatted), key);
                Assert.DoesNotContain("{0}", enFormatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", enFormatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", enFormatted, StringComparison.Ordinal);

                Strings.CurrentLanguage = "it";
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");
                var itFormatted = Strings.Format(key, args);
                Assert.False(string.IsNullOrWhiteSpace(itFormatted), key);
                Assert.NotEqual(enFormatted, itFormatted);
                Assert.DoesNotContain("{0}", itFormatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", itFormatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", itFormatted, StringComparison.Ordinal);
            }
        }
        finally
        {
            Strings.CurrentLanguage = saved;
            CultureInfo.CurrentCulture = savedCulture;
        }
    }
}
