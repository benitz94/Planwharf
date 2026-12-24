using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Tests;

// A sample of the server's state: one project with a chat and finished work, one idle project.
static class SampleState
{
    // Recorded identities belong to these results, independently of current assignments.
    public static JsonNode CrewConversation()
    {
        var state = Finished();
        state["execution"] = JsonNode.Parse("""
        { "megaTasks": [{ "id": "MT-1", "projectId": "weather" }],
          "results": [
            { "resultId": "r1", "megaTaskId": "MT-1", "assignedModelId": "opus", "provider": "claude" },
            { "resultId": "r2", "megaTaskId": "MT-1", "assignedModelId": "astra", "provider": "codex" } ],
          "timeline": [
            { "id": "e1", "projectId": "weather", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-11T15:45:00Z", "summary": "Built forecast", "reference": { "megaTaskId": "MT-1", "resultId": "r1" } },
            { "id": "e2", "projectId": "weather", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-11T15:46:00Z", "summary": "Checked forecast", "reference": { "megaTaskId": "MT-1", "resultId": "r2" } },
            { "id": "e3", "projectId": "weather", "type": "SUBTASK_FAILED", "createdAt": "2026-11-11T15:52:00Z", "summary": "Unattributed activity" } ] }
        """);
        state["asks"]!.AsArray().Add(JsonNode.Parse("""
        { "at": "2026-11-11T15:50:00Z", "projectId": "weather", "orchestratorId": "grok", "question": "How is it going?", "answer": "The forecast is ready." }
        """));
        return state;
    }

    // Open decisions on the sample project: one yes/no, one with a recorded suggestion, and one with no recorded choices.
    public static JsonNode DecisionConversation()
    {
        var state = Finished();
        state["projects"]![0]!["openDecisions"] = JsonNode.Parse("""
        [
          { "id": "dec-yn", "projectId": "weather", "at": "2026-11-11T15:53:00Z", "text": "Replace existing cached forecast records?", "kind": "yes-no", "breaks": true },
          { "id": "dec-sug", "projectId": "weather", "at": "2026-11-11T15:54:00Z", "text": "How long should the forecast cache last?", "suggestion": "15 minutes" },
          { "id": "dec-free", "projectId": "weather", "at": "2026-11-11T15:55:00Z", "text": "Which city should appear first on the home screen?" }
        ]
        """);
        return state;
    }

    // The 80b conversation: the lead asks, crew activity happens, and three open decisions show recorded options
    // with a suggestion and breaks, a suggestion only, and no recorded choices. Timestamps are fixed for deterministic screenshots.
    public static JsonNode DecisionThread()
    {
        var state = CrewConversation();
        state["asks"]!.AsArray().Add(JsonNode.Parse("""
        { "at": "2026-11-11T15:52:30Z", "projectId": "weather", "orchestratorId": "grok", "question": "Is anything blocking the forecast cache?", "answer": "Three decisions need your call before the crew continues." }
        """));
        state["projects"]![0]!["openDecisions"] = JsonNode.Parse("""
        [
          { "id": "dec-options", "projectId": "weather", "at": "2026-11-11T15:53:00Z", "text": "Which unit should the forecast charts use?", "suggestion": "Celsius with Fahrenheit labels", "options": ["Celsius", "Fahrenheit", "Kelvin", "Keep the current project setting"], "breaks": true },
          { "id": "dec-sug", "projectId": "weather", "at": "2026-11-11T15:54:00Z", "text": "How long should the forecast cache last?", "suggestion": "15 minutes" },
          { "id": "dec-free", "projectId": "weather", "at": "2026-11-11T15:55:00Z", "text": "Which city should appear first on the home screen?" }
        ]
        """);
        return state;
    }

