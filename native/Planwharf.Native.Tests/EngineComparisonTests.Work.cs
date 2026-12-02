using System.Text.Json.Nodes;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed partial class EngineComparisonTests
{
    [Fact]
    public async Task Work_screen_confirms_changed_plan_resumes_changes_crew_stops_and_resets()
    {
        var (nd, cd, nr, cr) = CreatePair("work");
        await ComparisonFixture.SeedStoppedWork(nd, nr, FixtureApp);
        foreach (var source in Directory.GetFiles(nd, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(cd, Path.GetRelativePath(nd, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, File.ReadAllText(source).Replace(nd.Replace("\\", "\\\\"), cd.Replace("\\", "\\\\"))
                .Replace(nr.Replace("\\", "\\\\"), cr.Replace("\\", "\\\\")).Replace(nd, cd).Replace(nr, cr));
        }
        // Make an actual revision change after the checkpoint, on both isolated notebooks.
        foreach (var data in new[] { nd, cd })
        {
            var file = Path.Combine(data, "plan.json");
            var notebook = JsonNode.Parse(File.ReadAllText(file))!;
            var revision = notebook["projects"]![0]!["revisions"]![0]!.DeepClone();
            revision["id"] = 2;
            revision["direction"] = "Build the changed fixture";
            notebook["projects"]![0]!["revisions"]!.AsArray().Add(revision);
            File.WriteAllText(file, notebook.ToJsonString());
        }
        var node = Track(ComparisonFixture.Node(nd, FixtureApp));
        var csharp = Track(ComparisonFixture.CSharp(cd, FixtureApp));
        await Task.WhenAll(node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)), csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)));
        var pair = new ScreenPair(node, csharp, new(nd, nr), new(cd, cr));
        var (initial, _) = await pair.Call("GET", "/api/orchestrator?x=1&team=alpha");
        Assert.Equal("checkpointed", JsonNode.Parse(initial.Body)!["projects"]![0]!["status"]!.GetValue<string>());
        var (resume, _) = await pair.Call("POST", "/api/orchestrator/resume", """{"projectId":"alpha"}""");
        Assert.Equal(409, resume.StatusCode);
        Assert.True(JsonNode.Parse(resume.Body)!["requiresConfirmation"]!.GetValue<bool>());
        Assert.NotEmpty(JsonNode.Parse(resume.Body)!["diff"]!["changes"]!.AsArray());
        // The facade must expose the same 409 instead of throwing or dropping diff.changes.
        var nApi = new PlanwharfApi(node);
        var cApi = new PlanwharfApi(csharp);
        var nConfirm = await nApi.ResumeOrAskAsync("alpha", false);
        var cConfirm = await cApi.ResumeOrAskAsync("alpha", false);
        Assert.True(nConfirm!["requiresConfirmation"]!.GetValue<bool>());
        AssertJsonEquivalent(pair.N.NormalizeJson(nConfirm, "$"), pair.C.NormalizeJson(cConfirm, "$"), "facade resume confirmation", "$");
        await pair.Call("POST", "/api/orchestrator/resume", """{"projectId":"alpha","confirmChanges":true}""");
        var (running, _) = await pair.Call("GET", "/api/orchestrator?readOnly=1&team=alpha");
        Assert.Equal("watching", JsonNode.Parse(running.Body)!["projects"]![0]!["status"]!.GetValue<string>());
        // No update was checked, so both refuse the install before counting the running work (Node: 500).
        var (installRefused, _) = await pair.Call("POST", "/api/app/updates/install", "{}");
        Assert.Equal(500, installRefused.StatusCode);
        var (added, _) = await pair.Call("POST", "/api/orchestrator/add-to-work",
            """{"projectId":"alpha","addition":"Add a fixture note","modelId":"luna"}""");
        Assert.Equal(200, added.StatusCode);
        var nSub = JsonNode.Parse(running.Body)!["execution"]!["subTasks"]![0]!["id"]!.GetValue<string>();
        var cSub = csharp.Orchestrator.Bridge.Data.SubTasks[0]!["id"]!.GetValue<string>();
        await CompareCall(node, csharp, pair.N, pair.C, "POST", "/api/orchestrator/crew",
            new JsonObject { ["projectId"] = "alpha", ["assignments"] = new JsonObject { [nSub] = "luna" } }.ToJsonString(),
            new JsonObject { ["projectId"] = "alpha", ["assignments"] = new JsonObject { [cSub] = "luna" } }.ToJsonString());
        await pair.Call("POST", "/api/orchestrator/stop", """{"projectId":"alpha"}""");
        await pair.Call("GET", "/api/execution?projectId=alpha");
        await pair.Call("GET", "/api/orchestrator/activity-sessions?projectId=alpha&offset=0&limit=24");
        var (nExport, cExport) = await CompareCall(node, csharp, pair.N, pair.C, "GET", "/api/project-export?projectId=alpha", null, rawText: true);
        Assert.NotEmpty(JsonNode.Parse(nExport.Body)!["settings"]!["modelRoles"]!.AsObject());
        Assert.EndsWith("\n", cExport.Body);
        await pair.Call("POST", "/api/orchestrator/reset", """{"projectId":"alpha"}""");
        var (reset, _) = await pair.Call("GET", "/api/orchestrator?readOnly=1&team=alpha");
        Assert.Equal("idle", JsonNode.Parse(reset.Body)!["projects"]![0]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Work_screen_approves_the_explicit_proposal_before_dispatch()
    {
        var (nd, cd, nr, cr) = CreatePair("approve");
        await ComparisonFixture.SeedStoppedWork(nd, nr, FixtureApp, stopped: false);
        await ComparisonFixture.SeedStoppedWork(cd, cr, FixtureApp, stopped: false);
        var node = Track(ComparisonFixture.Node(nd, FixtureApp));
        var csharp = Track(ComparisonFixture.CSharp(cd, FixtureApp));
        await Task.WhenAll(node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)), csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)));
        var pair = new ScreenPair(node, csharp, new(nd, nr), new(cd, cr));
        var (nSnapshot, cSnapshot) = await pair.Call("GET", "/api/orchestrator?x=1&team=alpha");
        Assert.Equal("needs_approval", JsonNode.Parse(nSnapshot.Body)!["projects"]![0]!["status"]!.GetValue<string>());
        var nId = JsonNode.Parse(nSnapshot.Body)!["projects"]![0]!["megaTaskId"]!.DeepClone();
        var cId = JsonNode.Parse(cSnapshot.Body)!["projects"]![0]!["megaTaskId"]!.DeepClone();
        var (approved, _) = await CompareCall(node, csharp, pair.N, pair.C, "POST", "/api/orchestrator/approve",
            new JsonObject { ["projectId"] = "alpha", ["megaTaskId"] = nId }.ToJsonString(),
            new JsonObject { ["projectId"] = "alpha", ["megaTaskId"] = cId }.ToJsonString());
        Assert.Equal(200, approved.StatusCode);
        Assert.Equal("watching", JsonNode.Parse(approved.Body)!["projects"]![0]!["status"]!.GetValue<string>());
        Assert.Equal(Planwharf.Engine.PlanFile.Read(nr), Planwharf.Engine.PlanFile.Read(cr));
    }
}
