using System.Net;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed partial class CSharpEngineConnectionTests
{
    [Theory]
    [InlineData(401, "wrong_token")]
    [InlineData(409, "conflict")]
    [InlineData(200, "no_message")]
    public async Task Phone_setup_reads_background_failures_and_checks_the_same_listener(int status, string expected)
    {
        var app = CreateAppRoot(new JsonObject { ["schema"] = 3, ["providers"] = new JsonArray() });
        var data = Directory.CreateDirectory(Path.Combine(_root, "phone-setup-data")).FullName;
        File.WriteAllText(Path.Combine(data, "plan.json"), """{"schema":2,"projects":[]}""");
        var polls = 0;
        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = app, RefreshModelsOverride = false, MonitorIntervalMs = 0,
            FetchPlansOverride = _ => Task.FromResult(new JsonArray()),
            PhoneFetchOverride = (_, _) =>
            {
                polls++;
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
                {
                    Content = new StringContent(status == 200 ? """{"ok":true,"result":[]}""" : """{"ok":false,"description":"synthetic-token secret"}""")
                });
            }
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        var api = new PlanwharfApi(engine);
        await api.SetPhoneSettingsAsync(new { telegramToken = "synthetic-token", telegram = new { enabled = true } });
        Assert.Equal("not_checked", (await api.PhonePollStateAsync())["state"]!.GetValue<string>());
        Assert.Equal(0, polls);
        await engine.PhoneNotifier!.PollUpdatesAsync();
        var state = await api.PhonePollStateAsync();
        Assert.Equal(expected, state["state"]!.GetValue<string>());
        Assert.DoesNotContain("synthetic-token", state.ToJsonString());
        Assert.Equal(expected, (await api.CheckPhoneConnectionAsync())!["state"]!.GetValue<string>());
        Assert.Equal(2, polls);
    }

    sealed class PhoneLead : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public readonly List<OrchestratorLeadQuestions.LeadAskInvocation> Calls = [];
        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            Calls.Add(invocation);
            return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse("The crew is ready."));
        }
    }

    [Fact]
    public async Task Telegram_poll_routes_questions_through_the_native_project_lead_without_local_http()
    {
        var app = CreateAppRoot(JsonNode.Parse("""
            {"schema":3,"providers":[{"id":"codex","adapter":"codex","enabled":true,
              "models":[{"id":"phone-lead","cli":"gpt-6.1-sol","label":"Phone lead","enabled":true}]}]}
            """)!.AsObject());
        var data = Directory.CreateDirectory(Path.Combine(_root, "phone-data")).FullName;
        File.WriteAllText(Path.Combine(data, "plan.json"), new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(CreateProjectJson("alpha", "Alpha", new JsonArray()))
        }.ToJsonString());
        var lead = new PhoneLead();
        var sent = new List<string>();
        var polls = 0;
        var spawned = 0;
        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = app, RefreshModelsOverride = false, MonitorIntervalMs = 0,
            AskModelOverride = lead,
            SpawnWorkerOverride = _ => { spawned++; return new JsonObject(); },
            FetchPlansOverride = _ => Task.FromResult(new JsonArray()),
            PhoneFetchOverride = async (req, ct) =>
            {
                Assert.Equal("api.telegram.org", req.RequestUri!.Host);
                var response = "{\"ok\":true,\"result\":{}}";
                if (req.RequestUri.AbsolutePath.EndsWith("/getUpdates", StringComparison.Ordinal))
                {
                    polls++;
                    response = "{\"ok\":true,\"result\":[{\"update_id\":10,\"message\":{\"chat\":{\"id\":\"owner\"},\"text\":\"How is Alpha?\"}}]}";
                }
                else
                {
                    Assert.EndsWith("/sendMessage", req.RequestUri.AbsolutePath);
                    sent.Add(JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!["text"]!.GetValue<string>());
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
            }
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        engine.Orchestrator.Store["orchestratorId"] = "phone-lead";
        engine.Orchestrator.EnsureTeam("alpha");
        engine.Orchestrator.Persist();
        Phone.SavePhoneSettings(engine.AttemptsFolder, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner" }
        }, newToken: "synthetic-token");
        await engine.PhoneNotifier!.PollUpdatesAsync();
        Assert.Equal(1, polls);
        Assert.Equal("The crew is ready.", Assert.Single(sent));
        var call = Assert.Single(lead.Calls);
        Assert.Equal("phone-lead", call.Model.Data["id"]!.GetValue<string>());
        Assert.Equal("gpt-6.1-sol", call.Model.Data["cli"]!.GetValue<string>());
        Assert.Equal("alpha", call.ProjectId);
        Assert.Equal("idle", call.State["project"]!["status"]!.GetValue<string>());
        Assert.Equal(0, spawned);
        Assert.False(File.Exists(Path.Combine(engine.AttemptsFolder, "phone-chat-memory.json")));
        Assert.Equal(11, Phone.LoadPhoneSettings(engine.AttemptsFolder)["telegram"]!["updateOffset"]!.GetValue<double>());
    }
}
