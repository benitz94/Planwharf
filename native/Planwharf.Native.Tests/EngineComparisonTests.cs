using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

[Collection("Real server")]
public sealed partial class EngineComparisonTests : IAsyncLifetime
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "pw-cmp-" + Guid.NewGuid().ToString("N"));
    readonly List<IAsyncDisposable> _disposables = [];
    string? _fixtureApp;
    string FixtureApp => _fixtureApp ??= ComparisonFixture.CreateApp(_root);

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            try { await _disposables[i].DisposeAsync(); } catch { /* best-effort cleanup */ }
        }
        try { Directory.Delete(_root, recursive: true); } catch { /* temp cleanup */ }
    }

    [Fact]
    public async Task Startup_and_lock_contention_match_between_node_and_csharp()
    {
        var (nodeDir, csharpDir, nodeRepo, csharpRepo) = CreatePair("startup");
        var starter = SeedTwoProjectNotebook(nodeDir, nodeRepo, csharpDir, csharpRepo);

        var app = ComparisonFixture.CreateStartupApp(_root);
        var node = Track(new NodeEngineConnection(nodeDir, app));
        var csharp = Track(new CSharpEngineConnection(csharpDir) { AppRootOverride = app, RefreshModelsOverride = false, MonitorIntervalMs = 0 });

        await node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60));
        await csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60));

        // Both hold app-instance.json with pid, ownerId, planFile.
        var nodeLock = JsonNode.Parse(File.ReadAllText(Path.Combine(nodeDir, ".attempts-plan", "app-instance.json")))!.AsObject();
        var csharpLock = JsonNode.Parse(File.ReadAllText(Path.Combine(csharpDir, ".attempts-plan", "app-instance.json")))!.AsObject();
        Assert.True(nodeLock["pid"]!.GetValue<int>() > 0);
        Assert.False(string.IsNullOrWhiteSpace(nodeLock["ownerId"]!.GetValue<string>()));
        Assert.Equal(Path.GetFullPath(Path.Combine(nodeDir, "plan.json")), nodeLock["planFile"]!.GetValue<string>());
        Assert.Equal(Environment.ProcessId, csharpLock["pid"]!.GetValue<int>());
        Assert.False(string.IsNullOrWhiteSpace(csharpLock["ownerId"]!.GetValue<string>()));
        Assert.Equal(Path.GetFullPath(Path.Combine(csharpDir, "plan.json")), csharpLock["planFile"]!.GetValue<string>());

        // Lock contention: C# refuses a live Node owner and a live C# owner with the exact message without touching the lock.
        var nodeLockBefore = File.ReadAllText(Path.Combine(nodeDir, ".attempts-plan", "app-instance.json"));
        var errOnNode = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new CSharpEngineConnection(nodeDir).StartAsync("v9.9.9", TimeSpan.FromSeconds(2)));
        Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, errOnNode.Message);
        Assert.Equal(nodeLockBefore, File.ReadAllText(Path.Combine(nodeDir, ".attempts-plan", "app-instance.json")));

        var csharpLockBefore = File.ReadAllText(Path.Combine(csharpDir, ".attempts-plan", "app-instance.json"));
        var errOnCSharp = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new CSharpEngineConnection(csharpDir).StartAsync("v9.9.9", TimeSpan.FromSeconds(2)));
        Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, errOnCSharp.Message);
        Assert.Equal(csharpLockBefore, File.ReadAllText(Path.Combine(csharpDir, ".attempts-plan", "app-instance.json")));

        // Clean shutdown releases both locks.
        await node.DisposeAsync();
        await csharp.DisposeAsync();
        Assert.False(File.Exists(Path.Combine(nodeDir, ".attempts-plan", "app-instance.json")));
        Assert.False(File.Exists(Path.Combine(csharpDir, ".attempts-plan", "app-instance.json")));
        _ = starter;
    }

    [Fact]
    public async Task Settings_and_app_and_skills_routes_match_between_node_and_csharp()
    {
        var (nodeDir, csharpDir, nodeRepo, csharpRepo) = CreatePair("settings");
        SeedTwoProjectNotebook(nodeDir, nodeRepo, csharpDir, csharpRepo);

        var node = Track(ComparisonFixture.Node(nodeDir, FixtureApp));
        var csharp = Track(ComparisonFixture.CSharp(csharpDir, FixtureApp));
        await Task.WhenAll(
            node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)),
            csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)));

        var nNorm = new SideNormalizer(nodeDir, nodeRepo);
        var cNorm = new SideNormalizer(csharpDir, csharpRepo);

        var nodeProjectsRoot = Path.Combine(nodeDir, "projects-root");
        var csharpProjectsRoot = Path.Combine(csharpDir, "projects-root");
        Directory.CreateDirectory(nodeProjectsRoot);
        Directory.CreateDirectory(csharpProjectsRoot);

        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/settings", null);
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/settings",
            JsonSerializer.Serialize(new { projectsRoot = nodeProjectsRoot, keepWorkPlan = true }),
            JsonSerializer.Serialize(new { projectsRoot = csharpProjectsRoot, keepWorkPlan = true }));
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/settings", null);
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/settings", """{"projectsRoot":"relative/bad"}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/settings", """{"keepWorkPlan":"yes"}""");

        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/settings/browser", null);
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/settings/browser", """{"kind":"invalid"}""");

        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/skills", null);

        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/app/updates", null);
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/app/updates/check", "{}");
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/app/updates", null);
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/app", null);
    }
    [Fact]
    public async Task Team_routes_match_between_node_and_csharp()
    {
        var (nodeDir, csharpDir, nodeRepo, csharpRepo) = CreatePair("team");
        SeedTwoProjectNotebook(nodeDir, nodeRepo, csharpDir, csharpRepo);

        var node = Track(ComparisonFixture.Node(nodeDir, FixtureApp));
        var csharp = Track(ComparisonFixture.CSharp(csharpDir, FixtureApp));
        await Task.WhenAll(
            node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)),
            csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)));

        var nNorm = new SideNormalizer(nodeDir, nodeRepo);
        var cNorm = new SideNormalizer(csharpDir, csharpRepo);

        // Wait for initialModelsSync on both sides via non-readOnly snapshot before comparing readOnly snapshot.
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/orchestrator?x=1&team=alpha", null);
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/orchestrator?readOnly=1", null);
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/models/status", null);
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/models.json", null);
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/models/refresh", "{}");
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/orchestrator/auto-switch", null);
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/orchestrator/auto-switch", """{"enabled":true,"fiveHourPercent":80,"weeklyPercent":90}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/orchestrator/auto-switch", """{"enabled":false,"extra":1}""");

        var (snapNode, _) = await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/orchestrator?readOnly=1", null);
        var models = JsonNode.Parse(snapNode.Body)!["models"]!.AsArray();
        var modelId = models.OfType<JsonObject>().First()["id"]!.GetValue<string>();
        var providerId = JsonNode.Parse(snapNode.Body)!["providers"]!.AsArray().OfType<JsonObject>().First()["id"]!.GetValue<string>();

        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/orchestrator/lead-allowed",
            JsonSerializer.Serialize(new { id = modelId, allowed = true, projectId = "alpha" }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/orchestrator/lead",
            JsonSerializer.Serialize(new { id = modelId, projectId = "alpha" }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/models/roles",
            JsonSerializer.Serialize(new { id = modelId, roles = new { worker = true, verifier = false }, projectId = "alpha" }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/models/roles/many",
            JsonSerializer.Serialize(new { ids = new[] { modelId }, roles = new { reviewer = true }, projectId = "alpha" }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/models/roles/bulk",
            """{"role":"reviewer","enabled":false}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/models/gold", """{"id":null}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/catalog/settings",
            JsonSerializer.Serialize(new { providerId, showAll = true }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/providers/policy",
            JsonSerializer.Serialize(new { id = providerId, policy = new { alwaysApprove = false } }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/models/policy",
            JsonSerializer.Serialize(new { id = modelId, policy = new { minRemainingPercent = 10 } }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/models/quota-limit",
            JsonSerializer.Serialize(new { id = modelId, fiveHourPercent = 25 }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/models/quota-limit",
            JsonSerializer.Serialize(new { id = modelId, none = true }));

        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/accounts", """{"providerId":"codex"}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/accounts", """{"providerId":"unknown"}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/providers/connections",
            """{"id":"api-cmp","label":"API Cmp","adapter":"api","baseUrl":"http://127.0.0.1:11434/v1","apiProtocol":"openai-chat","modelIds":["cmp-model"],"toolsEnabled":false}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/providers/connections",
            """{"id":"api-cmp","label":"API Cmp","adapter":"api","baseUrl":"http://127.0.0.1:11434/v1","apiProtocol":"openai-chat","modelIds":["cmp-model"],"toolsEnabled":false}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/orchestrator/model",
            """{"id":"api-cmp/cmp-model","enabled":true}""");
    }

    [Fact]
    public async Task Projects_routes_match_between_node_and_csharp()
    {
        var (nodeDir, csharpDir, nodeRepo, csharpRepo) = CreatePair("projects");
        SeedTwoProjectNotebook(nodeDir, nodeRepo, csharpDir, csharpRepo);

        var node = Track(ComparisonFixture.Node(nodeDir, FixtureApp));
        var csharp = Track(ComparisonFixture.CSharp(csharpDir, FixtureApp));
        await Task.WhenAll(
            node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)),
            csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)));

        var nNorm = new SideNormalizer(nodeDir, nodeRepo);
        var cNorm = new SideNormalizer(csharpDir, csharpRepo);

        var (nPlan0, cPlan0) = await CompareCallWithPlanVersion(node, csharp, nNorm, cNorm, "GET", "/api/plan", null, null);
        var nVer0 = JsonNode.Parse(nPlan0.Body)!["version"]!.GetValue<string>();
        var cVer0 = JsonNode.Parse(cPlan0.Body)!["version"]!.GetValue<string>();

        // Configure projectsRoot and create a project with createFolder: true.
        var nRoot = Path.Combine(nodeDir, "proj-root");
        var cRoot = Path.Combine(csharpDir, "proj-root");
        Directory.CreateDirectory(nRoot);
        Directory.CreateDirectory(cRoot);
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/settings",
            JsonSerializer.Serialize(new { projectsRoot = nRoot }),
            JsonSerializer.Serialize(new { projectsRoot = cRoot }));

        var (nCreated, cCreated) = await CompareCallWithPlanVersion(node, csharp, nNorm, cNorm, "POST", "/api/projects",
            JsonSerializer.Serialize(new { version = nVer0, project = new { name = "Beta App", direction = "Build Beta" }, createFolder = true }),
            JsonSerializer.Serialize(new { version = cVer0, project = new { name = "Beta App", direction = "Build Beta" }, createFolder = true }));
        var nVer1 = JsonNode.Parse(nCreated.Body)!["version"]!.GetValue<string>();
        var cVer1 = JsonNode.Parse(cCreated.Body)!["version"]!.GetValue<string>();

        // Update place (folder + github) on beta-app.
        var nBetaPlace = Path.Combine(nodeDir, "beta-place");
        var cBetaPlace = Path.Combine(csharpDir, "beta-place");
        Directory.CreateDirectory(nBetaPlace);
        Directory.CreateDirectory(cBetaPlace);
        var (nPlaced, cPlaced) = await CompareCallWithPlanVersion(node, csharp, nNorm, cNorm, "POST", "/api/place",
            JsonSerializer.Serialize(new { version = nVer1, project = new { id = "beta-app", folder = nBetaPlace, github = "https://github.com/octocat/Hello-World" } }),
            JsonSerializer.Serialize(new { version = cVer1, project = new { id = "beta-app", folder = cBetaPlace, github = "https://github.com/octocat/Hello-World" } }));
        var nVer2 = JsonNode.Parse(nPlaced.Body)!["version"]!.GetValue<string>();
        var cVer2 = JsonNode.Parse(cPlaced.Body)!["version"]!.GetValue<string>();

        // Focus + Notes (add, pin, relevance, delete, error).
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/focus", """{"projectId":"beta-app"}""");
        var (nNoteAdded, cNoteAdded) = await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/notes",
            """{"projectId":"beta-app","action":"add","text":"Remember edge cases","aiRelevant":true}""");
        var nNoteId = JsonNode.Parse(nNoteAdded.Body)!["notes"]![0]!["id"]!.GetValue<string>();
        var cNoteId = JsonNode.Parse(cNoteAdded.Body)!["notes"]![0]!["id"]!.GetValue<string>();
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/notes",
            JsonSerializer.Serialize(new { projectId = "beta-app", action = "pin", id = nNoteId, pinned = true }),
            JsonSerializer.Serialize(new { projectId = "beta-app", action = "pin", id = cNoteId, pinned = true }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/notes",
            JsonSerializer.Serialize(new { projectId = "beta-app", action = "relevance", id = nNoteId, aiRelevant = false }),
            JsonSerializer.Serialize(new { projectId = "beta-app", action = "relevance", id = cNoteId, aiRelevant = false }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/notes",
            JsonSerializer.Serialize(new { projectId = "beta-app", action = "delete", id = nNoteId }),
            JsonSerializer.Serialize(new { projectId = "beta-app", action = "delete", id = cNoteId }));
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/notes",
            """{"projectId":"beta-app","action":"delete","id":"missing"}""");

        // Project home visit + invalid baseline.
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/project-home",
            """{"projectId":"beta-app","baseline":{"revisionIds":["bad"]}}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/project-home",
            """{"projectId":"beta-app","visit":true}""");

        // Raw project-export text (must be raw text, not parsed JSON).
        var (nExport, cExport) = await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/project-export?projectId=beta-app", null, rawText: true);
        Assert.EndsWith("\n", nExport.Body, StringComparison.Ordinal);
        Assert.EndsWith("\n", cExport.Body, StringComparison.Ordinal);

        // Start over, remove project, then import the exported bundle back.
        var (nReset, cReset) = await CompareCallWithPlanVersion(node, csharp, nNorm, cNorm, "POST", "/api/start-over",
            JsonSerializer.Serialize(new { version = nVer2, projectId = "beta-app" }),
            JsonSerializer.Serialize(new { version = cVer2, projectId = "beta-app" }));
        var nVer3 = JsonNode.Parse(nReset.Body)!["version"]!.GetValue<string>();
        var cVer3 = JsonNode.Parse(cReset.Body)!["version"]!.GetValue<string>();

        var (nRemoved, cRemoved) = await CompareCallWithPlanVersion(node, csharp, nNorm, cNorm, "POST", "/api/remove-project",
            JsonSerializer.Serialize(new { version = nVer3, projectId = "beta-app" }),
            JsonSerializer.Serialize(new { version = cVer3, projectId = "beta-app" }));
        var nVer4 = JsonNode.Parse(nRemoved.Body)!["version"]!.GetValue<string>();
        var cVer4 = JsonNode.Parse(cRemoved.Body)!["version"]!.GetValue<string>();

        var nImportDir = Path.Combine(nodeDir, "beta-imported");
        var cImportDir = Path.Combine(csharpDir, "beta-imported");
        Directory.CreateDirectory(nImportDir);
        Directory.CreateDirectory(cImportDir);
        await CompareCallWithPlanVersion(node, csharp, nNorm, cNorm, "POST", "/api/project-import",
            new JsonObject { ["version"] = nVer4, ["bundle"] = JsonNode.Parse(nExport.Body), ["folder"] = nImportDir }.ToJsonString(),
            new JsonObject { ["version"] = cVer4, ["bundle"] = JsonNode.Parse(cExport.Body), ["folder"] = cImportDir }.ToJsonString());
    }

    [Fact]
    public async Task Progress_usage_pull_requests_and_phone_match_between_node_and_csharp()
    {
        var (nodeDir, csharpDir, nodeRepo, csharpRepo) = CreatePair("progress");
        InitGitRepo(nodeRepo);
        InitGitRepo(csharpRepo);
        File.WriteAllText(Path.Combine(nodeRepo, "work.txt"), "hello\n");
        File.WriteAllText(Path.Combine(csharpRepo, "work.txt"), "hello\n");
        SeedTwoProjectNotebook(nodeDir, nodeRepo, csharpDir, csharpRepo);

        var node = Track(ComparisonFixture.Node(nodeDir, FixtureApp));
        var csharp = Track(ComparisonFixture.CSharp(csharpDir, FixtureApp));
        await Task.WhenAll(
            node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)),
            csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)));

        var nNorm = new SideNormalizer(nodeDir, nodeRepo);
        var cNorm = new SideNormalizer(csharpDir, csharpRepo);

        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/execution?projectId=alpha", null);
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/orchestrator/activity-sessions?projectId=alpha&offset=0&limit=24", null);
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/repository?projectId=alpha&refresh=1", null);
        var nCommitTask = node.SendAsync("POST", "/api/repository/commit", """{"projectId":"alpha","message":"Add work.txt","push":false}""");
        var cCommitTask = csharp.SendAsync("POST", "/api/repository/commit", """{"projectId":"alpha","message":"Add work.txt","push":false}""");
        await Task.WhenAll(nCommitTask, cCommitTask);
        var (nCommitReply, cCommitReply) = (await nCommitTask, await cCommitTask);
        Assert.Equal(200, nCommitReply.StatusCode);
        Assert.Equal(200, cCommitReply.StatusCode);
        var nCommitHash = JsonNode.Parse(nCommitReply.Body)!["commit"]!.GetValue<string>();
        var cCommitHash = JsonNode.Parse(cCommitReply.Body)!["commit"]!.GetValue<string>();
        Assert.Equal(RunGit(nodeRepo, "rev-parse", "--short", "HEAD"), nCommitHash);
        Assert.Equal(RunGit(csharpRepo, "rev-parse", "--short", "HEAD"), cCommitHash);
        nNorm.TrackCommitHash(nCommitHash);
        cNorm.TrackCommitHash(cCommitHash);
        AssertRepliesMatch(nCommitReply, cCommitReply, nNorm, cNorm, "POST /api/repository/commit");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/repository/commit",
            """{"projectId":"alpha","message":"Nothing left","push":false}""");

        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/provider-status", null);

        // Pull requests routes (real repo without GitHub remote + validation/409).
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/prs?projectId=alpha", null);
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/prs/resolve", """{"projectId":"alpha"}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/prs/fix/stop", """{"projectId":"alpha"}""");
        await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/prs/fix/stop", """{"projectId":"alpha","number":42}""");

        // Phone routes + synthetic-token redaction.
        await CompareCall(node, csharp, nNorm, cNorm, "GET", "/api/settings/phone", null);
        var (nPhonePost, cPhonePost) = await CompareCall(node, csharp, nNorm, cNorm, "POST", "/api/settings/phone",
            """{"ntfyTopic":"pw-test-topic","telegramToken":"synthetic-token","telegramChatId":"12345","notifyOnDone":true}""");
        Assert.DoesNotContain("synthetic-token", nPhonePost.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-token", cPhonePost.Body, StringComparison.Ordinal);
        var retiredProbe = await csharp.SendAsync("POST", "/api/settings/phone/ollama", "{}");
        Assert.Equal(404, retiredProbe.StatusCode);
    }

    static async Task<(EngineReply Node, EngineReply CSharp)> CompareCallWithPlanVersion(
        IEngineConnection node,
        IEngineConnection csharp,
        SideNormalizer nNorm,
        SideNormalizer cNorm,
        string method,
        string path,
        string? nodeBody,
        string? csharpBody)
    {
        nNorm.TrackEphemeralUrl((node as NodeEngineConnection)?.Address);
        var nTask = node.SendAsync(method, path, nodeBody);
        var cTask = csharp.SendAsync(method, path, csharpBody);
        await Task.WhenAll(nTask, cTask);
        var nReply = await nTask;
        var cReply = await cTask;
        Assert.Equal(nReply.StatusCode, cReply.StatusCode);
        var nObj = JsonNode.Parse(nReply.Body)!.AsObject();
        var cObj = JsonNode.Parse(cReply.Body)!.AsObject();
        if (nObj["plan"] is JsonObject np && nObj["version"] is JsonValue nv)
            Assert.Equal(NotebookFile.PlanVersion(np), nv.GetValue<string>());
        if (cObj["plan"] is JsonObject cp && cObj["version"] is JsonValue cv)
            Assert.Equal(NotebookFile.PlanVersion(cp), cv.GetValue<string>());
        nNorm.TrackDerivedVersion(nObj["version"]?.GetValue<string>());
        cNorm.TrackDerivedVersion(cObj["version"]?.GetValue<string>());
        AssertRepliesMatch(nReply, cReply, nNorm, cNorm, $"{method} {path}");
        return (nReply, cReply);
    }

    static async Task<(EngineReply Node, EngineReply CSharp)> CompareCall(
        IEngineConnection node,
        IEngineConnection csharp,
        SideNormalizer nNorm,
        SideNormalizer cNorm,
        string method,
        string path,
        string? nodeBody,
        string? csharpBody = null,
        bool rawText = false)
    {
        nNorm.TrackEphemeralUrl((node as NodeEngineConnection)?.Address);
        var cBody = csharpBody ?? nodeBody;
        var nTask = node.SendAsync(method, path, nodeBody);
        var cTask = csharp.SendAsync(method, path, cBody);
        await Task.WhenAll(nTask, cTask);
        var nReply = await nTask;
        var cReply = await cTask;
        AssertRepliesMatch(nReply, cReply, nNorm, cNorm, $"{method} {path}", rawText);
        return (nReply, cReply);
    }

    static void AssertRepliesMatch(
        EngineReply nodeReply,
        EngineReply csharpReply,
        SideNormalizer nNorm,
        SideNormalizer cNorm,
        string context,
        bool rawText = false)
    {
        if (nodeReply.StatusCode != csharpReply.StatusCode)
        {
            Assert.Fail($"{context}: status mismatch Node={nodeReply.StatusCode} ({nodeReply.Body}) vs C#={csharpReply.StatusCode} ({csharpReply.Body})");
        }

        if (rawText)
        {
            CheckIdentities(JsonNode.Parse(nodeReply.Body));
            CheckIdentities(JsonNode.Parse(csharpReply.Body));
            var nText = nNorm.NormalizeRaw(nodeReply.Body);
            var cText = cNorm.NormalizeRaw(csharpReply.Body);
            var cParsed = JsonNode.Parse(cText);
            var cFull = cParsed?.ToJsonString();
            WithoutNativeOnlyKeys(cParsed);
            AssertJsonEquivalent(JsonNode.Parse(nText), cParsed, context + " raw JSON", "$");
            // The exact text can match only when the C# reply carried no native-only key.
            if (cParsed?.ToJsonString() == cFull)
                Assert.True(string.Equals(nText, cText, StringComparison.Ordinal),
                    $"{context}: raw formatting differs (Node {nText.Length} characters, C# {cText.Length} characters).");
            return;
        }

        var nJson = JsonNode.Parse(nodeReply.Body);
        var cJson = WithoutNativeOnlyKeys(JsonNode.Parse(csharpReply.Body));
        if (context is "GET /api/settings/phone" or "POST /api/settings/phone")
        {
            // Job 77a deliberately retires the native local-reply settings.
            Assert.NotNull(nJson?["ollama"]);
            Assert.False(cJson!.AsObject().ContainsKey("ollama"));
            nJson!.AsObject().Remove("ollama");
        }
        CheckIdentities(nJson);
        CheckIdentities(cJson);
        var nNormalized = nNorm.NormalizeJson(nJson, path: "$");
        var cNormalized = cNorm.NormalizeJson(cJson, path: "$");

        AssertJsonEquivalent(nNormalized, cNormalized, context, "$");
    }

    // Keys only the C# engine writes, on purpose (job 75: truthful check outcomes and the evidence links they are
    // recomputed from are native only; the Node engine is no longer extended). Dropped from the C# side before comparing.
    static JsonNode? WithoutNativeOnlyKeys(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            obj.Remove("checkOutcomes");
            // The steps between Let the crew do it and the start of the crew (1 January 2027).
            obj.Remove("gettingReady");
            // Models that could lead but are at their quota limit: Team names them (native only).
            obj.Remove("leadBackupsAtLimit");
            // Only the C# engine ranks the models (31 December 2026).
            (obj["aiUsage"] as JsonObject)?.Remove("ranking");
            // A worker result record (it has a resultId and its evidence kind) also keeps its log and exit files.
            if (obj.ContainsKey("resultId") && obj.ContainsKey("evidenceKind")) { obj.Remove("logPath"); obj.Remove("exitPath"); }
            foreach (var child in obj.Select(pair => pair.Value).ToArray()) WithoutNativeOnlyKeys(child);
        }
        else if (node is JsonArray array)
            foreach (var child in array) WithoutNativeOnlyKeys(child);
        return node;
    }

    static void AssertJsonEquivalent(JsonNode? node, JsonNode? csharp, string context, string jsonPath)
    {
        // The C# engine puts the leads in a better order (24 December 2026): here only which ones they are.
        if (jsonPath.EndsWith(".leadOrder", StringComparison.Ordinal) && node is JsonArray nodeLeads && csharp is JsonArray csharpLeads)
        {
            Assert.Equal(nodeLeads.Select(id => id?.ToString()).Order(StringComparer.Ordinal), csharpLeads.Select(id => id?.ToString()).Order(StringComparer.Ordinal));
            return;
        }
        if (node is null && csharp is null) return;
        if (node is null || csharp is null)
        {
            Assert.Fail($"{context} at {jsonPath}: null mismatch Node={node?.ToJsonString() ?? "null"} vs C#={csharp?.ToJsonString() ?? "null"}");
            return;
        }

        if (node is JsonObject nObj && csharp is JsonObject cObj)
        {
            var nKeys = nObj.Select(kv => kv.Key).ToArray();
            var cKeys = cObj.Select(kv => kv.Key).ToArray();
            if (!nKeys.SequenceEqual(cKeys, StringComparer.Ordinal))
            {
                Assert.Fail($"{context} at {jsonPath}: key order/set mismatch.\nNode keys:   [{string.Join(", ", nKeys)}]\nC# keys:     [{string.Join(", ", cKeys)}]");
            }
            foreach (var key in nKeys)
            {
                AssertJsonEquivalent(nObj[key], cObj[key], context, $"{jsonPath}.{key}");
            }
            return;
        }

        if (node is JsonArray nArr && csharp is JsonArray cArr)
        {
            if (nArr.Count != cArr.Count)
            {
                Assert.Fail($"{context} at {jsonPath}: array length mismatch Node={nArr.Count} vs C#={cArr.Count}\nNode: {nArr.ToJsonString()}\nC#:   {cArr.ToJsonString()}");
            }
            for (var i = 0; i < nArr.Count; i++)
            {
                AssertJsonEquivalent(nArr[i], cArr[i], context, $"{jsonPath}[{i}]");
            }
            return;
        }

        var nStr = node.ToJsonString();
        var cStr = csharp.ToJsonString();
        if (!string.Equals(nStr, cStr, StringComparison.Ordinal))
        {
            Assert.Fail($"{context} at {jsonPath}: value mismatch Node={nStr} vs C#={cStr}");
        }
    }

    T Track<T>(T item) where T : IAsyncDisposable
    {
        _disposables.Add(item);
        return item;
    }

    (string NodeDir, string CSharpDir, string NodeRepo, string CSharpRepo) CreatePair(string name)
    {
        var baseDir = Path.Combine(_root, name);
        var nodeDir = Path.Combine(baseDir, "node-data");
        var csharpDir = Path.Combine(baseDir, "csharp-data");
        var nodeRepo = Path.Combine(baseDir, "node-repo");
        var csharpRepo = Path.Combine(baseDir, "csharp-repo");
        Directory.CreateDirectory(nodeDir);
        Directory.CreateDirectory(csharpDir);
        Directory.CreateDirectory(nodeRepo);
        Directory.CreateDirectory(csharpRepo);
        return (nodeDir, csharpDir, nodeRepo, csharpRepo);
    }

    static string SeedTwoProjectNotebook(string nodeDir, string nodeRepo, string csharpDir, string csharpRepo)
    {
        File.WriteAllText(Path.Combine(nodeDir, "plan.json"), BuildNotebookJson(nodeRepo));
        File.WriteAllText(Path.Combine(csharpDir, "plan.json"), BuildNotebookJson(csharpRepo));
        return nodeDir;
    }

    internal static string BuildNotebookJson(string repoFolder)
    {
        var notebook = new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(
                new JsonObject
                {
                    ["schema"] = 1,
                    ["project"] = new JsonObject
                    {
                        ["id"] = "alpha",
                        ["name"] = "Alpha",
                        ["folder"] = repoFolder
                    },
                    ["revisions"] = new JsonArray(
                        new JsonObject
                        {
                            ["id"] = 1,
                            ["mode"] = "manual",
                            ["title"] = "Start",
                            ["createdAt"] = "2026-12-01T00:00:00.000Z",
                            ["direction"] = "Build Alpha",
                            ["state"] = "Ready",
                            ["closed"] = new JsonArray(),
                            ["open"] = new JsonArray()
                        }),
                    ["tasks"] = new JsonArray()
                })
        };
        return notebook.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    static void InitGitRepo(string folder)
    {
        RunGit(folder, "init", "-b", "feature/cmp");
        RunGit(folder, "config", "user.name", "Planwharf Test");
        RunGit(folder, "config", "user.email", "test@example.com");
        File.WriteAllText(Path.Combine(folder, "README.md"), "seed\n");
        RunGit(folder, "add", "-A");
        RunGit(folder, "commit", "-m", "Initial seed");
    }

    static string RunGit(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        // Equivalent repositories must have identical commit identities, independent of wall time.
        start.Environment["GIT_AUTHOR_DATE"] = "2026-12-01T00:00:00Z";
        start.Environment["GIT_COMMITTER_DATE"] = "2026-12-01T00:00:00Z";
        using var proc = Process.Start(start) ?? throw new InvalidOperationException("Failed to start git");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10000);
        if (proc.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr}");
        return stdout.Trim();
    }

    // Strict normalizer following sheet 53 lines 411-420:
    // Normalize ONLY:
    // - absolute temporary paths -> <ROOT>
    // - ephemeral ports & PIDs -> <PORT> / <PID>
    // - timestamps/durations -> <TS> / <DURATION>
    // - generated attempt/worktree/UUID IDs -> deterministic placeholders with uniqueness/reference checks
    // - synthetic-token -> <REDACTED>
    sealed class SideNormalizer
    {
        static readonly Regex IsoTimestamp = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant);
        static readonly Regex EphemeralUrlPort = new(@"(http://(?:127\.0\.0\.1|localhost)):(\d+)", RegexOptions.CultureInvariant);
        static readonly Regex UuidPattern = new(@"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex EmbeddedUuidPattern = new(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex PrefixedUuidId = new(@"^(task-|chat-|MT-|EV-|S-|D-|R-|ask-)([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex AttemptOrWorktreeId = new(@"^(attempt|worktree|wt|decision|research|chk|cp|acc)-([A-Za-z0-9-]+)$", RegexOptions.CultureInvariant);
        static readonly Regex Sha256Hex = new(@"^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

        readonly string[] _roots;
        readonly Dictionary<string, string> _idMap = new(StringComparer.Ordinal);
        readonly HashSet<string> _definedIds = new(StringComparer.Ordinal);
        readonly List<string> _idOrder = [];
        readonly HashSet<string> _derivedVersions = new(StringComparer.Ordinal);
        readonly HashSet<string> _shortCommits = new(StringComparer.Ordinal);
        readonly HashSet<string> _ports = new(StringComparer.Ordinal);

        public void TrackEphemeralUrl(string? address)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri)) _ports.Add(uri.Port.ToString(CultureInfo.InvariantCulture));
        }

        string NormalizePorts(string text) => EphemeralUrlPort.Replace(text,
            match => _ports.Contains(match.Groups[2].Value) ? match.Groups[1].Value + ":<PORT>" : match.Value);

        public void TrackDerivedVersion(string? version)
        {
            if (!string.IsNullOrEmpty(version)) _derivedVersions.Add(version);
        }

        public void TrackCommitHash(string? commit)
        {
            if (!string.IsNullOrEmpty(commit)) _shortCommits.Add(commit);
        }

        public SideNormalizer(params string[] roots)
        {
            // Each root also with its links resolved: the engines report resolved folders (on macOS the temporary
            // folder /var is a link to /private/var).
            _roots = roots
                .Select(Path.GetFullPath)
                .SelectMany(r => new[] { r, Resolved(r) })
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(r => r.Length)
                .ToArray();
        }

        static string Resolved(string path)
        {
            var root = Path.GetPathRoot(path) ?? "";
            var current = root;
            foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                try
                {
                    if (new DirectoryInfo(current).ResolveLinkTarget(true) is { } target) current = target.FullName;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return current;
        }

        public string NormalizeRaw(string text)
        {
            var result = text.Replace("\r\n", "\n");
            foreach (var root in _roots)
            {
                result = result.Replace(root, "<ROOT>", StringComparison.OrdinalIgnoreCase);
                result = result.Replace(root.Replace('\\', '/'), "<ROOT>", StringComparison.OrdinalIgnoreCase);
                result = result.Replace(root.Replace("\\", "\\\\"), "<ROOT>", StringComparison.OrdinalIgnoreCase);
            }
            result = result.Replace("synthetic-token", "<REDACTED>", StringComparison.Ordinal);
            result = NormalizePorts(result);
            result = Regex.Replace(result, @"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z", "<TS>");
            result = EmbeddedUuidPattern.Replace(result, m => MapId(m.Value, "UUID", isDefinition: false));
            return result;
        }

        public JsonNode? NormalizeJson(JsonNode? node, string path)
        {
            if (node is null) return null;
            if (node is JsonObject obj)
            {
                var copy = new JsonObject();
                foreach (var kv in obj)
                {
                    copy[kv.Key] = NormalizeProperty(kv.Key, kv.Value, $"{path}.{kv.Key}");
                }
                return copy;
            }
            if (node is JsonArray arr)
            {
                var copy = new JsonArray();
                for (var i = 0; i < arr.Count; i++)
                {
                    copy.Add(NormalizeJson(arr[i], $"{path}[{i}]"));
                }
                return copy;
            }
            if (node is JsonValue val)
            {
                if (val.TryGetValue<string>(out var s))
                    return JsonValue.Create(NormalizeString(s, key: null, path));
                return val.DeepClone();
            }
            return node.DeepClone();
        }

        JsonNode? NormalizeProperty(string key, JsonNode? value, string path)
        {
            if (value is null) return null;
            if (value is JsonValue val)
            {
                if (key == "pid" && val.TryGetValue<long>(out var pid) && pid > 0)
                    return JsonValue.Create("<PID>");
                if (key is "ms" or "durationMs" or "elapsedMs" or "medianMergeMs" && val.TryGetValue<double>(out _))
                    return JsonValue.Create("<DURATION>");
                if (val.TryGetValue<string>(out var text))
                    return JsonValue.Create(NormalizeString(text, key, path));
                return val.DeepClone();
            }
            return NormalizeJson(value, path);
        }

        string NormalizeString(string text, string? key, string path)
        {
            var s = text;
            foreach (var root in _roots)
            {
                s = s.Replace(root, "<ROOT>", StringComparison.OrdinalIgnoreCase);
                s = s.Replace(root.Replace('\\', '/'), "<ROOT>", StringComparison.OrdinalIgnoreCase);
            }
            if (s.Contains("synthetic-token", StringComparison.Ordinal))
                s = s.Replace("synthetic-token", "<REDACTED>", StringComparison.Ordinal);
            s = NormalizePorts(s);

            if (IsoTimestamp.IsMatch(s) || (key is "checkedAt" or "createdAt" or "updatedAt" or "startedAt" or "completedAt" && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _)))
                return "<TS>";

            if (PrefixedUuidId.Match(s) is { Success: true } pref)
                return MapId(s, pref.Groups[1].Value + "<UUID>", isDefinition: key == "id");

            if (UuidPattern.IsMatch(s))
                return MapId(s, "UUID", isDefinition: key == "id");

            if (key is "id" or "attemptId" or "megaTaskId" or "checkpointId" or "ownerId" or "decisionId" or "researchId"
                && AttemptOrWorktreeId.Match(s) is { Success: true } att)
                return MapId(s, att.Groups[1].Value + "-ID", isDefinition: key == "id");

            if (EmbeddedUuidPattern.IsMatch(s))
                s = EmbeddedUuidPattern.Replace(s, m => MapId(m.Value, "UUID", isDefinition: false));

            if (key == "version" && Sha256Hex.IsMatch(s) && (path != "$.version" || _derivedVersions.Contains(s)))
                return MapId(s, "PLAN_VERSION", isDefinition: true);

            if (key == "commit" && _shortCommits.Contains(s))
                return MapId(s, "COMMIT", isDefinition: true);

            return s;
        }

        string MapId(string raw, string prefix, bool isDefinition)
        {
            if (!_idMap.TryGetValue(raw, out var mapped))
            {
                mapped = $"<{prefix}:{_idOrder.Count + 1}>";
                _idMap[raw] = mapped;
                _idOrder.Add(raw);
            }
            if (isDefinition) _definedIds.Add(raw);
            return mapped;
        }
    }
}
