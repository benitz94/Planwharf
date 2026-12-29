using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class PipelineViewTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("pw view é ").FullName;
    const string ProjectAlpha = "proj-alpha";
    const string ProjectBeta = "proj-beta";
    const string Job1 = "job-1";
    const string Job2 = "job-2";

    public void Dispose()
    {
        for (var attempt = 0; Directory.Exists(root); attempt++)
        {
            try { Directory.Delete(root, true); }
            catch (IOException) when (attempt < 20) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(100); }
        }
    }

    string Attempts() => Path.Combine(root, "attempts");
    string JobDir(string proj, string job) => Path.Combine(Attempts(), "pipeline", proj, "jobs", job);

    void WriteJob(
        string proj,
        string job,
        string status,
        string risk = "low",
        long timeMs = 0,
        JsonObject? tokens = null,
        JsonObject? quota = null,
        string? awaitingOwnerReason = null)
    {
        var dir = JobDir(proj, job);
        Directory.CreateDirectory(dir);

        var obj = new JsonObject
        {
            ["summary"] = $"Job summary for {job}",
            ["id"] = job,
            ["projectId"] = proj,
            ["status"] = status,
            ["risk"] = risk,
            ["reportedTimeMs"] = timeMs
        };

        if (tokens is not null) obj["tokens"] = tokens;
        if (quota is not null) obj["quota"] = quota;
        if (awaitingOwnerReason is not null) obj["awaitingOwnerReason"] = awaitingOwnerReason;

        File.WriteAllText(Path.Combine(dir, "job.json"), obj.ToJsonString());
    }

    [Fact]
    public void View_ShowsSelectedProjectOnly_IgnoresOtherProjects()
    {
        WriteJob(ProjectAlpha, Job1, "building");
        WriteJob(ProjectBeta, Job2, "routing");

        var viewAlpha = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(viewAlpha.Jobs);
        Assert.Equal(Job1, viewAlpha.Jobs[0].JobId);
        Assert.Equal("building", viewAlpha.Jobs[0].Stage);

        var viewBeta = PipelineViews.ReadProjectView(Attempts(), ProjectBeta);
        Assert.Single(viewBeta.Jobs);
        Assert.Equal(Job2, viewBeta.Jobs[0].JobId);
        Assert.Equal("routing", viewBeta.Jobs[0].Stage);
    }

    [Fact]
    public void View_ApprovedJob_ShowsScheduleReason()
    {
        WriteJob(ProjectAlpha, Job1, "approved");
        var schedule = new PipelineRun.ScheduleRecord
        {
            Summary = "Schedule",
            ProjectId = ProjectAlpha,
            UpdatedAt = "2026-11-22T10:00:00Z",
            Running = [],
            Waiting =
            [
                new PipelineRun.WaitingSlot(Job1, PipelineRun.ReasonCap, "Cap reached")
            ]
        };
        PipelineRun.WriteScheduleAtomic(Attempts(), ProjectAlpha, schedule);

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(view.Jobs);
        Assert.Equal("approved", view.Jobs[0].Stage);
        Assert.Equal("approved (cap)", view.Jobs[0].StageDisplay);
        Assert.Equal(PipelineRun.ReasonCap, view.Jobs[0].ScheduleReason);
    }

    [Fact]
    public void View_NeedsYourDecision_ForAwaitingOwner_ReadyLocal_AndPullRequestWhenOwnerMerges()
    {
        WriteJob(ProjectAlpha, "job-await", "awaiting-owner");
        WriteJob(ProjectAlpha, "job-local", "ready-local");
        WriteJob(ProjectAlpha, "job-pr-med", "pull-request", risk: "medium");
        WriteJob(ProjectAlpha, "job-pr-low", "pull-request", risk: "low");

        var settings = new PipelineRun.PipelineRunSettings { MergeLowRisk = true };
        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha, settings);

        var map = view.Jobs.ToDictionary(j => j.JobId);
        Assert.True(map["job-await"].NeedsYourDecision);
        Assert.Equal("Needs your decision", map["job-await"].DecisionLabel);

        Assert.True(map["job-local"].NeedsYourDecision);
        Assert.Equal("Needs your decision", map["job-local"].DecisionLabel);

        Assert.True(map["job-pr-med"].NeedsYourDecision);
        Assert.Equal("Needs your decision", map["job-pr-med"].DecisionLabel);

        // Low risk when mergeLowRisk is on auto-merges, so not marked Needs your decision
        Assert.False(map["job-pr-low"].NeedsYourDecision);
        Assert.Null(map["job-pr-low"].DecisionLabel);
    }

    [Fact]
    public void View_QuotaDisplay_Unread_Reported_AndMissing()
    {
        // Unread quota
        var unreadQuota = new JsonObject
        {
            ["providerId"] = "anthropic",
            ["modelId"] = "claude-sonnet",
            ["unread"] = true
        };
        WriteJob(ProjectAlpha, "job-unread", "building", quota: unreadQuota);

        // Known quota
        var knownQuota = new JsonObject
        {
            ["providerId"] = "openai",
            ["modelId"] = "gpt-4",
            ["remainingPercent"] = 65
        };
        WriteJob(ProjectAlpha, "job-known", "building", quota: knownQuota);

        // Missing quota
        WriteJob(ProjectAlpha, "job-missing", "building", quota: null);

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var map = view.Jobs.ToDictionary(j => j.JobId);

        Assert.Equal("anthropic · claude-sonnet · unread", map["job-unread"].QuotaDisplay);
        Assert.Equal("openai · gpt-4 · 65%", map["job-known"].QuotaDisplay);
        Assert.Equal("not reported", map["job-missing"].QuotaDisplay);
    }

    [Fact]
    public void View_ElapsedTime_AndTokens()
    {
        var tokens = new JsonObject
        {
            ["input"] = 1200,
            ["output"] = 350
        };
        WriteJob(ProjectAlpha, Job1, "building", timeMs: 125000, tokens: tokens);

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(view.Jobs);
        Assert.Equal("2m 5s", view.Jobs[0].ElapsedTimeDisplay);
        Assert.Equal("1,550 tokens", view.Jobs[0].TokensDisplay);
    }

    [Fact]
    public void View_ButtonStates_CanMerge_CanRetryMerge_CanDrop()
    {
        WriteJob(ProjectAlpha, "job-pr", "pull-request");
        WriteJob(ProjectAlpha, "job-fail", "awaiting-owner", awaitingOwnerReason: PipelineRun.ReasonMergeFailed);
        WriteJob(ProjectAlpha, "job-merged", "merged");

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var map = view.Jobs.ToDictionary(j => j.JobId);

        Assert.True(map["job-pr"].CanMerge);
        Assert.False(map["job-pr"].CanRetryMerge);
        Assert.True(map["job-pr"].CanDrop);

        Assert.False(map["job-fail"].CanMerge);
        Assert.True(map["job-fail"].CanRetryMerge);
        Assert.True(map["job-fail"].CanDrop);

        Assert.False(map["job-merged"].CanMerge);
        Assert.False(map["job-merged"].CanRetryMerge);
        Assert.False(map["job-merged"].CanDrop);
    }

    [Fact]
    public void View_StageDetails_ShowsSummaryFirst_WithoutCredentials()
    {
        WriteJob(ProjectAlpha, Job1, "building");
        var dir = JobDir(ProjectAlpha, Job1);

        var intakeObj = new JsonObject
        {
            ["summary"] = "Evaluated intake request",
            ["risk"] = "low",
            ["secretApiKey"] = "SHOULD_NOT_LEAK"
        };
        File.WriteAllText(Path.Combine(dir, "intake.json"), intakeObj.ToJsonString());

        var prObj = new JsonObject
        {
            ["summary"] = "Created pull request #55",
            ["number"] = 55
        };
        File.WriteAllText(Path.Combine(dir, "pull-request.json"), prObj.ToJsonString());

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(view.Jobs);
        var details = view.Jobs[0].StageDetails;

        Assert.Equal(2, details.Count);
        Assert.Equal("Intake", details[0].StageName);
        Assert.Equal("Evaluated intake request", details[0].Summary);
        Assert.Equal("Pull Request", details[1].StageName);
        Assert.Equal("Created pull request #55", details[1].Summary);
        Assert.DoesNotContain("SHOULD_NOT_LEAK", details.Select(d => d.Summary));
    }


    [Fact]
    public void View_PartialStageFiles_DoesNotCrashOrAdvanceStatus()
    {
        WriteJob(ProjectAlpha, Job1, "building");
        var dir = JobDir(ProjectAlpha, Job1);

        // Valid intake
        File.WriteAllText(Path.Combine(dir, "intake.json"), new JsonObject { ["summary"] = "Valid intake" }.ToJsonString());

        // Corrupted/partial pull-request.json
        File.WriteAllText(Path.Combine(dir, "pull-request.json"), "{\"summary\": \"trunca");

        // Another job with totally unreadable/corrupted job.json
        var corruptedJobDir = JobDir(ProjectAlpha, "job-corrupted");
        Directory.CreateDirectory(corruptedJobDir);
        File.WriteAllText(Path.Combine(corruptedJobDir, "job.json"), "{ invalid-json ");

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);

        // Only the valid job row appears; the unreadable job.json is skipped and does not crash
        Assert.Single(view.Jobs);
        Assert.Equal(Job1, view.Jobs[0].JobId);
        Assert.Equal("building", view.Jobs[0].Stage);

        // The partial pull-request.json did not advance stage details
        Assert.Single(view.Jobs[0].StageDetails);
        Assert.Equal("Intake", view.Jobs[0].StageDetails[0].StageName);
        Assert.Equal("Valid intake", view.Jobs[0].StageDetails[0].Summary);
    }

    [Fact]
    public void View_ReadProjectView_PopulatesStageStripAndExplainer()
    {
        WriteJob(ProjectAlpha, Job1, "building");
        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);

        Assert.Single(view.Jobs);
        Assert.NotNull(view.Explainer);
        Assert.Equal(7, view.Explainer.Stages.Count);

        var strip = view.Jobs[0].Strip;
        Assert.NotNull(strip);
        Assert.Equal(7, strip.Stages.Count);
        Assert.Equal(PipelineStageStatus.Active, strip.Stages[3].Status);
        Assert.Equal(PipelineStageNames.BuildAndReview, strip.Stages[3].Id);
    }

    [Fact]
    public void IsPathInside_EnforcesStrictContainment()
    {
        var baseDir = Path.Combine(root, "base");
        var siblingDir = Path.Combine(root, "base-sibling", "child");
        var childDir = Path.Combine(baseDir, "child");
        var traversalDir = Path.Combine(baseDir, "..", "other");

        Assert.False(PipelineViews.IsPathInside(baseDir, baseDir));
        Assert.False(PipelineViews.IsPathInside(baseDir + Path.DirectorySeparatorChar, baseDir));
        Assert.False(PipelineViews.IsPathInside(baseDir, siblingDir));
        Assert.False(PipelineViews.IsPathInside(baseDir, traversalDir));
        Assert.False(PipelineViews.IsPathInside("", childDir));
        Assert.False(PipelineViews.IsPathInside(baseDir, "   "));
        Assert.True(PipelineViews.IsPathInside(baseDir, childDir));
    }

    [Fact]
    public void TryResolveProjectJobsDir_RejectsUnsafeInputs_AndResolvesValidPaths()
    {
        var rawAttempts = "  " + Attempts() + Path.DirectorySeparatorChar + "  ";
        Assert.True(PipelineViews.TryResolveProjectJobsDir(rawAttempts, ProjectAlpha, out var resolvedAttempts, out var resolvedJobs));
        Assert.Equal(Path.GetFullPath(Attempts()), resolvedAttempts);
        Assert.Equal(Path.GetFullPath(Path.Combine(Attempts(), "pipeline", ProjectAlpha, "jobs")), resolvedJobs);

        Assert.False(PipelineViews.TryResolveProjectJobsDir(null, ProjectAlpha, out _, out _));
        Assert.False(PipelineViews.TryResolveProjectJobsDir("   ", ProjectAlpha, out _, out _));
        Assert.False(PipelineViews.TryResolveProjectJobsDir("relative-attempts", ProjectAlpha, out _, out _));
        Assert.False(PipelineViews.TryResolveProjectJobsDir(Attempts(), null, out _, out _));
        Assert.False(PipelineViews.TryResolveProjectJobsDir(Attempts(), "   ", out _, out _));
        Assert.False(PipelineViews.TryResolveProjectJobsDir(Attempts(), "../other", out _, out _));
        Assert.False(PipelineViews.TryResolveProjectJobsDir(Attempts(), "a/b", out _, out _));
        Assert.False(PipelineViews.TryResolveProjectJobsDir(Attempts(), "a\\b", out _, out _));
        Assert.False(PipelineViews.TryResolveProjectJobsDir(Attempts(), ".hidden", out _, out _));
    }

    [Theory]
    [InlineData("../other")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData(".hidden")]
    [InlineData("   ")]
    [InlineData("")]
    public void View_RejectsUnsafeProjectIds_WithoutReadingOtherProjects(string unsafeProjectId)
    {
        WriteJob("other", "job-other", "building");
        var escapedDir = Path.Combine(Attempts(), "other", "jobs", "job-escaped");
        Directory.CreateDirectory(escapedDir);
        File.WriteAllText(Path.Combine(escapedDir, "job.json"), new JsonObject
        {
            ["id"] = "job-escaped",
            ["projectId"] = unsafeProjectId,
            ["status"] = "building",
            ["summary"] = "Should never be read"
        }.ToJsonString());

        var view = PipelineViews.ReadProjectView(Attempts(), unsafeProjectId);
        Assert.Empty(view.Jobs);
    }

    [Fact]
    public void View_RejectsRelativeAttemptsRoot_WithoutReadingJobs()
    {
        WriteJob(ProjectAlpha, Job1, "building");
        var view = PipelineViews.ReadProjectView(Path.Combine("relative", "attempts"), ProjectAlpha);
        Assert.Empty(view.Jobs);
    }

    [Fact]
    public void View_MismatchedScheduleProjectId_IsIgnored_AndBlankOrMatchingApplied()
    {
        WriteJob(ProjectAlpha, Job1, "approved");

        var schedulePath = PipelineRun.ScheduleFile(Attempts(), ProjectAlpha);
        Directory.CreateDirectory(Path.GetDirectoryName(schedulePath)!);

        // Mismatched projectId in schedule.json must not leak waiting reason
        var mismatched = new JsonObject
        {
            ["summary"] = "Schedule",
            ["schema"] = 1,
            ["projectId"] = ProjectBeta,
            ["updatedAt"] = "2026-11-22T10:00:00Z",
            ["running"] = new JsonArray(),
            ["waiting"] = new JsonArray
            {
                new JsonObject { ["jobId"] = Job1, ["reason"] = PipelineRun.ReasonCap, ["summary"] = "Leaked cap" }
            }
        };
        File.WriteAllText(schedulePath, mismatched.ToJsonString());

        var viewMismatch = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(viewMismatch.Jobs);
        Assert.Null(viewMismatch.Jobs[0].ScheduleReason);
        Assert.Equal("approved", viewMismatch.Jobs[0].StageDisplay);

        // Blank projectId in schedule.json is accepted for the owning project directory
        mismatched["projectId"] = "";
        File.WriteAllText(schedulePath, mismatched.ToJsonString());

        var viewBlank = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(viewBlank.Jobs);
        Assert.Equal(PipelineRun.ReasonCap, viewBlank.Jobs[0].ScheduleReason);
        Assert.Equal("approved (cap)", viewBlank.Jobs[0].StageDisplay);

        // Case-insensitive matching projectId is accepted
        mismatched["projectId"] = ProjectAlpha.ToUpperInvariant();
        File.WriteAllText(schedulePath, mismatched.ToJsonString());

        var viewMatch = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(viewMatch.Jobs);
        Assert.Equal(PipelineRun.ReasonCap, viewMatch.Jobs[0].ScheduleReason);
        Assert.Equal("approved (cap)", viewMatch.Jobs[0].StageDisplay);
    }

    [Fact]
    public void View_SkipsUnsafeJobDirs_AndSortsJobsDeterministically()
    {
        WriteJob(ProjectAlpha, "job-c", "building");
        WriteJob(ProjectAlpha, "job-A", "routing");
        WriteJob(ProjectAlpha, "job-b", "queued");

        foreach (var unsafeJob in new[] { ".hidden", "_bad", "-bad", "job space" })
        {
            var dir = JobDir(ProjectAlpha, unsafeJob);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "job.json"), new JsonObject
            {
                ["id"] = unsafeJob,
                ["projectId"] = ProjectAlpha,
                ["status"] = "building",
                ["summary"] = "Unsafe job"
            }.ToJsonString());
        }

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Equal(new[] { "job-A", "job-b", "job-c" }, view.Jobs.Select(j => j.JobId).ToArray());
    }

    [Fact]
    public void View_BlankSummaryAndStatus_UseFallbacks_AndPartialFilesSkipped()
    {
        var blankDir = JobDir(ProjectAlpha, "job-blank");
        Directory.CreateDirectory(blankDir);
        File.WriteAllText(Path.Combine(blankDir, "job.json"), new JsonObject
        {
            ["id"] = "job-blank",
            ["projectId"] = ProjectAlpha,
            ["summary"] = "   ",
            ["status"] = "  "
        }.ToJsonString());
        File.WriteAllText(Path.Combine(blankDir, "intake.json"), "[]");
        File.WriteAllText(Path.Combine(blankDir, "routing.json"), new JsonObject { ["summary"] = "Routed cleanly" }.ToJsonString());

        var noFileDir = JobDir(ProjectAlpha, "job-missing-json");
        Directory.CreateDirectory(noFileDir);

        var arrayJobDir = JobDir(ProjectAlpha, "job-non-object");
        Directory.CreateDirectory(arrayJobDir);
        File.WriteAllText(Path.Combine(arrayJobDir, "job.json"), "[]");

        var wrongProjDir = JobDir(ProjectAlpha, "job-wrong-proj");
        Directory.CreateDirectory(wrongProjDir);
        File.WriteAllText(Path.Combine(wrongProjDir, "job.json"), new JsonObject
        {
            ["id"] = "job-wrong-proj",
            ["projectId"] = ProjectBeta,
            ["status"] = "building"
        }.ToJsonString());

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(view.Jobs);
        var row = view.Jobs[0];
        Assert.Equal("job-blank", row.JobId);
        Assert.Equal("job-blank", row.Title);
        Assert.Equal("unknown", row.Stage);
        Assert.Equal("unknown", row.StageDisplay);
        Assert.Single(row.StageDetails);
        Assert.Equal("Routing", row.StageDetails[0].StageName);
        Assert.Equal("Routed cleanly", row.StageDetails[0].Summary);
    }

    [Theory]
    [InlineData("waiting")]
    [InlineData("waiting-questions")]
    [InlineData("questions")]
    [InlineData("awaiting-approval")]
    public void View_DecisionStatuses_SetNeedsYourDecision(string status)
    {
        WriteJob(ProjectAlpha, "job-decision", status);
        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);

        Assert.Single(view.Jobs);
        Assert.True(view.Jobs[0].NeedsYourDecision);
        Assert.Equal("Needs your decision", view.Jobs[0].DecisionLabel);
    }

    [Fact]
    public void View_Symlinks_AllowsOuterRootLink_AndSkipsEscapingJobOrStageLinks()
    {
        WriteJob(ProjectAlpha, Job1, "building");
        var job1Dir = JobDir(ProjectAlpha, Job1);
        File.WriteAllText(Path.Combine(job1Dir, "intake.json"), new JsonObject { ["summary"] = "Safe intake" }.ToJsonString());

        var outsideDir = Path.Combine(root, "outside");
        Directory.CreateDirectory(outsideDir);
        File.WriteAllText(Path.Combine(outsideDir, "job.json"), new JsonObject
        {
            ["id"] = "job-escape",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["summary"] = "Escaped job"
        }.ToJsonString());
        File.WriteAllText(Path.Combine(outsideDir, "secret-stage.json"), new JsonObject
        {
            ["summary"] = "Secret stage summary"
        }.ToJsonString());

        var outerLink = Path.Combine(root, "attempts-link");
        if (!TryCreateDirectoryLink(outerLink, Attempts()))
        {
            return;
        }

        // Outer symlinked attemptsRoot itself should still read valid contained jobs
        var viewViaOuterLink = PipelineViews.ReadProjectView(outerLink, ProjectAlpha);
        Assert.Single(viewViaOuterLink.Jobs);
        Assert.Equal(Job1, viewViaOuterLink.Jobs[0].JobId);

        // Escaping job directory symlink, escaping job.json symlink, and escaping stage file symlink must be skipped
        var escapingJobLink = JobDir(ProjectAlpha, "job-escape");
        var escapingJobJsonDir = JobDir(ProjectAlpha, "job-escape-json");
        Directory.CreateDirectory(escapingJobJsonDir);
        if (!TryCreateDirectoryLink(escapingJobLink, outsideDir) ||
            !TryCreateFileLink(Path.Combine(escapingJobJsonDir, "job.json"), Path.Combine(outsideDir, "job.json")) ||
            !TryCreateFileLink(Path.Combine(job1Dir, "merge.json"), Path.Combine(outsideDir, "secret-stage.json")))
        {
            return;
        }

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Single(view.Jobs);
        Assert.Equal(Job1, view.Jobs[0].JobId);
        Assert.Single(view.Jobs[0].StageDetails);
        Assert.Equal("Intake", view.Jobs[0].StageDetails[0].StageName);
        Assert.DoesNotContain(view.Jobs[0].StageDetails, d => d.Summary == "Secret stage summary");
    }

    [AvaloniaFact]
    public void RenderControls_SuppressDeadButtonsWhenCallbacksNull_AndEmitWorkingButtonsWhenSupplied()
    {
        var strip = PipelineViews.BuildStageStrip("awaiting-approval");
        Assert.True(strip.NeedsYou);

        var stripWithoutCallback = PipelineViews.RenderStageStrip(strip, onOpenDecision: null);
        Assert.Empty(CollectButtons(stripWithoutCallback));

        var decisionInvoked = false;
        var stripWithCallback = PipelineViews.RenderStageStrip(strip, onOpenDecision: () => decisionInvoked = true);
        var stripButtons = CollectButtons(stripWithCallback);
        Assert.Single(stripButtons);
        stripButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(decisionInvoked);

        var jobRow = new PipelineJobRow(
            JobId: "job-ui",
            Title: "UI job",
            Stage: "pull-request",
            StageDisplay: "pull-request",
            ElapsedTimeDisplay: "1m",
            TokensDisplay: "100 tokens",
            QuotaDisplay: "not reported",
            NeedsYourDecision: true,
            DecisionLabel: "Needs your decision",
            ScheduleReason: null,
            CanMerge: true,
            CanRetryMerge: true,
            CanDrop: true,
            StageDetails: [],
            Strip: strip);

        var cardNoCallbacks = PipelineViews.RenderJobCard(jobRow, onAction: null, onOpenDecision: null);
        Assert.Empty(CollectButtons(cardNoCallbacks));

        string? invokedAction = null;
        string? invokedJobId = null;
        var cardActionOnly = PipelineViews.RenderJobCard(
            jobRow,
            onAction: (action, id) => { invokedAction = action; invokedJobId = id; },
            onOpenDecision: null);
        var actionButtons = CollectButtons(cardActionOnly);
        Assert.Equal(3, actionButtons.Count);
        actionButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("merge", invokedAction);
        Assert.Equal("job-ui", invokedJobId);

        string? decisionJobId = null;
        var cardAllCallbacks = PipelineViews.RenderJobCard(
            jobRow,
            onAction: (_, _) => { },
            onOpenDecision: id => decisionJobId = id);
        var allButtons = CollectButtons(cardAllCallbacks);
        Assert.Equal(4, allButtons.Count);
        allButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("job-ui", decisionJobId);
    }

    static bool TryCreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    static bool TryCreateFileLink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    static List<Button> CollectButtons(Control rootControl)
    {
        var buttons = new List<Button>();
        void Walk(Control control)
        {
            if (control is Button button)
            {
                buttons.Add(button);
            }
            if (control is Panel panel)
            {
                foreach (var child in panel.Children) Walk(child);
            }
            else if (control is ScrollViewer scroll && scroll.Content is Control scrollChild)
            {
                Walk(scrollChild);
            }
            else if (control is ContentControl content && content.Content is Control contentChild)
            {
                Walk(contentChild);
            }
            else if (control is Border border && border.Child is Control borderChild)
            {
                Walk(borderChild);
            }
        }
        Walk(rootControl);
        return buttons;
    }
}
