using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Planwharf.Engine;
using Planwharf.Native.Core;

namespace Planwharf.Native.Tests;

public sealed class FactoryAssemblyLineLocalizationTests : IDisposable
{
    readonly string originalLanguage = Strings.CurrentLanguage;
    readonly MainWindow mainWindow = new("factory-assembly-line-localization");
    readonly List<Window> hostWindows = [];

    public FactoryAssemblyLineLocalizationTests()
    {
    }

    public void Dispose()
    {
        foreach (var window in hostWindows) window.Close();
        mainWindow.Close();
        Dispatcher.UIThread.RunJobs();
        Strings.CurrentLanguage = originalLanguage;
    }

    [AvaloniaFact]
    public void English_factory_assembly_line_uses_English_labels()
    {
        Strings.CurrentLanguage = "en";
        var root = RenderLine();
        AssertLabels(root,
            [("requests", "Requests"), ("questions", "Questions"), ("specification", "Specification"),
             ("builds", "Builds"), ("tests", "Tests"), ("reviews", "Reviews chosen by risk"),
             ("approve", "Approve"), ("pull-request", "Pull request"), ("you-decide", "You decide")],
            "unclear? asks you", "ok", "doubt", "tests failed: back to the builder",
            "changes: the same builder corrects",
            "Requests, questions, specification, builds and tests, reviews chosen by risk, approve, pull request or you decide.");
        AssertChipPlainWords(root);
    }

    [AvaloniaFact]
    public void Italian_factory_assembly_line_uses_Italian_labels()
    {
        Strings.CurrentLanguage = "it";
        var root = RenderLine();
        AssertLabels(root,
            [("requests", "Richieste"), ("questions", "Domande"), ("specification", "Specifica"),
             ("builds", "Costruisce"), ("tests", "Test"), ("reviews", "Revisioni in base al rischio"),
             ("approve", "Approva"), ("pull-request", "Pull request"), ("you-decide", "Decidi tu")],
            "non chiaro? ti chiede", "ok", "dubbio", "test falliti: torna al costruttore",
            "modifiche: lo stesso costruttore corregge",
            "Richieste, domande, specifica, costruzione e test, revisioni in base al rischio, approvazione, pull request oppure decidi tu.");
        AssertChipPlainWords(root);
    }

    [AvaloniaFact]
    public void English_factory_lanes_time_and_pr_use_English_labels()
    {
        Strings.CurrentLanguage = "en";
        var root = RenderRoutedLine("en");

        Assert.Equal("time not reported", Id<TextBlock>(root, "FactoryJobTime-factory-project-job-1").Text);
        Assert.Equal("#42", Id<TextBlock>(root, "FactoryJobPr-factory-project-job-1").Text);
        Assert.Contains("Low risk", Texts(Id<Button>(root, "FactoryJob-factory-project-job-1")));

        var reviews = Texts(Id<Border>(root, "FactoryReviews-factory-project-job-1"));
        Assert.Contains("Code", reviews);
        Assert.Contains("Interface", reviews);
        Assert.Contains("Security", reviews);
        Assert.Contains("Code Model Label", reviews);
        Assert.Equal(2, reviews.Count(text => text == "not needed"));
        Assert.Contains(
            "Builder Model Label",
            Texts(Id<Border>(root, "FactoryBuilder-factory-project-job-1")));
        Assert.Contains(
            "Routing not recorded",
            Texts(Id<Border>(root, "FactoryReviews-factory-project-job-2")));
        Assert.Contains(
            "Routing unavailable",
            Texts(Id<Border>(root, "FactoryReviews-factory-project-job-3")));
    }

