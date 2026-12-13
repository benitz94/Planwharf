using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class EngineRoutesTeamTests
{
    [Fact]
    public async Task Browser_choice_lists_the_catalog_and_reads_a_saved_preference()
    {
        using var world = new World();
        var missing = await world.Send("GET", "/api/settings/browser");
        Assert.Equal(200, missing.StatusCode);
        var first = JsonNode.Parse(missing.Body)!.AsObject();
        Assert.Equal("auto", first["selected"]!["id"]!.GetValue<string>());
        var browsers = first["browsers"]!.AsArray();
        Assert.Equal(new[] { "edge", "chrome", "brave", "opera", "firefox", "chromium" }, browsers.Select(item => item!["id"]!.GetValue<string>()).ToArray());
        Assert.Equal("Microsoft Edge", browsers[0]!["label"]!.GetValue<string>());
        Assert.True(browsers[0]!.AsObject().ContainsKey("path"));

        await File.WriteAllTextAsync(world.PlanFile + ".browser.json", """{"id":"default"}""");
        var saved = await world.Send("GET", "/api/settings/browser");
        Assert.Equal("default", JsonNode.Parse(saved.Body)!["selected"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Model_status_returns_the_discovery_snapshot_or_names_the_gap()
    {
        using var world = new World();
        var missing = await world.Send("GET", "/api/models/status");
        Assert.Equal(501, missing.StatusCode);
        Assert.Contains("GET /api/models/status", missing.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ok\":true", missing.Body, StringComparison.Ordinal);

        world.Models = new FakeModels(new JsonObject { ["status"] = "current", ["checking"] = false });
        var found = await world.Send("GET", "/api/models/status");
        Assert.Equal(200, found.StatusCode);
        var json = JsonNode.Parse(found.Body)!.AsObject();
        Assert.Equal("current", json["status"]!.GetValue<string>());
        Assert.False(json["checking"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Skills_overview_reads_only_the_temporary_home()
    {
        using var world = new World();
        var empty = await world.Send("GET", "/api/skills");
        Assert.Equal(200, empty.StatusCode);
        Assert.Empty(JsonNode.Parse(empty.Body)!["programs"]!.AsArray());

        Directory.CreateDirectory(Path.Combine(world.Dir, ".claude"));
        var listed = await world.Send("GET", "/api/skills");
        var programs = JsonNode.Parse(listed.Body)!["programs"]!.AsArray();
        Assert.Single(programs);
        Assert.Equal("claude", programs[0]!["cli"]!.GetValue<string>());
        Assert.Equal("Claude Code", programs[0]!["label"]!.GetValue<string>());
        Assert.EndsWith("skills", programs[0]!["skillsFolder"]!.GetValue<string>().Replace('\\', '/'), StringComparison.Ordinal);
        Assert.False(programs[0]!["instructionsExist"]!.GetValue<bool>());
        Assert.False(programs[0]!["settingsExist"]!.GetValue<bool>());
        Assert.Empty(programs[0]!["skills"]!.AsArray());
    }

    [Fact]
    public async Task Provider_status_wraps_the_pages_without_calling_the_network()
    {
        using var world = new World();
        world.Pages =
        [
            new StatusPageRecord("openai", "OpenAI", "https://status.openai.com", true, "Operational.")
        ];
        var reply = await world.Send("GET", "/api/provider-status");
        Assert.Equal(200, reply.StatusCode);
        var status = JsonNode.Parse(reply.Body)!["status"]!.AsArray();
        Assert.Equal("openai", status[0]!["id"]!.GetValue<string>());
        Assert.Equal("OpenAI", status[0]!["name"]!.GetValue<string>());
        Assert.True(status[0]!["up"]!.GetValue<bool>());
        Assert.Equal("Operational.", status[0]!["note"]!.GetValue<string>());
        Assert.Equal(1, world.StatusCalls);
    }

    [Fact]
    public async Task Provider_connections_validate_persist_and_return_snapshot()
    {
        using var world = new World();
        var bad = await world.Send("POST", "/api/providers/connections", """{"id":"api-local","label":"Local"}""");
        Assert.Equal(400, bad.StatusCode);
        Assert.Contains("Unsupported connection adapter.", bad.Body, StringComparison.Ordinal);

        var extraKey = await world.Send("POST", "/api/providers/connections", """{"id":"api-local","label":"Local","apiKey":"secret"}""");
        Assert.Equal(400, extraKey.StatusCode);
        Assert.Contains("Invalid connection fields.", extraKey.Body, StringComparison.Ordinal);

        var validBody = """{"id":"api-local","label":"Local API","adapter":"api","baseUrl":"https://api.example.com/v1","authEnv":"LOCAL_API_KEY","apiProtocol":"openai","modelIds":["gpt-local"],"toolsEnabled":true}""";
        var saved = await world.Send("POST", "/api/providers/connections", validBody);
        Assert.Equal(200, saved.StatusCode);
        var snapshot = JsonNode.Parse(saved.Body)!.AsObject();
        Assert.NotNull(snapshot["projects"]);
        Assert.Single(world.AddedConnections);
        Assert.Equal("api-local", world.AddedConnections[0]["id"]!.GetValue<string>());
        Assert.Equal(1, world.ConnectionInWriteQueueCalls);

        world.ConnectionError = "Provider ID already exists. Use a new connection ID.";
        var duplicate = await world.Send("POST", "/api/providers/connections", validBody);
        Assert.Equal(400, duplicate.StatusCode);
        Assert.Equal("Provider ID already exists. Use a new connection ID.", JsonNode.Parse(duplicate.Body)!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Auto_switch_returns_the_four_fields_and_rejects_an_extra_key()
    {
        using var world = new World();
        var read = await world.Send("GET", "/api/orchestrator/auto-switch");
        Assert.Equal(200, read.StatusCode);
        var current = JsonNode.Parse(read.Body)!.AsObject();
        Assert.Equal(new[] { "enabled", "fiveHourPercent", "weeklyPercent", "thresholdPercent" }, current.Select(pair => pair.Key).ToArray());
        Assert.True(current["enabled"]!.GetValue<bool>());
        Assert.Equal(35, current["fiveHourPercent"]!.GetValue<int>());
        Assert.Equal(35, current["weeklyPercent"]!.GetValue<int>());
        Assert.Equal(35, current["thresholdPercent"]!.GetValue<int>());

        var extra = await world.Send("POST", "/api/orchestrator/auto-switch", """{"enabled":false,"other":1}""");
        Assert.Equal(400, extra.StatusCode);
        Assert.Contains("Invalid data.", extra.Body, StringComparison.Ordinal);

        var high = await world.Send("POST", "/api/orchestrator/auto-switch", """{"thresholdPercent":91}""");
        Assert.Equal(400, high.StatusCode);
        Assert.Contains("The threshold must be between 0 and 90.", high.Body, StringComparison.Ordinal);

        var saved = await world.Send("POST", "/api/orchestrator/auto-switch", """{"enabled":false,"fiveHourPercent":10,"weeklyPercent":20}""");
        Assert.Equal(200, saved.StatusCode);
        var next = JsonNode.Parse(saved.Body)!.AsObject();
        Assert.False(next["enabled"]!.GetValue<bool>());
        Assert.Equal(10, next["fiveHourPercent"]!.GetValue<int>());
        Assert.Equal(20, next["weeklyPercent"]!.GetValue<int>());
        Assert.Equal(20, next["thresholdPercent"]!.GetValue<int>());
    }

    [Fact]
    public async Task Attempts_claim_returns_201_or_409_with_the_current_list()
    {
        using var world = new World();
        var empty = await world.Send("GET", "/api/attempts");
        Assert.Equal(200, empty.StatusCode);
        Assert.Empty(JsonNode.Parse(empty.Body)!["attempts"]!.AsArray());

        var unreadable = await world.Send("POST", "/api/attempts", "not json");
        Assert.Equal(400, unreadable.StatusCode);
        Assert.Contains("Request unreadable.", unreadable.Body, StringComparison.Ordinal);

        var rejected = await world.Send("POST", "/api/attempts", "{}");
        Assert.Equal(409, rejected.StatusCode);
        var bad = JsonNode.Parse(rejected.Body)!.AsObject();
        Assert.False(bad["ok"]!.GetValue<bool>());
        Assert.Equal("invalid data", bad["reason"]!.GetValue<string>());
        Assert.Empty(bad["attempts"]!.AsArray());

        var body = """{"taskId":"t1","projectId":"alpha","modelId":"fixture","candidates":[{"id":"fixture","enabled":true}]}""";
        var claimed = await world.Send("POST", "/api/attempts", body);
        Assert.Equal(201, claimed.StatusCode);
        var ok = JsonNode.Parse(claimed.Body)!.AsObject();
        Assert.True(ok["ok"]!.GetValue<bool>());
        Assert.Equal("attempt-1", ok["attempt"]!["id"]!.GetValue<string>());
        Assert.Single(ok["attempts"]!.AsArray());

        var again = await world.Send("POST", "/api/attempts", body);
        Assert.Equal(409, again.StatusCode);
        Assert.Contains("task already assigned", again.Body, StringComparison.Ordinal);
        Assert.Single(JsonNode.Parse(again.Body)!["attempts"]!.AsArray());
    }

    [Fact]
    public async Task Catalog_settings_save_a_switch_and_turn_every_model_off()
    {
        using var world = new World();
        var extra = await world.Send("POST", "/api/catalog/settings", """{"providerId":"codex","enabled":false,"show":true}""");
        Assert.Equal(400, extra.StatusCode);
        Assert.Contains("Invalid provider catalog settings.", extra.Body, StringComparison.Ordinal);
        Assert.Equal([(true, false)], world.WaitStartupCalls);
        Assert.Equal(1, world.SyncAccountsCalls);

        var off = await world.Send("POST", "/api/catalog/settings", """{"providerId":"codex","allModelsEnabled":false}""");
        Assert.Equal(200, off.StatusCode);
        var offSnapshot = JsonNode.Parse(off.Body)!.AsObject();
        Assert.NotNull(offSnapshot["projects"]);
        Assert.False(world.Orchestrator.Store["enabled"]!["fixture"]!.GetValue<bool>());
        var fixtureRoles = world.Orchestrator.Store["modelRoles"]!["fixture"]!.AsObject();
        Assert.False(fixtureRoles["worker"]!.GetValue<bool>());
        Assert.False(fixtureRoles["orchestrator"]!.GetValue<bool>());

        var saved = await world.Send("POST", "/api/catalog/settings", """{"providerId":"codex","enabled":false}""");
        Assert.Equal(200, saved.StatusCode);
        Assert.NotNull(JsonNode.Parse(saved.Body)!["projects"]);
        Assert.False(world.Orchestrator.Store["providerEnabled"]!["codex"]!.GetValue<bool>());

        var missing = await world.Send("POST", "/api/catalog/settings", """{"providerId":"missing","enabled":true}""");
        Assert.Equal(400, missing.StatusCode);
        Assert.Contains("Provider not present.", missing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lead_roles_and_policy_reject_bad_keys_and_return_a_snapshot()
    {
        using var world = new World();
        var lead = await world.Send("POST", "/api/orchestrator/lead", """{"id":"fixture","extra":1}""");
        Assert.Equal(400, lead.StatusCode);
        Assert.Contains("Invalid data.", lead.Body, StringComparison.Ordinal);

        var chosen = await world.Send("POST", "/api/orchestrator/lead", """{"id":"fixture","projectId":null}""");
        Assert.Equal(200, chosen.StatusCode);
        var chosenJson = JsonNode.Parse(chosen.Body)!.AsObject();
        Assert.NotNull(chosenJson["projects"]);
        Assert.Equal("fixture", chosenJson["selectedOrchestratorId"]?.GetValue<string>() ?? world.Orchestrator.Store["orchestratorId"]?.GetValue<string>());

        var unknown = await world.Send("POST", "/api/orchestrator/lead", """{"id":"missing"}""");
        Assert.Equal(400, unknown.StatusCode);
        Assert.Contains("model not present", unknown.Body, StringComparison.Ordinal);

        var role = await world.Send("POST", "/api/models/roles", """{"id":"fixture","roles":{"worker":false},"projectId":"alpha"}""");
        Assert.Equal(200, role.StatusCode);
        Assert.NotNull(JsonNode.Parse(role.Body)!["projects"]);

        var badRole = await world.Send("POST", "/api/models/roles", """{"id":"fixture","roles":{"worker":false},"title":"no"}""");
        Assert.Equal(400, badRole.StatusCode);
        Assert.Contains("Invalid model role settings.", badRole.Body, StringComparison.Ordinal);

        var many = await world.Send("POST", "/api/models/roles/many", """{"ids":["fixture"],"roles":{"verifier":true},"projectId":"alpha"}""");
        Assert.Equal(200, many.StatusCode);
        Assert.NotNull(JsonNode.Parse(many.Body)!["models"]);

        var emptyMany = await world.Send("POST", "/api/models/roles/many", """{"ids":[],"roles":{"worker":true}}""");
        Assert.Equal(400, emptyMany.StatusCode);
        Assert.Contains("Choose at least one model.", emptyMany.Body, StringComparison.Ordinal);

        var notArray = await world.Send("POST", "/api/models/roles/many", """{"ids":"fixture","roles":{"worker":true}}""");
        Assert.Equal(400, notArray.StatusCode);
        Assert.Contains("Invalid role settings.", notArray.Body, StringComparison.Ordinal);

        var allowed = await world.Send("POST", "/api/orchestrator/lead-allowed", """{"id":"fixture","allowed":"yes"}""");
        Assert.Equal(400, allowed.StatusCode);
        Assert.Contains("Invalid lead setting.", allowed.Body, StringComparison.Ordinal);

        var blocked = await world.Send("POST", "/api/orchestrator/lead-allowed", """{"id":"fixture","allowed":false}""");
        Assert.Equal(400, blocked.StatusCode);
        Assert.Contains("This model is the lead now: choose another lead first.", blocked.Body, StringComparison.Ordinal);

        var policy = await world.Send("POST", "/api/providers/policy", """{"id":"codex","policy":{"alwaysApprove":true}}""");
        Assert.Equal(200, policy.StatusCode);
        Assert.NotNull(JsonNode.Parse(policy.Body)!["projects"]);
        Assert.True(world.Orchestrator.Store["providerPolicies"]!["codex"]!["alwaysApprove"]!.GetValue<bool>());

        var badPolicy = await world.Send("POST", "/api/providers/policy", """{"id":"codex","policy":[]}""");
        Assert.Equal(400, badPolicy.StatusCode);
        Assert.Contains("Invalid provider policy.", badPolicy.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Quota_limit_accepts_model_pool_none_and_reset_then_returns_a_tick()
    {
        using var world = new World();
        var neither = await world.Send("POST", "/api/models/quota-limit", """{"fiveHourPercent":10}""");
        Assert.Equal(400, neither.StatusCode);
        Assert.Contains("Invalid data.", neither.Body, StringComparison.Ordinal);

        var model = await world.Send("POST", "/api/models/quota-limit", """{"id":"fixture","fiveHourPercent":11,"weeklyPercent":22}""");
        Assert.Equal(200, model.StatusCode);
        Assert.NotNull(JsonNode.Parse(model.Body)!["projects"]);
        Assert.Equal(11, world.Orchestrator.Store["quotaLimits"]!["fixture"]!["fiveHourPercent"]!.GetValue<int>());

        var none = await world.Send("POST", "/api/models/quota-limit", """{"id":"fixture","none":true}""");
        Assert.Equal(200, none.StatusCode);
        Assert.True(world.Orchestrator.Store["quotaLimits"]!["fixture"]!["none"]!.GetValue<bool>());

        var reset = await world.Send("POST", "/api/models/quota-limit", """{"id":"fixture","reset":true}""");
        Assert.Equal(200, reset.StatusCode);
        Assert.False(world.Orchestrator.Store["quotaLimits"]!.AsObject().ContainsKey("fixture"));

        var pool = await world.Send("POST", "/api/models/quota-limit", """{"pool":"codex","fiveHourPercent":8,"weeklyPercent":9}""");
        Assert.Equal(200, pool.StatusCode);
        Assert.Equal(9, world.Orchestrator.Store["poolLimits"]!["codex"]!["weeklyPercent"]!.GetValue<int>());

        var unknown = await world.Send("POST", "/api/models/quota-limit", """{"pool":"other","none":true}""");
        Assert.Equal(400, unknown.StatusCode);
        Assert.Contains("Unknown company.", unknown.Body, StringComparison.Ordinal);

        var high = await world.Send("POST", "/api/models/quota-limit", """{"id":"fixture","fiveHourPercent":91}""");
        Assert.Equal(400, high.StatusCode);
        Assert.Contains("The threshold must be between 0 and 90.", high.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Project_tools_return_the_saved_tools_and_a_snapshot()
    {
        using var world = new World();
        var extra = await world.Send("POST", "/api/projects/tools", """{"projectId":"alpha","tools":{"mcp":true},"extra":1}""");
        Assert.Equal(400, extra.StatusCode);
        Assert.Contains("Invalid data.", extra.Body, StringComparison.Ordinal);

        var bad = await world.Send("POST", "/api/project-tools", """{"projectId":"alpha","tools":{"shell":true}}""");
        Assert.Equal(400, bad.StatusCode);
        Assert.Contains("Invalid tools.", bad.Body, StringComparison.Ordinal);

        var saved = await world.Send("POST", "/api/projects/tools", """{"projectId":"alpha","tools":{"mcp":true}}""");
        Assert.Equal(200, saved.StatusCode);
        var json = JsonNode.Parse(saved.Body)!.AsObject();
        Assert.Equal(new[] { "ok", "tools", "snapshot" }, json.Select(pair => pair.Key).ToArray());
        Assert.True(json["ok"]!.GetValue<bool>());
        Assert.True(json["tools"]!["mcp"]!.GetValue<bool>());
        Assert.NotNull(json["snapshot"]!["projects"]);

        var same = await world.Send("POST", "/api/project-tools", """{"projectId":"alpha","modelId":"fixture","tools":{"browser":false}}""");
        Assert.Equal(200, same.StatusCode);
        Assert.False(JsonNode.Parse(same.Body)!["tools"]!["browser"]!.GetValue<bool>());

        var missing = await world.Send("POST", "/api/projects/tools", """{"projectId":"other","tools":{"mcp":true}}""");
        Assert.Equal(400, missing.StatusCode);
        Assert.Contains("Project not found.", missing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Supervisor_validates_the_body_and_returns_the_view_or_the_engine_error()
    {
        using var world = new World();
        var extra = await world.Send("POST", "/api/supervisor/settings", """{"name":"Ada","title":"no"}""");
        Assert.Equal(400, extra.StatusCode);
        Assert.Equal("Invalid Supervisor request.", JsonNode.Parse(extra.Body)!["error"]!.GetValue<string>());
        var blankName = await world.Send("POST", "/api/supervisor/settings", """{"name":null}""");
        Assert.Equal(400, blankName.StatusCode);
        Assert.Equal("Invalid Supervisor request.", JsonNode.Parse(blankName.Body)!["error"]!.GetValue<string>());
        var huge = await world.Send("POST", "/api/supervisor/ask", "{\"projectId\":\"alpha\",\"question\":\"" + new string('q', 16000) + "\"}");
        Assert.Equal(413, huge.StatusCode);
        Assert.Equal("Supervisor request too large.", JsonNode.Parse(huge.Body)!["error"]!.GetValue<string>());

        var named = await world.Send("POST", "/api/supervisor/settings", """{"name":"Ada"}""");
        Assert.Equal(200, named.StatusCode);
        Assert.StartsWith("{\"name\":\"Ada\",\"configured\":true", named.Body);
        var early = await world.Send("POST", "/api/supervisor/settings", """{"autoReview":true}""");
        Assert.Equal(400, early.StatusCode);
        Assert.Equal("Select a Supervisor before enabling anomaly analysis.", JsonNode.Parse(early.Body)!["error"]!.GetValue<string>());
        var unfit = await world.Send("POST", "/api/supervisor/settings", """{"modelId":"fixture"}""");
        Assert.Equal(400, unfit.StatusCode);
        Assert.Equal("Select an eligible Supervisor model; no substitution is allowed.", JsonNode.Parse(unfit.Body)!["error"]!.GetValue<string>());
        var ignored = await world.Send("POST", "/api/supervisor/ignore", """{"projectId":"alpha","alertId":"gone"}""");
        Assert.Equal(400, ignored.StatusCode);
        Assert.Equal("This alert is no longer active for the selected project.", JsonNode.Parse(ignored.Body)!["error"]!.GetValue<string>());
        var number = await world.Send("POST", "/api/supervisor/ask", """{"projectId":"alpha","question":1}""");
        Assert.Equal(400, number.StatusCode);
        Assert.Equal("Enter a question of at most 8000 characters.", JsonNode.Parse(number.Body)!["error"]!.GetValue<string>());
        var asked = await world.Send("POST", "/api/supervisor/ask", """{"projectId":"alpha","question":"What is running?"}""");
        Assert.Equal(200, asked.StatusCode);
        Assert.NotNull(JsonNode.Parse(asked.Body)!["projects"]);
    }

    [Theory]
    [InlineData(401, "wrong_token")]
    [InlineData(404, "wrong_token")]
    [InlineData(409, "conflict")]
    [InlineData(500, "unavailable")]
    [InlineData(200, "no_message")]
    public async Task Phone_connection_check_returns_only_a_safe_poll_state(int status, string expected)
    {
        using var world = new World();
        var requests = 0;
        world.PhoneFetch = (req, _) =>
        {
            requests++;
            Assert.EndsWith("/getUpdates", req.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(status == 200 ? """{"ok":true,"result":[]}"""
                    : """{"ok":false,"description":"synthetic-token secret"}""")
            });
        };
        await world.Send("POST", "/api/settings/phone", """{"telegramToken":"synthetic-token","telegram":{"enabled":true}}""");
        var read = await world.Send("GET", "/api/settings/phone/poll");
        Assert.Equal(0, requests);
        Assert.Equal("not_checked", JsonNode.Parse(read.Body)!["state"]!.GetValue<string>());
        var check = await world.Send("POST", "/api/settings/phone/poll", "{}");
        Assert.Equal(200, check.StatusCode);
        Assert.Equal(expected, JsonNode.Parse(check.Body)!["state"]!.GetValue<string>());
        Assert.Equal(1, requests);
        Assert.DoesNotContain("synthetic-token", check.Body);
    }

    [Fact]
    public async Task Phone_settings_and_test_keep_the_server_shape_without_a_local_model_probe()
    {
        using var world = new World();
        var read = await world.Send("GET", "/api/settings/phone");
        Assert.Equal(200, read.StatusCode);
        var settings = JsonNode.Parse(read.Body)!.AsObject();
        Assert.False(settings["ntfy"]!["enabled"]!.GetValue<bool>());
        Assert.False(settings["telegram"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("en", settings["language"]!.GetValue<string>());
        Assert.True(read.Body.IndexOf("\"ntfy\"", StringComparison.Ordinal) < read.Body.IndexOf("\"telegram\"", StringComparison.Ordinal));
        Assert.False(settings.ContainsKey("ollama"));
        var empty = await world.Send("POST", "/api/settings/phone", "");
        Assert.Equal(400, empty.StatusCode);
        Assert.Equal("Request unreadable.", JsonNode.Parse(empty.Body)!["error"]!.GetValue<string>());

        var saved = await world.Send("POST", "/api/settings/phone", """{"language":"it","telegramToken":"123456:team-route-secret"}""");
        Assert.Equal(200, saved.StatusCode);
        var updated = JsonNode.Parse(saved.Body)!.AsObject();
        Assert.Equal("it", updated["language"]!.GetValue<string>());
        Assert.True(updated["telegram"]!["tokenConfigured"]!.GetValue<bool>());
        Assert.DoesNotContain("team-route-secret", saved.Body, StringComparison.Ordinal);
        var again = await world.Send("GET", "/api/settings/phone");
        Assert.Equal("it", JsonNode.Parse(again.Body)!["language"]!.GetValue<string>());

        var fetches = 0;
        world.PhoneFetch = (_, _) =>
        {
            fetches++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"models":[{"name":"llama"}]}""")
            });
        };
        var probe = await world.Send("POST", "/api/settings/phone/ollama");
        Assert.Equal(404, probe.StatusCode);
        Assert.Equal(0, fetches);

        var quiet = await world.Send("POST", "/api/settings/phone/test");
        Assert.Equal(200, quiet.StatusCode);
        Assert.Equal("{\"ok\":true,\"result\":{\"ntfy\":null,\"telegram\":null}}", quiet.Body);
        Assert.Equal(0, fetches);
        world.PhoneAlert = new JsonObject { ["ok"] = false, ["reason"] = "down" };
        var failed = await world.Send("POST", "/api/settings/phone/test");
        Assert.Equal(502, failed.StatusCode);
        Assert.Equal("{\"ok\":false,\"result\":{\"ok\":false,\"reason\":\"down\"}}", failed.Body);
        Assert.Equal(0, fetches);
        world.PhoneAlert = new JsonObject { ["ok"] = "false" };
        var text = await world.Send("POST", "/api/settings/phone/test");
        Assert.Equal(200, text.StatusCode);
        Assert.True(JsonNode.Parse(text.Body)!["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Pull_request_resolve_reads_the_notebook_and_returns_the_check_body()
    {
        using var world = new World();
        var missingPlan = await world.Send("POST", "/api/prs/resolve", """{"projectId":"alpha","number":1}""");
        Assert.Equal(500, missingPlan.StatusCode);
        Assert.Equal("Failed to read or save file. No revision was added.", JsonNode.Parse(missingPlan.Body)!["error"]!.GetValue<string>());

        world.WriteNotebook();
        var fraction = await world.Send("POST", "/api/prs/resolve", """{"projectId":"alpha","number":1.5}""");
        Assert.Equal(400, fraction.StatusCode);
        Assert.Equal("Project and pull request number required.", JsonNode.Parse(fraction.Body)!["error"]!.GetValue<string>());

        world.Pull = (_, _, _) => Task.FromResult(new PrCommandResult(1, "", "missing"));
        var absent = await world.Send("POST", "/api/prs/resolve", """{"projectId":"alpha","number":4}""");
        Assert.Equal(409, absent.StatusCode);
        Assert.Equal("{\"ok\":false,\"reason\":\"Pull request not found.\"}", absent.Body);

        world.Pull = (_, command, args) => Task.FromResult(command == "gh" && args.Length > 1 && args[1] == "view"
            ? new PrCommandResult(0, """{"headRefName":"feature","baseRefName":"main","mergeable":"MERGEABLE"}""")
            : new PrCommandResult(1, "", "unexpected"));
        var clear = await world.Send("POST", "/api/prs/resolve", """{"projectId":"alpha","number":4}""");
        Assert.Equal(200, clear.StatusCode);
        Assert.Equal("{\"ok\":true,\"changed\":false,\"reason\":\"No conflicts.\"}", clear.Body);
    }

    [Fact]
    public async Task Research_report_returns_the_file_or_the_engine_reason()
    {
        using var world = new World();
        var missing = await world.Send("GET", "/api/orchestrator/research/report?id=missing");
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal("{\"error\":\"Research job not found.\"}", missing.Body);

        var id = "job-1";
        var root = Path.Combine(world.Dir, "research", id);
        Directory.CreateDirectory(root);
        var report = Path.Combine(root, "report.md");
        File.WriteAllText(report, "Findings\n");
        var rows = world.Orchestrator.Store["researches"] as JsonArray ?? new JsonArray();
        world.Orchestrator.Store["researches"] = rows;
        var record = new JsonObject { ["id"] = id, ["status"] = "complete", ["executionVersion"] = 1, ["reportPath"] = report };
        rows.Add(record);
        var found = await world.Send("GET", "/api/orchestrator/research/report?id=" + id);
        Assert.Equal(200, found.StatusCode);
        var body = JsonNode.Parse(found.Body)!.AsObject();
        Assert.True(body["ok"]!.GetValue<bool>());
        Assert.Equal(id, body["id"]!.GetValue<string>());
        Assert.Equal("Findings\n", body["report"]!.GetValue<string>());
        Assert.StartsWith("{\"ok\":true,\"id\":", found.Body);

        var outside = Path.Combine(world.Dir, "outside.md");
        File.WriteAllText(outside, "secret");
        record["reportPath"] = outside;
        var escaped = await world.Send("GET", "/api/orchestrator/research/report?id=" + id);
        Assert.Equal(404, escaped.StatusCode);
        Assert.Equal("{\"error\":\"Invalid research report path.\"}", escaped.Body);
    }

    [Fact]
    public async Task Models_refresh_waits_syncs_refreshes_and_returns_snapshot()
    {
        using var world = new World();
        var withoutModels = await world.Send("POST", "/api/models/refresh");
        Assert.Equal(200, withoutModels.StatusCode);
        var withoutBody = JsonNode.Parse(withoutModels.Body)!.AsObject();
        Assert.NotNull(withoutBody["projects"]);
        Assert.False(withoutBody.ContainsKey("providerModels"));
        Assert.Equal([(true, false)], world.WaitStartupCalls);
        Assert.Equal(1, world.SyncAccountsCalls);

        world.Models = new FakeModels(new JsonObject { ["status"] = "current", ["checking"] = false });
        var withModels = await world.Send("POST", "/api/models/refresh");
        Assert.Equal(200, withModels.StatusCode);
        var withBody = JsonNode.Parse(withModels.Body)!.AsObject();
        Assert.NotNull(withBody["projects"]);
        Assert.Equal("current", withBody["providerModels"]!["status"]!.GetValue<string>());
        Assert.Equal([true], world.Models.RefreshForceCalls);
        Assert.Equal(2, world.SyncAccountsCalls);
    }

    [Fact]
    public async Task Models_json_waits_for_startup_models_and_returns_live_models()
    {
        using var world = new World();
        world.CustomLiveModels = new JsonArray(new JsonObject
        {
            ["id"] = "live-model",
            ["provider"] = "codex",
            ["cli"] = "gpt-6-luna"
        });
        var reply = await world.Send("GET", "/models.json");
        Assert.Equal(200, reply.StatusCode);
        var models = JsonNode.Parse(reply.Body)!.AsArray();
        Assert.Single(models);
        Assert.Equal("live-model", models[0]!["id"]!.GetValue<string>());
        Assert.Equal([(true, false)], world.WaitStartupCalls);
        Assert.Equal(0, world.SyncAccountsCalls);
    }

    [Fact]
    public async Task Accounts_post_validates_provider_and_returns_account_with_snapshot()
    {
        using var world = new World();
        var empty = await world.Send("POST", "/api/accounts", "{}");
        Assert.Equal(400, empty.StatusCode);
        Assert.Equal("Invalid account request.", JsonNode.Parse(empty.Body)!["error"]!.GetValue<string>());

        var extra = await world.Send("POST", "/api/accounts", """{"providerId":"codex","extra":1}""");
        Assert.Equal(400, extra.StatusCode);
        Assert.Equal("Invalid account request.", JsonNode.Parse(extra.Body)!["error"]!.GetValue<string>());

        var nonString = await world.Send("POST", "/api/accounts", """{"providerId":123}""");
        Assert.Equal(400, nonString.StatusCode);
        Assert.Equal("Invalid account request.", JsonNode.Parse(nonString.Body)!["error"]!.GetValue<string>());

        var unknown = await world.Send("POST", "/api/accounts", """{"providerId":"missing"}""");
        Assert.Equal(400, unknown.StatusCode);
        Assert.Equal("This AI tool does not support another account.", JsonNode.Parse(unknown.Body)!["error"]!.GetValue<string>());

        world.Orchestrator.AddCatalogProvider(
            new JsonObject { ["id"] = "gemini", ["label"] = "Gemini", ["adapter"] = "gemini", ["enabled"] = true },
            []);
        var unsupported = await world.Send("POST", "/api/accounts", """{"providerId":"gemini"}""");
        Assert.Equal(400, unsupported.StatusCode);
        Assert.Equal("This AI tool does not support another account.", JsonNode.Parse(unsupported.Body)!["error"]!.GetValue<string>());

        world.Orchestrator.AddCatalogProvider(
            new JsonObject { ["id"] = "codex@acc-1", ["label"] = "Codex #2", ["adapter"] = "codex", ["enabled"] = true },
            []);
        var secondary = await world.Send("POST", "/api/accounts", """{"providerId":"codex@acc-1"}""");
        Assert.Equal(400, secondary.StatusCode);
        Assert.Equal("This AI tool does not support another account.", JsonNode.Parse(secondary.Body)!["error"]!.GetValue<string>());

        var created = await world.Send("POST", "/api/accounts", """{"providerId":"codex"}""");
        Assert.Equal(200, created.StatusCode);
        var body = JsonNode.Parse(created.Body)!.AsObject();
        Assert.Equal("codex@acc-2", body["providerId"]!.GetValue<string>());
        Assert.Equal(Path.Combine(world.Dir, "accounts", "acc-2"), body["folder"]!.GetValue<string>());
        Assert.Equal("CODEX_HOME='...' codex login", body["signInCommand"]!.GetValue<string>());
        Assert.NotNull(body["snapshot"]!["projects"]);
        Assert.Equal(["codex"], world.AddedAccountProviders);
    }

    [Fact]
    public async Task Startup_wait_and_account_sync_run_on_models_catalog_and_supervisor_posts()
    {
        using var world = new World();
        world.Models = new FakeModels(new JsonObject { ["status"] = "current" });

        await world.Send("GET", "/api/models/status");
        Assert.Empty(world.WaitStartupCalls);
        Assert.Equal(0, world.SyncAccountsCalls);

        await world.Send("POST", "/api/models/roles", """{"id":"fixture","roles":{"worker":true}}""");
        await world.Send("POST", "/api/models/roles/many", """{"ids":["fixture"],"roles":{"worker":true}}""");
        await world.Send("POST", "/api/models/quota-limit", """{"id":"fixture","none":true}""");
        await world.Send("POST", "/api/supervisor/settings", """{"name":"Ada"}""");

        Assert.Equal(4, world.WaitStartupCalls.Count);
        Assert.All(world.WaitStartupCalls, call => Assert.Equal((true, false), call));
        Assert.Equal(4, world.SyncAccountsCalls);
    }

    sealed class FakeModels(JsonObject body) : ProviderModels.IProviderModelsInstance
    {
        public List<bool> RefreshForceCalls { get; } = [];
        public JsonObject Snapshot() => (JsonObject)body.DeepClone();
        public Task<JsonObject> RefreshAsync(bool force = false, string? providerId = null)
        {
            RefreshForceCalls.Add(force);
            return Task.FromResult(Snapshot());
        }
        public Task InvalidateAsync(string providerId) => Task.CompletedTask;
        public void ObserveScope(string? providerId = null) { }
    }

    sealed class World : IEngineServices, IDisposable
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        readonly AsyncLocal<int> _depth = new();
        public string Dir { get; }
        public Orchestrator Orchestrator { get; }
        public string DataFolder => Dir;
        public string PlanFile { get; }
        public string AttemptsFolder { get; }
        public Func<string> Now { get; } = () => "2026-01-01T00:00:00.000Z";
        public ProviderModels.IProviderModelsInstance? ProviderModels => Models;
        public FakeModels? Models { get; set; }
        public IReadOnlyList<StatusPageRecord>? Pages { get; set; }
        public int StatusCalls { get; private set; }
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? PhoneFetch { get; set; }
        public JsonObject? PhoneAlert { get; set; }
        public PrCommand? Pull { get; set; }
        public JsonArray? CustomLiveModels { get; set; }
        public List<(bool WaitModels, bool WaitLegacy)> WaitStartupCalls { get; } = [];
        public int SyncAccountsCalls { get; private set; }
        public List<string> AddedAccountProviders { get; } = [];
        public List<JsonObject> AddedConnections { get; } = [];
        public int ConnectionInWriteQueueCalls { get; private set; }
        public string? ConnectionError { get; set; }

        public JsonArray LiveModels => CustomLiveModels ?? Orchestrator.ModelCatalog;

        public Task WaitStartupAsync(bool waitModels, bool waitLegacy, CancellationToken ct = default)
        {
            WaitStartupCalls.Add((waitModels, waitLegacy));
            return Task.CompletedTask;
        }

        public Task SyncAccountsAsync(CancellationToken ct = default)
        {
            SyncAccountsCalls++;
            return Task.CompletedTask;
        }

        public Task<JsonObject> AddAccountAsync(string providerId, CancellationToken ct = default)
        {
            AddedAccountProviders.Add(providerId);
            return Task.FromResult(new JsonObject
            {
                ["providerId"] = providerId + "@acc-2",
                ["folder"] = Path.Combine(Dir, "accounts", "acc-2"),
                ["signInCommand"] = "CODEX_HOME='...' codex login"
            });
        }

        public Task<JsonObject> AddConnectionAsync(JsonObject input, CancellationToken ct = default)
        {
            if (_depth.Value > 0) ConnectionInWriteQueueCalls++;
            if (ConnectionError is not null) throw new InvalidOperationException(ConnectionError);
            var clone = (JsonObject)input.DeepClone();
            AddedConnections.Add(clone);
            return Task.FromResult(clone);
        }

        public World()
        {
            Dir = Path.Combine(Path.GetTempPath(), "planwharf-team-routes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            PlanFile = Path.Combine(Dir, "plan.json");
            AttemptsFolder = Path.Combine(Dir, ".attempts-plan");
            Directory.CreateDirectory(AttemptsFolder);
            Orchestrator = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Dir,
                Phase2 = true,
                SessionId = "session-team",
                Now = Now,
                ReadPlan = _ => Task.FromResult(Plan()),
                Attempts = AttemptEngine.Create(AttemptsFolder),
                Models = new JsonArray(new JsonObject
                {
                    ["id"] = "fixture",
                    ["provider"] = "codex",
                    ["providerId"] = "codex",
                    ["plan"] = "codex",
                    ["cli"] = "gpt-6-luna",
                    ["label"] = "Fixture",
                    ["enabled"] = true,
                    ["available"] = true,
                    ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true, ["verifier"] = true, ["reviewer"] = true }
                }),
                Providers = new JsonArray(new JsonObject { ["id"] = "codex", ["label"] = "Codex", ["adapter"] = "codex", ["enabled"] = true }),
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0 },
                SpawnWorker = _ => new JsonObject { ["pid"] = 1 },
                IsProcessAlive = _ => false,
                KillWorker = _ => true
            });
            Orchestrator.Store["orchestratorId"] = "fixture";
        }

        public NotebookPlan Plan() => new(
        [
            new NotebookProject("alpha", "Alpha", Dir, Revisions: [new NotebookRevision("Build it", Id: "1")])
        ]);

        public void WriteNotebook()
        {
            var project = new JsonObject
            {
                ["schema"] = 1,
                ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["folder"] = Dir },
                ["revisions"] = new JsonArray(new JsonObject
                {
                    ["id"] = 1, ["mode"] = "manual", ["title"] = "Build it", ["createdAt"] = Now(),
                    ["direction"] = "Build it", ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                }),
                ["tasks"] = new JsonArray()
            };
            File.WriteAllText(PlanFile, new JsonObject { ["schema"] = 2, ["projects"] = new JsonArray(project) }.ToJsonString());
        }

        public Task<EngineReply> Send(string method, string path, string? body = null)
        {
            var previousHome = EngineRoutes.SkillsHome.Value;
            var previousPages = EngineRoutes.StatusPages.Value;
            var previousFetch = EngineRoutes.PhoneFetch.Value;
            var previousAlert = EngineRoutes.PhoneAlertStandIn.Value;
            var previousPull = EngineRoutes.PullCommand.Value;
            EngineRoutes.SkillsHome.Value = Dir;
            EngineRoutes.StatusPages.Value = Pages is null ? null : _ =>
            {
                StatusCalls++;
                return Task.FromResult(Pages);
            };
            EngineRoutes.PhoneFetch.Value = PhoneFetch;
            EngineRoutes.PhoneAlertStandIn.Value = PhoneAlert;
            EngineRoutes.PullCommand.Value = Pull;
            return Dispatch();

            async Task<EngineReply> Dispatch()
            {
                try { return await EngineRoutes.DispatchAsync(new EngineRequest(method, path, body), this); }
                finally
                {
                    EngineRoutes.SkillsHome.Value = previousHome;
                    EngineRoutes.StatusPages.Value = previousPages;
                    EngineRoutes.PhoneFetch.Value = previousFetch;
                    EngineRoutes.PhoneAlertStandIn.Value = previousAlert;
                    EngineRoutes.PullCommand.Value = previousPull;
                }
            }
        }

        public async Task<T> InWriteQueueAsync<T>(Func<Task<T>> work, CancellationToken ct = default)
        {
            if (_depth.Value > 0) return await work().ConfigureAwait(false);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            _depth.Value = 1;
            try { return await work().ConfigureAwait(false); }
            finally { _depth.Value = 0; _gate.Release(); }
        }

        public EngineReply NotPorted(string method, string path)
            => new(501, "{\"error\":\"Not ported yet: " + method + " " + path + "\"}");

        public void Dispose()
        {
            _gate.Dispose();
            try { Directory.Delete(Dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
