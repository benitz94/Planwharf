using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class OrchestratorPullRequestsTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    sealed class Harness : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "planwharf-pr-" + Guid.NewGuid().ToString("N"));
        public string ProjectFolder { get; }
        public Orchestrator Orchestra { get; }

        public Harness()
        {
            ProjectFolder = Path.Combine(Dir, "project");
            Directory.CreateDirectory(ProjectFolder);
            Orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Dir,
                SessionId = "session-pr",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("alpha", "Alpha", ProjectFolder, "owner/repo")
                ])),
                Attempts = AttemptEngine.Create(Path.Combine(Dir, "attempts")),
                Models = new JsonArray(new JsonObject
                {
                    ["id"] = "builder", ["label"] = "Builder", ["provider"] = "codex", ["cli"] = "gpt-builder",
                    ["enabled"] = true, ["available"] = true, ["providerCatalog"] = true, ["kind"] = "premium",
                    ["roles"] = new JsonObject { ["worker"] = true, ["verifier"] = true, ["orchestrator"] = true },
                    ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true, ["canInspectFilesystem"] = true }
                })
            });
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); } catch { }
        }
    }

    [Fact]
    public void RememberPullRequest_attaches_to_the_current_work_and_survives_reload()
    {
        using var world = new Harness();
        var mega = new JsonObject
        {
            ["id"] = "mega-1", ["projectId"] = "alpha", ["title"] = "Current goal",
            ["createdAt"] = "2026-01-01T00:00:00.000Z"
        };
        ((JsonArray)world.Orchestra.Store["execution"]!["megaTasks"]!).Add(mega);

        var result = world.Orchestra.RememberPullRequest("alpha", 13, "https://github.com/owner/repo/pull/13");

        Assert.True(result["ok"]?.GetValue<bool>());
        Assert.Equal(13, mega["pullRequest"]?.GetValue<int>());
        Assert.Equal("https://github.com/owner/repo/pull/13", Text(mega["pullRequestUrl"]));
        world.Orchestra.Persist();

        using var reloaded = new Harness();
        var reloadedOrchestra = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = world.Dir,
            SessionId = "session-pr",
            Now = () => "2026-01-01T00:00:00.000Z",
            ReadPlan = _ => Task.FromResult(new NotebookPlan([
                new NotebookProject("alpha", "Alpha", world.ProjectFolder, "owner/repo")
            ])),
            Attempts = AttemptEngine.Create(Path.Combine(world.Dir, "attempts-reload")),
            Models = new JsonArray(new JsonObject { ["id"] = "builder", ["enabled"] = true, ["available"] = true })
        });

        var context = reloadedOrchestra.PullRequestContext("alpha");
        Assert.Equal(13, context["works"]![0]!["number"]?.GetValue<int>());
        Assert.Equal("Current goal", Text(context["works"]![0]!["goal"]));
    }
}
