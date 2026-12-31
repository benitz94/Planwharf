using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class FactoryAssemblyLineLocalizationTests : IDisposable
{
    readonly string language = Strings.CurrentLanguage;

    public FactoryAssemblyLineLocalizationTests()
    {
        Strings.CurrentLanguage = "en";
    }

    public void Dispose()
    {
        Strings.CurrentLanguage = language;
    }

    [AvaloniaFact]
    public void English_factory_assembly_line_stage_and_arrow_texts()
    {
        var window = new MainWindow("factory-assembly-line-test")
        {
            MinWidth = 800,
            Width = 1200,
            Height = 600,
            WindowState = WindowState.Normal
        };

        using var _ = Strings.SetCurrentLanguage("en");

        var view = new FactoryAssemblyLineView()
        {
            Chips = new List<FactoryChip>
            {
                new()
                {
                    Id = "builds",
                    Node = "Builds",
                    ProjectId = "test-project",
                    JobId = "task-1",
                    Status = "progress",
                    PlainWords = "Building task 1 of 2"
                }
            }
        };

        MainWindow.RenderFactoryAssemblyLine(window, view);
        Settle(window);

        var expectedStageTexts = new[]
        {
            "Requests",
            "Questions",
            "Specification",
            "Builds",
            "Tests",
            "Reviews chosen by risk",
            "Approve",
            "Pull request",
            "You decide"
        };

        var expectedArrowTexts = new[]
        {
            "unclear? asks you",
            "doubt",
            "tests failed: back to the builder",
            "changes: the same builder corrects"
        };

        Assert.All(expectedStageTexts, stageText =>
            Assert.True(HasText(window, stageText), $"Missing expected stage text: {stageText}"));

        Assert.All(expectedArrowTexts, arrowText =>
            Assert.True(HasText(window, arrowText), $"Missing expected arrow text: {arrowText}"));

        // Verify chip plain words is exactly "Building task 1 of 2"
        var allText = AllVisibleText(window);
        Assert.Contains("Building task 1 of 2", allText);
        Assert.DoesNotContain("building task 1 of 2", allText, StringComparison.OrdinalIgnoreCase);

        window.Close();
    }

    [AvaloniaFact]
    public void Italian_factory_assembly_line_stage_and_arrow_texts()
    {
        var window = new MainWindow("factory-assembly-line-test-it")
        {
            MinWidth = 800,
            Width = 1200,
            Height = 600,
            WindowState = WindowState.Normal
        };

        using var _ = Strings.SetCurrentLanguage("it");

        var view = new FactoryAssemblyLineView()
        {
            Chips = new List<FactoryChip>
            {
                new()
                {
                    Id = "builds",
                    Node = "Builds",
                    ProjectId = "test-project",
                    JobId = "task-1",
                    Status = "progress",
                    PlainWords = "Building task 1 of 2"
                }
            }
        };

        MainWindow.RenderFactoryAssemblyLine(window, view);
        Settle(window);

        var expectedStageTexts = new[]
        {
            "Richieste",
            "Domande",
            "Specifica",
            "Costruisce",
            "Test",
            "Revisioni in base al rischio",
            "Approva",
            "Pull request",
            "Decidi tu"
        };

        var expectedArrowTexts = new[]
        {
            "non chiaro? ti chiede",
            "dubbio",
            "test falliti: torna al costruttore",
            "modifiche: lo stesso costruttore corregge"
        };

        Assert.All(expectedStageTexts, stageText =>
            Assert.True(HasText(window, stageText), $"Missing expected stage text: {stageText}"));

        Assert.All(expectedArrowTexts, arrowText =>
            Assert.True(HasText(window, arrowText), $"Missing expected arrow text: {arrowText}"));

        // Verify chip plain words is exactly "Building task 1 of 2" (unchanged in Italian)
        var allText = AllVisibleText(window);
        Assert.Contains("Building task 1 of 2", allText);

        window.Close();
    }

    static void Settle(Control control)
    {
        Dispatcher.UIThread.RunJobs();
        control.UpdateLayout();
    }

    static bool HasText(Control root, string expectedText)
    {
        var found = root.GetVisualDescendants().OfType<TextBlock>()
            .Any(tb => !string.IsNullOrWhiteSpace(tb.Text) && tb.Text.Equals(expectedText, StringComparison.Ordinal));
        return found;
    }

    static string AllVisibleText(Control root)
    {
        return string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>()
            .Where(tb => !string.IsNullOrWhiteSpace(tb.Text))
            .Select(tb => tb.Text!));
    }
}
