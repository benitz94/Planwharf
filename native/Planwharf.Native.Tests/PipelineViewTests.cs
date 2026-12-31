using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;
using Xunit.Abstractions;

namespace Planwharf.Native.Tests;

public sealed class PipelineViewTests : IDisposable
{
    readonly ITestOutputHelper output;
    readonly string root = RealRoot(Directory.CreateTempSubdirectory("pw view é ").FullName);
    const string ProjectAlpha = "proj-alpha";
    const string ProjectBeta = "proj-beta";
    const string Job1 = "job-1";
    const string Job2 = "job-2";

    public PipelineViewTests(ITestOutputHelper output) => this.output = output;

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
        if (!TryCreateLinkForTest(outerLink, Attempts(), isDirectory: true))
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
        if (!TryCreateLinkForTest(escapingJobLink, outsideDir, isDirectory: true) ||
            !TryCreateLinkForTest(Path.Combine(escapingJobJsonDir, "job.json"), Path.Combine(outsideDir, "job.json"), isDirectory: false) ||
            !TryCreateLinkForTest(Path.Combine(job1Dir, "merge.json"), Path.Combine(outsideDir, "secret-stage.json"), isDirectory: false))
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

    static string RealRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full) ?? "";
        foreach (var part in full[current.Length..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            var info = new DirectoryInfo(current);
            if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(true) is { } target)
            {
                current = target.FullName;
            }
        }
        return current;
    }

    void WriteJsonFile(string path, JsonNode node)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, node.ToJsonString());
    }

    static JsonObject BuildRoutingSnapshot(
        string jobId,
        string risk,
        bool touchesInterface,
        bool touchesSecurity,
        string? projectId = null,
        int? maxReviewRounds = 2,
        int? maxGateReturns = 2,
        string builderProvider = "anthropic",
        string builderModel = "claude-sonnet-4",
        string codeProvider = "openai",
        string codeModel = "gpt-5",
        string interfaceProvider = "google",
        string interfaceModel = "gemini-2.5-pro",
        string securityProvider = "custom-sec",
        string securityModel = "sec-audit-v9")
    {
        var chosen = new JsonObject
        {
            ["builder"] = new JsonObject { ["providerId"] = builderProvider, ["modelId"] = builderModel, ["weight"] = 10 },
            ["reviewer-code"] = new JsonObject { ["providerId"] = codeProvider, ["modelId"] = codeModel, ["weight"] = 8 }
        };
        var skipped = new JsonArray();
        if (touchesInterface)
            chosen["reviewer-interface"] = new JsonObject { ["providerId"] = interfaceProvider, ["modelId"] = interfaceModel, ["weight"] = 6 };
        else
            skipped.Add("reviewer-interface");

        if (touchesSecurity)
            chosen["reviewer-security"] = new JsonObject { ["providerId"] = securityProvider, ["modelId"] = securityModel, ["weight"] = 7 };
        else
            skipped.Add("reviewer-security");

        var obj = new JsonObject
        {
            ["summary"] = $"Routing for {jobId}",
            ["jobId"] = jobId,
            ["risk"] = risk,
            ["touchesInterface"] = touchesInterface,
            ["touchesSecurity"] = touchesSecurity,
            ["chosen"] = chosen,
            ["skippedLanes"] = skipped
        };
        if (projectId is not null) obj["projectId"] = projectId;
        if (maxReviewRounds is not null) obj["maxReviewRounds"] = maxReviewRounds.Value;
        if (maxGateReturns is not null) obj["maxGateReturns"] = maxGateReturns.Value;
        return obj;
    }

    static readonly string[] ExpectedLaneOrder = ["builder", "reviewer-code", "reviewer-interface", "reviewer-security"];

    [Theory]
    [InlineData("low", false, false)]
    [InlineData("low", false, true)]
    [InlineData("low", true, false)]
    [InlineData("low", true, true)]
    [InlineData("medium", false, false)]
    [InlineData("medium", false, true)]
    [InlineData("medium", true, false)]
    [InlineData("medium", true, true)]
    [InlineData("high", false, false)]
    [InlineData("high", false, true)]
    [InlineData("high", true, false)]
    [InlineData("high", true, true)]
    public void RecordedRoute_AllTouchFlagCombinationsAcrossAllRisks_PreservesExactIdsOrderAndSkippedLanes(
        string risk, bool touchesInterface, bool touchesSecurity)
    {
        var jobId = $"job-{risk}-{(touchesInterface ? "i" : "n")}{(touchesSecurity ? "s" : "n")}";
        WriteJob(ProjectAlpha, jobId, "reviewing", risk: risk);
        var snapshot = BuildRoutingSnapshot(
            jobId, risk, touchesInterface, touchesSecurity,
            projectId: ProjectAlpha,
            maxReviewRounds: 4,
            maxGateReturns: 3,
            builderProvider: "vendor-builder",
            builderModel: "builder-exact/1.2",
            codeProvider: "vendor-code",
            codeModel: "code-exact/3.4",
            interfaceProvider: "vendor-ui",
            interfaceModel: "ui-exact/5.6",
            securityProvider: "unknown-sec-provider",
            securityModel: "sec-exact/7.8");
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, jobId), "routing.json"), snapshot);

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var row = Assert.Single(view.Jobs);
        var route = row.FactoryFacts!.Route;
        Assert.NotNull(route);
        Assert.Equal(FactoryRouteStatus.Ready, route!.Status);
        Assert.Equal(risk, route.Risk);
        Assert.Equal(touchesInterface, route.TouchesInterface);
        Assert.Equal(touchesSecurity, route.TouchesSecurity);
        Assert.Equal(4, route.MaxReviewRounds);
        Assert.Equal(3, route.MaxGateReturns);

        Assert.Equal(ExpectedLaneOrder, route.Lanes.Select(l => l.LaneId).ToArray());

        Assert.Equal(FactoryLaneState.Chosen, route.Lanes[0].State);
        Assert.Equal("vendor-builder", route.Lanes[0].ProviderId);
        Assert.Equal("builder-exact/1.2", route.Lanes[0].ModelId);

        Assert.Equal(FactoryLaneState.Chosen, route.Lanes[1].State);
        Assert.Equal("vendor-code", route.Lanes[1].ProviderId);
        Assert.Equal("code-exact/3.4", route.Lanes[1].ModelId);

        if (touchesInterface)
        {
            Assert.Equal(FactoryLaneState.Chosen, route.Lanes[2].State);
            Assert.Equal("vendor-ui", route.Lanes[2].ProviderId);
            Assert.Equal("ui-exact/5.6", route.Lanes[2].ModelId);
        }
        else
        {
            Assert.Equal(FactoryLaneState.Skipped, route.Lanes[2].State);
            Assert.Equal("", route.Lanes[2].ProviderId);
            Assert.Equal("", route.Lanes[2].ModelId);
        }

        if (touchesSecurity)
        {
            Assert.Equal(FactoryLaneState.Chosen, route.Lanes[3].State);
            Assert.Equal("unknown-sec-provider", route.Lanes[3].ProviderId);
            Assert.Equal("sec-exact/7.8", route.Lanes[3].ModelId);
        }
        else
        {
            Assert.Equal(FactoryLaneState.Skipped, route.Lanes[3].State);
            Assert.Equal("", route.Lanes[3].ProviderId);
            Assert.Equal("", route.Lanes[3].ModelId);
        }
    }

    [Fact]
    public void RecordedRoute_IgnoresUnknownLanes_NeverPromotesDroppedOrRowsUsed_AndKeepsUnknownProvider()
    {
        WriteJob(ProjectAlpha, Job1, "reviewing", risk: "low");
        var snapshot = BuildRoutingSnapshot(
            Job1, "low", touchesInterface: false, touchesSecurity: true,
            builderProvider: "mystery-prov", builderModel: "mystery-model-9",
            securityProvider: "acme-sec", securityModel: "acme-guard-2");
        snapshot["chosen"]!.AsObject()["reviewer-future-perf"] = new JsonObject
        {
            ["providerId"] = "future-prov",
            ["modelId"] = "future-model"
        };
        snapshot["skippedLanes"]!.AsArray().Add("reviewer-future-docs");
        snapshot["dropped"] = new JsonObject
        {
            ["reviewer-interface"] = new JsonArray
            {
                new JsonObject { ["providerId"] = "dropped-prov", ["modelId"] = "dropped-ui", ["reason"] = "quota" }
            },
            ["builder"] = new JsonArray
            {
                new JsonObject { ["providerId"] = "dropped-b-prov", ["modelId"] = "dropped-builder", ["reason"] = "busy" }
            }
        };
        snapshot["rowsUsed"] = new JsonArray
        {
            new JsonObject
            {
                ["risk"] = "high",
                ["lane"] = "reviewer-interface",
                ["candidates"] = new JsonArray
                {
                    new JsonObject { ["providerId"] = "row-prov", ["modelId"] = "row-ui-model", ["weight"] = 99 }
                }
            }
        };
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, Job1), "routing.json"), snapshot);

        var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
        var route = row.FactoryFacts!.Route!;
        Assert.Equal(FactoryRouteStatus.Ready, route.Status);
        Assert.Equal(ExpectedLaneOrder, route.Lanes.Select(l => l.LaneId).ToArray());
        Assert.Equal("mystery-prov", route.Lanes[0].ProviderId);
        Assert.Equal("mystery-model-9", route.Lanes[0].ModelId);
        Assert.Equal(FactoryLaneState.Skipped, route.Lanes[2].State);
        Assert.Equal("", route.Lanes[2].ModelId);
        Assert.Equal(FactoryLaneState.Chosen, route.Lanes[3].State);
        Assert.Equal("acme-sec", route.Lanes[3].ProviderId);
        Assert.DoesNotContain(route.Lanes, l => l.ModelId is "dropped-ui" or "dropped-builder" or "row-ui-model" or "future-model");
    }

    [Fact]
    public void RecordedRoute_RereadsUpdatedChoicesAndLimits_AndKeepsIndependentJobRostersSeparate()
    {
        WriteJob(ProjectAlpha, "job-a", "building", risk: "low");
        WriteJob(ProjectAlpha, "job-b", "reviewing", risk: "high");

        var routingA = BuildRoutingSnapshot(
            "job-a", "low", touchesInterface: false, touchesSecurity: false,
            maxReviewRounds: 2, maxGateReturns: 2,
            builderProvider: "prov-a1", builderModel: "model-a1",
            codeProvider: "prov-a2", codeModel: "model-a2");
        var routingB = BuildRoutingSnapshot(
            "job-b", "high", touchesInterface: true, touchesSecurity: true,
            maxReviewRounds: 5, maxGateReturns: 4,
            builderProvider: "prov-b1", builderModel: "model-b1",
            codeProvider: "prov-b2", codeModel: "model-b2",
            interfaceProvider: "prov-b3", interfaceModel: "model-b3",
            securityProvider: "prov-b4", securityModel: "model-b4");

        var pathA = Path.Combine(JobDir(ProjectAlpha, "job-a"), "routing.json");
        var pathB = Path.Combine(JobDir(ProjectAlpha, "job-b"), "routing.json");
        WriteJsonFile(pathA, routingA);
        WriteJsonFile(pathB, routingB);

        var first = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);
        var earlierRouteA = first["job-a"].FactoryFacts!.Route!;
        Assert.Equal("model-a1", earlierRouteA.Lanes[0].ModelId);
        Assert.Equal(2, earlierRouteA.MaxReviewRounds);
        Assert.Equal(FactoryLaneState.Skipped, earlierRouteA.Lanes[2].State);
        Assert.Equal(FactoryLaneState.Chosen, first["job-b"].FactoryFacts!.Route!.Lanes[2].State);
        Assert.Equal("model-b3", first["job-b"].FactoryFacts!.Route!.Lanes[2].ModelId);
        Assert.Equal(5, first["job-b"].FactoryFacts!.Route!.MaxReviewRounds);

        // Update job-a after a quota switch and extra review round limit
        var updatedA = BuildRoutingSnapshot(
            "job-a", "low", touchesInterface: true, touchesSecurity: false,
            maxReviewRounds: 6, maxGateReturns: 3,
            builderProvider: "prov-a1-switch", builderModel: "model-a1-switch",
            codeProvider: "prov-a2", codeModel: "model-a2",
            interfaceProvider: "prov-a3-new", interfaceModel: "model-a3-new");
        WriteJsonFile(pathA, updatedA);

        var second = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);
        var laterRouteA = second["job-a"].FactoryFacts!.Route!;
        Assert.Equal("model-a1-switch", laterRouteA.Lanes[0].ModelId);
        Assert.Equal("prov-a1-switch", laterRouteA.Lanes[0].ProviderId);
        Assert.Equal(FactoryLaneState.Chosen, laterRouteA.Lanes[2].State);
        Assert.Equal("model-a3-new", laterRouteA.Lanes[2].ModelId);
        Assert.Equal(6, laterRouteA.MaxReviewRounds);
        Assert.Equal(3, laterRouteA.MaxGateReturns);

        // job-b remains completely independent; earlier snapshot of job-a stays unchanged
        Assert.Equal("model-b1", second["job-b"].FactoryFacts!.Route!.Lanes[0].ModelId);
        Assert.Equal("model-a1", earlierRouteA.Lanes[0].ModelId);
        Assert.Equal(2, earlierRouteA.MaxReviewRounds);
        Assert.Equal(FactoryLaneState.Skipped, earlierRouteA.Lanes[2].State);
    }

    [Theory]
    [InlineData("queued")]
    [InlineData("intake")]
    [InlineData("waiting")]
    [InlineData("waiting-questions")]
    [InlineData("questions")]
    [InlineData("specifying")]
    [InlineData("awaiting-approval")]
    [InlineData("approved")]
    [InlineData("routing")]
    [InlineData("dropped")]
    [InlineData("stopped")]
    [InlineData("rejected")]
    [InlineData("withdrawn")]
    public void RecordedRoute_MissingBeforeRouting_IsNotRecordedWithNoLanes(string status)
    {
        WriteJob(ProjectAlpha, Job1, status, risk: "medium", timeMs: 12_000);

        var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
        Assert.NotNull(row.FactoryFacts!.Route);
        Assert.Equal(FactoryRouteStatus.NotRecorded, row.FactoryFacts!.Route!.Status);
        Assert.Null(row.FactoryFacts!.Route.Risk);
        Assert.Null(row.FactoryFacts!.Route.TouchesInterface);
        Assert.Null(row.FactoryFacts!.Route.TouchesSecurity);
        Assert.Null(row.FactoryFacts!.Route.MaxReviewRounds);
        Assert.Null(row.FactoryFacts!.Route.MaxGateReturns);
        Assert.Empty(row.FactoryFacts!.Route.Lanes);
        Assert.Equal(status, row.FactoryFacts.Status);
        Assert.Equal(12_000L, row.FactoryFacts.ReportedTimeMs);
    }

    [Theory]
    [InlineData("building")]
    [InlineData("gating")]
    [InlineData("reviewing")]
    [InlineData("syncing")]
    [InlineData("ready-local")]
    [InlineData("opening-pr")]
    [InlineData("pull-request")]
    [InlineData("merging")]
    [InlineData("merged")]
    public void RecordedRoute_MissingAfterRouting_IsUnavailableWithUnknownLanesAndJobSurvives(string status)
    {
        WriteRawJobJson(ProjectAlpha, Job1, new JsonObject
        {
            ["summary"] = "Post-routing without routing.json",
            ["id"] = Job1,
            ["projectId"] = ProjectAlpha,
            ["status"] = status,
            ["risk"] = "high",
            ["reportedTimeMs"] = 34_000,
            ["pullRequestNumber"] = 19
        });

        var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
        Assert.NotNull(row.FactoryFacts!.Route);
        Assert.Equal(FactoryRouteStatus.Unavailable, row.FactoryFacts!.Route!.Status);
        Assert.Equal(ExpectedLaneOrder, row.FactoryFacts!.Route.Lanes.Select(l => l.LaneId).ToArray());
        Assert.All(row.FactoryFacts!.Route.Lanes, lane =>
        {
            Assert.Equal(FactoryLaneState.Unknown, lane.State);
            Assert.Equal("", lane.ProviderId);
            Assert.Equal("", lane.ModelId);
        });
        Assert.Equal(status, row.FactoryFacts.Status);
        Assert.Equal("high", row.FactoryFacts.Risk);
        Assert.Equal(34_000L, row.FactoryFacts.ReportedTimeMs);
        Assert.Equal(19, row.FactoryFacts.PullRequestNumber);
    }

    [Fact]
    public void RecordedRoute_MissingWithFirstBuilderStartedTrue_IsUnavailable()
    {
        WriteRawJobJson(ProjectAlpha, Job1, new JsonObject
        {
            ["summary"] = "Approved but builder already started",
            ["id"] = Job1,
            ["projectId"] = ProjectAlpha,
            ["status"] = "approved",
            ["firstBuilderStarted"] = true
        });

        var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
        Assert.Equal(FactoryRouteStatus.Unavailable, row.FactoryFacts!.Route!.Status);
        Assert.Equal(4, row.FactoryFacts!.Route.Lanes.Count);
        Assert.All(row.FactoryFacts!.Route.Lanes, l => Assert.Equal(FactoryLaneState.Unknown, l.State));
    }

    [Theory]
    [InlineData("{invalid-json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"routing\"")]
    [InlineData("42")]
    [InlineData("true")]
    public void RecordedRoute_MalformedJsonAndInvalidRoots_AreUnavailableAndJobSurvives(string rawJson)
    {
        WriteJob(ProjectAlpha, Job1, "building", risk: "medium", timeMs: 5_000);
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, Job1), "routing.json"), rawJson);

        var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
        Assert.Equal(FactoryRouteStatus.Unavailable, row.FactoryFacts!.Route!.Status);
        Assert.Equal(ExpectedLaneOrder, row.FactoryFacts!.Route.Lanes.Select(l => l.LaneId).ToArray());
        Assert.All(row.FactoryFacts!.Route.Lanes, l => Assert.Equal(FactoryLaneState.Unknown, l.State));
        Assert.Equal("building", row.FactoryFacts.Status);
        Assert.Equal(5_000L, row.FactoryFacts.ReportedTimeMs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecordedRoute_DeniedOrIoFailureThroughReaderSeam_IsUnavailableWhileFactsSurvive(bool unauthorized)
    {
        WriteRawJobJson(ProjectAlpha, Job1, new JsonObject
        {
            ["summary"] = "Denied routing read",
            ["id"] = Job1,
            ["projectId"] = ProjectAlpha,
            ["status"] = "reviewing",
            ["risk"] = "medium",
            ["reportedTimeMs"] = 90_000,
            ["currentTaskId"] = "T1",
            ["currentRound_T1"] = 2,
            ["reviewReturns_T1"] = 1,
            ["gateReturns_T1"] = 0
        });
        var dir = JobDir(ProjectAlpha, Job1);
        WriteJsonFile(Path.Combine(dir, "routing.json"),
            BuildRoutingSnapshot(Job1, "medium", touchesInterface: true, touchesSecurity: false));
        WriteJsonFile(Path.Combine(dir, "pull-request.json"), new JsonObject
        {
            ["jobId"] = Job1,
            ["number"] = 77
        });
        WriteJsonFile(Path.Combine(dir, "spec.json"), new JsonObject
        {
            ["tasks"] = new JsonArray { new JsonObject { ["id"] = "T1", ["title"] = "Task 1" } }
        });

        var routingPath = RealRoot(Path.GetFullPath(Path.Combine(dir, "routing.json")));
        var seamCalls = 0;
        var view = PipelineViews.ReadProjectView(
            Attempts(), ProjectAlpha, settings: null,
            readText: path =>
            {
                if (string.Equals(Path.GetFullPath(path), routingPath,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    seamCalls++;
                    throw unauthorized
                        ? new UnauthorizedAccessException("Simulated denied read")
                        : new IOException("Simulated I/O failure");
                }
                return File.ReadAllText(path);
            });

        Assert.Equal(1, seamCalls);
        var row = Assert.Single(view.Jobs);
        Assert.Equal(FactoryRouteStatus.Unavailable, row.FactoryFacts!.Route!.Status);
        Assert.All(row.FactoryFacts!.Route.Lanes, l => Assert.Equal(FactoryLaneState.Unknown, l.State));
        Assert.Equal("reviewing", row.FactoryFacts.Status);
        Assert.Equal("medium", row.FactoryFacts.Risk);
        Assert.Equal(90_000L, row.FactoryFacts.ReportedTimeMs);
        Assert.Equal(77, row.FactoryFacts.PullRequestNumber);
        Assert.Equal(1, row.FactoryFacts.TaskIndex);
        Assert.Equal(1, row.FactoryFacts.TaskCount);
        Assert.Equal(2, row.FactoryFacts.CurrentRound);
        Assert.Equal(1, row.FactoryFacts.ReviewReturns);
        Assert.Equal(0, row.FactoryFacts.GateReturns);
    }

    [Fact]
    public void RecordedRoute_InvalidRisksFlagsModelsLimitsAndMismatchedIds_ProduceTruthfulUnavailableStates()
    {
        void AddCase(string jobId, Action<JsonObject> mutate)
        {
            WriteJob(ProjectAlpha, jobId, "reviewing", risk: "low");
            var snap = BuildRoutingSnapshot(jobId, "low", touchesInterface: true, touchesSecurity: false, projectId: ProjectAlpha);
            mutate(snap);
            WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, jobId), "routing.json"), snap);
        }

        AddCase("bad-risk-word", s => s["risk"] = "critical");
        AddCase("bad-risk-empty", s => s["risk"] = "");
        AddCase("bad-risk-num", s => s["risk"] = 1);
        AddCase("bad-risk-missing", s => s.Remove("risk"));
        AddCase("bad-flag-str-false", s => s["touchesInterface"] = "false");
        AddCase("bad-flag-str-true", s => s["touchesSecurity"] = "true");
        AddCase("bad-flag-num", s => s["touchesInterface"] = 1);
        AddCase("bad-flag-null", s => s["touchesSecurity"] = null);
        AddCase("missing-builder", s => s["chosen"]!.AsObject().Remove("builder"));
        AddCase("missing-code", s => s["chosen"]!.AsObject().Remove("reviewer-code"));
        AddCase("bad-builder-model", s => s["chosen"]!.AsObject()["builder"]!.AsObject()["modelId"] = "   ");
        AddCase("bad-code-provider", s => s["chosen"]!.AsObject()["reviewer-code"]!.AsObject()["providerId"] = 123);
        AddCase("bad-chosen-array", s => s["chosen"] = new JsonArray());
        AddCase("bad-skipped-string", s => s["skippedLanes"] = "reviewer-security");
        AddCase("mismatch-jobid", s => s["jobId"] = "other-job");
        AddCase("mismatch-id", s => s["id"] = "other-job");
        AddCase("mismatch-projectid", s => s["projectId"] = ProjectBeta);
        AddCase("bad-limits", s =>
        {
            s["maxReviewRounds"] = 0;
            s["maxGateReturns"] = "2";
        });
        AddCase("bad-limits-float", s =>
        {
            s["maxReviewRounds"] = 2.5;
            s["maxGateReturns"] = true;
        });

        var map = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);

        foreach (var id in new[]
                 {
                     "bad-risk-word", "bad-risk-empty", "bad-risk-num", "bad-risk-missing",
                     "bad-flag-str-false", "bad-flag-str-true", "bad-flag-num", "bad-flag-null",
                     "missing-builder", "missing-code", "bad-builder-model", "bad-code-provider",
                     "bad-chosen-array", "bad-skipped-string",
                     "mismatch-jobid", "mismatch-id", "mismatch-projectid"
                 })
        {
            Assert.Equal(FactoryRouteStatus.Unavailable, map[id].FactoryFacts!.Route!.Status);
        }

        // Independent valid lanes stay Chosen while only bad/missing lanes become Unknown
        Assert.Equal(FactoryLaneState.Unknown, map["missing-builder"].FactoryFacts!.Route!.Lanes[0].State);
        Assert.Equal(FactoryLaneState.Chosen, map["missing-builder"].FactoryFacts!.Route!.Lanes[1].State);
        Assert.Equal(FactoryLaneState.Chosen, map["missing-code"].FactoryFacts!.Route!.Lanes[0].State);
        Assert.Equal(FactoryLaneState.Unknown, map["missing-code"].FactoryFacts!.Route!.Lanes[1].State);
        Assert.Equal(FactoryLaneState.Unknown, map["bad-builder-model"].FactoryFacts!.Route!.Lanes[0].State);
        Assert.Equal(FactoryLaneState.Unknown, map["bad-code-provider"].FactoryFacts!.Route!.Lanes[1].State);

        // Mismatched identities reject the entire snapshot (never borrow a foreign roster)
        foreach (var id in new[] { "mismatch-jobid", "mismatch-id", "mismatch-projectid" })
        {
            Assert.All(map[id].FactoryFacts!.Route!.Lanes, l => Assert.Equal(FactoryLaneState.Unknown, l.State));
        }

        // Invalid limits become null without fabricating defaults or rejecting coherent lanes
        foreach (var id in new[] { "bad-limits", "bad-limits-float" })
        {
            var route = map[id].FactoryFacts!.Route!;
            Assert.Equal(FactoryRouteStatus.Ready, route.Status);
            Assert.Null(route.MaxReviewRounds);
            Assert.Null(route.MaxGateReturns);
        }
    }

    [Fact]
    public void RecordedRoute_InvalidSkippedEntries_DoNotConfirmAnyAssignment()
    {
        WriteJob(ProjectAlpha, Job1, "reviewing", risk: "low");
        var snapshot = BuildRoutingSnapshot(Job1, "low", true, true);
        snapshot["risk"] = "LoW";
        var routePath = Path.Combine(JobDir(ProjectAlpha, Job1), "routing.json");
        WriteJsonFile(routePath, snapshot);

        var ready = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs).FactoryFacts!.Route;
        Assert.Equal(FactoryRouteStatus.Ready, ready.Status);
        Assert.Equal("LoW", ready.Risk);
        Assert.All(ready.Lanes, lane => Assert.Equal(FactoryLaneState.Chosen, lane.State));

        snapshot["skippedLanes"] = new JsonArray(7);
        WriteJsonFile(routePath, snapshot);
        var unavailable = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs).FactoryFacts!.Route;
        Assert.Equal(FactoryRouteStatus.Unavailable, unavailable.Status);
        Assert.All(unavailable.Lanes, lane => Assert.Equal(FactoryLaneState.Unknown, lane.State));
    }

    [Fact]
    public void RecordedRoute_DanglingLinkIsUnavailableBeforeRouting()
    {
        WriteJob(ProjectAlpha, Job1, "queued", risk: "low");
        var jobDir = JobDir(ProjectAlpha, Job1);
        if (!TryCreateLinkForTest(Path.Combine(jobDir, "routing.json"),
            Path.Combine(jobDir, "absent.json"), isDirectory: false))
            return;

        var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
        Assert.Equal(FactoryRouteStatus.Unavailable, row.FactoryFacts!.Route.Status);
    }

    [Fact]
    public void RecordedRoute_ChosenSkippedConflicts_MarkConflictingLanesUnknown()
    {
        void AddConflict(string jobId, bool touchesInterface, bool touchesSecurity, Action<JsonObject> mutate)
        {
            WriteJob(ProjectAlpha, jobId, "reviewing", risk: "medium");
            var snap = BuildRoutingSnapshot(jobId, "medium", touchesInterface, touchesSecurity);
            mutate(snap);
            WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, jobId), "routing.json"), snap);
        }

        AddConflict("if-true-skip", true, false, s =>
        {
            s["chosen"]!.AsObject().Remove("reviewer-interface");
            s["skippedLanes"]!.AsArray().Add("reviewer-interface");
        });
        AddConflict("if-true-both", true, false, s =>
            s["skippedLanes"]!.AsArray().Add("reviewer-interface"));
        AddConflict("if-false-chosen", false, false, s =>
        {
            s["skippedLanes"] = new JsonArray { "reviewer-security" };
            s["chosen"]!.AsObject()["reviewer-interface"] = new JsonObject
            {
                ["providerId"] = "p", ["modelId"] = "m"
            };
        });
        AddConflict("sec-true-both", false, true, s =>
            s["skippedLanes"]!.AsArray().Add("reviewer-security"));
        AddConflict("builder-skipped", false, false, s =>
            s["skippedLanes"]!.AsArray().Add("builder"));
        AddConflict("code-skipped", false, false, s =>
            s["skippedLanes"]!.AsArray().Add("reviewer-code"));

        var map = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);

        Assert.Equal(FactoryLaneState.Unknown, map["if-true-skip"].FactoryFacts!.Route!.Lanes[2].State);
        Assert.Equal(FactoryLaneState.Unknown, map["if-true-both"].FactoryFacts!.Route!.Lanes[2].State);
        Assert.Equal(FactoryLaneState.Unknown, map["if-false-chosen"].FactoryFacts!.Route!.Lanes[2].State);
        Assert.Equal(FactoryLaneState.Unknown, map["sec-true-both"].FactoryFacts!.Route!.Lanes[3].State);
        Assert.Equal(FactoryLaneState.Unknown, map["builder-skipped"].FactoryFacts!.Route!.Lanes[0].State);
        Assert.Equal(FactoryLaneState.Unknown, map["code-skipped"].FactoryFacts!.Route!.Lanes[1].State);

        foreach (var pair in map)
        {
            Assert.Equal(FactoryRouteStatus.Unavailable, pair.Value.FactoryFacts!.Route!.Status);
        }
    }

    [Fact]
    public void RecordedRoute_LaneCollections_AreDetachedAndReadOnly()
    {
        WriteJob(ProjectAlpha, "job-ready", "reviewing", risk: "low");
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, "job-ready"), "routing.json"),
            BuildRoutingSnapshot("job-ready", "low", touchesInterface: true, touchesSecurity: false));
        WriteJob(ProjectAlpha, "job-pre", "queued");
        WriteJob(ProjectAlpha, "job-unavail", "building");

        var first = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);
        var second = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);

        foreach (var id in new[] { "job-ready", "job-pre", "job-unavail" })
        {
            var lanes1 = first[id].FactoryFacts!.Route!.Lanes;
            var lanes2 = second[id].FactoryFacts!.Route!.Lanes;
            Assert.NotSame(lanes1, lanes2);

            var asList = Assert.IsAssignableFrom<IList<FactoryLaneView>>(lanes1);
            Assert.True(asList.IsReadOnly);
            Assert.Throws<NotSupportedException>(() =>
                asList.Add(new FactoryLaneView("x", "X", FactoryLaneState.Unknown, "", "")));
            Assert.Throws<NotSupportedException>(() => asList.Clear());
            if (asList.Count > 0)
            {
                Assert.Throws<NotSupportedException>(() =>
                    asList[0] = new FactoryLaneView("x", "X", FactoryLaneState.Unknown, "", ""));
            }
        }
    }

    [Fact]
    public void Containment_CollidingJobIdsInSeparateProjects_StayCompletelyIsolated()
    {
        const string sharedId = "job-shared";

        WriteRawJobJson(ProjectAlpha, sharedId, new JsonObject
        {
            ["summary"] = "Alpha shared",
            ["id"] = sharedId,
            ["projectId"] = ProjectAlpha,
            ["status"] = "reviewing",
            ["risk"] = "low",
            ["reportedTimeMs"] = 10_000,
            ["currentTaskId"] = "T1",
            ["currentRound_T1"] = 1
        });
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, sharedId), "routing.json"),
            BuildRoutingSnapshot(sharedId, "low", false, false, ProjectAlpha,
                maxReviewRounds: 2, maxGateReturns: 2,
                builderProvider: "prov-alpha", builderModel: "model-alpha"));
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, sharedId), "pull-request.json"),
            new JsonObject { ["jobId"] = sharedId, ["number"] = 101 });
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, sharedId), "spec.json"),
            new JsonObject
            {
                ["tasks"] = new JsonArray
                {
                    new JsonObject { ["id"] = "T1" },
                    new JsonObject { ["id"] = "T2" }
                }
            });
        WriteJsonFile(PipelineRun.ScheduleFile(Attempts(), ProjectAlpha), new JsonObject
        {
            ["projectId"] = ProjectAlpha,
            ["maxConcurrentJobs"] = 2
        });

        WriteRawJobJson(ProjectBeta, sharedId, new JsonObject
        {
            ["summary"] = "Beta shared",
            ["id"] = sharedId,
            ["projectId"] = ProjectBeta,
            ["status"] = "building",
            ["risk"] = "high",
            ["reportedTimeMs"] = 50_000,
            ["currentTaskId"] = "T1",
            ["currentRound_T1"] = 3
        });
        WriteJsonFile(Path.Combine(JobDir(ProjectBeta, sharedId), "routing.json"),
            BuildRoutingSnapshot(sharedId, "high", true, true, ProjectBeta,
                maxReviewRounds: 5, maxGateReturns: 4,
                builderProvider: "prov-beta", builderModel: "model-beta"));
        WriteJsonFile(Path.Combine(JobDir(ProjectBeta, sharedId), "pull-request.json"),
            new JsonObject { ["jobId"] = sharedId, ["number"] = 202 });
        WriteJsonFile(Path.Combine(JobDir(ProjectBeta, sharedId), "spec.json"),
            new JsonObject
            {
                ["tasks"] = new JsonArray
                {
                    new JsonObject { ["id"] = "T1" },
                    new JsonObject { ["id"] = "T2" },
                    new JsonObject { ["id"] = "T3" },
                    new JsonObject { ["id"] = "T4" }
                }
            });
        WriteJsonFile(PipelineRun.ScheduleFile(Attempts(), ProjectBeta), new JsonObject
        {
            ["projectId"] = ProjectBeta,
            ["maxConcurrentJobs"] = 7
        });

        // Cross-project file planted under alpha must be ignored
        WriteRawJobJson(ProjectAlpha, "job-mismatched-proj", new JsonObject
        {
            ["summary"] = "Should not appear in alpha",
            ["id"] = "job-mismatched-proj",
            ["projectId"] = ProjectBeta,
            ["status"] = "building"
        });

        var alpha = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var beta = PipelineViews.ReadProjectView(Attempts(), ProjectBeta);

        Assert.Equal(2, alpha.RecordedMaxConcurrentJobs);
        var alphaRow = Assert.Single(alpha.Jobs);
        Assert.Equal("model-alpha", alphaRow.FactoryFacts!.Route!.Lanes[0].ModelId);
        Assert.Equal(FactoryLaneState.Skipped, alphaRow.FactoryFacts!.Route.Lanes[2].State);
        Assert.Equal(101, alphaRow.FactoryFacts!.PullRequestNumber);
        Assert.Equal(2, alphaRow.FactoryFacts.TaskCount);
        Assert.Equal(1, alphaRow.FactoryFacts.CurrentRound);

        Assert.Equal(7, beta.RecordedMaxConcurrentJobs);
        var betaRow = Assert.Single(beta.Jobs);
        Assert.Equal("model-beta", betaRow.FactoryFacts!.Route!.Lanes[0].ModelId);
        Assert.Equal(FactoryLaneState.Chosen, betaRow.FactoryFacts!.Route.Lanes[2].State);
        Assert.Equal(202, betaRow.FactoryFacts!.PullRequestNumber);
        Assert.Equal(4, betaRow.FactoryFacts.TaskCount);
        Assert.Equal(3, betaRow.FactoryFacts.CurrentRound);
    }

    [Fact]
    public void Containment_SiblingPrefixEscapes_AreRejectedForPathsAndLinks()
    {
        WriteJob(ProjectAlpha, Job1, "reviewing", risk: "low");
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, Job1), "routing.json"),
            BuildRoutingSnapshot(Job1, "low", false, false, builderModel: "safe-model"));

        var siblingAttempts = Path.Combine(root, "attempts-evil");
        var siblingProj = Path.Combine(Attempts(), "pipeline", ProjectAlpha + "-evil");
        var siblingJob = JobDir(ProjectAlpha, Job1 + "-evil");
        WriteJsonFile(Path.Combine(siblingAttempts, "pipeline", ProjectAlpha, "jobs", Job1, "job.json"),
            new JsonObject { ["id"] = Job1, ["projectId"] = ProjectAlpha, ["status"] = "building" });
        WriteJsonFile(Path.Combine(siblingProj, "jobs", Job1, "job.json"),
            new JsonObject { ["id"] = Job1, ["projectId"] = ProjectAlpha, ["status"] = "building" });
        var siblingRouting = Path.Combine(siblingJob, "routing.json");
        WriteJsonFile(siblingRouting,
            BuildRoutingSnapshot(Job1, "high", true, true, builderModel: "sibling-escape-model"));

        Assert.False(PipelineViews.IsPathInside(Attempts(), siblingAttempts));
        Assert.False(PipelineViews.IsPathInside(Path.Combine(Attempts(), "pipeline", ProjectAlpha), siblingProj));
        Assert.False(PipelineViews.IsPathInside(JobDir(ProjectAlpha, Job1), siblingJob));

        var escapeJobDir = JobDir(ProjectAlpha, "job-sibling-link");
        Directory.CreateDirectory(escapeJobDir);
        WriteRawJobJson(ProjectAlpha, "job-sibling-link", new JsonObject
        {
            ["summary"] = "Sibling escape attempt",
            ["id"] = "job-sibling-link",
            ["projectId"] = ProjectAlpha,
            ["status"] = "reviewing",
            ["risk"] = "low"
        });

        if (!TryCreateLinkForTest(Path.Combine(escapeJobDir, "routing.json"), siblingRouting, isDirectory: false) ||
            !TryCreateLinkForTest(JobDir(ProjectAlpha, "job-prefix-dir-link"), siblingProj, isDirectory: true))
        {
            return;
        }

        var map = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);
        Assert.DoesNotContain("job-prefix-dir-link", map.Keys);
        Assert.Equal("safe-model", map[Job1].FactoryFacts!.Route!.Lanes[0].ModelId);
        Assert.Equal(FactoryRouteStatus.Unavailable, map["job-sibling-link"].FactoryFacts!.Route!.Status);
        Assert.DoesNotContain(map["job-sibling-link"].FactoryFacts!.Route!.Lanes, l => l.ModelId == "sibling-escape-model");
    }

    [Fact]
    public void Containment_ReadContainedJson_RejectsTraversalAndReportsDistinctStatuses()
    {
        var container = Path.Combine(root, "contained-unit");
        var outside = Path.Combine(root, "outside-unit");
        Directory.CreateDirectory(container);
        Directory.CreateDirectory(outside);

        WriteJsonFile(Path.Combine(container, "valid.json"), new JsonObject { ["sentinel"] = "contained-ok" });
        File.WriteAllText(Path.Combine(container, "null.json"), "null");
        File.WriteAllText(Path.Combine(container, "array.json"), "[]");
        File.WriteAllText(Path.Combine(container, "bad.json"), "{nope");
        WriteJsonFile(Path.Combine(outside, "secret.json"), new JsonObject { ["sentinel"] = "EXTERNAL_NO" });

        Assert.Equal(PipelineViews.ContainedReadStatus.Rejected,
            PipelineViews.ReadContainedJson(container, ["..", "outside-unit", "secret.json"]).Status);
        Assert.Equal(PipelineViews.ContainedReadStatus.Rejected,
            PipelineViews.ReadContainedJson(container, ["sub/valid.json"]).Status);
        Assert.Equal(PipelineViews.ContainedReadStatus.Missing,
            PipelineViews.ReadContainedJson(container, ["absent.json"]).Status);
        var nullRead = PipelineViews.ReadContainedJson(container, ["null.json"]);
        Assert.Equal(PipelineViews.ContainedReadStatus.Success, nullRead.Status);
        Assert.Null(nullRead.Value);
        Assert.Equal(PipelineViews.ContainedReadStatus.Malformed,
            PipelineViews.ReadContainedJson(container, ["array.json"]).Status);
        Assert.Equal(PipelineViews.ContainedReadStatus.Malformed,
            PipelineViews.ReadContainedJson(container, ["bad.json"]).Status);
        Assert.Equal(PipelineViews.ContainedReadStatus.Unreadable,
            PipelineViews.ReadContainedJson(container, ["valid.json"],
                _ => throw new UnauthorizedAccessException("denied")).Status);

        var okSub = Path.Combine(container, "real-sub");
        WriteJsonFile(Path.Combine(okSub, "routing.json"), new JsonObject { ["sentinel"] = "contained-dir-link" });
        if (!TryCreateLinkForTest(Path.Combine(container, "good-link-sub"), okSub, isDirectory: true) ||
            !TryCreateLinkForTest(Path.Combine(container, "bad-link-sub"), outside, isDirectory: true) ||
            !TryCreateLinkForTest(Path.Combine(container, "bad-file.json"), Path.Combine(outside, "secret.json"), isDirectory: false))
        {
            return;
        }

        var goodLink = PipelineViews.ReadContainedJson(container, ["good-link-sub", "routing.json"]);
        Assert.Equal(PipelineViews.ContainedReadStatus.Success, goodLink.Status);
        Assert.Equal("contained-dir-link", goodLink.Value!["sentinel"]!.GetValue<string>());

        Assert.Equal(PipelineViews.ContainedReadStatus.Rejected,
            PipelineViews.ReadContainedJson(container, ["bad-link-sub", "secret.json"]).Status);
        Assert.Equal(PipelineViews.ContainedReadStatus.Rejected,
            PipelineViews.ReadContainedJson(container, ["bad-file.json"]).Status);
    }

    [Fact]
    public void Containment_MetadataLinks_AllowsContainedSentinels_AndRejectsExternalSentinels()
    {
        var external = Path.Combine(root, "external-sentinels");
        WriteJsonFile(Path.Combine(external, "schedule.json"),
            new JsonObject { ["projectId"] = ProjectAlpha, ["maxConcurrentJobs"] = 99 });
        WriteJsonFile(Path.Combine(external, "routing.json"),
            BuildRoutingSnapshot("job-ext-route", "high", true, true, builderModel: "EXTERNAL_ROUTE_SENTINEL"));
        WriteJsonFile(Path.Combine(external, "pull-request.json"),
            new JsonObject { ["number"] = 999 });
        WriteJsonFile(Path.Combine(external, "merge.json"),
            new JsonObject { ["pullRequestNumber"] = 888 });
        WriteJsonFile(Path.Combine(external, "spec-final.json"),
            MakeSpec(7));
        WriteJsonFile(Path.Combine(external, "revs-ext", "1", "spec.json"),
            MakeSpec(8));
        WriteJsonFile(Path.Combine(external, "rev1-ext", "spec.json"),
            MakeSpec(6));
        WriteJsonFile(Path.Combine(external, "rev2-ext", "spec.json"),
            MakeSpec(11));
        WriteJsonFile(Path.Combine(external, "spec-fallback.json"),
            MakeSpec(4));

        // Project-level allowed contained schedule link
        var projectDir = Path.Combine(Attempts(), "pipeline", ProjectAlpha);
        var localSchedule = Path.Combine(projectDir, "local-schedules", "real-schedule.json");
        WriteJsonFile(localSchedule, new JsonObject { ["projectId"] = ProjectAlpha, ["maxConcurrentJobs"] = 9 });
        if (!TryCreateLinkForTest(Path.Combine(projectDir, "schedule.json"), localSchedule, isDirectory: false))
            return;

        // Allowed contained job with links for routing, PR, merge, and intermediate/final spec.json
        const string allowedJob = "job-allowed-links";
        var allowedDir = JobDir(ProjectAlpha, allowedJob);
        WriteRawJobJson(ProjectAlpha, allowedJob, new JsonObject
        {
            ["summary"] = "Allowed contained links",
            ["id"] = allowedJob,
            ["projectId"] = ProjectAlpha,
            ["status"] = "reviewing",
            ["risk"] = "low"
        });
        var localRoute = Path.Combine(allowedDir, "local-r", "real-routing.json");
        var localPr = Path.Combine(allowedDir, "local-p", "real-pr.json");
        var localMerge = Path.Combine(allowedDir, "local-m", "real-merge.json");
        var localRevDir = Path.Combine(allowedDir, "local-revs");
        var localSpec = Path.Combine(allowedDir, "local-s", "real-spec.json");
        WriteJsonFile(localRoute, BuildRoutingSnapshot(allowedJob, "low", false, false, builderModel: "contained-route-sentinel"));
        WriteJsonFile(localPr, new JsonObject { ["jobId"] = allowedJob, ["number"] = 321 });
        WriteJsonFile(localMerge, new JsonObject { ["jobId"] = allowedJob, ["pullRequestNumber"] = 654 });
        Directory.CreateDirectory(Path.Combine(localRevDir, "1"));
        WriteJsonFile(localSpec, MakeSpec(5));

        Assert.True(TryCreateLinkForTest(Path.Combine(allowedDir, "routing.json"), localRoute, isDirectory: false));
        Assert.True(TryCreateLinkForTest(Path.Combine(allowedDir, "pull-request.json"), localPr, isDirectory: false));
        Assert.True(TryCreateLinkForTest(Path.Combine(allowedDir, "revisions"), localRevDir, isDirectory: true));
        Assert.True(TryCreateLinkForTest(Path.Combine(localRevDir, "1", "spec.json"), localSpec, isDirectory: false));

        const string allowedMergeJob = "job-allowed-merge-link";
        var allowedMergeDir = JobDir(ProjectAlpha, allowedMergeJob);
        WriteJob(ProjectAlpha, allowedMergeJob, "merged");
        var localMerge2 = Path.Combine(allowedMergeDir, "local-m", "real-merge.json");
        WriteJsonFile(localMerge2, new JsonObject { ["jobId"] = allowedMergeJob, ["pullRequestNumber"] = 654 });
        Assert.True(TryCreateLinkForTest(Path.Combine(allowedMergeDir, "merge.json"), localMerge2, isDirectory: false));

        // Rejected external links for routing, PR, merge, and intermediate/final task metadata
        WriteJob(ProjectAlpha, "job-ext-route", "reviewing");
        Assert.True(TryCreateLinkForTest(Path.Combine(JobDir(ProjectAlpha, "job-ext-route"), "routing.json"),
            Path.Combine(external, "routing.json"), isDirectory: false));

        WriteJob(ProjectAlpha, "job-ext-pr", "pull-request");
        Assert.True(TryCreateLinkForTest(Path.Combine(JobDir(ProjectAlpha, "job-ext-pr"), "pull-request.json"),
            Path.Combine(external, "pull-request.json"), isDirectory: false));

        WriteJob(ProjectAlpha, "job-ext-merge", "merged");
        Assert.True(TryCreateLinkForTest(Path.Combine(JobDir(ProjectAlpha, "job-ext-merge"), "merge.json"),
            Path.Combine(external, "merge.json"), isDirectory: false));

        WriteJob(ProjectAlpha, "job-ext-spec-final", "building");
        Directory.CreateDirectory(Path.Combine(JobDir(ProjectAlpha, "job-ext-spec-final"), "revisions", "1"));
        Assert.True(TryCreateLinkForTest(
            Path.Combine(JobDir(ProjectAlpha, "job-ext-spec-final"), "revisions", "1", "spec.json"),
            Path.Combine(external, "spec-final.json"), isDirectory: false));

        WriteJob(ProjectAlpha, "job-ext-revs-dir", "building");
        Assert.True(TryCreateLinkForTest(
            Path.Combine(JobDir(ProjectAlpha, "job-ext-revs-dir"), "revisions"),
            Path.Combine(external, "revs-ext"), isDirectory: true));

        WriteJob(ProjectAlpha, "job-ext-rev1-dir", "building");
        Directory.CreateDirectory(Path.Combine(JobDir(ProjectAlpha, "job-ext-rev1-dir"), "revisions"));
        Assert.True(TryCreateLinkForTest(
            Path.Combine(JobDir(ProjectAlpha, "job-ext-rev1-dir"), "revisions", "1"),
            Path.Combine(external, "rev1-ext"), isDirectory: true));

        WriteRawJobJson(ProjectAlpha, "job-ext-rev2-dir", new JsonObject
        {
            ["summary"] = "External rev 2",
            ["id"] = "job-ext-rev2-dir",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["specRevision"] = 2
        });
        Directory.CreateDirectory(Path.Combine(JobDir(ProjectAlpha, "job-ext-rev2-dir"), "revisions"));
        Assert.True(TryCreateLinkForTest(
            Path.Combine(JobDir(ProjectAlpha, "job-ext-rev2-dir"), "revisions", "2"),
            Path.Combine(external, "rev2-ext"), isDirectory: true));

        WriteJob(ProjectAlpha, "job-ext-spec-fallback", "building");
        Assert.True(TryCreateLinkForTest(
            Path.Combine(JobDir(ProjectAlpha, "job-ext-spec-fallback"), "spec.json"),
            Path.Combine(external, "spec-fallback.json"), isDirectory: false));

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Equal(9, view.RecordedMaxConcurrentJobs);
        var map = view.Jobs.ToDictionary(j => j.JobId);

        Assert.Equal("contained-route-sentinel", map[allowedJob].FactoryFacts!.Route!.Lanes[0].ModelId);
        Assert.Equal(321, map[allowedJob].FactoryFacts!.PullRequestNumber);
        Assert.Equal(5, map[allowedJob].FactoryFacts!.TaskCount);
        Assert.Equal(654, map[allowedMergeJob].FactoryFacts!.PullRequestNumber);

        Assert.Equal(FactoryRouteStatus.Unavailable, map["job-ext-route"].FactoryFacts!.Route!.Status);
        Assert.DoesNotContain(map["job-ext-route"].FactoryFacts!.Route!.Lanes, l => l.ModelId == "EXTERNAL_ROUTE_SENTINEL");
        Assert.Null(map["job-ext-pr"].FactoryFacts!.PullRequestNumber);
        Assert.Null(map["job-ext-merge"].FactoryFacts!.PullRequestNumber);
        Assert.Null(map["job-ext-spec-final"].FactoryFacts!.TaskCount);
        Assert.Null(map["job-ext-revs-dir"].FactoryFacts!.TaskCount);
        Assert.Null(map["job-ext-rev1-dir"].FactoryFacts!.TaskCount);
        Assert.Null(map["job-ext-rev2-dir"].FactoryFacts!.TaskCount);
        Assert.Null(map["job-ext-spec-fallback"].FactoryFacts!.TaskCount);

        // Now replace schedule.json with an external link and verify 99 is rejected
        File.Delete(Path.Combine(projectDir, "schedule.json"));
        Assert.True(TryCreateLinkForTest(Path.Combine(projectDir, "schedule.json"),
            Path.Combine(external, "schedule.json"), isDirectory: false));
        Assert.Null(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).RecordedMaxConcurrentJobs);
    }

    static JsonObject MakeSpec(int count)
    {
        var tasks = new JsonArray();
        for (var i = 1; i <= count; i++)
            tasks.Add(new JsonObject { ["id"] = $"T{i}" });
        return new JsonObject { ["tasks"] = tasks };
    }

    bool TryCreateLinkForTest(string linkPath, string targetPath, bool isDirectory)
    {
        var created = isDirectory
            ? TryCreateDirectoryLink(linkPath, targetPath)
            : TryCreateFileLink(linkPath, targetPath);
        if (!created)
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Fail($"Expected symbolic link creation to succeed on non-Windows host: {linkPath} -> {targetPath}");
            }
            output.WriteLine($"SKIPPED symlink check on Windows (cannot create link): {linkPath} -> {targetPath}");
        }
        return created;
    }

    [Fact]
    public void Containment_ExternalIntermediateProjectAndJobsDirLinks_RejectScheduleAndJobs()
    {
        var extProj = Path.Combine(root, "ext-proj");
        WriteJsonFile(Path.Combine(extProj, "schedule.json"),
            new JsonObject { ["projectId"] = ProjectAlpha, ["maxConcurrentJobs"] = 77 });
        WriteJsonFile(Path.Combine(extProj, "jobs", Job1, "job.json"),
            new JsonObject { ["id"] = Job1, ["projectId"] = ProjectAlpha, ["status"] = "building" });

        var pipelineDir = Path.Combine(Attempts(), "pipeline");
        Directory.CreateDirectory(pipelineDir);
        if (!TryCreateLinkForTest(Path.Combine(pipelineDir, ProjectAlpha), extProj, isDirectory: true))
            return;

        var escapedProjView = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        Assert.Null(escapedProjView.RecordedMaxConcurrentJobs);
        Assert.Empty(escapedProjView.Jobs);

        // External jobs dir symlink under a valid project dir
        var extJobs = Path.Combine(root, "ext-jobs");
        WriteJsonFile(Path.Combine(extJobs, "job-ext", "job.json"),
            new JsonObject { ["id"] = "job-ext", ["projectId"] = ProjectBeta, ["status"] = "building" });
        var betaDir = Path.Combine(pipelineDir, ProjectBeta);
        WriteJsonFile(Path.Combine(betaDir, "schedule.json"),
            new JsonObject { ["projectId"] = ProjectBeta, ["maxConcurrentJobs"] = 3 });
        if (!TryCreateLinkForTest(Path.Combine(betaDir, "jobs"), extJobs, isDirectory: true))
            return;

        var escapedJobsView = PipelineViews.ReadProjectView(Attempts(), ProjectBeta);
        Assert.Equal(3, escapedJobsView.RecordedMaxConcurrentJobs);
        Assert.Empty(escapedJobsView.Jobs);
    }

    [Fact]
    public void FactoryFacts_AmbiguousOptionalJson_KeepsJobAndDiscardsEvidence()
    {
        WriteJob(ProjectAlpha, Job1, "reviewing", risk: "low");
        var jobDir = JobDir(ProjectAlpha, Job1);
        File.WriteAllText(Path.Combine(jobDir, "routing.json"), """{"chosen":{"builder":{},"builder":{}}}""");
        File.WriteAllText(Path.Combine(jobDir, "pull-request.json"), """{"number":18,"number":19}""");
        File.WriteAllText(PipelineRun.ScheduleFile(Attempts(), ProjectAlpha),
            """{"maxConcurrentJobs":4,"maxConcurrentJobs":5}""");

        var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var row = Assert.Single(view.Jobs);
        var facts = Assert.IsType<FactoryJobFacts>(row.FactoryFacts);
        Assert.Null(view.RecordedMaxConcurrentJobs);
        Assert.Null(facts.PullRequestNumber);
        Assert.Equal(FactoryRouteStatus.Unavailable, facts.Route.Status);
        Assert.All(facts.Route.Lanes, lane => Assert.Equal(FactoryLaneState.Unknown, lane.State));
        Assert.Equal(7, row.Strip!.Stages.Count);
    }

    [Fact]
    public void Containment_ProjectAliasCannotBorrowAnotherProjectsLegacySchedule()
    {
        var pipelineDir = Path.Combine(Attempts(), "pipeline");
        var otherProject = Path.Combine(pipelineDir, ProjectBeta);
        WriteJsonFile(Path.Combine(otherProject, "schedule.json"), new JsonObject { ["maxConcurrentJobs"] = 19 });
        if (!TryCreateLinkForTest(Path.Combine(pipelineDir, ProjectAlpha), otherProject, isDirectory: true))
            return;

        var project = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha, settings: null,
            _ => throw new InvalidOperationException("The selected project's alias must not read any evidence."));
        Assert.Null(project.RecordedMaxConcurrentJobs);
        Assert.Empty(project.Jobs);
        Assert.Equal(19, PipelineViews.ReadProjectView(Attempts(), ProjectBeta).RecordedMaxConcurrentJobs);
    }

    static string[] SnapshotInventory(string baseDir)
    {
        return Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => Path.GetRelativePath(baseDir, p), StringComparer.Ordinal)
            .Select(path =>
            {
                var rel = Path.GetRelativePath(baseDir, path);
                var bytes = File.ReadAllBytes(path);
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                return $"{rel}|{bytes.Length}|{hash}";
            })
            .ToArray();
    }

    [Fact]
    public void ReadOnly_PreservesFileInventoryAndHashes_AcrossOrdinaryRepeatedMalformedAndUnavailableReads()
    {
        // Schedule with unknown raw fields
        WriteJsonFile(PipelineRun.ScheduleFile(Attempts(), ProjectAlpha), new JsonObject
        {
            ["summary"] = "Schedule",
            ["schema"] = 1,
            ["projectId"] = ProjectAlpha,
            ["maxConcurrentJobs"] = 4,
            ["unknownScheduleField"] = new JsonObject { ["preserve"] = true, ["items"] = new JsonArray(1, 2, 3) },
            ["waiting"] = new JsonArray
            {
                new JsonObject { ["jobId"] = "job-valid", ["reason"] = PipelineRun.ReasonCap, ["extra"] = "keep" }
            }
        });

        // 1. Valid job with unknown raw fields across all metadata files
        var validDir = JobDir(ProjectAlpha, "job-valid");
        WriteRawJobJson(ProjectAlpha, "job-valid", new JsonObject
        {
            ["summary"] = "Valid read-only job",
            ["id"] = "job-valid",
            ["projectId"] = ProjectAlpha,
            ["status"] = "reviewing",
            ["risk"] = "medium",
            ["reportedTimeMs"] = 42_000,
            ["unknownJobField"] = "raw-bytes-unchanged"
        });
        var validRouting = BuildRoutingSnapshot("job-valid", "medium", true, false, ProjectAlpha);
        validRouting["futureMetadata"] = new JsonObject { ["nested"] = "keep-me" };
        validRouting["dropped"] = new JsonObject
        {
            ["builder"] = new JsonArray { new JsonObject { ["providerId"] = "p", ["modelId"] = "m", ["reason"] = "quota" } }
        };
        validRouting["rowsUsed"] = new JsonArray { new JsonObject { ["risk"] = "medium", ["lane"] = "builder" } };
        WriteJsonFile(Path.Combine(validDir, "routing.json"), validRouting);
        WriteJsonFile(Path.Combine(validDir, "intake.json"), new JsonObject { ["summary"] = "Intake", ["rawNote"] = "x" });
        WriteJsonFile(Path.Combine(validDir, "pull-request.json"), new JsonObject { ["jobId"] = "job-valid", ["number"] = 51, ["rawPr"] = 1 });
        WriteJsonFile(Path.Combine(validDir, "merge.json"), new JsonObject { ["jobId"] = "job-valid", ["pullRequestNumber"] = 51, ["rawMerge"] = true });
        WriteJsonFile(Path.Combine(validDir, "revisions", "1", "spec.json"), new JsonObject
        {
            ["tasks"] = new JsonArray { new JsonObject { ["id"] = "T1", ["unknownTaskField"] = "untouched" } },
            ["unknownSpecField"] = "untouched"
        });

        // 2. Malformed metadata job
        WriteJob(ProjectAlpha, "job-malformed", "reviewing", risk: "low");
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-malformed"), "routing.json"), "{broken-json");
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-malformed"), "pull-request.json"), "[]");
        File.WriteAllText(Path.Combine(JobDir(ProjectAlpha, "job-malformed"), "spec.json"), "\"not-an-object\"");

        // 3. Unavailable post-routing job (missing routing.json)
        WriteJob(ProjectAlpha, "job-missing-route", "building", risk: "high");

        // 4. Conflicting routing job with unknown raw field
        WriteJob(ProjectAlpha, "job-conflict-route", "reviewing", risk: "low");
        var conflict = BuildRoutingSnapshot("job-conflict-route", "low", false, false, ProjectAlpha);
        conflict["skippedLanes"]!.AsArray().Add("builder");
        conflict["unknownConflictField"] = "must-stay-intact";
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, "job-conflict-route"), "routing.json"), conflict);

        var before = SnapshotInventory(Attempts());
        Assert.True(before.Length >= 10);

        // Ordinary, repeated, settings-varied, and denied-seam reads
        var v1 = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var v2 = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var v3 = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha, new PipelineRun.PipelineRunSettings { MergeLowRisk = true });
        var deniedTarget = RealRoot(Path.GetFullPath(Path.Combine(validDir, "routing.json")));
        var vDenied = PipelineViews.ReadProjectView(
            Attempts(), ProjectAlpha, settings: null,
            readText: p => string.Equals(Path.GetFullPath(p), deniedTarget,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? throw new UnauthorizedAccessException("denied")
                : File.ReadAllText(p));

        Assert.Equal(4, v1.Jobs.Count);
        Assert.Equal(4, v2.Jobs.Count);
        Assert.Equal(4, v3.Jobs.Count);
        Assert.Equal(4, vDenied.Jobs.Count);
        Assert.Equal(FactoryRouteStatus.Unavailable,
            vDenied.Jobs.Single(j => j.JobId == "job-valid").FactoryFacts!.Route!.Status);
        Assert.Equal(FactoryRouteStatus.Ready,
            v1.Jobs.Single(j => j.JobId == "job-valid").FactoryFacts!.Route!.Status);

        var after = SnapshotInventory(Attempts());
        Assert.Equal(before, after);
    }

    [Fact]
    public void ReadOnly_EarlierProjectedResultsRemainUnchanged_AfterFixtureUpdates()
    {
        var dir = JobDir(ProjectAlpha, Job1);
        var schedulePath = PipelineRun.ScheduleFile(Attempts(), ProjectAlpha);
        WriteJsonFile(schedulePath, new JsonObject
        {
            ["projectId"] = ProjectAlpha,
            ["maxConcurrentJobs"] = 2,
            ["waiting"] = new JsonArray()
        });
        WriteRawJobJson(ProjectAlpha, Job1, new JsonObject
        {
            ["summary"] = "Initial summary",
            ["id"] = Job1,
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["risk"] = "low",
            ["reportedTimeMs"] = 10_000,
            ["currentTaskId"] = "T1",
            ["currentRound_T1"] = 1,
            ["reviewReturns_T1"] = 0,
            ["gateReturns_T1"] = 0
        });
        WriteJsonFile(Path.Combine(dir, "routing.json"),
            BuildRoutingSnapshot(Job1, "low", false, false, ProjectAlpha,
                maxReviewRounds: 2, maxGateReturns: 2,
                builderProvider: "prov-1", builderModel: "model-1"));
        WriteJsonFile(Path.Combine(dir, "pull-request.json"),
            new JsonObject { ["jobId"] = Job1, ["number"] = 10 });
        WriteJsonFile(Path.Combine(dir, "spec.json"), MakeSpec(2));

        var earlierView = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var earlierRow = Assert.Single(earlierView.Jobs);
        var earlierFacts = earlierRow.FactoryFacts!;
        var earlierRoute = earlierRow.FactoryFacts!.Route!;
        var earlierLanes = earlierRoute.Lanes.ToArray();

        // Mutate every fixture file on disk
        WriteJsonFile(schedulePath, new JsonObject
        {
            ["projectId"] = ProjectAlpha,
            ["maxConcurrentJobs"] = 6,
            ["waiting"] = new JsonArray()
        });
        WriteRawJobJson(ProjectAlpha, Job1, new JsonObject
        {
            ["summary"] = "Updated summary",
            ["id"] = Job1,
            ["projectId"] = ProjectAlpha,
            ["status"] = "reviewing",
            ["risk"] = "high",
            ["reportedTimeMs"] = 75_000,
            ["currentTaskId"] = "T2",
            ["currentRound_T2"] = 4,
            ["reviewReturns_T2"] = 3,
            ["gateReturns_T2"] = 2
        });
        WriteJsonFile(Path.Combine(dir, "routing.json"),
            BuildRoutingSnapshot(Job1, "high", true, true, ProjectAlpha,
                maxReviewRounds: 5, maxGateReturns: 4,
                builderProvider: "prov-2", builderModel: "model-2"));
        WriteJsonFile(Path.Combine(dir, "pull-request.json"),
            new JsonObject { ["jobId"] = Job1, ["number"] = 99 });
        WriteJsonFile(Path.Combine(dir, "spec.json"), MakeSpec(4));

        var laterView = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
        var laterRow = Assert.Single(laterView.Jobs);

        // Later view sees all updates
        Assert.Equal(6, laterView.RecordedMaxConcurrentJobs);
        Assert.Equal("Updated summary", laterRow.Title);
        Assert.Equal("reviewing", laterRow.FactoryFacts!.Status);
        Assert.Equal("high", laterRow.FactoryFacts.Risk);
        Assert.Equal(75_000L, laterRow.FactoryFacts.ReportedTimeMs);
        Assert.Equal(99, laterRow.FactoryFacts.PullRequestNumber);
        Assert.Equal(2, laterRow.FactoryFacts.TaskIndex);
        Assert.Equal(4, laterRow.FactoryFacts.TaskCount);
        Assert.Equal(4, laterRow.FactoryFacts.CurrentRound);
        Assert.Equal(3, laterRow.FactoryFacts.ReviewReturns);
        Assert.Equal(2, laterRow.FactoryFacts.GateReturns);
        Assert.Equal("model-2", laterRow.FactoryFacts!.Route!.Lanes[0].ModelId);
        Assert.Equal(FactoryLaneState.Chosen, laterRow.FactoryFacts!.Route.Lanes[2].State);
        Assert.Equal(5, laterRow.FactoryFacts!.Route.MaxReviewRounds);

        // Earlier view remains completely unchanged
        Assert.Equal(2, earlierView.RecordedMaxConcurrentJobs);
        Assert.Equal("Initial summary", earlierRow.Title);
        Assert.Equal("building", earlierFacts.Status);
        Assert.Equal("low", earlierFacts.Risk);
        Assert.Equal(10_000L, earlierFacts.ReportedTimeMs);
        Assert.Equal(10, earlierFacts.PullRequestNumber);
        Assert.Equal(1, earlierFacts.TaskIndex);
        Assert.Equal(2, earlierFacts.TaskCount);
        Assert.Equal(1, earlierFacts.CurrentRound);
        Assert.Equal(0, earlierFacts.ReviewReturns);
        Assert.Equal(0, earlierFacts.GateReturns);
        Assert.Equal("model-1", earlierRoute.Lanes[0].ModelId);
        Assert.Equal(FactoryLaneState.Skipped, earlierRoute.Lanes[2].State);
        Assert.Equal(2, earlierRoute.MaxReviewRounds);
        Assert.Equal(earlierLanes, earlierRoute.Lanes.ToArray());
    }

    [Fact]
    public void FactoryFacts_ReportedTimeMs_ZeroStaysZeroAndFractionalZeroIsNullAcrossReads()
    {
        WriteRawJobJson(ProjectAlpha, "job-zero", new JsonObject
        {
            ["summary"] = "Zero time",
            ["id"] = "job-zero",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["reportedTimeMs"] = 0
        });
        var fractionalDir = JobDir(ProjectAlpha, "job-zero-fractional");
        Directory.CreateDirectory(fractionalDir);
        File.WriteAllText(Path.Combine(fractionalDir, "job.json"), $$"""
            {
              "summary": "Fractional zero time",
              "id": "job-zero-fractional",
              "projectId": "{{ProjectAlpha}}",
              "status": "building",
              "reportedTimeMs": 0.0
            }
            """);

        var first = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);
        var second = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);

        Assert.NotNull(first["job-zero"].FactoryFacts!.ReportedTimeMs);
        Assert.Equal(0L, first["job-zero"].FactoryFacts!.ReportedTimeMs);
        Assert.Equal(0L, second["job-zero"].FactoryFacts!.ReportedTimeMs);
        Assert.Equal("time not reported", first["job-zero"].ElapsedTimeDisplay);

        Assert.Null(first["job-zero-fractional"].FactoryFacts!.ReportedTimeMs);
        Assert.Null(second["job-zero-fractional"].FactoryFacts!.ReportedTimeMs);
    }

    [Fact]
    public void FactoryFacts_RawVerbatimWhitespace_IsNotTrimmedOrNormalized()
    {
        WriteRawJobJson(ProjectAlpha, Job1, new JsonObject
        {
            ["summary"] = "Verbatim fields",
            ["id"] = Job1,
            ["projectId"] = ProjectAlpha,
            ["status"] = "  Building  ",
            ["risk"] = "  LOW  ",
            ["awaitingOwnerReason"] = "  no-row  ",
            ["awaitingOwnerLane"] = "  reviewer-security  "
        });

        var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
        var facts = Assert.IsType<FactoryJobFacts>(row.FactoryFacts);
        Assert.Equal("  Building  ", facts.Status);
        Assert.Equal("  LOW  ", facts.Risk);
        Assert.Equal("  no-row  ", facts.AwaitingOwnerReason);
        Assert.Equal("  reviewer-security  ", facts.AwaitingOwnerLane);
    }

    [Fact]
    public void FactoryFacts_PullRequestNumber_RejectsMismatchedProjectAndId_AndFallsBackToMatchingSource()
    {
        // Mismatched projectId in pull-request.json must fall back to matching merge.json
        WriteRawJobJson(ProjectAlpha, "job-pr-proj-mismatch", new JsonObject
        {
            ["summary"] = "PR project mismatch",
            ["id"] = "job-pr-proj-mismatch",
            ["projectId"] = ProjectAlpha,
            ["status"] = "merged",
            ["pullRequestNumber"] = 12
        });
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, "job-pr-proj-mismatch"), "pull-request.json"), new JsonObject
        {
            ["projectId"] = ProjectBeta,
            ["jobId"] = "job-pr-proj-mismatch",
            ["number"] = 91
        });
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, "job-pr-proj-mismatch"), "merge.json"), new JsonObject
        {
            ["projectId"] = ProjectAlpha,
            ["jobId"] = "job-pr-proj-mismatch",
            ["pullRequestNumber"] = 34
        });

        // Mismatched id in pull-request.json and mismatched projectId in merge.json must fall back to legacy job.json number
        WriteRawJobJson(ProjectAlpha, "job-pr-both-mismatch", new JsonObject
        {
            ["summary"] = "Both files mismatched",
            ["id"] = "job-pr-both-mismatch",
            ["projectId"] = ProjectAlpha,
            ["status"] = "merged",
            ["pullRequestNumber"] = 12
        });
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, "job-pr-both-mismatch"), "pull-request.json"), new JsonObject
        {
            ["id"] = "other-job",
            ["number"] = 92
        });
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, "job-pr-both-mismatch"), "merge.json"), new JsonObject
        {
            ["projectId"] = ProjectBeta,
            ["pullRequestNumber"] = 35
        });

        // All external files mismatched with no legacy job number -> null
        WriteRawJobJson(ProjectAlpha, "job-pr-none", new JsonObject
        {
            ["summary"] = "No matching PR source",
            ["id"] = "job-pr-none",
            ["projectId"] = ProjectAlpha,
            ["status"] = "merged"
        });
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, "job-pr-none"), "pull-request.json"), new JsonObject
        {
            ["projectId"] = ProjectBeta,
            ["number"] = 93
        });
        WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, "job-pr-none"), "merge.json"), new JsonObject
        {
            ["id"] = "other-job",
            ["pullRequestNumber"] = 36
        });

        var map = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);
        Assert.Equal(34, map["job-pr-proj-mismatch"].FactoryFacts!.PullRequestNumber);
        Assert.Equal(12, map["job-pr-both-mismatch"].FactoryFacts!.PullRequestNumber);
        Assert.Null(map["job-pr-none"].FactoryFacts!.PullRequestNumber);
    }

    [Fact]
    public void FactoryFacts_ExplicitCurrentTaskWithoutSpec_AndHigherSpecRevision_UseExactSource()
    {
        WriteRawJobJson(ProjectAlpha, "job-explicit-no-spec", new JsonObject
        {
            ["summary"] = "Explicit task without spec",
            ["id"] = "job-explicit-no-spec",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["currentTaskId"] = "T2",
            ["currentRound_T2"] = 3,
            ["reviewReturns_T2"] = 2,
            ["gateReturns_T2"] = 0
        });

        WriteRawJobJson(ProjectAlpha, "job-rev-2", new JsonObject
        {
            ["summary"] = "Spec revision 2",
            ["id"] = "job-rev-2",
            ["projectId"] = ProjectAlpha,
            ["status"] = "building",
            ["specRevision"] = 2,
            ["task_T1_status"] = "accepted"
        });
        var rev2JobDir = JobDir(ProjectAlpha, "job-rev-2");
        WriteJsonFile(Path.Combine(rev2JobDir, "revisions", "1", "spec.json"), MakeSpec(2));
        WriteJsonFile(Path.Combine(rev2JobDir, "revisions", "2", "spec.json"), MakeSpec(4));

        var map = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs.ToDictionary(j => j.JobId);

        var noSpec = map["job-explicit-no-spec"].FactoryFacts!;
        Assert.Null(noSpec.TaskIndex);
        Assert.Null(noSpec.TaskCount);
        Assert.Equal(3, noSpec.CurrentRound);
        Assert.Equal(2, noSpec.ReviewReturns);
        Assert.Equal(0, noSpec.GateReturns);

        var rev2 = map["job-rev-2"].FactoryFacts!;
        Assert.Equal(2, rev2.TaskIndex);
        Assert.Equal(4, rev2.TaskCount);
    }

    [Theory]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("false")]
    [InlineData("null")]
    public void RecordedRoute_NonTrueFirstBuilderStarted_StaysNotRecorded(string rawStarted)
    {
        var jobJson = $$"""
            {
              "summary": "Pre-routing with non-true firstBuilderStarted",
              "id": "{{Job1}}",
              "projectId": "{{ProjectAlpha}}",
              "status": "approved",
              "firstBuilderStarted": {{rawStarted}}
            }
            """;
        var dir = JobDir(ProjectAlpha, Job1);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "job.json"), jobJson);

        var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
        Assert.Equal(FactoryRouteStatus.NotRecorded, row.FactoryFacts!.Route.Status);
        Assert.Empty(row.FactoryFacts!.Route.Lanes);
    }

    [Theory]
    [InlineData("jobId", "other-job")]
    [InlineData("projectId", ProjectBeta)]
    public void RecordedRoute_MismatchedRoutingFile_DoesNotLeakIntoSevenStageStripOrDetails(string idField, string wrongValue)
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            WriteJob(ProjectAlpha, Job1, "reviewing", risk: "medium");
            var foreignRouting = BuildRoutingSnapshot(
                Job1, "medium", touchesInterface: true, touchesSecurity: true, projectId: ProjectAlpha,
                maxReviewRounds: 9,
                builderProvider: "foreign-prov", builderModel: "foreign-builder",
                codeProvider: "foreign-rev-prov", codeModel: "foreign-reviewer-model");
            foreignRouting["summary"] = "Foreign routing summary";
            foreignRouting[idField] = wrongValue;
            WriteJsonFile(Path.Combine(JobDir(ProjectAlpha, Job1), "routing.json"), foreignRouting);

            var row = Assert.Single(PipelineViews.ReadProjectView(Attempts(), ProjectAlpha).Jobs);
            Assert.Equal(FactoryRouteStatus.Unavailable, row.FactoryFacts!.Route.Status);
            Assert.All(row.FactoryFacts!.Route.Lanes, lane => Assert.Equal(FactoryLaneState.Unknown, lane.State));
            Assert.DoesNotContain(row.StageDetails, d => d.StageName == "Routing" || d.Summary.Contains("Foreign routing summary", StringComparison.Ordinal));
            Assert.NotNull(row.Strip);
            Assert.DoesNotContain("foreign", row.Strip!.ActiveStagePlainWords, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(9, row.Strip.ReviewLoop?.MaxRounds);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Fact]
    public void Compatibility_StripStageIdsMatchPipelineStageNames_AndEmptyFactoryProjectKeepsCap()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            WriteJob(ProjectAlpha, Job1, "building");
            var view = PipelineViews.ReadProjectView(Attempts(), ProjectAlpha);
            var row = Assert.Single(view.Jobs);
            Assert.Equal(PipelineStageNames.All, row.Strip!.Stages.Select(s => s.Id).ToArray());

            var emptyWithCap = new PipelineProjectView(
                ProjectBeta,
                [],
                PipelineViews.GetWorkflowExplainer(ProjectBeta),
                RecordedMaxConcurrentJobs: 3);
            var emptyState = FactoryViews.Project(emptyWithCap);
            Assert.Equal(FactoryLoadStatus.Empty, emptyState.Status);
            Assert.Same(emptyWithCap, emptyState.PipelineView);
            Assert.Equal(3, emptyState.PipelineView!.RecordedMaxConcurrentJobs);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }
}
