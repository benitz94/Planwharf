using System.Text.Json;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class FactoryViewTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("pw factory ").FullName;
    const string ProjectAlpha = "proj-alpha";
    const string ProjectBeta = "proj-beta";

    public void Dispose()
    {
        for (var attempt = 0; Directory.Exists(root); attempt++)
        {
            try { Directory.Delete(root, true); }
            catch (IOException) when (attempt < 20) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(100); }
        }
    }

    string AttemptsDir() => Path.Combine(root, "attempts");

    string JobDir(string projectId, string jobId) =>
        Path.Combine(AttemptsDir(), "pipeline", projectId, "jobs", jobId);

    void WriteJob(
        string projectId,
        string jobId,
        string status,
        string risk = "low",
        long timeMs = 125_000,
        JsonObject? tokens = null,
        JsonObject? quota = null,
        string? awaitingOwnerReason = null)
    {
        var dir = JobDir(projectId, jobId);
        Directory.CreateDirectory(dir);

        var obj = new JsonObject
        {
            ["summary"] = $"Build feature {jobId}",
            ["id"] = jobId,
            ["projectId"] = projectId,
            ["status"] = status,
            ["risk"] = risk,
            ["reportedTimeMs"] = timeMs
        };

        if (tokens is not null) obj["tokens"] = tokens;
        if (quota is not null) obj["quota"] = quota;
        if (awaitingOwnerReason is not null) obj["awaitingOwnerReason"] = awaitingOwnerReason;

        File.WriteAllText(Path.Combine(dir, "job.json"), obj.ToJsonString());
    }

    static string AppPayloadJson(string attemptsDir) =>
        new JsonObject { ["attemptsDir"] = attemptsDir }.ToJsonString();

    sealed class FakeEngineConnection : IEngineConnection
    {
        readonly Func<string, string, string?, CancellationToken, Task<EngineReply>> handler;

        public List<(string Method, string Path, string? Body)> Requests { get; } = [];

        public FakeEngineConnection(Func<string, string, string?, CancellationToken, Task<EngineReply>> handler) =>
            this.handler = handler;

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Requests.Add((method, path, jsonBody));
            return handler(method, path, jsonBody, ct);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    static FakeEngineConnection OkAppConnection(string attemptsDir) =>
        new((_, _, _, _) => Task.FromResult(new EngineReply(200, AppPayloadJson(attemptsDir))));

    [Fact]
    public void Loading_And_Unavailable_Messages_Localize_In_English_And_Italian()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            var enLoading = FactoryViews.Loading(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Loading, enLoading.Status);
            Assert.Equal(ProjectAlpha, enLoading.ProjectId);
            Assert.Empty(enLoading.Jobs);
            Assert.Equal("Loading factory\u2026", enLoading.Message);
            Assert.Null(enLoading.PipelineView);

            var enUnavailable = FactoryViews.Unavailable(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Unavailable, enUnavailable.Status);
            Assert.Equal("Factory is unavailable.", enUnavailable.Message);
            Assert.Null(enUnavailable.PipelineView);

            Strings.CurrentLanguage = "it";
            var itLoading = FactoryViews.Loading(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Loading, itLoading.Status);
            Assert.Equal("Caricamento della fabbrica\u2026", itLoading.Message);
            Assert.Null(itLoading.PipelineView);

            var itUnavailable = FactoryViews.Unavailable(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Unavailable, itUnavailable.Status);
            Assert.Equal("La fabbrica non è disponibile.", itUnavailable.Message);
            Assert.Null(itUnavailable.PipelineView);

            Assert.Equal("Seleziona un progetto esistente.", Strings.T("Select an existing project."));
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Fact]
    public async Task LoadAsync_ReadyState_Projects_Real_Pipeline_Jobs_And_Calls_Single_Get_App()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            Directory.CreateDirectory(AttemptsDir());
            WriteJob(
                ProjectAlpha,
                "job-build",
                "building",
                tokens: new JsonObject { ["total"] = 1234 },
                quota: new JsonObject { ["percent"] = 42 });
            WriteJob(
                ProjectAlpha,
                "job-sched",
                "approved");
            WriteJob(
                ProjectAlpha,
                "job-await",
                "awaiting-owner",
                awaitingOwnerReason: "Clarify scope");
            WriteJob(
                ProjectAlpha,
                "job-merged",
                "merged");

            var schedule = new PipelineRun.ScheduleRecord
            {
                Summary = "Schedule",
                ProjectId = ProjectAlpha,
                UpdatedAt = "2026-12-29T10:00:00Z",
                Running = [],
                Waiting = [new PipelineRun.WaitingSlot("job-sched", PipelineRun.ReasonCap, "Cap reached")]
            };
            PipelineRun.WriteScheduleAtomic(AttemptsDir(), ProjectAlpha, schedule);

            var conn = OkAppConnection(AttemptsDir());
            var loader = new FactoryLoader(new PlanwharfApi(conn));

            var state = await loader.LoadAsync(ProjectAlpha);

            Assert.Single(conn.Requests);
            Assert.Equal(("GET", "/api/app", (string?)null), conn.Requests[0]);

            Assert.Equal(FactoryLoadStatus.Ready, state.Status);
            Assert.Equal(ProjectAlpha, state.ProjectId);
            Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(AttemptsDir())), state.AttemptsDir);
            Assert.NotNull(state.Explainer);
            Assert.NotNull(state.PipelineView);
            Assert.Equal(ProjectAlpha, state.PipelineView!.ProjectId);
            Assert.Equal(4, state.PipelineView.Jobs.Count);
            Assert.Equal(4, state.Jobs.Count);

            var byId = state.Jobs.ToDictionary(j => j.JobId);

            var buildJob = byId["job-build"];
            Assert.Equal("Build feature job-build", buildJob.Title);
            Assert.Equal("building", buildJob.Stage);
            Assert.Equal("Build ⇄ Review", buildJob.ActiveStageLabel);
            Assert.False(string.IsNullOrWhiteSpace(buildJob.ActivePlainWords));
            Assert.Equal("2m 5s", buildJob.ElapsedTimeDisplay);
            Assert.False(string.IsNullOrWhiteSpace(buildJob.TokensDisplay));
            Assert.False(string.IsNullOrWhiteSpace(buildJob.QuotaDisplay));
            Assert.False(buildJob.NeedsYourDecision);
            Assert.False(buildJob.IsDone);

            var schedJob = byId["job-sched"];
            Assert.Equal(PipelineRun.ReasonCap, schedJob.ScheduleReason);

            var awaitJob = byId["job-await"];
            Assert.True(awaitJob.NeedsYourDecision);
            Assert.Equal("Needs your decision", awaitJob.DecisionLabel);
            Assert.False(awaitJob.IsDone);

            var mergedJob = byId["job-merged"];
            Assert.True(mergedJob.IsDone);
            Assert.Equal("merged", mergedJob.ActiveStageLabel);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Fact]
    public async Task LoadAsync_EmptyState_Does_Not_Leak_Other_Projects_Jobs()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            Directory.CreateDirectory(AttemptsDir());
            WriteJob(ProjectBeta, "job-other", "building");

            var conn = OkAppConnection(AttemptsDir());
            var loader = new FactoryLoader(new PlanwharfApi(conn));

            var state = await loader.LoadAsync(ProjectAlpha);

            Assert.Single(conn.Requests);
            Assert.Equal(("GET", "/api/app", (string?)null), conn.Requests[0]);
            Assert.Equal(FactoryLoadStatus.Empty, state.Status);
            Assert.Equal(ProjectAlpha, state.ProjectId);
            Assert.Empty(state.Jobs);
            Assert.NotNull(state.PipelineView);
            Assert.Equal(ProjectAlpha, state.PipelineView!.ProjectId);
            Assert.Empty(state.PipelineView.Jobs);
            Assert.Contains(ProjectAlpha, state.Message);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../other")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData(".hidden")]
    public async Task LoadAsync_Invalid_Or_Unsafe_ProjectId_Fails_Closed_With_Zero_Http_Calls(string? projectId)
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            var conn = OkAppConnection(AttemptsDir());
            var loader = new FactoryLoader(new PlanwharfApi(conn));

            var state = await loader.LoadAsync(projectId);

            Assert.Empty(conn.Requests);
            Assert.Equal(FactoryLoadStatus.Unavailable, state.Status);
            Assert.Empty(state.Jobs);
            Assert.Equal("Select an existing project.", state.Message);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Fact]
    public async Task LoadAsync_Fails_Closed_On_Http500_ConnectionThrow_And_MalformedJson()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";

            var http500Conn = new FakeEngineConnection((_, _, _, _) =>
                Task.FromResult(new EngineReply(500, "{\"error\":\"boom\"}")));
            var state500 = await new FactoryLoader(new PlanwharfApi(http500Conn)).LoadAsync(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Unavailable, state500.Status);
            Assert.Equal("Factory is unavailable.", state500.Message);
            Assert.Empty(state500.Jobs);

            var throwConn = new FakeEngineConnection((_, _, _, _) =>
                Task.FromException<EngineReply>(new InvalidOperationException("connection down")));
            var stateThrow = await new FactoryLoader(new PlanwharfApi(throwConn)).LoadAsync(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Unavailable, stateThrow.Status);
            Assert.Equal("Factory is unavailable.", stateThrow.Message);
            Assert.Empty(stateThrow.Jobs);

            var badJsonConn = new FakeEngineConnection((_, _, _, _) =>
                Task.FromResult(new EngineReply(200, "{not-valid-json")));
            var stateBadJson = await new FactoryLoader(new PlanwharfApi(badJsonConn)).LoadAsync(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Unavailable, stateBadJson.Status);
            Assert.Equal("Factory is unavailable.", stateBadJson.Message);
            Assert.Empty(stateBadJson.Jobs);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"attemptsDir\":null}")]
    [InlineData("{\"attemptsDir\":\"\"}")]
    [InlineData("{\"attemptsDir\":\"   \"}")]
    [InlineData("{\"attemptsDir\":123}")]
    [InlineData("{\"attemptsDir\":\"relative/path\"}")]
    public async Task LoadAsync_Fails_Closed_On_Missing_Blank_Or_Relative_AttemptsDir(string payload)
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            var conn = new FakeEngineConnection((_, _, _, _) =>
                Task.FromResult(new EngineReply(200, payload)));
            var readerCalled = false;
            var loader = new FactoryLoader(new PlanwharfApi(conn), (_, _) =>
            {
                readerCalled = true;
                return new PipelineProjectView(ProjectAlpha, []);
            });

            var state = await loader.LoadAsync(ProjectAlpha);

            Assert.False(readerCalled);
            Assert.Equal(FactoryLoadStatus.Unavailable, state.Status);
            Assert.Equal("Factory is unavailable.", state.Message);
            Assert.Empty(state.Jobs);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Fact]
    public async Task LoadAsync_Fails_Closed_On_Reader_Exception_And_Propagates_Caller_Cancellation()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            Directory.CreateDirectory(AttemptsDir());
            var conn = OkAppConnection(AttemptsDir());

            var failingLoader = new FactoryLoader(
                new PlanwharfApi(conn),
                (_, _) => throw new IOException("disk read error"));
            var state = await failingLoader.LoadAsync(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Unavailable, state.Status);
            Assert.Equal("Factory is unavailable.", state.Message);
            Assert.Equal("disk read error", state.ErrorDetail);
            Assert.Empty(state.Jobs);

            using var cts = new CancellationTokenSource();
            var slowConn = new FakeEngineConnection(async (_, _, _, _) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cts.Token);
                return new EngineReply(200, AppPayloadJson(AttemptsDir()));
            });
            var cancelLoader = new FactoryLoader(new PlanwharfApi(slowConn));
            var loadTask = cancelLoader.LoadAsync(ProjectAlpha, cts.Token);
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loadTask);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Fact]
    public async Task LoadAsync_Is_Strictly_ReadOnly_On_AttemptsDir()
    {
        Directory.CreateDirectory(AttemptsDir());
        WriteJob(ProjectAlpha, "job-1", "building");

        var beforeSnapshot = Directory
            .EnumerateFiles(AttemptsDir(), "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => (Path: p, Content: File.ReadAllText(p), LastWriteUtc: File.GetLastWriteTimeUtc(p)))
            .ToArray();

        var conn = OkAppConnection(AttemptsDir());
        var loader = new FactoryLoader(new PlanwharfApi(conn));

        var state = await loader.LoadAsync(ProjectAlpha);
        Assert.Equal(FactoryLoadStatus.Ready, state.Status);

        var afterSnapshot = Directory
            .EnumerateFiles(AttemptsDir(), "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => (Path: p, Content: File.ReadAllText(p), LastWriteUtc: File.GetLastWriteTimeUtc(p)))
            .ToArray();

        Assert.Equal(beforeSnapshot, afterSnapshot);
        Assert.All(conn.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task LoadAsync_OutOfOrder_Concurrent_Loads_Never_Return_Stale_Ready_Or_Empty()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            Directory.CreateDirectory(AttemptsDir());
            WriteJob(ProjectAlpha, "job-alpha", "building");
            WriteJob(ProjectBeta, "job-beta", "merged");

            var alphaGate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            var alphaStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var callCount = 0;

            var conn = new FakeEngineConnection((_, _, _, _) =>
            {
                var call = Interlocked.Increment(ref callCount);
                if (call == 1)
                {
                    alphaStarted.TrySetResult();
                    return alphaGate.Task;
                }

                return Task.FromResult(new EngineReply(200, AppPayloadJson(AttemptsDir())));
            });

            var loader = new FactoryLoader(new PlanwharfApi(conn));

            var alphaTask = loader.LoadAsync(ProjectAlpha);
            await alphaStarted.Task;

            var betaState = await loader.LoadAsync(ProjectBeta);
            Assert.Equal(FactoryLoadStatus.Ready, betaState.Status);
            Assert.Equal(ProjectBeta, betaState.ProjectId);
            Assert.Single(betaState.Jobs);
            Assert.Equal("job-beta", betaState.Jobs[0].JobId);

            alphaGate.SetResult(new EngineReply(200, AppPayloadJson(AttemptsDir())));
            var alphaState = await alphaTask;

            Assert.Equal(FactoryLoadStatus.Unavailable, alphaState.Status);
            Assert.Empty(alphaState.Jobs);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }

    [Fact]
    public async Task LoadAsync_Localizes_Projected_Ready_And_Empty_States_In_Italian()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "it";
            Directory.CreateDirectory(AttemptsDir());
            WriteJob(ProjectAlpha, "job-await", "awaiting-owner", awaitingOwnerReason: "Need confirmation");
            WriteJob(ProjectAlpha, "job-build", "building");

            var conn = OkAppConnection(AttemptsDir());
            var loader = new FactoryLoader(new PlanwharfApi(conn));

            var readyState = await loader.LoadAsync(ProjectAlpha);
            Assert.Equal(FactoryLoadStatus.Ready, readyState.Status);
            Assert.Equal(2, readyState.Jobs.Count);
            var byId = readyState.Jobs.ToDictionary(j => j.JobId);
            Assert.Equal("Serve una tua decisione", byId["job-await"].DecisionLabel);
            Assert.Equal("Richiesta", byId["job-await"].ActiveStageLabel);
            Assert.Equal("Costruzione ⇄ Revisione", byId["job-build"].ActiveStageLabel);

            var emptyState = await loader.LoadAsync(ProjectBeta);
            Assert.Equal(FactoryLoadStatus.Empty, emptyState.Status);
            Assert.Equal($"Nessuna attività in pipeline per {ProjectBeta}.", emptyState.Message);
        }
        finally
        {
            Strings.CurrentLanguage = previous;
        }
    }
}
