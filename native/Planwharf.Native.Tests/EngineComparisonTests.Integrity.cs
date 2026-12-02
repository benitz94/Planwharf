using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed partial class EngineComparisonTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(100)]
    public async Task Quota_comparisons_keep_exact_provider_percentages(int remaining)
    {
        var quota = ComparisonFixture.Quota();
        quota[2]!["leftPct"] = remaining;
        File.WriteAllText(Path.Combine(FixtureApp, "quota.json"), quota.ToJsonString());
        var pair = await StartScreenPair("quota-" + remaining);
        var (reply, _) = await pair.Call("GET", "/api/orchestrator?x=1&team=alpha");
        var plans = JsonNode.Parse(reply.Body)!["plans"]!.AsArray();
        Assert.Equal(remaining, plans.OfType<JsonObject>().Single(plan => plan["id"]!.GetValue<string>() == "Gemini")["leftPct"]!.GetValue<int>());
    }

    static void CheckIdentities(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            var ids = array.OfType<JsonObject>().Select(row => row["id"]?.ToJsonString()).Where(id => id is not null).ToArray();
            Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
            foreach (var child in array) CheckIdentities(child);
        }
        if (node is not JsonObject obj) return;
        if (obj["megaTasks"] is JsonArray megas && obj["subTasks"] is JsonArray subs)
        {
            var megaIds = megas.Select(row => row!["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            var subIds = subs.Select(row => row!["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (var sub in subs.OfType<JsonObject>())
            {
                Assert.Contains(sub["megaTaskId"]!.GetValue<string>(), megaIds);
                foreach (var dependency in sub["dependencies"] as JsonArray ?? [])
                    Assert.Contains(dependency!.GetValue<string>(), subIds);
            }
            foreach (var result in (obj["results"] as JsonArray ?? []).OfType<JsonObject>())
            {
                Assert.Contains(result["megaTaskId"]!.GetValue<string>(), megaIds);
                Assert.Contains(result["subTaskId"]!.GetValue<string>(), subIds);
            }
        }
        foreach (var pair in obj) CheckIdentities(pair.Value);
    }

    [Fact]
    public void Comparison_helpers_reject_duplicate_and_dangling_ids_before_normalization()
    {
        Assert.ThrowsAny<Exception>(() => CheckIdentities(JsonNode.Parse("""[{"id":"a"},{"id":"a"}]""")));
        Assert.ThrowsAny<Exception>(() => CheckIdentities(JsonNode.Parse("""
            {"megaTasks":[{"id":"MT-1"}],"subTasks":[{"id":"ST-1","megaTaskId":"missing"}]}
            """)));
        Assert.ThrowsAny<Exception>(() => CheckIdentities(JsonNode.Parse("""
            {"megaTasks":[{"id":"MT-1"}],"subTasks":[{"id":"ST-1","megaTaskId":"MT-1","dependencies":["missing"]}]}
            """)));
    }

    [Fact]
    public void Raw_comparison_keeps_roster_settings_order_missing_fields_and_formatting()
    {
        const string raw = "{\n  \"exportedAt\": \"2026-12-01T00:00:00.000Z\",\n  \"enabled\": {\"luna\": true},\n  \"quota\": 49\n}\n";
        var normalized = new SideNormalizer().NormalizeRaw(raw);
        Assert.Contains("<TS>", normalized);
        Assert.EndsWith("\n", normalized);
        Assert.Equal("http://127.0.0.1:11434/v1", new SideNormalizer().NormalizeRaw("http://127.0.0.1:11434/v1"));
        foreach (var changed in new[]
        {
            raw.Replace("49", "50"), raw.Replace("true", "false"), raw.Replace("\n", ""),
            raw.Replace("  \"enabled\": {\"luna\": true},\n", ""), raw.Replace("luna", "other-model")
        }) Assert.NotEqual(normalized, new SideNormalizer().NormalizeRaw(changed));
    }
}
