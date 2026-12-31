using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

// Owner, 31 December 2026: which models worked most, how much the ones on this computer did, how often each was replaced.
public sealed class ModelRankingTests
{
    static JsonObject Call(string role, string provider, string model, string at, double ms = 60000, string? step = null, string? id = null) => new()
    {
        ["role"] = role, ["provider"] = provider, ["model"] = model, ["modelId"] = id ?? model, ["startTime"] = "2026-12-" + at + ":00Z", ["durationMs"] = ms, ["subTaskId"] = step
    };
    static JsonObject Event(string type, string at, string? from = null, string? to = null, string? step = null, string summary = "") => new()
    {
        ["type"] = type, ["createdAt"] = "2026-12-" + at + ":00Z", ["summary"] = summary, ["reference"] = new JsonObject { ["fromModelId"] = from, ["modelId"] = to, ["subTaskId"] = step }
    };
    static readonly JsonObject[] Catalog =
    [
        new() { ["id"] = "opus", ["providerId"] = "claude", ["cli"] = "opus", ["label"] = "Opus" },
        new() { ["id"] = "sol", ["providerId"] = "codex", ["cli"] = "sol", ["label"] = "Sol" },
        new() { ["id"] = "luna", ["providerId"] = "codex", ["cli"] = "luna", ["label"] = "Luna" }
    ];
    static string Lines(JsonNode? rows) => string.Join("; ", rows!.AsArray().Select(row => $"{row!["company"]} {row["model"]} {row["calls"]}={row["lead"]}+{row["crew"]} replaced {row["replaced"]}"));

    [Fact]
    public void The_most_used_come_first_with_accounts_and_the_two_local_programs_together()
    {
        var ranking = ModelRanking.Build(
        [
            Call("orchestrator", "codex", "sol", "02T10:00"), Call("worker", "claude", "opus", "01T10:00", 120000, "a"),
            Call("worker", "claude@two", "opus", "03T10:00", 60000, "b", "opus@two"), Call("supervisor", "claude", "opus", "04T10:00"),
            Call("worker", "local", "qwen4", "05T10:00", 1000, "c"), Call("worker", "ollama", "planwharf-qwen3.5:9b", "06T10:00", 2000, "d"),
            new JsonObject { ["role"] = "worker" }
        ], null, Catalog);
        Assert.Equal("claude opus 3=1+2 replaced 0; codex sol 1=1+0 replaced 0; ollama qwen3.5:9b 1=0+1 replaced 0; ollama qwen4 1=0+1 replaced 0", Lines(ranking["models"]));
        Assert.Equal("claude  3=1+2 replaced 0; ollama  2=0+2 replaced 0; codex  1=1+0 replaced 0", Lines(ranking["companies"]));
        Assert.Equal(6, (int)ranking["calls"]!);
        Assert.Equal(303000, (double)ranking["durationMs"]!);
        Assert.StartsWith("2026-12-01T10:00:00", (string?)ranking["since"]);
    }

    [Fact]
    public void Each_replacement_counts_once_for_the_model_that_was_replaced()
    {
        var ranking = ModelRanking.Build(
        [
            Call("worker", "claude", "opus", "01T10:00", step: "a"), Call("worker", "claude", "opus", "01T11:00", step: "a"), Call("worker", "codex", "sol", "01T12:00", step: "a"),
            Call("worker", "claude", "opus", "01T10:00", step: "other")
        ],
        new JsonArray(
            Event("MODEL_REFUSAL_FALLBACK", "01T11:30", "opus", "sol", "a"), Event("MODEL_USAGE_FALLBACK", "01T11:59", "opus", "sol", "a"),
            // Out of quota before it began: no call shows it.
            Event("MODEL_USAGE_FALLBACK", "01T09:59", "luna", "opus", "other")), Catalog);
        Assert.Equal("claude opus 3=0+3 replaced 1; codex sol 1=0+1 replaced 0; codex luna 0=0+0 replaced 1", Lines(ranking["models"]));
        Assert.Equal(2, (int)ranking["replaced"]!);
    }

    [Fact]
    public void A_change_of_lead_counts_once_although_every_project_notes_it()
    {
        const string text = "Planwharf switched the lead: Opus → Sol. Why: Opus is out of quota.";
        var ranking = ModelRanking.Build([Call("orchestrator", "claude", "opus", "01T10:00")], new JsonArray(
            Event("NOTE", "01T10:01", summary: text), Event("LEAD_SWITCHED", "01T10:01", summary: text), Event("NOTE", "01T10:01", summary: text),
            Event("NOTE", "02T10:01", summary: text), Event("NOTE", "02T10:02", summary: "Opus → Sol")), Catalog);
        Assert.Equal("claude opus 1=1+0 replaced 2", Lines(ranking["models"]));
    }
}
