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
        var chip = Id<Border>(root, "FactoryJob-factory-project-job-1");
        Assert.Single(chip.GetVisualDescendants().OfType<TextBlock>(), block =>
            block.Text == "Building task 1 of 2");
    }

    static T Id<T>(Control root, string automationId) where T : Control => Assert.Single(
        root.GetVisualDescendants().OfType<T>(),
        control => AutomationProperties.GetAutomationId(control) == automationId);
}
