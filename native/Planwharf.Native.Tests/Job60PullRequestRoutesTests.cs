using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class Job60PullRequestRoutesTests
{
    [Fact]
    public async Task Post_fix_reports_acceptance_without_claiming_background_completion()
    {
        using var world = new World();
        var reply = await EngineRoutes.DispatchAsync(new EngineRequest("POST", "/api/prs/fix", "{\"projectId\":\"alpha\",\"number\":12}"), world);

        Assert.Equal(200, reply.StatusCode);
        var payload = JsonNode.Parse(reply.Body)!.AsObject();
        Assert.True(payload["ok"]!.GetValue<bool>());
        Assert.True(payload["started"]!.GetValue<bool>());
        Assert.Null(payload["fixStatus"]);
        Assert.Single(world.Orchestrator.PullRequestContext("alpha")["fixing"]!.AsArray());
        world.AllowBackgroundCompletion.TrySetResult();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && world.Orchestrator.PullRequestContext("alpha")["fixing"] is JsonArray { Count: > 0 })
            await Task.Delay(20);
        Assert.Empty(world.Orchestrator.PullRequestContext("alpha")["fixing"]!.AsArray());
    }

    [Fact]
    public async Task Get_prs_maps_the_persisted_publication_outcome_through_the_real_route()
    {
        using var world = new World();
        EngineRoutes.PullCommand.Value = world.Pull;
        try
        {
            var reply = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/prs?projectId=alpha", null), world);
            Assert.Equal(200, reply.StatusCode);
            var payload = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.True(payload["ok"]!.GetValue<bool>());
            var row = Assert.IsType<JsonObject>(Assert.Single(payload["items"]!.AsArray()));
            Assert.Equal("published", row["fixStatus"]!.GetValue<string>());
            Assert.True(row["fixed"]!.GetValue<bool>());
            Assert.Equal("Published commit abc123 to topic/fix.", row["fixText"]!.GetValue<string>());
        }
        finally { EngineRoutes.PullCommand.Value = null; }
    }

    sealed class World : IEngineServices, IDisposable
    {
        public string DataFolder { get; }
        public string PlanFile { get; }
        public string AttemptsFolder { get; }
        public string ProjectFolder { get; }
        public Func<string> Now { get; } = () => "2026-12-10T12:00:00.000Z";
        public Orchestrator Orchestrator { get; }
        public ProviderModels.IProviderModelsInstance? ProviderModels => null;
        public TaskCompletionSource AllowBackgroundCompletion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public World()
        {
            DataFolder = Path.Combine(Path.GetTempPath(), "planwharf-pr-route-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataFolder);
            PlanFile = Path.Combine(DataFolder, "plan.json");
            AttemptsFolder = Path.Combine(DataFolder, ".attempts-plan");
            Directory.CreateDirectory(AttemptsFolder);
            ProjectFolder = Path.Combine(DataFolder, "project");
            Directory.CreateDirectory(ProjectFolder);
            File.WriteAllText(PlanFile, new JsonObject
            {
                ["schema"] = 2,
                ["projects"] = new JsonArray(new JsonObject
                {
                    ["schema"] = 1,
                    ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["folder"] = ProjectFolder },
                    ["revisions"] = new JsonArray(new JsonObject
                    {
                        ["id"] = 1, ["mode"] = "manual", ["title"] = "Repair",
                        ["createdAt"] = Now(), ["direction"] = "Repair the fixture",
                        ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                    }),
                    ["tasks"] = new JsonArray()
                })
            }.ToJsonString());
            Assert.True(Plan.Validate(NotebookFile.ReadPlan(PlanFile)));
            var options = new OrchestratorOptions
            {
                Dir = DataFolder,
                Attempts = AttemptEngine.Create(AttemptsFolder),
                Now = Now,
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", ProjectFolder)])),
                SpawnWorker = _ => new JsonObject { ["pid"] = 123 },
                RunCommand = async (_, _, _) =>
                {
                    await AllowBackgroundCompletion.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    return new JsonObject { ["status"] = 1, ["stderr"] = "controlled failure" };
                }
            };
            Orchestrator = Orchestrator.Create(options);
            Orchestrator.Store["pullRequestFixes"] = new JsonArray(new JsonObject
            {
                ["projectId"] = "alpha", ["number"] = 12, ["result"] = "published",
                ["text"] = "Published commit abc123 to topic/fix."
            });
            Orchestrator.Persist();
            Orchestrator = Orchestrator.Create(options);
        }

        public Task<T> InWriteQueueAsync<T>(Func<Task<T>> work, CancellationToken ct = default) => work();
        public EngineReply NotPorted(string method, string path) => new(501, "{}");

        public Task<PrCommandResult> Pull(string folder, string command, string[] arguments)
        {
            if (arguments[0] == "run") return Task.FromResult(new PrCommandResult(0, "[]"));
            var state = arguments[Array.IndexOf(arguments, "--state") + 1];
            var prs = state == "open" ? new JsonArray(new JsonObject
            {
                ["number"] = 12, ["title"] = "Repair", ["headRefName"] = "topic/fix", ["state"] = "OPEN",
                ["statusCheckRollup"] = new JsonArray(), ["author"] = new JsonObject { ["login"] = "owner" }
            }) : new JsonArray();
            return Task.FromResult(new PrCommandResult(0, prs.ToJsonString()));
        }

        public void Dispose()
        {
            AllowBackgroundCompletion.TrySetResult();
            try { Directory.Delete(DataFolder, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
