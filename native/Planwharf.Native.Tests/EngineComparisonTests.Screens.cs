using System.Text.Json.Nodes;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed partial class EngineComparisonTests
{
    sealed record ScreenPair(IEngineConnection Node, CSharpEngineConnection CSharp, SideNormalizer N, SideNormalizer C)
    {
        public Task<(EngineReply Node, EngineReply CSharp)> Call(string method, string path, string? body = null)
        {
            ComparisonFixture.UseExternalServices();
            return CompareCall(Node, CSharp, N, C, method, path, body);
        }
    }

    async Task<ScreenPair> StartScreenPair(string name)
    {
        var (nd, cd, nr, cr) = CreatePair(name);
        SeedTwoProjectNotebook(nd, nr, cd, cr);
        var node = Track(ComparisonFixture.Node(nd, FixtureApp));
        var csharp = Track(ComparisonFixture.CSharp(cd, FixtureApp));
        await Task.WhenAll(node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)), csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)));
        var pair = new ScreenPair(node, csharp, new(nd, nr), new(cd, cr));
        await PrepareScreenPair(pair.Node, pair.CSharp, pair.N, pair.C);
        return pair;
    }

    static async Task PrepareScreenPair(IEngineConnection node, IEngineConnection csharp, SideNormalizer n, SideNormalizer c)
    {
        ComparisonFixture.UseExternalServices();
        // StartAsync accepts requests while model discovery runs. The non-readOnly route waits
        // for initialModelsSync on both engines before we compare snapshots containing models.
        await CompareCall(node, csharp, n, c, "GET", "/api/orchestrator?x=1&team=alpha", null);
        // Finish repository discovery before comparing replies: ordinary ticks refresh it in the background.
        await CompareCall(node, csharp, n, c, "GET", "/api/repository?projectId=alpha&refresh=1", null);
    }

    [Fact]
    public async Task Chat_screen_sends_replies_changes_modes_and_preserves_history()
    {
        var pair = await StartScreenPair("chat");
        await pair.Call("GET", "/api/orchestrator?x=1&team=alpha");
        await pair.Call("POST", "/api/orchestrator/lead", """{"projectId":"alpha","id":"luna"}""");
        await pair.Call("POST", "/api/orchestrator/chat-mode", """{"projectId":"alpha","mode":"talk"}""");
        var (reply, _) = await pair.Call("POST", "/api/orchestrator/ask",
            """{"projectId":"alpha","question":"Explain this isolated fixture","chatSessionId":"fixture-chat"}""");
        Assert.Equal(200, reply.StatusCode);
        Assert.Contains("Fixture reply.", reply.Body);
        var (snapshot, _) = await pair.Call("GET", "/api/orchestrator?readOnly=1&team=alpha");
        Assert.NotEmpty(JsonNode.Parse(snapshot.Body)!["asks"]!.AsArray());
        await pair.Call("POST", "/api/orchestrator/ask/cancel", """{"projectId":"alpha"}""");
        await pair.Call("POST", "/api/orchestrator/chat-mode", """{"projectId":"alpha","mode":"plan"}""");
        await pair.Call("POST", "/api/orchestrator/saving-mode", """{"projectId":"alpha","mode":"safe"}""");
        await pair.Call("POST", "/api/orchestrator/saving-mode", """{"projectId":"alpha","mode":"standard"}""");
        await pair.Call("POST", "/api/orchestrator/mode", """{"mode":"auto"}""");
        await pair.Call("POST", "/api/orchestrator/autonomy", """{"projectId":"alpha","enabled":true}""");
        await pair.Call("POST", "/api/orchestrator/autonomy", """{"projectId":"alpha","enabled":false}""");
        await pair.Call("POST", "/api/orchestrator/mode", """{"mode":"manual"}""");
        await pair.Call("GET", "/api/decisions");
        await pair.Call("POST", "/api/decisions/auto", """{"projectId":"alpha","enabled":true}""");
        await pair.Call("POST", "/api/decisions/auto", """{"defaultEnabled":false}""");
        await pair.Call("POST", "/api/orchestrator/reset", """{"projectId":"alpha"}""");
        await pair.Call("GET", "/api/orchestrator?readOnly=1&team=alpha");
    }

    [Fact]
    public async Task Settings_tools_phone_and_screen_errors_match_with_fixed_external_services()
    {
        var pair = await StartScreenPair("screen-matrix");
        await pair.Call("POST", "/api/projects/tools", """{"projectId":"alpha","tools":{"browser":true,"mcp":false,"hooks":false,"memory":false}}""");
        await pair.Call("POST", "/api/projects/tools", """{"projectId":"alpha","modelId":"luna","tools":{"browser":false}}""");
        await pair.Call("POST", "/api/projects/tools", """{"projectId":"alpha","modelId":"luna","tools":null}""");
        await pair.Call("POST", "/api/settings/phone", """{"ntfy":{"enabled":false,"topic":"fixture"},"telegram":{"enabled":false},"language":"en"}""");
        await pair.Call("POST", "/api/settings/phone/test", "{}");
        Assert.Equal(404, (await pair.CSharp.SendAsync("POST", "/api/settings/phone/ollama", "{}")).StatusCode);
        await pair.Call("GET", "/api/provider-status");
        await pair.Call("POST", "/api/skills/open", """{"program":"unknown","kind":"unknown"}""");
        var (skill404, _) = await pair.Call("POST", "/api/skills/open", """{"cli":"unknown","what":"file"}""");
        Assert.Equal(404, skill404.StatusCode);
        await pair.Call("POST", "/api/settings/browser", """{"kind":"invalid"}""");
        await pair.Call("POST", "/api/app/updates/check", "{}");
        await pair.Call("GET", "/api/app/updates");
        await pair.Call("GET", "/api/prs?projectId=alpha&state=closed&author=all&offset=0");
        await pair.Call("GET", "/api/prs?projectId=alpha&state=merged&author=all&offset=20");
        await pair.Call("GET", "/api/orchestrator/activity-sessions?projectId=alpha&offset=-1");
        var (nPlan, cPlan) = await CompareCallWithPlanVersion(pair.Node, pair.CSharp, pair.N, pair.C, "GET", "/api/plan", null, null);
        Assert.NotEmpty(JsonNode.Parse(nPlan.Body)!["version"]!.GetValue<string>());
        Assert.NotEmpty(JsonNode.Parse(cPlan.Body)!["version"]!.GetValue<string>());
        await pair.Call("POST", "/api/project-home", """{"projectId":"alpha","visit":true}""");
        var (nAfterVisit, cAfterVisit) = await CompareCallWithPlanVersion(pair.Node, pair.CSharp, pair.N, pair.C, "GET", "/api/plan", null, null);
        Assert.Equal(JsonNode.Parse(nPlan.Body)!["version"]!.GetValue<string>(), JsonNode.Parse(nAfterVisit.Body)!["version"]!.GetValue<string>());
        Assert.Equal(JsonNode.Parse(cPlan.Body)!["version"]!.GetValue<string>(), JsonNode.Parse(cAfterVisit.Body)!["version"]!.GetValue<string>());
        var (stale, _) = await pair.Call("POST", "/api/revisions", """{"version":"stale","projectId":"alpha","draft":{"title":"Changed","direction":"Fixture goal","state":"Ready","closed":[],"open":[]}}""");
        Assert.Equal(409, stale.StatusCode);
    }

    [Fact]
    public async Task Invalid_screen_inputs_preserve_status_messages_and_notebook()
    {
        var pair = await StartScreenPair("invalid");
        var before = (await pair.Node.SendAsync("GET", "/api/plan", null)).Body;
        var beforeCSharp = (await pair.CSharp.SendAsync("GET", "/api/plan", null)).Body;
        string[] paths =
        [
            "/api/orchestrator/ask", "/api/orchestrator/chat-mode", "/api/orchestrator/saving-mode",
            "/api/orchestrator/autonomy", "/api/orchestrator/mode", "/api/orchestrator/approve",
            "/api/orchestrator/resume", "/api/orchestrator/stop", "/api/orchestrator/reset",
            "/api/orchestrator/add-to-work", "/api/orchestrator/crew", "/api/supervisor/ignore",
            "/api/models/roles", "/api/models/roles/many", "/api/models/quota-limit", "/api/catalog/settings",
            "/api/providers/policy", "/api/accounts", "/api/providers/connections", "/api/projects/tools",
            "/api/decisions/answer", "/api/decisions/delegate", "/api/decisions/auto", "/api/repository/commit",
            "/api/projects", "/api/place", "/api/start-over", "/api/remove-project", "/api/project-import",
            "/api/revisions", "/api/prs/fix", "/api/prs/fix/stop"
        ];
        foreach (var path in paths)
        {
            var (reply, _) = await pair.Call("POST", path, "{}");
            Assert.InRange(reply.StatusCode, 400, 499);
        }
        foreach (var path in new[] { "/api/project-export?projectId=missing", "/api/prs?projectId=missing", "/api/repository?projectId=missing" })
        {
            var (reply, _) = await pair.Call("GET", path);
            Assert.InRange(reply.StatusCode, 400, 499);
        }
        await pair.Call("POST", "/api/settings", "{");
        await pair.Call("POST", "/api/orchestrator/ask", new JsonObject { ["question"] = new string('x', 1024 * 1024) }.ToJsonString());
        Assert.Equal(before, (await pair.Node.SendAsync("GET", "/api/plan", null)).Body);
        Assert.Equal(beforeCSharp, (await pair.CSharp.SendAsync("GET", "/api/plan", null)).Body);
        await CompareCallWithPlanVersion(pair.Node, pair.CSharp, pair.N, pair.C, "GET", "/api/plan", null, null);
    }
}