    public static JsonNode Finished(string? stopReason = "GOAL_REACHED", bool enabled = true, bool includeCheckOutcomes = true)
    {
        var state = JsonNode.Parse($$"""
    {
      "aiUsage": { "recent": [
        { "megaTaskId": "MT-1", "modelId": "opus", "durationMs": 540000, "tokens": { "input": 182000, "output": 21400, "cachedInput": 140000 } },
        { "megaTaskId": "MT-1", "modelId": "astra", "durationMs": 260000 } ] },
      "mode": "auto",
      "autonomy": { "weather": { "enabled": {{(enabled ? "true" : "false")}}, "stopReason": {{(stopReason == null ? "null" : "\"" + stopReason + "\"")}} } },
      "models": [ { "id": "opus", "label": "Opus 5.5" }, { "id": "astra", "label": "GPT-6 Astra" }, { "id": "grok", "label": "Grok 4.7" } ],
      "execution": { "timeline": [
        { "projectId": "weather", "type": "PLAN_REVISION", "createdAt": "2026-11-11T15:40:30Z", "summary": "Living Plan R2: Goal from the chat" },
        { "projectId": "weather", "type": "MEGATASK_APPROVED", "createdAt": "2026-11-11T15:41:00Z", "summary": "Approved Add a 7-day forecast page with charts and tests." },
        { "projectId": "weather", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-11T15:50:00Z", "summary": "Implement the whole job.: Finished Implement the whole job.." } ] },
      "asks": [ { "at": "2026-11-11T15:40:00Z", "ms": 6100, "thinking": "Read src/api.js and the tests.", "projectId": "weather", "orchestratorId": "grok",
        "question": "I want a 7-day forecast page with charts.",
        "answer": "Good plan: the app already has **24 files** and `src/api.js` fetches the data.\n\nSuggested next goal: Add a 7-day forecast page with charts and tests." } ],
      "projects": [
        { "id": "weather", "name": "Weather dashboard", "label": "Done", "status": "complete", "goal": "Add a 7-day forecast page with charts and tests.",
          "megaTaskId": "MT-1", "megaTask": { "id": "MT-1", "title": "Add a 7-day forecast page with charts and tests.", "leadSummary": "Built the 7-day forecast page with temperature charts. All unit and integration tests pass.", "status": "COMPLETE", "approvedAt": "2026-11-11T15:41:00Z", "completedAt": "2026-11-11T15:55:00Z" },
          "subTasks": [
            { "id": "s1", "title": "Implement the whole job.", "plainLine": "Opus built the forecast page and charts.", "detail": "Implement weather forecast page with temperature chart components and test suites.", "status": "COMPLETE", "assignedModelId": "opus" },
            { "id": "s2", "title": "Verify the work independently against the job.", "plainLine": "Checks the whole work and runs the tests.", "detail": "Verify forecast calculations and test coverage independently.", "status": "COMPLETE", "assignedModelId": "astra" } ],
          "results": [ { "subTaskId": "s1", "status": "COMPLETE", "summary": "Added the page and 9 tests.", "testsReported": 1 },
                       { "subTaskId": "s2", "status": "BLOCKED", "summary": "Model changed.", "modelChange": true },
                       { "subTaskId": "s2", "status": "COMPLETE", "summary": "Covered time zones; 47 tests pass." } ] },
        { "id": "notes", "name": "Recipe notes app", "label": "Ready", "status": "idle", "goal": "" } ]
    }
    """)!;
        if (includeCheckOutcomes)
        {
            state["projects"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate(
            [
                new JsonObject
                {
                    ["command"] = "npm test",
                    ["provenance"] = CheckOutcomes.Observed,
                    ["exitCode"] = 0
                }
            ]);
        }
        return state;
    }

    // The same project while the crew works, with its team: a lead, roles, quota left and a model that is not available.
    public static JsonNode Working()
    {
        var state = Finished(stopReason: null, includeCheckOutcomes: false).AsObject();
        state["orchestratorId"] = "grok";
        state["plans"] = JsonNode.Parse("""[ { "id": "max", "readable": true, "leftPct": 71 }, { "id": "plus", "readable": true, "leftPct": 38 } ]""");
        state["models"] = JsonNode.Parse("""
        [ { "id": "opus", "label": "Opus 5.5", "plan": "max", "enabled": true, "roles": { "worker": true } },
          { "id": "astra", "label": "GPT-6 Astra", "plan": "plus", "enabled": true, "roles": { "verifier": true } },
          { "id": "grok", "label": "Grok 4.7", "plan": "supergrok", "enabled": true, "roles": { "orchestrator": true, "worker": true } },
          { "id": "gemini", "label": "Gemini 3.5 Pro", "plan": "google", "enabled": true, "available": false, "unavailableReason": "CLI not installed", "roles": {} },
          { "id": "sonnet", "label": "Sonnet 5.5", "plan": "max", "enabled": true, "roles": {} } ]
        """);
        state["providers"] = JsonNode.Parse("""[ { "id": "claude", "label": "Claude Code", "models": [ {}, {} ] }, { "id": "codex", "label": "Codex", "models": [ {} ] }, { "id": "grok", "label": "Grok", "models": [ {} ] }, { "id": "gemini", "label": "Gemini", "installed": false, "installHint": "Antigravity is not installed on this computer. Install Antigravity and sign in, then look for models again.", "models": [ {} ] } ]""");
        var project = state["projects"]![0]!.AsObject();
        project["folder"] = "/home/sample/weather";
        project["label"] = "Working"; project["status"] = "running";
        project["megaTask"]!["status"] = "RUNNING";
        project["subTasks"]![1]!["status"] = "RUNNING";
        project["dispatch"] = JsonNode.Parse("""
            [ { "alive": true, "modelId": "astra", "activitySession": { "events": [
            { "friendly": "Reading src/forecast.js" }, { "friendly": "Running npm test" }, { "friendly": "Running npm test" }, { "friendly": "Fixing the time zone in the chart labels" } ] } } ]
            """);
        project["megaTask"]!["approvedAt"] = DateTimeOffset.UtcNow.AddMinutes(-14).ToString("o");
        state["supervisor"] = JsonNode.Parse("""{ "projects": [ { "projectId": "weather", "alerts": [ { "id": "a1", "title": "Two steps edit the same file", "message": "src/forecast.js is changed by Build and Verify." } ] } ] }""");
        project["results"] = new JsonArray(JsonNode.Parse("""{ "subTaskId": "s1", "status": "COMPLETE", "summary": "Added the page and 9 tests." }"""));
        return state;
    }
}
