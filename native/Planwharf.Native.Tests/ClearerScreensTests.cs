using Avalonia.Automation;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class ClearerScreensTests
{
    static double RelativeLuminance(Avalonia.Media.Color color)
    {
        double Channel(byte c)
        {
            var s = c / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    static double ContrastRatio(Avalonia.Media.Color foreground, Avalonia.Media.Color background)
    {
        var l1 = RelativeLuminance(foreground);
        var l2 = RelativeLuminance(background);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    [Fact]
    public void Repeated_crew_events_are_joined_in_chat_views()
    {
        var snapshot = JsonNode.Parse("""
        {
          "asks": [],
          "execution": {
            "timeline": [
              { "projectId": "p", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-22T10:00:00Z", "summary": "Add the chart: Finished Add the chart." },
              { "projectId": "p", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-22T10:01:00Z", "summary": "Add the chart: Finished Add the chart." },
              { "projectId": "p", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-22T10:02:00Z", "summary": "Add the chart: Finished Add the chart." }
            ]
          }
        }
        """)!;
        var thread = ChatViews.Thread(snapshot, "p", _ => "");
        Assert.Single(thread);
        var group = Assert.IsType<CrewGroupItem>(thread[0]);
        var entry = Assert.Single(group.Entries);
        Assert.Equal(3, entry.Count);
        Assert.Equal("Step done: Add the chart", entry.Text);
    }

    [Fact]
    public void WorkStep_preserves_plain_line_and_worker_instruction()
    {
        var snapshot = JsonNode.Parse("""
        {
          "projects": [
            {
              "id": "p", "name": "Test Project",
              "megaTask": { "id": "m1", "title": "Weather feature", "status": "RUNNING" },
              "subTasks": [
                {
                  "id": "s1", "title": "Build forecast component with API",
                  "detail": "Long instructions for the worker: connect to weather endpoint, add error handling.",
                  "plainLine": "Opus builds the forecast page.",
                  "assignedModelId": "opus",
                  "status": "IN_PROGRESS"
                }
              ]
            }
          ]
        }
        """)!;
        var view = ProjectViews.Project(snapshot, "p")!;
        Assert.NotNull(view.Work);
        Assert.Single(view.Work.Steps);
        var step = view.Work.Steps[0];
        Assert.Equal("Opus builds the forecast page.", step.PlainLine);
        Assert.StartsWith("Long instructions for the worker", step.Instruction);
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public void Narrow_chat_keeps_the_work_model_selector_inside_the_card_with_logs_open(string language)
    {
        var oldLanguage = Strings.CurrentLanguage;
        Strings.CurrentLanguage = language;
        var state = SampleState.Working();
        state["projects"]![0]!["subTasks"]![1]!["status"] = "PENDING";
        var window = new MainWindow("layout-test") { Width = 900, Height = 900 };
        window.Show();
        try
        {
            window.Show(state);
            foreach (var side in new string?[] { null, "logs", null })
            {
                window.OpenSide(side);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var menu = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(),
                    candidate => candidate.ItemsSource?.OfType<string>().Any(label => label.StartsWith("GPT-6 Astra", StringComparison.Ordinal)) == true);
                var card = menu.GetVisualAncestors().OfType<Border>().First(border => border.CornerRadius.TopLeft == 12);
                Assert.True(menu.IsEffectivelyVisible && menu.Bounds.Width > 0);
                Assert.True(menu.IsEnabled && menu.Focusable);
                var left = menu.TranslatePoint(default, card)!.Value.X;
                Assert.InRange(left, 0, card.Bounds.Width - menu.Bounds.Width + 1);
                var status = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == Strings.T("waiting"));
                var menuRect = new Rect(menu.TranslatePoint(default, card)!.Value, menu.Bounds.Size);
                var statusRect = new Rect(status.TranslatePoint(default, card)!.Value, status.Bounds.Size);
                Assert.False(menuRect.Deflate(1).Intersects(statusRect));
            }
        }
        finally { window.Close(); Strings.CurrentLanguage = oldLanguage; }
    }

    [AvaloniaFact]
    public void Work_finished_shows_three_lines_first_and_details_closed()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(SampleState.Finished());
            window.UpdateLayout();

            // Find the fold for Steps and results:
            var folds = window.GetVisualDescendants()
                .Where(c => c.GetType().Name == "FoldBox")
                .ToList();

            var stepsFold = folds.FirstOrDefault(f =>
            {
                var textBlocks = f.GetVisualDescendants().OfType<TextBlock>().ToList();
                return textBlocks.Any(tb => tb.Text == Strings.T("Steps and results"));
            });

            Assert.NotNull(stepsFold);
            var prop = stepsFold.GetType().GetProperty("IsExpanded");
            Assert.NotNull(prop);
            Assert.False((bool)prop.GetValue(stepsFold)!);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Settings_shows_advanced_section_closed_by_default()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            window.OpenSide("settings");
            window.UpdateLayout();

            var folds = window.GetVisualDescendants()
                .Where(c => c.GetType().Name == "FoldBox")
                .ToList();

            var advFold = folds.FirstOrDefault(f =>
            {
                var textBlocks = f.GetVisualDescendants().OfType<TextBlock>().ToList();
                return textBlocks.Any(tb => tb.Text == Strings.T("Advanced settings"));
            });

            Assert.NotNull(advFold);
            var prop = advFold.GetType().GetProperty("IsExpanded");
            Assert.NotNull(prop);
            Assert.False((bool)prop.GetValue(advFold)!);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData(true)]  // Dark theme
    [InlineData(false)] // Light theme
    public void Theme_contrast_meets_accessibility_minimums(bool dark)
    {
        try
        {
            Palette.Apply(dark, null);
            var text = Palette.ColorOf(Palette.Text);
            var muted = Palette.ColorOf(Palette.Muted);
            var card = Palette.ColorOf(Palette.Card);
            var bg = Palette.ColorOf(Palette.Background);

            // Body text against card and background >= 4.5:1
            Assert.True(ContrastRatio(text, card) >= 4.5, $"Text against Card contrast ratio in {(dark ? "dark" : "light")} theme must be >= 4.5");
            Assert.True(ContrastRatio(text, bg) >= 4.5, $"Text against Background contrast ratio in {(dark ? "dark" : "light")} theme must be >= 4.5");

            // Secondary / muted text contrast >= 4.5:1
            Assert.True(ContrastRatio(muted, card) >= 4.5, $"Muted against Card contrast ratio in {(dark ? "dark" : "light")} theme must be >= 4.5");
            Assert.True(ContrastRatio(muted, bg) >= 4.5, $"Muted against Background contrast ratio in {(dark ? "dark" : "light")} theme must be >= 4.5");
        }
        finally { Palette.Apply(true, null); }
    }

    [Fact]
    public void Sample_state_contains_only_sample_paths_no_real_user_paths()
    {
        var finished = SampleState.Finished().ToJsonString();
        var working = SampleState.Working().ToJsonString();

        foreach (var json in new[] { finished, working })
        {
            Assert.DoesNotContain("D:\\benit", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("C:\\Users\\benit", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("@users.noreply.github.com", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("github.com/benitz94", json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Repeated_crew_events_keep_neighbour_and_kind_boundaries()
    {
        var snapshot = JsonNode.Parse("""
        {
          "asks": [],
          "execution": {
            "timeline": [
              { "projectId": "p", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-22T10:00:00Z", "summary": "Add the chart: Finished Add the chart." },
              { "projectId": "p", "type": "SUBTASK_STARTED", "createdAt": "2026-11-22T10:01:00Z", "summary": "Add the chart" },
              { "projectId": "p", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-22T10:02:00Z", "summary": "Add the chart: Finished Add the chart." },
              { "projectId": "q", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-22T10:03:00Z", "summary": "Add the chart: Finished Add the chart." },
              { "projectId": "p", "type": "WORKER_HEARTBEAT", "createdAt": "2026-11-22T10:04:00Z", "summary": "tick" },
              { "projectId": "p", "type": "SUBTASK_FAILED", "createdAt": "2026-11-22T10:05:00Z", "summary": "" },
              { "projectId": "p", "type": "SUBTASK_FAILED", "createdAt": "2026-11-22T10:05:30Z", "summary": "Build stopped." },
              { "projectId": "p", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-22T10:06:00Z", "summary": "Add the chart: Finished Add the chart." },
              { "projectId": "p", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-22T10:07:00Z", "summary": "Add the chart: Finished Add the chart." }
            ]
          }
        }
        """)!;
        var thread = ChatViews.Thread(snapshot, "p", _ => "");
        // Heartbeats, other projects and empty text are dropped. Crew records remain in one
        // collapsible group, while different neighbouring entries retain separate counts.
        var group = Assert.IsType<CrewGroupItem>(Assert.Single(thread));
        Assert.Equal(5, group.Entries.Count);
        Assert.Equal(("Step done: Add the chart", 1), (group.Entries[0].Text, group.Entries[0].Count));
        Assert.Equal("start", group.Entries[1].Kind);
        Assert.Equal(("Step done: Add the chart", 1), (group.Entries[2].Text, group.Entries[2].Count));
        Assert.Equal(("bad", "Build stopped."), (group.Entries[3].Kind, group.Entries[3].Text));
        Assert.Equal(("Step done: Add the chart", 2), (group.Entries[4].Text, group.Entries[4].Count));
    }

    [Fact]
    public void Long_event_text_is_kept_whole_and_a_broken_time_still_shows_the_event()
    {
        var longSummary = "Add the chart: Finished Add the chart. " + new string('x', 300);
        var snapshot = new JsonObject
        {
            ["asks"] = new JsonArray(),
            ["execution"] = new JsonObject
            {
                ["timeline"] = new JsonArray(
                    new JsonObject { ["projectId"] = "p", ["type"] = "SUBTASK_COMPLETED", ["createdAt"] = "not-a-time", ["summary"] = longSummary },
                    new JsonObject { ["projectId"] = "p", ["type"] = "SUBTASK_COMPLETED", ["createdAt"] = "also-bad", ["summary"] = longSummary }
                )
            }
        };
        var thread = ChatViews.Thread(snapshot, "p", _ => "");
        Assert.Single(thread);
        var group = Assert.IsType<CrewGroupItem>(thread[0]);
        var entry = Assert.Single(group.Entries);
        Assert.Equal(2, entry.Count);
        Assert.Equal(DateTimeOffset.MinValue, entry.At);
        Assert.EndsWith(new string('x', 300), entry.Text);
    }

    [Fact]
    public void Work_fallback_skips_verify_and_survives_missing_or_wrong_typed_fields()
    {
        var snapshot = JsonNode.Parse("""
        {
          "projects": [
            {
              "id": "p", "name": "Test",
              "megaTask": { "id": "m1", "title": "Weather page", "status": "COMPLETE" },
              "subTasks": [
                { "id": "s1", "title": "Build the forecast. Extra.", "detail": "Long worker instructions.", "status": "COMPLETE", "assignedModelId": "opus" },
                { "id": "s2", "title": "Verify the work independently against the job", "status": "COMPLETE", "assignedModelId": "astra" }
              ],
              "results": [
                { "subTaskId": "s1", "status": "COMPLETE", "summary": "Built the page. Extra." },
                { "subTaskId": "s2", "status": "COMPLETE", "summary": "Verified independently." }
              ]
            }
          ]
        }
        """)!;
        var view = ProjectViews.Project(snapshot, "p")!;
        Assert.Equal("Weather page", view.Work!.PlainSummary);
        Assert.Equal("fallback", view.Work.PlainSummaryFrom);
        Assert.Equal("Build the forecast.", view.Work.Steps[0].PlainLine);
        Assert.Equal("Long worker instructions.", view.Work.Steps[0].Instruction);
        Assert.Equal("Checks the whole work and runs the tests.", view.Work.Steps[1].PlainLine);

        var corrupt = JsonNode.Parse("""
        {
          "projects": [
            {
              "id": "p", "name": "Test",
              "megaTask": { "id": "m1", "title": "Weather page", "leadSummary": 12, "status": "COMPLETE" },
              "subTasks": [
                { "id": "s1", "title": "Build it", "leadLine": 12, "plainLine": "", "status": "COMPLETE" }
              ],
              "results": [ { "subTaskId": "s1", "status": "FAILED", "summary": "Boom." } ]
            }
          ]
        }
        """)!;
        var recovered = ProjectViews.Project(corrupt, "p")!;
        Assert.Equal("Weather page", recovered.Work!.PlainSummary);
        Assert.Equal("fallback", recovered.Work.PlainSummaryFrom);
        Assert.Equal("Build it", recovered.Work.Steps[0].PlainLine);
    }

    [Fact]
    public void Engine_plain_summary_wins_over_the_local_fallback()
    {
        var snapshot = JsonNode.Parse("""
        {
          "projects": [
            {
              "id": "p", "name": "Test",
              "megaTask": { "id": "m1", "title": "Weather page", "status": "COMPLETE", "leadSummary": "Ignored because plain is set." },
              "subTasks": [ { "id": "s1", "title": "Build it", "status": "COMPLETE" } ],
              "results": [ { "subTaskId": "s1", "status": "COMPLETE", "summary": "Built it." } ],
              "plain": { "summary": "Lead summary from the engine.", "summaryFrom": "lead" }
            }
          ]
        }
        """)!;
        var view = ProjectViews.Project(snapshot, "p")!;
        Assert.Equal("Lead summary from the engine.", view.Work!.PlainSummary);
        Assert.Equal("lead", view.Work.PlainSummaryFrom);
    }

    static IEnumerable<string> Texts(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "");

    static Button? ButtonNamed(Control root, string label) =>
        root.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == label));

    [AvaloniaFact]
    public void Files_panel_shows_commit_controls_after_changed_files_with_or_without_work()
    {
        foreach (var hasWork in new[] { true, false })
        {
            var window = new MainWindow("v0.2.24");
            window.Show();
            try
            {
                var state = SampleState.Finished();
                state["projects"]![0]!["folder"] = "/sample/weather";
                if (!hasWork)
                {
                    state["projects"]![0]!["megaTask"] = null;
                    state["projects"]![0]!["megaTaskId"] = null;
                }
                Assert.Equal(hasWork, ProjectViews.Project(state, "weather")!.Work != null);
                window.Show(state);
                window.ShowRepo("weather", hasWork ? "MT-1" : "", JsonNode.Parse("""{ "local": { "exists": true, "git": true, "branch": "main", "uncommitted": 2, "changes": [" M docs/a.md", "?? new.txt"] } }""")!);
                window.OpenSide("files");
                window.UpdateLayout();

                var section = window.GetVisualDescendants().OfType<StackPanel>().Single(panel =>
                    panel.Children.Any(child => child.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "docs/a.md") && !child.GetVisualDescendants().OfType<TextBox>().Any(box => box.AcceptsReturn)) &&
                    panel.Children.Any(child => child.GetVisualDescendants().OfType<TextBox>().Any(box => box.AcceptsReturn)));
                var fileIndex = section.Children.ToList().FindIndex(child => child.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "new.txt"));
                var gitIndex = section.Children.ToList().FindIndex(child => child.GetVisualDescendants().OfType<TextBox>().Any(box => box.AcceptsReturn));
                Assert.True(fileIndex >= 0 && gitIndex > fileIndex);
                var git = section.Children[gitIndex];
                var message = Assert.Single(git.GetVisualDescendants().OfType<TextBox>());
                if (!hasWork) Assert.Equal(Strings.T("Work by the crew"), message.Text);
                Assert.NotNull(ButtonNamed(git, "Commit"));
                Assert.NotNull(ButtonNamed(git, "Commit and push"));
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaFact]
    public void Files_panel_offers_push_when_clean_and_ahead()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            var state = SampleState.Finished();
            state["projects"]![0]!["folder"] = "/sample/weather";
            window.Show(state);
            window.ShowRepo("weather", "MT-1", JsonNode.Parse("""{ "local": { "exists": true, "git": true, "branch": "main", "uncommitted": 0, "changes": [] }, "comparison": { "ahead": 1 } }""")!);
            window.OpenSide("files");
            window.UpdateLayout();
            Assert.NotNull(ButtonNamed(window, "Push 1 commit to GitHub"));
            Assert.Contains("Nothing changed. The folder matches the last commit.", Texts(window));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Files_panel_renders_inspector_porcelain_and_updates_commit_box_across_state_changes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pw-ui-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempDir, ".git"));
        File.WriteAllText(Path.Combine(tempDir, ".git", "config"), "[core]\n\trepositoryformatversion = 0\n");
        var canonical = ProjectWorkspace.LinkedWorkspace(tempDir)!;
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            var inspector = Repository.CreateRepositoryInspector(execute: (_, args, _) =>
                Task.FromResult(args.Contains("--show-toplevel")
                    ? new RepoExecResult(true, canonical, null)
                    : args.Contains("symbolic-ref")
                        ? new RepoExecResult(true, "main", null)
                        : args.Contains("--porcelain")
                            ? new RepoExecResult(true, " M docs/a.md\r\n\r\n?? new.txt\r\n", null)
                            : new RepoExecResult(true, "", null)));
            var inspected = JsonNode.Parse((await inspector(new JsonObject { ["folder"] = canonical }, true)).ToJsonString())!;

            // Start with no work, then show inspected changes, then attach work and verify default message updates.
            var noWork = SampleState.Finished();
            noWork["projects"]![0]!["folder"] = canonical;
            noWork["projects"]![0]!["megaTask"] = null;
            noWork["projects"]![0]!["megaTaskId"] = null;
            window.Show(noWork);
            window.OpenSide("files");

            window.ShowRepo("weather", "", JsonNode.Parse("""{ "local": { "exists": true, "git": true, "branch": "main", "uncommitted": 0, "changes": [] } }""")!);
            window.UpdateLayout();
            Assert.Null(ButtonNamed(window, "Commit"));

            window.ShowRepo("weather", "", inspected);
            window.UpdateLayout();
            var texts = Texts(window).ToList();
            Assert.Contains("docs/a.md", texts);
            Assert.Contains("new.txt", texts);
            Assert.DoesNotContain("ocs/a.md", texts);

            var section = window.GetVisualDescendants().OfType<StackPanel>().Single(panel =>
                panel.Children.Any(child => child.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "docs/a.md") && !child.GetVisualDescendants().OfType<TextBox>().Any(b => b.AcceptsReturn)) &&
                panel.Children.Any(child => child.GetVisualDescendants().OfType<TextBox>().Any(b => b.AcceptsReturn)));
            Assert.Contains(section.Children, child =>
            {
                var childTexts = child.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                return childTexts.Contains("changed") && childTexts.Contains("docs/a.md");
            });
            Assert.Contains(section.Children, child =>
            {
                var childTexts = child.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                return childTexts.Contains("new") && childTexts.Contains("new.txt");
            });

            var initialBox = Assert.Single(section.Children.Last().GetVisualDescendants().OfType<TextBox>());
            Assert.Equal(Strings.T("Work by the crew"), initialBox.Text);

            // Attaching a work item refreshes the Files panel default commit message when unedited.
            var withWork = SampleState.Finished();
            withWork["projects"]![0]!["folder"] = canonical;
            var expectedDefault = CommitMessages.Default(ProjectViews.Project(withWork, "weather")!.Work!);
            window.Show(withWork);
            window.UpdateLayout();
            var workSection = window.GetVisualDescendants().OfType<StackPanel>().Single(panel =>
                panel.Children.Any(child => child.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "docs/a.md") && !child.GetVisualDescendants().OfType<TextBox>().Any(b => b.AcceptsReturn)) &&
                panel.Children.Any(child => child.GetVisualDescendants().OfType<TextBox>().Any(b => b.AcceptsReturn)));
            var box = Assert.Single(workSection.Children.Last().GetVisualDescendants().OfType<TextBox>());
            Assert.Equal(expectedDefault, box.Text);

            // Editing the message keeps it across a Files-panel re-render, and Showing X of Y precedes GitBox.
            box.Text = "";
            box.Focus();
            window.KeyTextInput("Custom commit message");
            Dispatcher.UIThread.RunJobs();
            var withShowingNotice = inspected.DeepClone();
            withShowingNotice["local"]!["uncommitted"] = 5;
            withShowingNotice["comparison"]!["ahead"] = 1;
            window.ShowRepo("weather", "MT-1", JsonNode.Parse(withShowingNotice.ToJsonString())!);
            window.UpdateLayout();

            var updatedSection = window.GetVisualDescendants().OfType<StackPanel>().Single(panel =>
                panel.Children.Any(child => child.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "docs/a.md") && !child.GetVisualDescendants().OfType<TextBox>().Any(b => b.AcceptsReturn)) &&
                panel.Children.Any(child => child.GetVisualDescendants().OfType<TextBox>().Any(b => b.AcceptsReturn)));
            var showingIndex = updatedSection.Children.ToList().FindIndex(child => child is TextBlock tb && tb.Text == "Showing 2 of 5.");
            var gitIndex = updatedSection.Children.ToList().FindIndex(child => child.GetVisualDescendants().OfType<TextBox>().Any(b => b.AcceptsReturn));
            Assert.True(showingIndex >= 0 && gitIndex > showingIndex);
            var keptBox = Assert.Single(updatedSection.Children[gitIndex].GetVisualDescendants().OfType<TextBox>());
            Assert.Equal("Custom commit message", keptBox.Text);

            // Transitioning to clean + ahead replaces Commit controls with Push 2 commits to GitHub.
            window.ShowRepo("weather", "MT-1", JsonNode.Parse("""{ "local": { "exists": true, "git": true, "branch": "main", "uncommitted": 0, "changes": [] }, "comparison": { "ahead": 2 } }""")!);
            window.UpdateLayout();
            Assert.Null(ButtonNamed(window, "Commit"));
            Assert.NotNull(ButtonNamed(window, "Push 2 commits to GitHub"));
        }
        finally
        {
            window.Close();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void Work_finished_shows_the_three_lines_the_action_and_body_text_large_enough()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(SampleState.Finished());
            window.UpdateLayout();
            var texts = Texts(window).ToList();
            Assert.Contains("Built the 7-day forecast page with temperature charts. All unit and integration tests pass.", texts);
            Assert.Contains("Tests passed and verification confirmed the goal.", texts);
            Assert.Contains("Try the result in the project folder.", texts);
            Assert.NotNull(ButtonNamed(window, "Open project folder"));
            var body = window.GetVisualDescendants().OfType<TextBlock>()
                .Where(block => block.Text is "Built the 7-day forecast page with temperature charts. All unit and integration tests pass."
                    or "Tests passed and verification confirmed the goal."
                    or "Try the result in the project folder.");
            Assert.All(body, block => Assert.True(block.FontSize >= 14, block.Text + " is " + block.FontSize));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Failed_check_and_an_open_decision_stand_out_on_work_finished()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            var failed = SampleState.Finished();
            var results = (JsonArray)failed["projects"]![0]!["results"]!;
            results.Add(JsonNode.Parse("""{ "subTaskId": "s2", "status": "FAILED", "summary": "Time zone tests failed." }""")!);
            window.Show(failed);
            window.UpdateLayout();
            Assert.Contains("Verification failed: Time zone tests failed.", Texts(window));
            Assert.NotNull(ButtonNamed(window, "Tell the lead to fix it"));

            // A decision the worker named but Planwharf or the lead already answered is not asked again.
            var answered = SampleState.Finished();
            ((JsonArray)answered["projects"]![0]!["results"]!).Add(JsonNode.Parse("""{ "subTaskId": "s2", "status": "COMPLETE", "summary": "Covered time zones.\nNeeds your decision: keep the sample charts? | suggestion: yes | breaks: no" }""")!);
            window.Show(answered);
            window.UpdateLayout();
            Assert.DoesNotContain("Needs your decision", Texts(window));
            Assert.Contains("Tests passed and verification confirmed the goal.", Texts(window));
            Assert.Contains("Try the result in the project folder.", Texts(window));

            // Job 80b: an open decision is answered inline in the thread as an orange box.
            // A suggestion without recorded choices adds fallback acceptance alongside Yes and No.
            var decided = SampleState.Finished();
            decided["projects"]![0]!["openDecisions"] = JsonNode.Parse("""[{ "id": "d1", "projectId": "weather", "text": "Keep the sample charts?", "suggestion": "Keep them", "at": "2026-11-11T15:55:00Z" }]""");
            window.Show(decided);
            window.UpdateLayout();
            Assert.Contains("Tests passed and verification confirmed the goal.", Texts(window));
            Assert.Contains("Keep the sample charts?", Texts(window));
            Assert.Contains("Suggestion: Keep them", Texts(window));
            var decisionCard = Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(),
                card => card.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Keep the sample charts?"));
            Assert.Same(Palette.Warn, decisionCard.BorderBrush);
            Assert.Same(Palette.WarnSoft, decisionCard.Background);
            var workCard = Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(),
                card => card.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Work finished"));
            Assert.Same(workCard.Parent, decisionCard.Parent);
            Assert.Contains("Answer the decision below to go on.", Texts(workCard));
            Assert.DoesNotContain("Keep the sample charts?", Texts(workCard));
            Assert.DoesNotContain("Lead asks for your decision", Texts(workCard));
            Assert.Equal(1, Texts(window).Count(text => text == "Lead asks for your decision"));
            Assert.NotNull(ButtonNamed(window, "Accept suggestion"));
            Assert.NotNull(ButtonNamed(window, "Yes"));
            Assert.NotNull(ButtonNamed(window, "No"));
            Assert.NotNull(ButtonNamed(window, "Let the lead decide"));
            Assert.NotNull(ButtonNamed(window, "Send"));
            Assert.Null(ButtonNamed(window, "Answer decision"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Work_is_not_finished_while_the_lead_is_still_checking_it()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            // Every step is done, but the crew is still on: the lead checks the result and may send it back.
            window.Show(SampleState.Finished(stopReason: null));
            window.UpdateLayout();
            Assert.Contains("Planwharf is checking the result", Texts(window));
            Assert.DoesNotContain("Work finished", Texts(window));
            Assert.DoesNotContain(Texts(window), text => text.StartsWith("Push ") || text.StartsWith("Commit"));
            Assert.Null(ButtonNamed(window, "Open project folder"));

            // The lead said the goal is reached: now it is finished.
            window.Show(SampleState.Finished());
            window.UpdateLayout();
            Assert.Contains("Work finished", Texts(window));
            Assert.DoesNotContain("Planwharf is checking the result", Texts(window));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_top_bar_has_no_pull_requests_button()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(SampleState.Finished());
            window.UpdateLayout();
            Assert.NotNull(ButtonNamed(window, "Decisions"));
            Assert.Null(ButtonNamed(window, "Pull requests"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Long_events_offer_more_and_step_instructions_start_closed()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            var working = SampleState.Working();
            var timeline = (JsonArray)working["execution"]!["timeline"]!;
            timeline.Add(JsonNode.Parse("""{ "projectId": "weather", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-11T16:00:00Z", "summary": "Implement the whole job.: Finished Implement the whole job. Extra notes that make this event long enough to hide behind more." }""")!);
            window.Show(working);
            window.UpdateLayout();
            var group = Assert.Single(ChatCrewTests.Groups(window));
            ChatCrewTests.Click(group);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Implement the whole job.: Finished Implement the whole job. Extra notes that make this event long enough to hide behind more.");
            Assert.Null(ButtonNamed(window, "more"));

            var folds = window.GetVisualDescendants().Where(c => c.GetType().Name == "FoldBox").ToList();
            var instructions = folds.FirstOrDefault(fold =>
                fold.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == Strings.T("Instructions")));
            Assert.NotNull(instructions);
            var prop = instructions!.GetType().GetProperty("IsExpanded");
            Assert.False((bool)prop!.GetValue(instructions)!);

            window.OpenSide("team");
            window.UpdateLayout();
            var teamFolds = window.GetVisualDescendants().Where(c => c.GetType().Name == "FoldBox").ToList();
            var limit = teamFolds.FirstOrDefault(fold =>
                fold.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == Strings.T("Limit and tools")));
            Assert.NotNull(limit);
            Assert.False((bool)limit!.GetType().GetProperty("IsExpanded")!.GetValue(limit)!);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Thread_keeps_the_last_sixty_events_and_is_safe_to_read_together()
    {
        var timeline = new JsonArray();
        for (var i = 0; i < 80; i++)
            timeline.Add(new JsonObject
            {
                ["projectId"] = "p",
                ["type"] = "SUBTASK_COMPLETED",
                ["createdAt"] = $"2026-11-22T10:{i:00}:00Z",
                ["summary"] = "Add the chart: Finished Add the chart."
            });
        var snapshot = new JsonObject { ["asks"] = new JsonArray(), ["execution"] = new JsonObject { ["timeline"] = timeline } };
        var thread = ChatViews.Thread(snapshot, "p", _ => "");
        Assert.Single(thread);
        Assert.Equal(60, Assert.Single(Assert.IsType<CrewGroupItem>(thread[0]).Entries).Count);

        var copies = new IReadOnlyList<ThreadItem>[16];
        Parallel.For(0, copies.Length, i => copies[i] = ChatViews.Thread(snapshot, "p", _ => ""));
        Assert.All(copies, copy =>
        {
            Assert.Single(copy);
            Assert.Equal(60, Assert.Single(Assert.IsType<CrewGroupItem>(copy[0]).Entries).Count);
        });
    }

    static TextBlock WorkFinishedLeadLine(MainWindow window)
    {
        var panel = window.GetVisualDescendants()
            .OfType<StackPanel>()
            .First(sp => sp.Children.Count >= 2
                && sp.Children[1] is TextBlock
                && sp.Children[0].GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.Text == Strings.T("Work finished")));
        return (TextBlock)panel.Children[1];
    }

    static JsonNode ShoppingListSnapshot(string? leadSummary, string? megaTitle, string? megaGoal, string? projectGoal, string stepSummary) =>
        new JsonObject
        {
            ["mode"] = "auto",
            ["autonomy"] = new JsonObject
            {
                ["shop"] = new JsonObject { ["enabled"] = true, ["stopReason"] = "GOAL_REACHED" }
            },
            ["models"] = new JsonArray
            {
                new JsonObject { ["id"] = "opus", ["label"] = "Opus 5.5" },
                new JsonObject { ["id"] = "astra", ["label"] = "GPT-6 Astra" }
            },
            ["asks"] = new JsonArray(),
            ["execution"] = new JsonObject { ["timeline"] = new JsonArray() },
            ["projects"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "shop",
                    ["name"] = "Shopping list",
                    ["label"] = "Done",
                    ["status"] = "complete",
                    ["goal"] = projectGoal,
                    ["megaTaskId"] = "MT-shop",
                    ["megaTask"] = new JsonObject
                    {
                        ["id"] = "MT-shop",
                        ["title"] = megaTitle,
                        ["goal"] = megaGoal,
                        ["leadSummary"] = leadSummary,
                        ["status"] = "COMPLETE",
                        ["approvedAt"] = "2026-12-09T19:00:00Z",
                        ["completedAt"] = "2026-12-09T19:05:00Z"
                    },
                    ["subTasks"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["id"] = "s1",
                            ["title"] = "Implement shopping list changes",
                            ["status"] = "COMPLETE",
                            ["assignedModelId"] = "opus"
                        },
                        new JsonObject
                        {
                            ["id"] = "s2",
                            ["title"] = "Verify the work independently against the job.",
                            ["status"] = "COMPLETE",
                            ["assignedModelId"] = "astra"
                        }
                    },
                    ["results"] = new JsonArray
                    {
                        new JsonObject { ["subTaskId"] = "s1", ["status"] = "COMPLETE", ["summary"] = stepSummary },
                        new JsonObject { ["subTaskId"] = "s2", ["status"] = "COMPLETE", ["summary"] = "All tests passed." }
                    }
                }
            }
        };

    [AvaloniaFact]
    public void Work_finished_shows_whole_work_summary_for_shopping_list_examples_without_cutting()
    {
        // Example 1: last build step contains a colon inside "(private: true)" while leadSummary is absent.
        // Whole-work summary (mega-task title) must be shown rather than cutting at "(private".
        const string stepWithColon = "Created package.json (private: true) and added scripts.";
        const string megaTitle = "Build a shopping-list app with tests/shopping-list.test.mjs.";
        const string megaGoal = "Create a shopping list app (items: milk, bread) with tests.";
        var ex1 = ShoppingListSnapshot(leadSummary: null, megaTitle: megaTitle, megaGoal: megaGoal, projectGoal: megaGoal, stepSummary: stepWithColon);

        var ex1View = ProjectViews.Project(ex1, "shop")!;
        Assert.Equal(megaTitle, ex1View.Work!.PlainSummary);
        Assert.Equal("fallback", ex1View.Work.PlainSummaryFrom);

        var w1 = new MainWindow("v0.2.24");
        w1.Show();
        try
        {
            w1.Show(ex1);
            w1.UpdateLayout();
            var lead1 = WorkFinishedLeadLine(w1);
            Assert.Equal(megaTitle, lead1.Text);
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, lead1.TextWrapping);
            Assert.DoesNotContain(Texts(w1), text => text.Contains("Created package.json (private", StringComparison.Ordinal) && !text.Contains("(private: true)", StringComparison.Ordinal));
        }
        finally { w1.Close(); }

        // Example 2a: leadSummary contains dotted filenames, a colon, >2 sentences, and >280 chars.
        const string longLeadSummary =
            "Extended tests/shopping-list.test.mjs without modifying index.html. " +
            "Updated package.json (private: true) scripts and verified the shopping-list store handles adding, toggling, and removing items cleanly. " +
            "All 18 unit tests and end-to-end checks passed with zero changes to existing markup or styles.";
        Assert.True(longLeadSummary.Length > 280);

        var ex2a = ShoppingListSnapshot(leadSummary: longLeadSummary, megaTitle: megaTitle, megaGoal: megaGoal, projectGoal: megaGoal, stepSummary: stepWithColon);
        var ex2aView = ProjectViews.Project(ex2a, "shop")!;
        Assert.Equal(longLeadSummary, ex2aView.Work!.PlainSummary);
        Assert.Equal("lead", ex2aView.Work.PlainSummaryFrom);

        var w2a = new MainWindow("v0.2.24");
        w2a.Show();
        try
        {
            w2a.Show(ex2a);
            w2a.UpdateLayout();
            var lead2a = WorkFinishedLeadLine(w2a);
            Assert.Equal(longLeadSummary, lead2a.Text);
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, lead2a.TextWrapping);
            Assert.Contains(longLeadSummary, Texts(w2a));
        }
        finally { w2a.Close(); }

        // Example 2b: dotted-filename summary as last build step with leadSummary absent falls back to mega-task title/goal.
        const string stepWithDots = "Extended tests/shopping-list.test.mjs without modifying index.html.";
        var ex2b = ShoppingListSnapshot(leadSummary: null, megaTitle: megaTitle, megaGoal: megaGoal, projectGoal: megaGoal, stepSummary: stepWithDots);
        var ex2bView = ProjectViews.Project(ex2b, "shop")!;
        Assert.Equal(megaTitle, ex2bView.Work!.PlainSummary);
        Assert.Equal("fallback", ex2bView.Work.PlainSummaryFrom);

        var w2b = new MainWindow("v0.2.24");
        w2b.Show();
        try
        {
            w2b.Show(ex2b);
            w2b.UpdateLayout();
            var lead2b = WorkFinishedLeadLine(w2b);
            Assert.Equal(megaTitle, lead2b.Text);
            Assert.DoesNotContain("Extended tests/shopping-list.", Texts(w2b));
        }
        finally { w2b.Close(); }

        // Fallback to row["goal"] when megaTask title and goal are empty, and to "Work completed." when all whole-work text is absent.
        const string rowGoalWithColonAndDots = "Verify tests/shopping-list.test.mjs (mode: offline) without touching index.html.";
        var goalFallback = ShoppingListSnapshot(leadSummary: null, megaTitle: "", megaGoal: "", projectGoal: rowGoalWithColonAndDots, stepSummary: stepWithColon);
        var goalView = ProjectViews.Project(goalFallback, "shop")!;
        Assert.Equal(rowGoalWithColonAndDots, goalView.Work!.PlainSummary);
        Assert.Equal("fallback", goalView.Work.PlainSummaryFrom);

        var wGoal = new MainWindow("v0.2.24");
        wGoal.Show();
        try
        {
            wGoal.Show(goalFallback);
            wGoal.UpdateLayout();
            Assert.Equal(rowGoalWithColonAndDots, WorkFinishedLeadLine(wGoal).Text);
        }
        finally { wGoal.Close(); }

        var noWholeText = ShoppingListSnapshot(leadSummary: null, megaTitle: "", megaGoal: "", projectGoal: "", stepSummary: stepWithDots);
        var emptyView = ProjectViews.Project(noWholeText, "shop")!;
        Assert.Equal("", emptyView.Work!.PlainSummary);
        Assert.Equal("none", emptyView.Work.PlainSummaryFrom);

        var wEmpty = new MainWindow("v0.2.24");
        wEmpty.Show();
        try
        {
            wEmpty.Show(noWholeText);
            wEmpty.UpdateLayout();
            Assert.Equal(Strings.T("Work completed."), WorkFinishedLeadLine(wEmpty).Text);
        }
        finally { wEmpty.Close(); }

        // Updating leadSummary on an already-rendered MainWindow must refresh the Work finished line.
        var wLive = new MainWindow("v0.2.24");
        wLive.Show();
        try
        {
            wLive.Show(ex1);
            wLive.UpdateLayout();
            Assert.Equal(megaTitle, WorkFinishedLeadLine(wLive).Text);

            wLive.Show(ex2a);
            wLive.UpdateLayout();
            Assert.Equal(longLeadSummary, WorkFinishedLeadLine(wLive).Text);
        }
        finally { wLive.Close(); }

        // Fallback to megaTask["goal"] when megaTask["title"] is whitespace and project["goal"] is empty.
        const string megaGoalOnly = "Ship tests/shopping-list.test.mjs (private: true) without modifying index.html.";
        var megaGoalFallback = ShoppingListSnapshot(leadSummary: null, megaTitle: "   ", megaGoal: megaGoalOnly, projectGoal: "", stepSummary: stepWithColon);
        var megaGoalView = ProjectViews.Project(megaGoalFallback, "shop")!;
        Assert.Equal(megaGoalOnly, megaGoalView.Work!.PlainSummary);
        Assert.Equal("fallback", megaGoalView.Work.PlainSummaryFrom);

        // Whitespace-only engine plain.summary must not block fallback to the whole-work summary.
        var blankPlain = ShoppingListSnapshot(leadSummary: null, megaTitle: megaTitle, megaGoal: megaGoal, projectGoal: megaGoal, stepSummary: stepWithDots);
        blankPlain["projects"]![0]!["plain"] = new JsonObject { ["summary"] = "   ", ["summaryFrom"] = "none" };
        var blankPlainView = ProjectViews.Project(blankPlain, "shop")!;
        Assert.Equal(megaTitle, blankPlainView.Work!.PlainSummary);
        Assert.Equal("fallback", blankPlainView.Work.PlainSummaryFrom);
    }

    static void RenderFinished(JsonObject? checkOutcomes, Action<MainWindow, List<string>> assert, string? stopReason = "GOAL_REACHED")
    {
        var state = SampleState.Finished(stopReason: stopReason, includeCheckOutcomes: false);
        if (checkOutcomes != null)
            state["projects"]![0]!["checkOutcomes"] = checkOutcomes;
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(state);
            window.UpdateLayout();
            assert(window, Texts(window).ToList());
        }
        finally { window.Close(); }
    }

    static TextBlock? FindTextBlock(Control root, Func<string, bool> predicate) =>
        root.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(tb => predicate(tb.Text ?? ""));

    [AvaloniaFact]
    public void WorkCard_shows_Tests_did_not_run_in_warn_orange_across_all_not_run_causes()
    {
        var cases = new (string ExpectedLine, JsonObject CheckOutcomes)[]
        {
            ("Tests did not run: dotnet test", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 127 }])),
            ("Tests did not run: pytest", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "pytest", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1, ["output"] = "bash: pytest: command not found" }])),
            ("Tests did not run: vitest run", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "vitest run", ["provenance"] = CheckOutcomes.Observed, ["launchFailed"] = true }])),
            ("Tests did not run: cargo test", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "cargo test", ["status"] = "NOT_RUN" }])),
            ("Tests did not run", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "", ["provenance"] = CheckOutcomes.Observed, ["launchFailed"] = true }]))
        };

        foreach (var (expectedLine, outcomes) in cases)
        {
            RenderFinished(outcomes, (window, texts) =>
            {
                var line = FindTextBlock(window, text => text == expectedLine);
                Assert.NotNull(line);
                Assert.Equal(Palette.ColorOf(Palette.Warn), Palette.ColorOf(line!.Foreground!));
                Assert.Contains("Tests did not run", texts);
                Assert.DoesNotContain(texts, text => text.Contains("Tests passed", StringComparison.Ordinal));
                Assert.DoesNotContain("Goal reached", texts);
                Assert.Contains("The crew built the work, but a check could not start, so nobody knows yet if it works. Press Tell the lead to fix it, then Send.", texts);
                Assert.Contains("Work done, but a check did not run", texts);
                Assert.DoesNotContain("Work finished", texts);
                Assert.NotNull(ButtonNamed(window, "Tell the lead to fix it"));
            });
        }
    }

    [AvaloniaFact]
    public void With_unmet_checks_the_push_button_stays_next_to_tell_the_lead()
    {
        // Owner, 13 December 2026: "I pushed with the hidden button". The owner decides; the push is not hidden in the fold.
        var state = SampleState.Finished(includeCheckOutcomes: false);
        state["projects"]![0]!["folder"] = "/sample/weather";
        state["projects"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 127 }]);
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(state);
            window.ShowRepo("weather", "MT-1", JsonNode.Parse("""{ "local": { "exists": true, "git": true, "branch": "main", "uncommitted": 0, "changes": [] }, "comparison": { "ahead": 2 } }""")!);
            // As on the owner's screen: a side panel open, so the card is narrow.
            window.Width = 1920; window.Height = 1080;
            window.OpenSide("team");
            window.UpdateLayout();
            var tell = ButtonNamed(window, "Tell the lead to fix it");
            Assert.NotNull(tell);
            var line = (Panel)tell!.Parent!;
            var push = Assert.Single(line.Children.OfType<Button>(), button => Texts(button).Contains("Push 2 commits to GitHub"));
            // Both buttons stay inside the card (owner, 14 December 2026: the Push button stood past its edge).
            var card = (Control)((Control)line).Parent!;
            var right = push.TranslatePoint(new Avalonia.Point(push.Bounds.Width, 0), card)!.Value.X;
            Assert.True(right <= card.Bounds.Width + 0.5, $"Push ends at {right}, card is {card.Bounds.Width} wide");
            // Owner, 30 December 2026: with a check that did not pass, the fix is the main action and the push says what it does.
            Assert.Equal(Palette.ColorOf(Palette.Accent), Palette.ColorOf(tell.Background!));
            Assert.NotEqual(Palette.ColorOf(Palette.Accent), Palette.ColorOf(push.Background!));
            Assert.Contains("You can push now, but the problem goes to GitHub too.", Texts(window));
            if (Environment.GetEnvironmentVariable("PLANWHARF_PUSH_SHOT") is { Length: > 0 } shot) window.CaptureRenderedFrame()!.Save(shot);
        }
        finally { window.Close(); }
    }

    // Owner, 30 December 2026: "Stopped: checks unmet", a green "Finished" and "Work finished" on one screen, and a failed
    // check of which the card said only the command.
    [AvaloniaFact]
    public void A_failed_check_gives_one_state_and_says_how_every_run_ended()
    {
        const string command = "python3 -B exp/measure.py";
        JsonObject Ran(string attempt, int exit, string output, string? at) => new() { ["command"] = command, ["attemptId"] = attempt, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = exit, ["output"] = output, ["at"] = at };
        var state = SampleState.Finished(stopReason: "CHECKS_UNMET", includeCheckOutcomes: false);
        var project = state["projects"]![0]!;
        project["checkOutcomes"] = CheckOutcomes.Aggregate([Ran("attempt-7", 2, "no such file", "2026-12-30T11:07:00Z"), Ran("attempt-9", 1, "Traceback\nAssertionError: 9120 > 8000", null)]);
        ((JsonArray)project["results"]!).Add(new JsonObject { ["attemptId"] = "attempt-9", ["status"] = "COMPLETE", ["summary"] = "Measured.", ["createdAt"] = "2026-12-30T12:30:00Z" });
        var mega = (string?)project["megaTaskId"] is { Length: > 0 } id ? id : (string)project["megaTask"]!["id"]!;
        ((JsonArray)state["execution"]!["timeline"]!).Add(new JsonObject { ["id"] = "end", ["projectId"] = "weather", ["type"] = "MEGATASK_COMPLETED", ["createdAt"] = "2026-12-30T12:31:00Z",
            ["summary"] = "Completed Measure the memory. COMMITTED.", ["reference"] = new JsonObject { ["megaTaskId"] = mega } });
        var window = new MainWindow("v0.2.24") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Show(state);
            window.ShowRepo("weather", "MT-1", JsonNode.Parse("""{ "local": { "exists": true, "git": true, "branch": "main", "uncommitted": 0, "changes": [] }, "comparison": { "ahead": 2 } }""")!);
            window.UpdateLayout();
            var texts = Texts(window).ToList();
            Assert.Contains("Work done, but a check did not pass", texts);
            Assert.Contains("Checks failed", texts);
            Assert.Contains("Built, but a check did not pass: Measure the memory.", texts);
            foreach (var other in new[] { "Work finished", "Stopped: checks unmet", "Finished: Measure the memory.", "Goal reached", "Finished: check the result" }) Assert.DoesNotContain(other, texts);
            string At(string utc) => DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture).ToLocalTime().ToString("d MMM HH:mm", Strings.Culture);
            Assert.Contains("Run 1 of 2 · attempt 7 · " + At("2026-12-30T11:07:00Z") + " · exit code 2 · failed", texts);
            Assert.Contains("Run 2 of 2 · attempt 9 · step ended " + At("2026-12-30T12:30:00Z") + " · exit code 1 · failed", texts);
            Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(), block => block.Text == "Traceback\nAssertionError: 9120 > 8000");
            ButtonNamed(window, "Tell the lead to fix it")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBox>(), box => box.Text == "Fix the failed check. " + command + " (exit code 1)");
            if (Environment.GetEnvironmentVariable("PLANWHARF_CHECK_SHOT") is { Length: > 0 } shot) window.CaptureRenderedFrame()!.Save(shot);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void WorkCard_shows_failed_and_timed_out_checks_in_danger_red()
    {
        var cases = new (string ExpectedLine, string ExpectedBadge, JsonObject CheckOutcomes)[]
        {
            ("Tests failed: dotnet test", "Checks failed", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1 }])),
            ("Tests or checks failed.", "Checks failed", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 2 }])),
            ("Tests timed out: playwright test", "Checks timed out", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "playwright test", ["provenance"] = CheckOutcomes.Observed, ["timedOut"] = true }])),
            ("Tests timed out.", "Checks timed out", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "", ["provenance"] = CheckOutcomes.Observed, ["timedOut"] = true }]))
        };

        foreach (var (expectedLine, expectedBadge, outcomes) in cases)
        {
            RenderFinished(outcomes, (window, texts) =>
            {
                var line = FindTextBlock(window, text => text == expectedLine);
                Assert.NotNull(line);
                Assert.Equal(Palette.ColorOf(Palette.Danger), Palette.ColorOf(line!.Foreground!));
                Assert.Contains(expectedBadge, texts);
                Assert.DoesNotContain(texts, text => text.Contains("Tests passed", StringComparison.Ordinal));
                Assert.DoesNotContain("Goal reached", texts);
                Assert.Contains(texts, text => text.StartsWith("The crew built the work, but a check ", StringComparison.Ordinal) && text.EndsWith("Press Tell the lead to fix it, then Send.", StringComparison.Ordinal));
                Assert.Contains("Work done, but a check did not pass", texts);
                Assert.DoesNotContain("Work finished", texts);
                Assert.NotNull(ButtonNamed(window, "Tell the lead to fix it"));
            });
        }
    }

    [AvaloniaFact]
    public void WorkCard_shows_neutral_text_for_reported_only_unknown_and_zero_runtime_checks()
    {
        var cases = new (string ExpectedLine, Avalonia.Media.IBrush ExpectedBrush, JsonObject CheckOutcomes)[]
        {
            ("Tests were reported, but execution was not observed.", Palette.Warn, CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["status"] = "PASSED" }])),
            ("Check results could not be confirmed.", Palette.Warn, CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["status"] = "COMPLETE" }])),
            ("Check results could not be confirmed.", Palette.Warn, new JsonObject
            {
                ["schemaVersion"] = CheckOutcomes.SchemaVersion,
                ["outcome"] = CheckOutcomes.Unknown,
                ["runtimeChecks"] = 1,
                ["requiredChecks"] = 1,
                ["testsObserved"] = 0,
                ["testsReported"] = 0,
                ["entries"] = new JsonArray(),
                ["commands"] = new JsonArray(new JsonObject
                {
                    ["command"] = "npm test",
                    ["outcome"] = CheckOutcomes.Unknown,
                    ["required"] = true,
                    ["runtime"] = true
                })
            }),
            ("No runtime tests were required or run.", Palette.Muted, CheckOutcomes.Aggregate([])),
            ("No runtime tests were required or run.", Palette.Muted, CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["status"] = "SKIPPED" }]))
        };

        foreach (var (expectedLine, expectedBrush, outcomes) in cases)
        {
            RenderFinished(outcomes, (window, texts) =>
            {
                var line = FindTextBlock(window, text => text == expectedLine);
                Assert.NotNull(line);
                Assert.Equal(Palette.ColorOf(expectedBrush), Palette.ColorOf(line!.Foreground!));
                Assert.DoesNotContain(texts, text => text.Contains("Tests passed", StringComparison.Ordinal));
                Assert.DoesNotContain(texts, text => text.Contains("Tests finished", StringComparison.Ordinal));
            });
        }
    }

    [AvaloniaTheory]
    [InlineData("GOAL_REACHED")]
    [InlineData("LEAD_UNCONFIRMED")]
    [InlineData("UNREADABLE_LEAD_DECISION")]
    public void WorkCard_shows_neutral_legacy_line_when_checkOutcomes_are_absent(string stopReason)
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(SampleState.Finished(stopReason: stopReason, includeCheckOutcomes: false));
            window.UpdateLayout();
            var texts = Texts(window).ToList();
            var line = FindTextBlock(window, text => text == "No observed test results recorded.");
            Assert.NotNull(line);
            Assert.Equal(Palette.ColorOf(Palette.Warn), Palette.ColorOf(line!.Foreground!));
            Assert.DoesNotContain(texts, text => text.Contains("Tests passed", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, text => text.Contains("Tests finished", StringComparison.Ordinal));
            Assert.DoesNotContain("Goal reached", texts);
            Assert.Contains("Finished: check the result", texts);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("LEAD_UNCONFIRMED")]
    [InlineData("UNREADABLE_LEAD_DECISION")]
    public void WorkCard_shows_tests_passed_but_lead_unconfirmed_when_observed_pass_exists(string stopReason)
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(SampleState.Finished(stopReason: stopReason, includeCheckOutcomes: true));
            window.UpdateLayout();
            var texts = Texts(window).ToList();
            var line = FindTextBlock(window, text => text == "Tests passed, but the lead did not confirm the goal: check the result.");
            Assert.NotNull(line);
            Assert.Equal(Palette.ColorOf(Palette.Warn), Palette.ColorOf(line!.Foreground!));
            Assert.DoesNotContain("Tests finished, but the lead did not confirm the goal: check the result.", texts);
            Assert.DoesNotContain("Tests passed and verification confirmed the goal.", texts);
            Assert.Contains("Finished: check the result", texts);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void WorkCard_rerenders_when_only_checkOutcomes_change_on_open_window()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            // Same LEAD_UNCONFIRMED summary, transitioning from observed pass to did-not-run must redraw WorkCard.
            var initial = SampleState.Finished(stopReason: "LEAD_UNCONFIRMED", includeCheckOutcomes: true);
            window.Show(initial);
            window.UpdateLayout();
            var passedLine = FindTextBlock(window, text => text == "Tests passed, but the lead did not confirm the goal: check the result.");
            Assert.NotNull(passedLine);

            var updated = SampleState.Finished(stopReason: "LEAD_UNCONFIRMED", includeCheckOutcomes: false);
            updated["projects"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 127 }]);
            window.Show(updated);
            window.UpdateLayout();

            var didNotRunLine = FindTextBlock(window, text => text == "Tests did not run: dotnet test");
            Assert.NotNull(didNotRunLine);
            Assert.Equal(Palette.ColorOf(Palette.Warn), Palette.ColorOf(didNotRunLine!.Foreground!));
            Assert.Null(FindTextBlock(window, text => text == "Tests passed, but the lead did not confirm the goal: check the result."));

            // Same GOAL_REACHED summary, transitioning from unknown to reported-only must redraw WorkCard.
            var unknownState = SampleState.Finished(stopReason: "GOAL_REACHED", includeCheckOutcomes: false);
            unknownState["projects"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["status"] = "COMPLETE" }]);
            window.Show(unknownState);
            window.UpdateLayout();
            Assert.NotNull(FindTextBlock(window, text => text == "Check results could not be confirmed."));

            var reportedState = SampleState.Finished(stopReason: "GOAL_REACHED", includeCheckOutcomes: false);
            reportedState["projects"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["status"] = "PASSED" }]);
            window.Show(reportedState);
            window.UpdateLayout();
            Assert.NotNull(FindTextBlock(window, text => text == "Tests were reported, but execution was not observed."));
            Assert.Null(FindTextBlock(window, text => text == "Check results could not be confirmed."));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("did-not-run", "Tests did not run", "Tests did not run: dotnet test")]
    [InlineData("failed", "Checks failed", "Tests failed: dotnet test")]
    [InlineData("timed-out", "Checks timed out", "Tests timed out: dotnet test")]
    [InlineData("reported-only", "A check is not confirmed", "Tests were reported, but execution was not observed.")]
    [InlineData("legacy", "Finished: check the result", "No observed test results recorded.")]
    public void Top_badge_and_sidebar_list_render_warn_orange_for_unmet_and_legacy_megaTask_checks(
        string kind, string expectedStatus, string expectedCardLine)
    {
        var outcomes = kind switch
        {
            "did-not-run" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 127 }]),
            "failed" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1 }]),
            "timed-out" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["timedOut"] = true }]),
            "reported-only" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["status"] = "PASSED" }]),
            _ => null
        };

        var state = SampleState.Finished(stopReason: "GOAL_REACHED", includeCheckOutcomes: false);
        if (outcomes != null)
            state["projects"]![0]!["megaTask"]!["checkOutcomes"] = outcomes;

        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(state);
            window.UpdateLayout();

            // The Job 80c goal sidebar repeats the status as secondary text; this test covers
            // the top badge and the project list, so leave the goal sidebar out.
            var goalSidebar = window.GetVisualDescendants().OfType<Control>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "GoalSidebar");
            var statusBlocks = window.GetVisualDescendants().OfType<TextBlock>()
                .Where(tb => tb.Text == expectedStatus && !tb.GetVisualAncestors().Contains(goalSidebar))
                .ToList();
            Assert.True(statusBlocks.Count >= 2, $"Expected top badge and sidebar status '{expectedStatus}', found {statusBlocks.Count}");
            Assert.All(statusBlocks, tb => Assert.Equal(Palette.ColorOf(Palette.Warn), Palette.ColorOf(tb.Foreground!)));

            var topBadgeBorder = statusBlocks
                .Select(tb => tb.Parent as Border)
                .FirstOrDefault(b => b != null && Equals(b.Background, Palette.WarnSoft));
            Assert.NotNull(topBadgeBorder);

            Assert.NotNull(FindTextBlock(window, text => text == expectedCardLine));
            Assert.Null(FindTextBlock(window, text => text == "Goal reached"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void WorkCard_shows_tests_passed_in_accent_when_observed_pass_and_goal_reached()
    {
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(SampleState.Finished(stopReason: "GOAL_REACHED", includeCheckOutcomes: true));
            window.UpdateLayout();

            var line = FindTextBlock(window, text => text == "Tests passed and verification confirmed the goal.");
            Assert.NotNull(line);
            Assert.Equal(Palette.ColorOf(Palette.Accent), Palette.ColorOf(line!.Foreground!));

            var topBadge = window.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(tb => tb.Text == "Goal reached" && tb.Parent is Border b && Equals(b.Background, Palette.AccentSoft));
            Assert.NotNull(topBadge);
            Assert.Equal(Palette.ColorOf(Palette.Accent), Palette.ColorOf(topBadge!.Foreground!));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void WorkCard_never_shows_Tests_passed_for_LEAD_UNCONFIRMED_without_observed_pass()
    {
        var cases = new (string ExpectedLine, JsonObject? CheckOutcomes)[]
        {
            ("Tests were reported, but execution was not observed.", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["status"] = "PASSED" }])),
            ("Check results could not be confirmed.", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["status"] = "COMPLETE" }])),
            ("No runtime tests were required or run.", CheckOutcomes.Aggregate([])),
            ("No runtime tests were required or run.", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["status"] = "SKIPPED" }])),
            ("Tests did not run: dotnet test", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 127 }])),
            ("Tests failed: dotnet test", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1 }])),
            ("Tests timed out: dotnet test", CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["timedOut"] = true }])),
            ("No observed test results recorded.", null)
        };

        foreach (var (expectedLine, outcomes) in cases)
        {
            RenderFinished(outcomes, (window, texts) =>
            {
                Assert.NotNull(FindTextBlock(window, text => text == expectedLine));
                Assert.DoesNotContain(texts, text => text.Contains("Tests passed", StringComparison.Ordinal));
                Assert.DoesNotContain(texts, text => text.Contains("Tests finished", StringComparison.Ordinal));
            }, stopReason: "LEAD_UNCONFIRMED");
        }
    }
}
