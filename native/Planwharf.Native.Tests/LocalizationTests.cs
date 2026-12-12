using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Planwharf.Native.Tests;

[CollectionDefinition("Localization", DisableParallelization = true)]
public sealed class LocalizationCollection;

[Collection("Localization")]
public sealed class LocalizationTests : IDisposable
{
    readonly string previousLanguage = Strings.CurrentLanguage;
    readonly string previousFile = Prefs.File;
    readonly AlertOptions previousAlerts = Prefs.Alerts;
    readonly string previousTheme = Prefs.Theme, previousInk = Prefs.Ink, previousAccent = Prefs.Accent;
    readonly string directory = Path.Combine(AppContext.BaseDirectory, "localization-" + Guid.NewGuid().ToString("N"));

    public LocalizationTests()
    {
        Directory.CreateDirectory(directory);
        Prefs.File = Path.Combine(directory, "native-window.json");
    }

    public void Dispose()
    {
        Prefs.Save(theme: previousTheme, ink: previousInk, accent: previousAccent, alerts: previousAlerts);
        Prefs.File = previousFile;
        Directory.Delete(directory, true);
    }

    [Fact]
    public void Split_card_labels_have_explicit_Italian_text_without_translating_part_titles()
    {
        Assert.Equal("Troppo grande per una sola pull request: diviso in {0} parti",
            Strings.T("Too big for one pull request: split into {0} parts", "it"));
        Assert.Equal("Fai tutto in una volta", Strings.T("Do it all at once", "it"));
        Assert.Equal("Parte {0}: {1} · {2} · branch {3}", Strings.T("Part {0}: {1} · {2} · branch {3}", "it"));
        Assert.Equal("Owner's original goal", Strings.T("Owner's original goal", "it"));
        Assert.Equal("Do it all at once", Strings.T("Do it all at once", "en"));
    }

    [Fact]
    public void Split_chain_stop_reasons_have_localized_labels_and_sentences()
    {
        string[] codes = ["GOAL_PART_BUILT", "GOAL_PART_PR_CLOSED", "GOAL_SPLIT_PAUSED", "GOAL_PART_FAILED"];
        foreach (var code in codes)
        {
            var label = ProjectViews.StopLabel(code);
            var sentence = ProjectViews.StopSentence(code);
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.NotEqual("The crew stopped.", sentence);
            Assert.DoesNotContain(code.Replace('_', ' '), label, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(label, Strings.T(label, "it"));
            Assert.NotEqual(sentence, Strings.T(sentence, "it"));
        }
        Assert.Contains("Waiting", ProjectViews.StopLabel("GOAL_PART_BUILT"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Merge", ProjectViews.StopSentence("GOAL_PART_BUILT"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ProjectViews.StopLabel("GOAL_PART_FAILED"), ProjectViews.StopLabel("GOAL_PART_FAILED: worker crashed"));
        Assert.EndsWith(": worker crashed", ProjectViews.StopSentence("GOAL_PART_FAILED: worker crashed"), StringComparison.Ordinal);
        Assert.Equal("en", Strings.CurrentLanguage);
    }

    [Fact]
    public void Split_view_maps_multi_part_statuses_across_stages_and_restricts_whole_goal_override()
    {
        const string goal = "Deliver split feature across three PRs";
        var goalId = GoalSplitting.GoalId(goal);
        var row = new JsonObject
        {
            ["id"] = "alpha",
            ["goal"] = goal,
            ["megaTask"] = new JsonObject { ["id"] = "mt-1", ["taskId"] = "task-p1", ["status"] = "COMPLETE" },
            ["subTasks"] = new JsonArray(new JsonObject { ["status"] = "PENDING" }),
            ["goalSize"] = new JsonObject
            {
                ["verdict"] = "too-big",
                ["goalId"] = goalId,
                ["taskId"] = "task-parent",
                ["parts"] = new JsonArray(
                    new JsonObject { ["id"] = goalId + "-p1", ["title"] = "Part 1", ["branch"] = "feat/p1", ["status"] = "merged" },
                    new JsonObject { ["id"] = goalId + "-p2", ["title"] = "Part 2", ["branch"] = "feat/p2", ["status"] = "suggested" },
                    new JsonObject { ["id"] = goalId + "-p3", ["title"] = "Part 3", ["branch"] = "feat/p3", ["status"] = "suggested" })
            },
            ["goalSplit"] = new JsonObject
            {
                ["goalId"] = goalId,
                ["partId"] = goalId + "-p2",
                ["partNumber"] = 2,
                ["previousTaskId"] = "task-p1",
                ["stage"] = "preparing"
            }
        };

        // During preparing/prepared before part 2's task exists, previousTaskId keeps the split card visible.
        var preparing = ProjectViews.Split(row);
        Assert.NotNull(preparing);
        Assert.Equal(["merged", "building", "suggested"], preparing!.Parts.Select(p => p.Status));
        Assert.False(preparing.CanDoWhole);

        // Once part 3 finishes in complete stage, all parts appear merged.
        row["megaTask"]!["taskId"] = "task-p3";
        row["goalSize"]!["parts"]![1]!["status"] = "merged";
        row["goalSplit"]!["partId"] = goalId + "-p3";
        row["goalSplit"]!["partNumber"] = 3;
        row["goalSplit"]!["partTaskId"] = "task-p3";
        row["goalSplit"]!["stage"] = "complete";
        var complete = ProjectViews.Split(row)!;
        Assert.Equal(["merged", "merged", "merged"], complete.Parts.Select(p => p.Status));
        Assert.False(complete.CanDoWhole);

        // Even if partNumber is omitted on a READY_FOR_APPROVAL proposal, merged/built parts disallow Do it all at once.
        row["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        row["goalSplit"]!.AsObject().Remove("partNumber");
        row["goalSplit"]!["stage"] = "proposed";
        Assert.False(ProjectViews.Split(row)!.CanDoWhole);

        // Only an unstarted part 1 proposal allows Do it all at once.
        row["goalSize"]!["parts"]![0]!["status"] = "building";
        row["goalSize"]!["parts"]![1]!["status"] = "suggested";
        row["goalSize"]!["parts"]![2]!["status"] = "suggested";
        row["goalSplit"]!["partId"] = goalId + "-p1";
        row["goalSplit"]!["partNumber"] = 1;
        row["goalSplit"]!["partTaskId"] = "task-p1";
        row["megaTask"]!["taskId"] = "task-p1";
        Assert.True(ProjectViews.Split(row)!.CanDoWhole);

        // Dropped override keeps all parts dropped and disables Do it all at once.
        row["goalSize"]!["override"] = "whole";
        var dropped = ProjectViews.Split(row)!;
        Assert.Equal(["dropped", "dropped", "dropped"], dropped.Parts.Select(p => p.Status));
        Assert.False(dropped.CanDoWhole);
    }
}
