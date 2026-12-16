using System.Text.Json.Nodes;

namespace Planwharf.Native.Tests;

// Isolated snapshots for the four chat cards in job 78d. These deliberately use the
// same public snapshot boundary as the existing SampleState tests and never connect
// a window to an engine or a personal project.
internal static class ChatSectionFixtures
{
    public const int Width = 1360;
    public const int Height = 1100;

    public static JsonNode Welcome() => JsonNode.Parse("""
        {
          "mode": "plan",
          "models": [
            { "id": "grok", "label": "Grok 4.7", "enabled": true, "roles": { "orchestrator": true } },
            { "id": "opus", "label": "Opus 5.5", "enabled": true, "roles": { "worker": true } }
          ],
          "projects": [],
          "asks": [],
          "execution": { "timeline": [] }
        }
        """)!;

    public static JsonNode Start()
    {
        var state = SampleState.Working();
        var project = state["projects"]![0]!.AsObject();
        project.Remove("megaTask");
        project.Remove("subTasks");
        project.Remove("results");
        project.Remove("dispatch");
        project["status"] = "idle";
        project["label"] = "Ready";
        project["goal"] = "";
        project["chatMode"] = "plan";
        project["folder"] = Path.Combine(Path.GetTempPath(), "sample-weather");
        state.AsObject().Remove("supervisor");
        state["asks"] = new JsonArray();
        state["execution"] = new JsonObject { ["timeline"] = new JsonArray() };
        state["autonomy"] = new JsonObject { ["weather"] = new JsonObject { ["enabled"] = false } };
        return state;
    }

    public static JsonNode Work()
    {
        var state = SampleState.Finished();
        var project = state["projects"]![0]!.AsObject();
        state["orchestratorId"] = "grok";
        state["models"]![0]!["roles"] = new JsonObject { ["orchestrator"] = true };
        state["models"]![1]!["roles"] = new JsonObject { ["worker"] = true };
        state["models"]![2]!["roles"] = new JsonObject { ["verifier"] = true };
        project["folder"] = Path.Combine(Path.GetTempPath(), "sample-weather");
        project["plain"] = new JsonObject { ["summary"] = "Built the 7-day forecast page and charts." };
        state["asks"] = new JsonArray();
        state["execution"] = new JsonObject { ["timeline"] = new JsonArray() };
        return state;
    }

    public static JsonNode ThreadDecision()
    {
        var state = Work();
        var project = state["projects"]![0]!.AsObject();
        project["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        project["megaTask"]!["title"] = "Add a 7-day forecast page with charts and tests.";
        project["openDecisions"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "decision-78d",
                ["text"] = "Should the forecast page show temperatures in Celsius by default?",
                ["suggestion"] = "Yes, keep the existing metric default."
            }
        };
        return state;
    }

    public static JsonNode Repository()
    {
        return JsonNode.Parse("""
            {
              "local": {
                "exists": true,
                "git": true,
                "branch": "main",
                "changes": []
              }
            }
            """)!;
    }
}
