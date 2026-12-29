using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;
using Path = System.IO.Path;

namespace Planwharf.Native.Tests;

public sealed class GoalSidebarScreenshotTests
{
    const string Goal = "Publish a seven-day forecast with readable charts";
    const string Passed = "Forecast data covers all seven days";
    const string Failed = "Cached forecasts refresh within 15 minutes";
    const string Unknown = "Charts are readable on phones";
    const int Height = 1080;

    [AvaloniaTheory]
    [InlineData("en", 1920)]
    [InlineData("en", 900)]
    [InlineData("it", 1920)]
    [InlineData("it", 900)]
    public void Goal_sidebar_fits_the_rendered_window(string language, int width)
    {
        var oldLanguage = Strings.CurrentLanguage;
        var oldDark = Palette.Dark;
        var oldInk = Palette.ColorOf(Palette.Text).ToString();
        var oldAccent = Palette.Accents.FirstOrDefault(item =>
            Color.Parse(Palette.Dark ? item.Dark : item.Light) == Palette.ColorOf(Palette.Accent)).Key;
        var app = Application.Current!;
        var oldTheme = app.RequestedThemeVariant;
        var oldCards = Look.SectionCards;
        var oldPreferences = Prefs.File;
        var oldData = Environment.GetEnvironmentVariable("PLANWHARF_DATA");
        var oldConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var directory = Directory.CreateTempSubdirectory("planwharf-goal-capture-").FullName;

        try
        {
            Prefs.File = Path.Combine(directory, "native-window.json");
            Environment.SetEnvironmentVariable("PLANWHARF_DATA", Path.Combine(directory, "data"));
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(directory, "config"));
            Strings.CurrentLanguage = language;
            Palette.Apply(true, null);
            app.RequestedThemeVariant = ThemeVariant.Dark;
            Look.SectionCards = true;

            var window = new MainWindow("sample") { Width = width, Height = Height, WindowState = WindowState.Normal };
            try
            {
                window.Show();
                window.Show(Snapshot());
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(new Size(width, Height), window.ClientSize);
                var sidebar = Find<Border>(window, "");
                AssertInside(sidebar, window);
                var scroll = Find<ScrollViewer>(sidebar, "Scroll");
                var viewport = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollContentPresenter>(),
                    presenter => presenter.TemplatedParent == scroll);
                Assert.Equal(ScrollBarVisibility.Disabled, scroll.HorizontalScrollBarVisibility);
                Assert.Equal(0, scroll.Offset.X);
                Assert.Equal(0, scroll.Offset.Y);
                Assert.InRange(scroll.Extent.Width, 1, scroll.Viewport.Width + 0.5);
                Assert.InRange(scroll.Extent.Height, 1, scroll.Viewport.Height + 0.5);

                AssertContent(sidebar, viewport, language == "it");

                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.Equal(new PixelSize(width, Height), frame.PixelSize);
                if (Environment.GetEnvironmentVariable("PLANWHARF_CAPTURE_JOB80C") == "1")
                {
                    var captures = Path.Combine(LookSectionTests.RepoRoot(), "docs", "images", "job80c");
                    Directory.CreateDirectory(captures);
                    frame.Save(Path.Combine(captures, $"goal-sidebar-{language}-{width}.png"));
                }
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            Strings.CurrentLanguage = oldLanguage;
            Palette.Apply(oldDark, oldInk, oldAccent);
            app.RequestedThemeVariant = oldTheme;
            Look.SectionCards = oldCards;
            Prefs.File = oldPreferences;
            Environment.SetEnvironmentVariable("PLANWHARF_DATA", oldData);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", oldConfig);
            Directory.Delete(directory, recursive: true);
        }
    }

    static JsonNode Snapshot()
    {
        var state = SampleState.Finished(stopReason: null, includeCheckOutcomes: false);
        state["orchestratorId"] = "grok";
        state["models"] = JsonNode.Parse("""
        [ { "id": "grok", "label": "Grok 4.7", "providerId": "grok", "roles": { "orchestrator": true } },
          { "id": "opus", "label": "Opus 5.5", "providerId": "claude", "roles": { "worker": true } },
          { "id": "astra", "label": "GPT-6 Astra", "providerId": "codex", "roles": { "verifier": true } },
          { "id": "local", "label": "Local reviewer", "providerId": "ollama", "roles": {} } ]
        """);
        state["execution"]!["timeline"] = new JsonArray();
        var ask = state["asks"]![0]!;
        ask["question"] = "How is the forecast page coming along?";
        ask["answer"] = "The charts are ready. We're checking cache refresh and readability on phones.";
        ask.AsObject().Remove("thinking");
        var project = state["projects"]![0]!;
        project["goal"] = Goal;
        project["label"] = "Working";
        project["status"] = "running";
        project["megaTask"] = new JsonObject { ["id"] = "MT-1", ["title"] = Goal, ["status"] = "RUNNING" };
        project["subTasks"]![1]!["status"] = "RUNNING";
        project["results"] = new JsonArray();
        project["subTasks"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "review", ["title"] = "Review the forecast page", ["type"] = "AUDIT",
            ["status"] = "COMPLETE", ["assignedModelId"] = "local"
        });
        project["checkOutcomes"] = CheckOutcomes.Aggregate(
        [
            new JsonObject { ["command"] = Passed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 0 },
            new JsonObject { ["command"] = Failed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1 },
            new JsonObject { ["command"] = Unknown, ["provenance"] = CheckOutcomes.Reported, ["status"] = "PASSED" }
        ]);
        return state;
    }

    static void AssertContent(Border sidebar, ScrollContentPresenter viewport, bool italian)
    {
        void Text(string id, string expected)
        {
            var label = Find<TextBlock>(sidebar, id);
            Assert.Equal(expected, label.Text);
            AssertInside(label, viewport);
        }

        Text("GoalHeading", italian ? "Obiettivo" : "Goal");
        Text("Goal", Goal);
        Text("TeamHeading", italian ? "Squadra" : "Team");
        Text("ProgressHeading", italian ? "A che punto" : "Progress");

        foreach (var (index, label, glyph) in new[] { (0, Passed, "✓"), (1, Failed, "✗"), (2, Unknown, "?") })
        {
            AssertInside(Find<Border>(sidebar, $"Condition{index}"), viewport);
            Text($"Condition{index}Label", label);
            Text($"Condition{index}Glyph", glyph);
        }

        var roles = italian ? new[] { "Lead", "Costruisce", "Controlla", "Revisione" }
            : ["Lead", "Build", "Verify", "Review"];
        var team = new[] { ("Grok 4.7", "grok"), ("Opus 5.5", "claude"), ("GPT-6 Astra", "codex"), ("Local reviewer", "ollama") };
        for (var index = 0; index < team.Length; index++)
        {
            var (name, provider) = team[index];
            Text($"Member{index}Label", $"{name} · {roles[index]}");
            var dot = Find<Ellipse>(sidebar, $"Member{index}Provider");
            AssertInside(dot, viewport);
            Assert.Equal(Palette.ColorOf(Look.ProviderColour(provider)), Palette.ColorOf(dot.Fill!));
        }

        var stages = new[]
        {
            ("Goal", italian ? "Obiettivo" : "Goal", "✓"),
            ("Build", roles[1], "✓"),
            ("Review", roles[3], "✓"),
            ("Verify", roles[2], "●"),
            ("Done", italian ? "Fatto" : "Done", "○")
        };
        foreach (var (stage, title, glyph) in stages)
        {
            AssertInside(Find<Grid>(sidebar, $"Stage{stage}"), viewport);
            Text($"Stage{stage}Label", title);
            Text($"Stage{stage}Glyph", glyph);
            Text($"Stage{stage}Status", stage switch
            {
                "Verify" => italian ? "In corso" : "In progress",
                "Done" => italian ? "Non iniziato" : "Not started",
                _ => italian ? "Completato" : "Completed"
            });
        }
    }

    static T Find<T>(Control root, string suffix) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(),
            control => AutomationProperties.GetAutomationId(control) == "GoalSidebar" + suffix);

    static void AssertInside(Control control, Visual container)
    {
        var id = AutomationProperties.GetAutomationId(control);
        Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0,
            $"{id} must be visible and have a nonempty layout.");
        var point = control.TranslatePoint(default, container);
        Assert.NotNull(point);
        var rect = new Rect(point.Value, control.Bounds.Size);
        Assert.True(new Rect(container.Bounds.Size).Inflate(0.5).Contains(rect),
            $"{id} at {rect} is outside its container of size {container.Bounds.Size}.");
    }
}
