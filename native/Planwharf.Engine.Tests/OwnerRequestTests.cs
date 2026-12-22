using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

// Owner, 22 December 2026: asked for spese.py, the lead's goal said only "the program and the requested tests", and the
// crew built another program. The crew and the lead that judges the work now get the owner's own words.
public sealed class OwnerRequestTests
{
    const string Goal = "Creare prova-qwen con il programma, il CSV di esempio e i test richiesti.";
    const string Request = "Crea spese.py: legge data, categoria, importo e stampa il totale per categoria.";

    static JsonObject Ask(string question, string answer, string project = "a", string chat = "c1") => new()
    {
        ["projectId"] = project, ["question"] = question, ["answer"] = answer, ["chatSessionId"] = chat
    };

    static JsonArray Goals(params string[] goals) => new(goals.Select(goal => (JsonNode?)new JsonObject { ["direction"] = goal }).ToArray());

    [Fact]
    public void The_messages_behind_the_goal_and_the_agreed_plan_are_kept_in_order()
    {
        var asks = new JsonArray(
            Ask("Quanto manca?", "Poco."),
            Ask("Accetta anche la virgola", "Va bene: Build e Verifica.\nSuggested next goal: " + Goal),
            Ask(Request, "Ecco il piano.\nSuggested next goal: Creare spese.py."),
            Ask("Un altro progetto", "Suggested next goal: " + Goal, project: "b"),
            Ask("Un lavoro di ieri", "Suggested next goal: Lavoro di ieri"));
        var text = OwnerRequest.For(asks, "a", Goals("Lavoro di ieri", Goal));
        Assert.True(text.IndexOf(Request, StringComparison.Ordinal) is > 0 and var first && first < text.IndexOf("Accetta anche la virgola", StringComparison.Ordinal));
        Assert.Contains("Va bene: Build e Verifica.", text);
        foreach (var other in new[] { "Quanto manca?", "Un altro progetto", "Un lavoro di ieri", "Suggested next goal" }) Assert.DoesNotContain(other, text);
    }

    [Fact]
    public void A_goal_that_does_not_come_from_the_chat_adds_nothing()
    {
        var asks = new JsonArray(Ask(Request, "Suggested next goal: " + Goal));
        Assert.Equal("", OwnerRequest.For(asks, "a", Goals("Written by hand")));
        Assert.Equal("", OwnerRequest.For(asks, "a", Goals()));
        Assert.Equal("", OwnerRequest.For(null, "a", Goals(Goal)));
    }

    [Fact]
    public void The_lead_judges_and_splits_the_work_with_the_request()
    {
        var options = new JsonObject { ["name"] = "A", ["goal"] = Goal, ["asked"] = "ASKED " + Request, ["results"] = new JsonArray(), ["said"] = "said before" };
        Assert.Contains(Request, Autonomy.EvaluationPrompt(options));
        Assert.Contains("does something else is not done", Autonomy.EvaluationPrompt(options));
        Assert.Contains(Request, Autonomy.ContinuePrompt(options));
        Assert.Contains(Request, Autonomy.SplitPrompt(options));
    }

    [Fact]
    public void Every_worker_launched_by_the_engine_receives_the_request()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-asked-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var launched = new List<JsonObject>();
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Phase2 = true, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(new JsonObject
                {
                    ["id"] = "fixture", ["provider"] = "codex", ["cli"] = "gpt-6-luna", ["label"] = "Fixture", ["enabled"] = true, ["available"] = true,
                    ["cost"] = 1, ["limit"] = 100, ["remaining"] = 100, ["workerEligible"] = true, ["roles"] = new JsonObject { ["worker"] = true }
                }),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision(Goal, Id: "1")])])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => true, KillWorker = _ => false,
                SpawnWorker = request => { launched.Add((JsonObject)request.DeepClone()); return new JsonObject { ["pid"] = 4242 }; },
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() }
            });
            root.Store["asks"] = new JsonArray(Ask(Request, "Suggested next goal: " + Goal));
            var item = new JsonObject
            {
                ["project"] = new JsonObject { ["id"] = "a", ["name"] = "A", ["folder"] = dir },
                ["revisions"] = new JsonArray(new JsonObject { ["id"] = 1, ["direction"] = Goal })
            };
            var job = new JsonObject { ["id"] = "job", ["title"] = "Job", ["detail"] = "Goal: " + Goal, ["revision_id"] = 1, ["kind"] = "implementation", ["executionVersion"] = 2 };
            var parts = new[] { new JsonObject { ["slice"] = "Build", ["modelId"] = "fixture" } };
            var mega = root.Bridge.Propose(item, job, parts);
            root.Bridge.Approve("a", mega["id"]!.GetValue<string>());
            root.Bridge.Advance(item, job, parts);
            Assert.Contains(Request, Assert.Single(launched)["job"]!["detail"]!.GetValue<string>());
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
