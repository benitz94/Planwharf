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

        Assert.Equal("anthropic, claude-sonnet, unread", map["job-unread"].QuotaDisplay);
        Assert.Equal("openai, gpt-4, 65%", map["job-known"].QuotaDisplay);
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

    void WriteRawJobJson(string proj, string job, JsonObject obj)
    {
        var dir = JobDir(proj, job);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "job.json"), obj.ToJsonString());
    }

    [Fact]
    public void Compatibility_LegacyConstructors_SevenStageConsumers_FactoryProject_AndLowRiskPolicy()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";

            // Legacy 14-arg and 15-arg PipelineJobRow constructors and 2-arg/3-arg PipelineProjectView constructors
            var legacyStrip = PipelineViews.BuildStageStrip("building");
            var row14 = new PipelineJobRow(
                "job-legacy-14",
                "Legacy 14",
                "building",
                "building",
                "1m 0s",
                "100 tokens",
                "not reported",
                false,
                null,
                null,
                false,
                false,
                true,
                []);
            Assert.Null(row14.Strip);
            Assert.Null(row14.FactoryFacts);

            var row15 = new PipelineJobRow(
                "job-legacy-15",
                "Legacy 15",
                "building",
                "building",
                "1m 0s",
                "100 tokens",
                "not reported",
                false,
                null,
                null,
                false,
                false,
                true,
                [],
                legacyStrip);
            Assert.Same(legacyStrip, row15.Strip);
            Assert.Null(row15.FactoryFacts);

            var explainer = PipelineViews.GetWorkflowExplainer(ProjectAlpha);
            var view2 = new PipelineProjectView(ProjectAlpha, [row14]);
            Assert.Null(view2.Explainer);
            Assert.Null(view2.RecordedMaxConcurrentJobs);

            var view3 = new PipelineProjectView(ProjectAlpha, [row15], explainer);
            Assert.Same(explainer, view3.Explainer);
            Assert.Null(view3.RecordedMaxConcurrentJobs);

            // FactoryViews.Project retains PipelineView (including additive properties when present)
            var viewWithCap = new PipelineProjectView(ProjectAlpha, [row15], explainer, RecordedMaxConcurrentJobs: 4);
            var factoryState = FactoryViews.Project(viewWithCap);
            Assert.Equal(FactoryLoadStatus.Ready, factoryState.Status);
            Assert.Same(viewWithCap, factoryState.PipelineView);
            Assert.Equal(4, factoryState.PipelineView!.RecordedMaxConcurrentJobs);
            Assert.Single(factoryState.Jobs);
            Assert.Equal("Build ⇄ Review", factoryState.Jobs[0].ActiveStageLabel);

            // Seven-stage consumer retention & low-risk vs other PR decision semantics
            WriteJob(ProjectAlpha, "pr-low", "pull-request", risk: "low");
            WriteJob(ProjectAlpha, "pr-med", "pull-request", risk: "medium");
            WriteJob(ProjectAlpha, "pr-high", "pull-request", risk: "high");
            WriteRawJobJson(ProjectAlpha, "pr-missing-risk", new JsonObject
            {
                ["summary"] = "PR missing risk",
                ["id"] = "pr-missing-risk",
                ["projectId"] = ProjectAlpha,
                ["status"] = "pull-request"
            });

            var defaultView = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha, settings: null);
            Assert.Equal(7, PipelineStageNames.All.Count);
            Assert.All(defaultView.Jobs, row =>
            {
                Assert.True(row.NeedsYourDecision);
                Assert.NotNull(row.Strip);
                Assert.Equal(7, row.Strip!.Stages.Count);
                Assert.True(row.CanMerge);
            });

            var disabledLowRiskView = PipelineViews.ReadProjectView(
                Attempts(),
                ProjectAlpha,
                new PipelineRun.PipelineRunSettings { MergeLowRisk = false });
            Assert.All(disabledLowRiskView.Jobs, row => Assert.True(row.NeedsYourDecision));

            var enabledLowRiskView = PipelineViews.ReadProjectView(
                Attempts(),
                ProjectAlpha,
                new PipelineRun.PipelineRunSettings { MergeLowRisk = true });
            var byId = enabledLowRiskView.Jobs.ToDictionary(j => j.JobId);
            Assert.False(byId["pr-low"].NeedsYourDecision);
            Assert.Null(byId["pr-low"].DecisionLabel);
            Assert.True(byId["pr-med"].NeedsYourDecision);
            Assert.True(byId["pr-high"].NeedsYourDecision);
            Assert.True(byId["pr-missing-risk"].NeedsYourDecision);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Fact]
    public void FactoryFacts_RetainsRawStatus_Risk_OwnerReasonAndLane_RejectionAndErrors_AndToleratesMalformedOptionals()
    {
        WriteRawJobJson(ProjectAlpha, "job-await", new JsonObject
        {
            ["summary"] = "Needs security row",
            ["id"] = "job-await",
            ["projectId"] = ProjectAlpha,
            ["status"] = "awaiting-owner",
            ["risk"] = "medium",
            ["awaitingOwnerReason"] = "no-row",
            ["awaitingOwnerLane"] = "reviewer-security",
            ["pushError"] = "remote rejected push",
            ["mergeError"] = "conflict on main",
            ["worktreeError"] = "dirty worktree"
        });

        WriteRawJobJson(ProjectAlpha, "job-rejected", new JsonObject
        {
            ["summary"] = "Rejected intake",
            ["id"] = "job-rejected",
            ["projectId"] = ProjectAlpha,
            ["status"] = "rejected",
            ["risk"] = "high",
            ["rejectionReason"] = "Out of project scope"
        });

        WriteRawJobJson(ProjectAlpha, "job-custom-status", new JsonObject
        {
            ["summary"] = "Custom status",
            ["id"] = "job-custom-status",
            ["projectId"] = ProjectAlpha,
            ["status"] = "Awaiting-Custom",
            ["risk"] = ""
        });

        WriteRawJobJson(ProjectAlpha, "job-malformed-optionals", new JsonObject
        {
            ["summary"] = "Malformed optionals",
            ["id"] = "job-malformed-optionals",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["risk"] = 123,
            ["awaitingOwnerReason"] = true,
            ["awaitingOwnerLane"] = new JsonArray { "builder" },
            ["rejectionReason"] = new JsonObject { ["text"] = "bad" },
            ["pushError"] = 42,
            ["mergeError"] = false,
            ["worktreeError"] = new JsonArray()
        });

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var byId = view.Jobs.ToDictionary(j => j.JobId);

        var awaitFacts = byId["job-await"].FactoryFacts;
        Assert.NotNull(awaitFacts);
        Assert.Equal(ProjectAlpha, awaitFacts!.ProjectId);
        Assert.Equal("job-await", awaitFacts.JobId);
        Assert.Equal("awaiting-owner", awaitFacts.Status);
        Assert.Equal("medium", awaitFacts.Risk);
        Assert.Equal("no-row", awaitFacts.AwaitingOwnerReason);
        Assert.Equal("reviewer-security", awaitFacts.AwaitingOwnerLane);
        Assert.Equal("remote rejected push", awaitFacts.PushError);
        Assert.Equal("conflict on main", awaitFacts.MergeError);
        Assert.Equal("dirty worktree", awaitFacts.WorktreeError);
        Assert.True(string.IsNullOrEmpty(awaitFacts.RejectionReason));

        var rejectedFacts = byId["job-rejected"].FactoryFacts;
        Assert.NotNull(rejectedFacts);
        Assert.Equal("rejected", rejectedFacts!.Status);
        Assert.Equal("high", rejectedFacts.Risk);
        Assert.Equal("Out of project scope", rejectedFacts.RejectionReason);
        Assert.Equal("", rejectedFacts.AwaitingOwnerReason);
        Assert.Equal("", rejectedFacts.AwaitingOwnerLane);

        var customFacts = byId["job-custom-status"].FactoryFacts;
        Assert.NotNull(customFacts);
        Assert.Equal("Awaiting-Custom", customFacts!.Status);
        Assert.Equal("", customFacts.Risk);

        var malformedFacts = byId["job-malformed-optionals"].FactoryFacts;
        Assert.NotNull(malformedFacts);
        Assert.Equal("building", malformedFacts!.Status);
        Assert.Equal("", malformedFacts.Risk);
        Assert.Equal("", malformedFacts.AwaitingOwnerReason);
        Assert.Equal("", malformedFacts.AwaitingOwnerLane);
        Assert.True(string.IsNullOrEmpty(malformedFacts.RejectionReason));
        Assert.True(string.IsNullOrEmpty(malformedFacts.PushError));
        Assert.True(string.IsNullOrEmpty(malformedFacts.MergeError));
        Assert.True(string.IsNullOrEmpty(malformedFacts.WorktreeError));
    }

    [Fact]
    public void FactoryFacts_ReportedTimeMs_HandlesFixed_Missing_AndMalformedValues()
    {
        WriteRawJobJson(ProjectAlpha, "job-fixed", new JsonObject
        {
            ["summary"] = "Fixed time",
            ["id"] = "job-fixed",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["reportedTimeMs"] = 125_000
        });

        WriteRawJobJson(ProjectAlpha, "job-missing", new JsonObject
        {
            ["summary"] = "Missing time",
            ["id"] = "job-missing",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building"
        });

        WriteRawJobJson(ProjectAlpha, "job-negative", new JsonObject
        {
            ["summary"] = "Negative time",
            ["id"] = "job-negative",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["reportedTimeMs"] = -500
        });

        WriteRawJobJson(ProjectAlpha, "job-fractional", new JsonObject
        {
            ["summary"] = "Fractional time",
            ["id"] = "job-fractional",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["reportedTimeMs"] = 125.5
        });

        WriteRawJobJson(ProjectAlpha, "job-string", new JsonObject
        {
            ["summary"] = "String time",
            ["id"] = "job-string",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["reportedTimeMs"] = "not-a-number"
        });

        WriteRawJobJson(ProjectAlpha, "job-bool", new JsonObject
        {
            ["summary"] = "Bool time",
            ["id"] = "job-bool",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["reportedTimeMs"] = true
        });

        var firstView = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var secondView = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);

        var firstMap = firstView.Jobs.ToDictionary(j => j.JobId);
        var secondMap = secondView.Jobs.ToDictionary(j => j.JobId);

        Assert.NotNull(firstMap["job-fixed"].FactoryFacts);
        Assert.Equal(125_000L, firstMap["job-fixed"].FactoryFacts!.ReportedTimeMs);
        Assert.Equal(125_000L, secondMap["job-fixed"].FactoryFacts!.ReportedTimeMs);
        Assert.Equal("2m 5s", firstMap["job-fixed"].ElapsedTimeDisplay);

        foreach (var id in new[] { "job-missing", "job-negative", "job-fractional", "job-string", "job-bool" })
        {
            var facts = firstMap[id].FactoryFacts;
            Assert.NotNull(facts);
            Assert.Null(facts!.ReportedTimeMs);
        }
    }

    [Fact]
    public void FactoryFacts_TaskData_HandlesMissing_Valid_ExplicitTask_ZeroVsAbsent_OverLimit_AndMalformed()
    {
        // 1. Missing spec and missing counters: stays null (must not borrow strip defaults)
        WriteRawJobJson(ProjectAlpha, "job-missing-spec", new JsonObject
        {
            ["summary"] = "Missing spec",
            ["id"] = "job-missing-spec",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building"
        });

        // 2. Valid revisions/1/spec.json with explicit zero return counters
        WriteRawJobJson(ProjectAlpha, "job-rev-spec", new JsonObject
        {
            ["summary"] = "Revision spec",
            ["id"] = "job-rev-spec",
            ["projectId"] = ProjectAlpha,
            ["status"] = "reviewing",
            ["task_T1_status"] = "accepted",
            ["currentRound_T2"] = 1,
            ["reviewReturns_T2"] = 0,
            ["gateReturns_T2"] = 0
        });
        var revDir = Path.Combine(JobDir(ProjectAlpha, "job-rev-spec"), "revisions", "1");
        Directory.CreateDirectory(revDir);
        File.WriteAllText(Path.Combine(revDir, "spec.json"), new JsonObject
        {
            ["tasks"] = new JsonArray
            {
                new JsonObject { ["id"] = "T1", ["title"] = "Task 1" },
                new JsonObject { ["id"] = "T2", ["title"] = "Task 2" },
                new JsonObject { ["id"] = "T3", ["title"] = "Task 3" }
            }
        }.ToJsonString());

        // 3. Fallback spec.json with absent return counters (unknown != 0)
        WriteRawJobJson(ProjectAlpha, "job-absent-returns", new JsonObject
        {
            ["summary"] = "Absent returns",
            ["id"] = "job-absent-returns",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["currentRound_T1"] = 2
        });
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-absent-returns"), "spec.json"), new JsonObject
        {
            ["tasks"] = new JsonArray
            {
                new JsonObject { ["id"] = "T1", ["title"] = "Task 1" },
                new JsonObject { ["id"] = "T2", ["title"] = "Task 2" }
            }
        }.ToJsonString());

        // 4. Explicit currentTaskId and recorded over-limit counters (never clamped)
        WriteRawJobJson(ProjectAlpha, "job-explicit-overlimit", new JsonObject
        {
            ["summary"] = "Explicit over-limit",
            ["id"] = "job-explicit-overlimit",
            ["projectId"] = ProjectAlpha,
            ["status"] = "awaiting-owner",
            ["awaitingOwnerReason"] = "review-rounds",
            ["task_T1_status"] = "accepted",
            ["currentTaskId"] = "T3",
            ["currentRound_T2"] = 1,
            ["reviewReturns_T2"] = 0,
            ["gateReturns_T2"] = 0,
            ["currentRound_T3"] = 5,
            ["reviewReturns_T3"] = 4,
            ["gateReturns_T3"] = 3
        });
        var explicitDir = JobDir(ProjectAlpha, "job-explicit-overlimit");
        File.WriteAllText(Path.Combine(explicitDir, "spec.json"), new JsonObject
        {
            ["tasks"] = new JsonArray
            {
                new JsonObject { ["id"] = "T1", ["title"] = "Task 1" },
                new JsonObject { ["id"] = "T2", ["title"] = "Task 2" },
                new JsonObject { ["id"] = "T3", ["title"] = "Task 3" }
            }
        }.ToJsonString());
        File.WriteAllText(Path.Combine(explicitDir, "routing.json"), new JsonObject
        {
            ["jobId"] = "job-explicit-overlimit",
            ["risk"] = "low",
            ["touchesInterface"] = false,
            ["touchesSecurity"] = false,
            ["maxReviewRounds"] = 2,
            ["maxGateReturns"] = 2,
            ["chosen"] = new JsonObject
            {
                ["builder"] = new JsonObject { ["providerId"] = "anthropic", ["modelId"] = "claude-sonnet" },
                ["reviewer-code"] = new JsonObject { ["providerId"] = "openai", ["modelId"] = "gpt-5" }
            },
            ["skippedLanes"] = new JsonArray { "reviewer-interface", "reviewer-security" }
        }.ToJsonString());

        // 5. Malformed task spec and malformed counters
        WriteRawJobJson(ProjectAlpha, "job-malformed-task", new JsonObject
        {
            ["summary"] = "Malformed task",
            ["id"] = "job-malformed-task",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["currentTaskId"] = 123,
            ["currentRound_T1"] = "two",
            ["reviewReturns_T1"] = -1,
            ["gateReturns_T1"] = 1.5
        });
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-malformed-task"), "spec.json"), new JsonObject
        {
            ["tasks"] = "not-an-array"
        }.ToJsonString());

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var byId = view.Jobs.ToDictionary(j => j.JobId);

        var missingFacts = byId["job-missing-spec"].FactoryFacts;
        Assert.NotNull(missingFacts);
        Assert.Null(missingFacts!.TaskIndex);
        Assert.Null(missingFacts.TaskCount);
        Assert.Null(missingFacts.CurrentRound);
        Assert.Null(missingFacts.ReviewReturns);
        Assert.Null(missingFacts.GateReturns);

        var revFacts = byId["job-rev-spec"].FactoryFacts;
        Assert.NotNull(revFacts);
        Assert.Equal(2, revFacts!.TaskIndex);
        Assert.Equal(3, revFacts.TaskCount);
        Assert.Equal(1, revFacts.CurrentRound);
        Assert.Equal(0, revFacts.ReviewReturns);
        Assert.Equal(0, revFacts.GateReturns);

        var absentFacts = byId["job-absent-returns"].FactoryFacts;
        Assert.NotNull(absentFacts);
        Assert.Equal(1, absentFacts!.TaskIndex);
        Assert.Equal(2, absentFacts.TaskCount);
        Assert.Equal(2, absentFacts.CurrentRound);
        Assert.Null(absentFacts.ReviewReturns);
        Assert.Null(absentFacts.GateReturns);

        var overFacts = byId["job-explicit-overlimit"].FactoryFacts;
        Assert.NotNull(overFacts);
        Assert.Equal(3, overFacts!.TaskIndex);
        Assert.Equal(3, overFacts.TaskCount);
        Assert.Equal(5, overFacts.CurrentRound);
        Assert.Equal(4, overFacts.ReviewReturns);
        Assert.Equal(3, overFacts.GateReturns);

        var malformedFacts = byId["job-malformed-task"].FactoryFacts;
        Assert.NotNull(malformedFacts);
        Assert.Null(malformedFacts!.TaskIndex);
        Assert.Null(malformedFacts.TaskCount);
        Assert.Null(malformedFacts.CurrentRound);
        Assert.Null(malformedFacts.ReviewReturns);
        Assert.Null(malformedFacts.GateReturns);
    }

    [Fact]
    public void FactoryFacts_PullRequestNumber_Precedence_NullReadyLocal_MismatchedIds_InvalidNumbers_NoTextInference()
    {
        // 1. Precedence: pull-request.json.number > merge.json.pullRequestNumber > job.json.pullRequestNumber
        WriteRawJobJson(ProjectAlpha, "job-pr-1", new JsonObject
        {
            ["summary"] = "PR precedence 1",
            ["id"] = "job-pr-1",
            ["projectId"] = ProjectAlpha,
            ["status"] = "merged",
            ["pullRequestNumber"] = 11
        });
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-pr-1"), "pull-request.json"), new JsonObject
        {
            ["summary"] = "Pull request #42",
            ["number"] = 42
        }.ToJsonString());
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-pr-1"), "merge.json"), new JsonObject
        {
            ["jobId"] = "job-pr-1",
            ["pullRequestNumber"] = 33
        }.ToJsonString());

        // 2. Fallback to matching merge.json when pull-request.json is absent
        WriteRawJobJson(ProjectAlpha, "job-pr-2", new JsonObject
        {
            ["summary"] = "PR precedence 2",
            ["id"] = "job-pr-2",
            ["projectId"] = ProjectAlpha,
            ["status"] = "merged",
            ["pullRequestNumber"] = 11
        });
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-pr-2"), "merge.json"), new JsonObject
        {
            ["jobId"] = "job-pr-2",
            ["pullRequestNumber"] = 33
        }.ToJsonString());

        // 3. Fallback to legacy job.json.pullRequestNumber when PR and merge files absent
        WriteRawJobJson(ProjectAlpha, "job-pr-3", new JsonObject
        {
            ["summary"] = "PR precedence 3",
            ["id"] = "job-pr-3",
            ["projectId"] = ProjectAlpha,
            ["status"] = "pull-request",
            ["pullRequestNumber"] = 11
        });

        // 4. Null pull-request.json for ready-local is valid absent evidence
        WriteRawJobJson(ProjectAlpha, "job-ready-local", new JsonObject
        {
            ["summary"] = "Local branch ready",
            ["id"] = "job-ready-local",
            ["projectId"] = ProjectAlpha,
            ["status"] = "ready-local",
            ["awaitingOwnerReason"] = PipelineRun.ReasonNoLinkedRepo
        });
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-ready-local"), "pull-request.json"), "null");

        // 5. Mismatched jobId in merge.json and pull-request.json must be rejected
        WriteRawJobJson(ProjectAlpha, "job-mismatch", new JsonObject
        {
            ["summary"] = "Mismatched IDs",
            ["id"] = "job-mismatch",
            ["projectId"] = ProjectAlpha,
            ["status"] = "merged"
        });
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-mismatch"), "pull-request.json"), new JsonObject
        {
            ["jobId"] = "other-job",
            ["number"] = 88
        }.ToJsonString());
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-mismatch"), "merge.json"), new JsonObject
        {
            ["jobId"] = "other-job",
            ["pullRequestNumber"] = 77
        }.ToJsonString());

        // 6. Invalid PR numbers across pull-request.json, merge.json and job.json
        var invalidValues = new JsonNode[] { 0, -5, 12.5, "42", true };
        for (var i = 0; i < invalidValues.Length; i++)
        {
            var jid = $"job-invalid-pr-{i}";
            WriteRawJobJson(ProjectAlpha, jid, new JsonObject
            {
                ["summary"] = "Invalid PR",
                ["id"] = jid,
                ["projectId"] = ProjectAlpha,
                ["status"] = "pull-request",
                ["pullRequestNumber"] = invalidValues[i].DeepClone()
            });
            File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, jid), "pull-request.json"), new JsonObject
            {
                ["number"] = invalidValues[i].DeepClone()
            }.ToJsonString());
            File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, jid), "merge.json"), new JsonObject
            {
                ["jobId"] = jid,
                ["pullRequestNumber"] = invalidValues[i].DeepClone()
            }.ToJsonString());
        }

        // 7. No inference from summary or URL text
        WriteRawJobJson(ProjectAlpha, "job-text-only", new JsonObject
        {
            ["summary"] = "Fix issue #999",
            ["id"] = "job-text-only",
            ["projectId"] = ProjectAlpha,
            ["status"] = "pull-request"
        });
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-text-only"), "pull-request.json"), new JsonObject
        {
            ["summary"] = "Pull request #123",
            ["url"] = "https://github.com/org/repo/pull/456"
        }.ToJsonString());

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var byId = view.Jobs.ToDictionary(j => j.JobId);

        Assert.NotNull(byId["job-pr-1"].FactoryFacts);
        Assert.Equal(42, byId["job-pr-1"].FactoryFacts!.PullRequestNumber);
        Assert.Equal(33, byId["job-pr-2"].FactoryFacts!.PullRequestNumber);
        Assert.Equal(11, byId["job-pr-3"].FactoryFacts!.PullRequestNumber);

        Assert.NotNull(byId["job-ready-local"].FactoryFacts);
        Assert.Equal("ready-local", byId["job-ready-local"].FactoryFacts!.Status);
        Assert.Null(byId["job-ready-local"].FactoryFacts!.PullRequestNumber);
        Assert.True(byId["job-ready-local"].NeedsYourDecision);

        Assert.NotNull(byId["job-mismatch"].FactoryFacts);
        Assert.Null(byId["job-mismatch"].FactoryFacts!.PullRequestNumber);

        for (var i = 0; i < invalidValues.Length; i++)
        {
            var facts = byId[$"job-invalid-pr-{i}"].FactoryFacts;
            Assert.NotNull(facts);
            Assert.Null(facts!.PullRequestNumber);
        }

        Assert.NotNull(byId["job-text-only"].FactoryFacts);
        Assert.Null(byId["job-text-only"].FactoryFacts!.PullRequestNumber);
    }

    [Fact]
    public void ScheduleCap_ValidPositive_PreservesWaitingReasons_AndRejectsMismatchedOrMissingSchedule()
    {
        WriteJob(ProjectAlpha, Job1, "approved");

        // 1. Missing schedule.json -> null cap
        var viewMissing = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Null(viewMissing.RecordedMaxConcurrentJobs);
        Assert.Null(viewMissing.Jobs[0].ScheduleReason);

        var schedulePath = PipelineRun.ScheduleFile(Attempts(), ProjectAlpha);
        Directory.CreateDirectory(Path.GetDirectoryName(schedulePath)!);

        // 2. Valid positive maxConcurrentJobs with matching projectId preserves waiting reasons
        var validSchedule = new JsonObject
        {
            ["summary"] = "Schedule",
            ["schema"] = 1,
            ["projectId"] = ProjectAlpha,
            ["maxConcurrentJobs"] = 4,
            ["updatedAt"] = "2026-12-31T10:00:00Z",
            ["running"] = new JsonArray(),
            ["waiting"] = new JsonArray
            {
                new JsonObject { ["jobId"] = Job1, ["reason"] = PipelineRun.ReasonCap, ["summary"] = "Cap reached" }
            }
        };
        File.WriteAllText(schedulePath, validSchedule.ToJsonString());

        var viewValid = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Equal(4, viewValid.RecordedMaxConcurrentJobs);
        Assert.Single(viewValid.Jobs);
        Assert.Equal(PipelineRun.ReasonCap, viewValid.Jobs[0].ScheduleReason);
        Assert.Equal("approved (cap)", viewValid.Jobs[0].StageDisplay);

        // 3. Case-insensitive matching projectId is accepted
        validSchedule["projectId"] = ProjectAlpha.ToUpperInvariant();
        validSchedule["maxConcurrentJobs"] = 2;
        File.WriteAllText(schedulePath, validSchedule.ToJsonString());

        var viewCaseMatch = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Equal(2, viewCaseMatch.RecordedMaxConcurrentJobs);
        Assert.Equal(PipelineRun.ReasonCap, viewCaseMatch.Jobs[0].ScheduleReason);

        // 4. Mismatched schedule projectId -> null cap and waiting reason ignored
        validSchedule["projectId"] = ProjectBeta;
        validSchedule["maxConcurrentJobs"] = 5;
        File.WriteAllText(schedulePath, validSchedule.ToJsonString());

        var viewMismatch = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Null(viewMismatch.RecordedMaxConcurrentJobs);
        Assert.Null(viewMismatch.Jobs[0].ScheduleReason);
        Assert.Equal("approved", viewMismatch.Jobs[0].StageDisplay);
    }

    [Fact]
    public void ScheduleCap_DoesNotInferFromSettingsOrRunningSlots()
    {
        WriteJob(ProjectAlpha, Job1, "approved");

        var schedulePath = PipelineRun.ScheduleFile(Attempts(), ProjectAlpha);
        Directory.CreateDirectory(Path.GetDirectoryName(schedulePath)!);
        File.WriteAllText(schedulePath, new JsonObject
        {
            ["summary"] = "Schedule",
            ["schema"] = 1,
            ["projectId"] = ProjectAlpha,
            ["updatedAt"] = "2026-12-31T10:00:00Z",
            ["running"] = new JsonArray
            {
                new JsonObject { ["jobId"] = "r1", ["modelId"] = "m1", ["providerId"] = "p1", ["status"] = "building", ["startedAt"] = "2026-12-31T09:50:00Z" },
                new JsonObject { ["jobId"] = "r2", ["modelId"] = "m1", ["providerId"] = "p1", ["status"] = "building", ["startedAt"] = "2026-12-31T09:51:00Z" },
                new JsonObject { ["jobId"] = "r3", ["modelId"] = "m1", ["providerId"] = "p1", ["status"] = "building", ["startedAt"] = "2026-12-31T09:52:00Z" }
            },
            ["waiting"] = new JsonArray
            {
                new JsonObject { ["jobId"] = Job1, ["reason"] = PipelineRun.ReasonCap, ["summary"] = "Waiting" }
            }
        }.ToJsonString());

        var settings = new PipelineRun.PipelineRunSettings { MaxConcurrentJobs = 5 };
        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha, settings);

        Assert.Null(view.RecordedMaxConcurrentJobs);
        Assert.Single(view.Jobs);
        Assert.Equal(PipelineRun.ReasonCap, view.Jobs[0].ScheduleReason);
    }

    [Theory]
    [InlineData("{invalid-json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"projectId\":\"proj-alpha\",\"maxConcurrentJobs\":null}")]
    [InlineData("{\"projectId\":\"proj-alpha\",\"maxConcurrentJobs\":2.5}")]
    [InlineData("{\"projectId\":\"proj-alpha\",\"maxConcurrentJobs\":\"3\"}")]
    [InlineData("{\"projectId\":\"proj-alpha\",\"maxConcurrentJobs\":\"abc\"}")]
    [InlineData("{\"projectId\":\"proj-alpha\",\"maxConcurrentJobs\":true}")]
    [InlineData("{\"projectId\":\"proj-alpha\",\"maxConcurrentJobs\":0}")]
    [InlineData("{\"projectId\":\"proj-alpha\",\"maxConcurrentJobs\":-1}")]
    [InlineData("{\"projectId\":\"proj-alpha\",\"maxConcurrentJobs\":99999999999999}")]
    public void ScheduleCap_MalformedOrInvalidCaps_YieldNull_WhileKeepingJobsAndValidWaitingReasons(string scheduleJson)
    {
        WriteJob(ProjectAlpha, Job1, "approved");

        var schedulePath = PipelineRun.ScheduleFile(Attempts(), ProjectAlpha);
        Directory.CreateDirectory(Path.GetDirectoryName(schedulePath)!);
        File.WriteAllText(schedulePath, scheduleJson);

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Null(view.RecordedMaxConcurrentJobs);
        Assert.Single(view.Jobs);
        Assert.Equal(Job1, view.Jobs[0].JobId);

        // When schedule object itself is valid JSON with waiting entries and only maxConcurrentJobs is invalid, waiting reasons still apply
        if (scheduleJson.StartsWith("{\"projectId\"", StringComparison.Ordinal))
        {
            var obj = JsonNode.Parse(scheduleJson)!.AsObject();
            obj["waiting"] = new JsonArray
            {
                new JsonObject { ["jobId"] = Job1, ["reason"] = PipelineRun.ReasonCap, ["summary"] = "Cap reached" }
            };
            File.WriteAllText(schedulePath, obj.ToJsonString());

            var viewWithWaiting = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
            Assert.Null(viewWithWaiting.RecordedMaxConcurrentJobs);
            Assert.Equal(PipelineRun.ReasonCap, viewWithWaiting.Jobs[0].ScheduleReason);
        }
    }

    [AvaloniaFact]
    public void Compatibility_SevenStageRenderer_WorksWithAdditiveProperties()
    {
        var strip = PipelineViews.BuildStageStrip("building");
        var row = new PipelineJobRow(
            JobId: "job-render-compat",
            Title: "Render compatibility",
            Stage: "building",
            StageDisplay: "building",
            ElapsedTimeDisplay: "1m 0s",
            TokensDisplay: "100 tokens",
            QuotaDisplay: "not reported",
            NeedsYourDecision: false,
            DecisionLabel: null,
            ScheduleReason: null,
            CanMerge: false,
            CanRetryMerge: false,
            CanDrop: true,
            StageDetails: [],
            Strip: strip,
            FactoryFacts: null);

        var explainer = PipelineViews.GetWorkflowExplainer(ProjectAlpha);
        var projectView = new PipelineProjectView(ProjectAlpha, [row], explainer, RecordedMaxConcurrentJobs: 3);

        var panel = PipelineViews.RenderPipelinePanel(projectView, showExplainer: true);
        Assert.NotNull(panel);

        var factoryState = FactoryViews.Project(projectView);
        Assert.Same(projectView, factoryState.PipelineView);
        Assert.Equal(3, factoryState.PipelineView!.RecordedMaxConcurrentJobs);
    }
}