    [AvaloniaFact]
    public void Italian_factory_lanes_time_and_pr_use_Italian_labels()
    {
        Strings.CurrentLanguage = "it";
        var root = RenderRoutedLine("it");

        Assert.Equal("tempo non riportato", Id<TextBlock>(root, "FactoryJobTime-factory-project-job-1").Text);
        Assert.Equal("#42", Id<TextBlock>(root, "FactoryJobPr-factory-project-job-1").Text);
        Assert.Contains("Rischio basso", Texts(Id<Button>(root, "FactoryJob-factory-project-job-1")));
        Assert.Contains(
            "Builder Model Label",
            Texts(Id<Border>(root, "FactoryBuilder-factory-project-job-1")));

        var reviews = Texts(Id<Border>(root, "FactoryReviews-factory-project-job-1"));
        Assert.Contains("Codice", reviews);
        Assert.Contains("Interfaccia", reviews);
        Assert.Contains("Sicurezza", reviews);
        Assert.Contains("Code Model Label", reviews);
        Assert.Equal(2, reviews.Count(text => text == "non serve"));
        Assert.Contains(
            "Assegnazioni non registrate",
            Texts(Id<Border>(root, "FactoryReviews-factory-project-job-2")));
        Assert.Contains(
            "Assegnazioni non disponibili",
            Texts(Id<Border>(root, "FactoryReviews-factory-project-job-3")));
    }

    Control RenderLine()
    {
        var root = mainWindow.RenderFactoryAssemblyLine(new FactoryAssemblyLineView(
            "factory-project",
            [new FactoryJobChip(
                "factory-project", "job-1", "Build task", FactoryNodeId.Builds,
                FactoryChipState.InProgress, "Building task 1 of 2", "", null, null,
                new FactoryRouteView(FactoryRouteStatus.NotRecorded, null, null, null, null, null, []))],
            [],
            false,
            null));

        var host = new Window { Width = 1800, Height = 720, Content = root };
        hostWindows.Add(host);
        host.Show();
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        return root;
    }

    Control RenderRoutedLine(string lang)
    {
        var root = mainWindow.RenderFactoryAssemblyLine(RoutedLine(lang));
        var host = new Window { Width = 1800, Height = 720, Content = root };
        hostWindows.Add(host);
        host.Show();
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        return root;
    }

