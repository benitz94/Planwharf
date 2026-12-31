using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class SlowTurnTests
{
    [Fact]
    public void The_diary_names_the_work_that_kept_everything_else_waiting()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-slow-turn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var lines = new ConcurrentQueue<string>();
        var previous = Diary.Write;
        Diary.Write = lines.Enqueue;
        try
        {
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([]))
            });
            orchestra.ReadTogether(null, () => 1);
            Assert.DoesNotContain(lines, line => line.StartsWith("slow turn: ReadTogether", StringComparison.Ordinal));
            // The roster asked inside the turn is part of the same turn: one line, with the name of who took it.
            orchestra.ReadTogether(null, () => { Thread.Sleep(2100); return orchestra.Roster().Count; });
            Assert.Single(lines, line => line.StartsWith("slow turn: ReadTogether held it ", StringComparison.Ordinal));
        }
        finally { Diary.Write = previous; Directory.Delete(dir, true); }
    }

    [Fact]
    public void Every_model_keeps_the_policy_of_its_own_company()
    {
        static JsonObject Model(string id, string company, int least) => new()
        {
            ["id"] = id, ["provider"] = company, ["cli"] = id, ["enabled"] = true, ["available"] = true,
            ["policy"] = new JsonObject { ["minRemainingPercent"] = least }
        };
        var roster = OrchestratorTeamModels.BuildRoster(new TeamRosterContext
        {
            Models = new JsonArray(Model("a1", "codex", 10), Model("b1", "grok", 5), Model("a2", "codex", 30), Model("b2", "grok", 7)),
            Store = new JsonObject(),
            ProviderDefinitions = new JsonArray(new JsonObject { ["id"] = "codex" }, new JsonObject { ["id"] = "grok" }),
            PlansLive = new JsonArray(),
            Now = () => "2026-12-23T12:00:00Z"
        });
        Assert.Equal([30d, 7d, 30d, 7d], roster.Select(model => model!["policy"]!["minRemainingPercent"]!.GetValue<double>()));
        roster[0]!["policy"]!["minRemainingPercent"] = 99;
        Assert.Equal(30d, roster[2]!["policy"]!["minRemainingPercent"]!.GetValue<double>());
    }

    [Fact]
    public void The_team_is_read_for_a_lead_name_only_when_the_project_has_its_own_lead()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-lead-name-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([]))
            });
            orchestra.Store["projectTeams"] = new JsonObject { ["alpha"] = new JsonObject { ["orchestratorId"] = "own" } };
            var read = 0;
            IReadOnlyList<JsonObject> Team() { read++; return [new JsonObject { ["id"] = "own", ["label"] = "Own lead" }]; }
            Assert.Equal("Shared lead", orchestra.ProjectLeadLabel("beta", new JsonObject { ["id"] = "shared", ["label"] = "Shared lead" }, Team));
            Assert.Equal(0, read);
            Assert.Equal("Own lead", orchestra.ProjectLeadLabel("alpha", null, Team));
            Assert.Equal(1, read);
        }
        finally { Directory.Delete(dir, true); }
    }
}