    static FactoryAssemblyLineView RoutedLine(string lang) => new(
        "factory-project",
        [
            new FactoryJobChip(
                "factory-project", "job-1", "Build task", FactoryNodeId.Builds,
                FactoryChipState.InProgress, "Building task 1 of 2",
                Strings.T("time not reported", lang), null, 42,
                new FactoryRouteView(
                    FactoryRouteStatus.Ready, "low", false, false, 2, 2,
                    [
                        new FactoryLaneView("builder", "Builder", FactoryLaneState.Chosen, "model-build", "claude"),
                        new FactoryLaneView("reviewer-code", "Code", FactoryLaneState.Chosen, "model-code", "openai"),
                        new FactoryLaneView("reviewer-interface", "Interface", FactoryLaneState.Skipped, "", ""),
                        new FactoryLaneView("reviewer-security", "Security", FactoryLaneState.Skipped, "", "")
                    ])),
            new FactoryJobChip(
                "factory-project", "job-2", "Unrouted task", FactoryNodeId.Requests,
                FactoryChipState.Inactive, "Stopped", "", null, null,
                new FactoryRouteView(FactoryRouteStatus.NotRecorded, null, null, null, null, null, [])),
            new FactoryJobChip(
                "factory-project", "job-3", "Broken route task", FactoryNodeId.Reviews,
                FactoryChipState.WaitingForYou, "Needs you", "", null, null,
                new FactoryRouteView(FactoryRouteStatus.Unavailable, null, null, null, null, null, []))
        ],
        [],
        false,
        null,
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["model-build"] = "Builder Model Label",
            ["model-code"] = "Code Model Label"
        });

    static string[] Texts(Control control) =>
        control.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();

    static void AssertLabels(
        Control root,
        IReadOnlyList<(string WireId, string Text)> stages,
        string hint,
        string ok,
        string doubt,
        string testsReturn,
        string reviewsReturn,
        string rootName)
    {
        Assert.Equal(rootName, AutomationProperties.GetName(root));
        foreach (var (wireId, text) in stages)
            Assert.Equal(text, StageLabel(root, wireId));

        Assert.Equal(hint, Id<TextBlock>(root, "FactoryQuestionsHint").Text);
        Assert.Equal(ok, ArrowLabel(root, "FactoryArrow-approve-pull-request"));
        Assert.Equal(doubt, ArrowLabel(root, "FactoryArrow-approve-you-decide"));
        Assert.Equal(testsReturn, ArrowLabel(root, "FactoryReturn-tests-builds"));
        Assert.Equal(reviewsReturn, ArrowLabel(root, "FactoryReturn-reviews-builds"));
    }

    static string StageLabel(Control root, string wireId)
    {
        var stage = Id<StackPanel>(root, $"FactoryStage-{wireId}");
        var header = Assert.IsType<Border>(stage.Children[0]);
        return Assert.IsType<TextBlock>(header.Child).Text!;
    }

    static string ArrowLabel(Control root, string automationId) =>
        Assert.Single(Id<Panel>(root, automationId).GetVisualDescendants().OfType<TextBlock>()).Text!;

    static void AssertChipPlainWords(Control root)
    {
        var chip = Id<Button>(root, "FactoryJob-factory-project-job-1");
        Assert.Single(chip.GetVisualDescendants().OfType<TextBlock>(), block =>
            block.Text == "Building task 1 of 2");
    }

    static T Id<T>(Control root, string automationId) where T : Control => Assert.Single(
        root.GetVisualDescendants().OfType<T>(),
        control => AutomationProperties.GetAutomationId(control) == automationId);

    // The catalog stays private in Strings; read it the way the Engine string tests do.
    static T PrivateCatalog<T>(string field) => (T)typeof(Strings)
        .GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
        .GetValue(null)!;

    static string[] Placeholders(string text) => System.Text.RegularExpressions.Regex
        .Matches(text, @"\{\d+\}").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();

    [AvaloniaFact]
    public void Viewing_factory_job_key_is_listed_translated_and_formats_in_both_languages()
    {
        const string key = "Viewing factory job: {0}";
        const string close = "Close";
        var keys = PrivateCatalog<HashSet<string>>("Keys");
        var english = PrivateCatalog<Dictionary<string, string>>("English");
        var italian = PrivateCatalog<Dictionary<string, string>>("Italian");

        Assert.Contains(key, keys);
        Assert.Contains(close, keys);
        Assert.Contains(key, english.Keys);
        Assert.Contains(close, english.Keys);
        Assert.Contains(key, italian.Keys);
        Assert.Contains(close, italian.Keys);
        Assert.Equal(key, english[key]);
        Assert.Equal(close, english[close]);
        Assert.Equal("Attività della fabbrica aperta: {0}", italian[key]);
        Assert.Equal("Chiudi", italian[close]);
        Assert.Contains("{0}", Placeholders(english[key]));
        Assert.Contains("{0}", Placeholders(italian[key]));

        Strings.CurrentLanguage = "en";
        Assert.Equal("Viewing factory job: Alpha · j-1", Strings.Format(key, "Alpha · j-1"));
        Strings.CurrentLanguage = "it";
        Assert.Equal("Attività della fabbrica aperta: Alpha · j-1", Strings.Format(key, "Alpha · j-1"));
    }

    [AvaloniaFact]
    public void Close_key_is_listed_and_translated_to_Chiudi()
    {
        const string key = "Viewing factory job: {0}";
        const string close = "Close";
        var keys = PrivateCatalog<HashSet<string>>("Keys");
        var english = PrivateCatalog<Dictionary<string, string>>("English");
        var italian = PrivateCatalog<Dictionary<string, string>>("Italian");

        Assert.Contains(key, keys);
        Assert.Contains(close, keys);
        Assert.Contains(key, english.Keys);
        Assert.Contains(close, english.Keys);
        Assert.Contains(key, italian.Keys);
        Assert.Contains(close, italian.Keys);
        Assert.Equal(key, english[key]);
        Assert.Equal(close, english[close]);
        Assert.Equal("Attività della fabbrica aperta: {0}", italian[key]);
        Assert.Equal("Chiudi", italian[close]);
        Assert.Contains("{0}", Placeholders(english[key]));
        Assert.Contains("{0}", Placeholders(italian[key]));

        Strings.CurrentLanguage = "en";
        Assert.Equal("Close", Strings.T(close));
        Strings.CurrentLanguage = "it";
        Assert.Equal("Chiudi", Strings.T(close));
    }
}
