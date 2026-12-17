// Port of the module-alone cases in engine/chat-mode.test.cjs.
//
// Ported:
//  - "Plan is the default and Pipeline is not a visible mode"
//  - "Talk and Plan are saved; a former Auto and Pipeline come back as Plan"
//  - "Talk forbids a crew goal and drops one the lead still wrote" (instruction
//    sentences, suggestedGoal, withoutSuggestion; askPrompt needs runner.cjs)
//  - "orders select the same positions as the switch, and Pipeline is refused"
//  - "work in flight is the current goal, not a finished one"
//  - "order parser handles punctuation, Italian variants and non-order phrases"
//  - "suggestedGoal edge cases: formatted bold lines, indentation, empty suggestions"
//  - "addition marker parsing, stripping, and the running-work prompt" (markers
//    and instructions; askPrompt needs runner.cjs)
//
// Deferred (need the server, orchestrator, phone, or runner, not this module alone):
//  - askPrompt assertions in "Talk forbids a crew goal and drops one the lead still wrote"
//    (engine/runner.cjs).
//  - "each project defaults to Plan, Talk and Plan are saved, and Auto is refused"
//    (createOrchestrator).
//  - "Talk drops a crew goal and both start controls; Plan keeps them" (orchestrator ask).
//  - "chat orders stay on the same position as the switch" (orchestrator ask).
//  - "phone /status names the mode of each project" (engine/phone.cjs formatStatusMessage).
//  - "state file recovers from corrupt or reserved chatModes on startup" (orchestrator).
//  - "server /api/orchestrator/chat-mode endpoint validates inputs and changes mode"
//    (server.cjs HTTP).
//  - "orchestrator setChatMode edge cases: input validation and casing normalization".
//  - askPrompt running/idle/talk assertions in "addition marker parsing, stripping,
//    and the running-work prompt".
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public class ChatModeTests
{
    [Fact]
    public void Plan_is_the_default_and_Pipeline_is_not_a_visible_mode()
    {
        Assert.Equal("plan", ChatMode.DEFAULT);
        Assert.Null(ChatMode.Normalize(null));
        Assert.Equal("plan", ChatMode.Normalize("plan"));
        Assert.Equal("talk", ChatMode.Normalize(" Talk "));
        Assert.Null(ChatMode.Normalize("AUTO"));
        Assert.Null(ChatMode.Normalize("pipeline"));
        Assert.Null(ChatMode.Normalize("manual"));
        Assert.Equal(["talk", "plan"], ChatMode.VISIBLE);
        Assert.Contains("pipeline", ChatMode.RESERVED);
    }

    [Fact]
    public void Talk_and_Plan_are_saved_a_former_Auto_and_Pipeline_come_back_as_Plan()
    {
        Assert.Equal("talk", ChatMode.Persisted("talk"));
        Assert.Equal("plan", ChatMode.Persisted("plan"));
        Assert.Equal("plan", ChatMode.Persisted("auto"));
        Assert.Equal("plan", ChatMode.Persisted("pipeline"));
        Assert.Equal("plan", ChatMode.Persisted("nope"));
        Assert.Equal("plan", ChatMode.Persisted(null));
    }

    [Fact]
    public void Talk_instruction_and_addition_instruction_match_the_JavaScript_sentences()
    {
        Assert.Equal(
            "This project is in Talk: a conversation to think an idea through. Do not suggest a goal for the crew. Do not write a line that starts with \"Suggested next goal:\". Do not offer to start work. Nothing starts from this conversation.",
            ChatMode.TalkInstruction());
        Assert.Equal(
            "While work is running, when the user talks about something to add, help shape the plan, then end with one line that starts exactly with \"Addition to this work:\" followed by the agreed addition in one or two sentences, instead of a suggested next goal. After finished work, say briefly what it did when it helps. The user adds it with the Add to this work button; never claim it has started, and never say you created a task.",
            ChatMode.AdditionInstruction());
    }

    [Fact]
    public void Talk_forbids_a_crew_goal_and_drops_one_the_lead_still_wrote()
    {
        Assert.Contains("Do not suggest a goal for the crew", ChatMode.TalkInstruction());
        Assert.Contains("Do not write a line that starts with \"Suggested next goal:\"", ChatMode.TalkInstruction());
        Assert.DoesNotContain("end with one line that starts exactly with \"Suggested next goal:\"", ChatMode.TalkInstruction());
        var answer = "A map could work.\n\nSuggested next goal: Replace the list with a map.";
        Assert.Equal("Replace the list with a map.", ChatMode.SuggestedGoal(answer));
        Assert.Null(ChatMode.SuggestedGoal(ChatMode.WithoutSuggestion(answer)));
        Assert.Contains("A map could work", ChatMode.WithoutSuggestion(answer));
    }

    [Fact]
    public void suggestedGoal_edge_cases_formatted_bold_lines_indentation_empty_suggestions()
    {
        Assert.Equal("Deploy the service", ChatMode.SuggestedGoal("**Suggested next goal:** Deploy the service"));
        Assert.Equal("Ship release 2.0", ChatMode.SuggestedGoal("  Suggested next goal:    Ship release 2.0  "));
        Assert.Equal("Do something", ChatMode.SuggestedGoal("*Suggested next goal:* Do something"));
        Assert.Null(ChatMode.SuggestedGoal("Suggested next goal:"));
        Assert.Null(ChatMode.SuggestedGoal("Suggested next goal:   \r\n"));
        Assert.Null(ChatMode.SuggestedGoal("Just a normal discussion with no suggestion."));
        Assert.Null(ChatMode.SuggestedGoal("Suggested next goal:   \n"));
        Assert.Null(ChatMode.SuggestedGoal(null));

        var complex = "Here is the plan:\n\n**Suggested next goal:** Build feature\n\nNotes follow.";
        Assert.Equal("Build feature", ChatMode.SuggestedGoal(complex));
        var stripped = ChatMode.WithoutSuggestion(complex);
        Assert.DoesNotContain("Suggested next goal", stripped, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Here is the plan:", stripped);
        Assert.Contains("Notes follow.", stripped);
        Assert.Equal("Hi", ChatMode.SuggestedGoal("***Suggested next goal:*** Hi"));
        Assert.Equal("a\n\nb", ChatMode.WithoutSuggestion("a\n\n\n\nSuggested next goal: x\n\n\nb"));
    }

    [Fact]
    public void addition_marker_parsing_stripping_and_the_running_work_prompt()
    {
        Assert.Equal("Add a logger.", ChatMode.Addition("Addition to this work: Add a logger."));
        Assert.Equal("Add a logger.", ChatMode.Addition("**Addition to this work:** Add a logger."));
        Assert.Equal("Add a logger.", ChatMode.Addition("  Addition to this work:    Add a logger.  "));
        Assert.Null(ChatMode.Addition("Addition to this work:"));
        Assert.Null(ChatMode.Addition("Addition to this work:   \n"));
        Assert.Null(ChatMode.Addition("Suggested next goal: Add a logger."));
        Assert.Null(ChatMode.Addition(null));

        var reply = "Agreed.\n\n**Addition to this work:** Cover empty input.\n\nThanks.";
        Assert.Equal("Cover empty input.", ChatMode.Addition(reply));
        var body = ChatMode.WithoutAddition(reply);
        Assert.DoesNotContain("Addition to this work", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Agreed", body);
        Assert.Contains("Thanks", body);

        Assert.Contains("Addition to this work:", ChatMode.AdditionInstruction());
        Assert.DoesNotContain("end with one line that starts exactly with \"Suggested next goal:\"", ChatMode.AdditionInstruction());
        Assert.Contains("Do not suggest a goal for the crew", ChatMode.TalkInstruction());
        Assert.DoesNotContain("Addition to this work:", ChatMode.TalkInstruction());
    }

    [Fact]
    public void orders_select_the_same_positions_as_the_switch_and_Pipeline_is_refused()
    {
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("mode talk"));
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("modalità chat"));
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("modalita chat"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("mode plan"));
        AssertJson("""{"action":"mode","mode":"auto"}""", ChatMode.Order("mode auto"));
        AssertJson("""{"action":"mode","mode":"auto"}""", ChatMode.Order("Switch to automatic"));
        AssertJson("""{"action":"mode","mode":"manual","chatMode":"plan"}""", ChatMode.Order("Switch to manual"));
        AssertJson("""{"action":"mode","mode":"manual","chatMode":"plan"}""", ChatMode.Order("mode manual"));
        Assert.Equal("reject", ChatMode.Order("mode pipeline")!["action"]!.GetValue<string>());
        Assert.Equal("pipeline", ChatMode.Order("set to pipeline")!["mode"]!.GetValue<string>());
        Assert.Null(ChatMode.Order("How should the list be organised?"));
        Assert.Null(ChatMode.Order("Tell me about automatic mode")!["chatMode"]);
        Assert.Equal("Talk", ChatMode.Label("talk"));
        Assert.Equal("Plan", ChatMode.Label("plan"));
        Assert.Equal("Plan", ChatMode.Label("auto"));
        Assert.Equal("Plan", ChatMode.Label("Talk"));
        Assert.Equal("Plan", ChatMode.Label(null));
        Assert.Null(ChatMode.Order("switch to auto start"));
    }

    [Fact]
    public void work_in_flight_is_the_current_goal_not_a_finished_one()
    {
        Assert.False(ChatMode.WorkInFlight(null));
        Assert.False(ChatMode.WorkInFlight(new JsonObject { ["status"] = "idle" }));
        Assert.False(ChatMode.WorkInFlight(new JsonObject
        {
            ["status"] = "complete",
            ["megaTask"] = new JsonObject { ["status"] = "COMPLETE" }
        }));
        Assert.True(ChatMode.WorkInFlight(new JsonObject { ["status"] = "watching", ["canStop"] = true }));
        Assert.True(ChatMode.WorkInFlight(new JsonObject
        {
            ["status"] = "needs_approval",
            ["megaTask"] = new JsonObject { ["status"] = "READY_FOR_APPROVAL" }
        }));
        Assert.True(ChatMode.WorkInFlight(new JsonObject
        {
            ["status"] = "idle",
            ["dispatch"] = new JsonArray { new JsonObject { ["alive"] = true } }
        }));
        Assert.True(ChatMode.WorkInFlight(new JsonObject
        {
            ["megaTask"] = new JsonObject { ["status"] = "RUNNING" }
        }));
        Assert.True(ChatMode.WorkInFlight(new JsonObject { ["status"] = "watching" }));
        Assert.True(ChatMode.WorkInFlight(new JsonObject
        {
            ["status"] = "checkpointed",
            ["megaTask"] = new JsonObject { ["status"] = "PAUSED" }
        }), "stopped work still takes additions");
        Assert.False(ChatMode.WorkInFlight(new JsonObject { ["canStop"] = 1 }));
        Assert.True(ChatMode.WorkInFlight(new JsonObject
        {
            ["dispatch"] = new JsonArray { new JsonObject { ["alive"] = 1 } }
        }));
        Assert.False(ChatMode.WorkInFlight(new JsonObject
        {
            ["dispatch"] = new JsonArray { new JsonObject { ["alive"] = false } }
        }));
        Assert.True(ChatMode.WorkInFlight(new JsonObject
        {
            ["dispatch"] = new JsonArray { null, new JsonObject { ["alive"] = true } }
        }));
    }

    [Fact]
    public void order_parser_handles_punctuation_Italian_variants_and_non_order_phrases()
    {
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("mode talk!"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("mode plan?"));
        AssertJson("""{"action":"mode","mode":"auto"}""", ChatMode.Order("mode auto..."));
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("modalità chat."));

        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("modalità piano"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("modalita piano"));
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("passa a chat"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("passa a piano"));
        AssertJson("""{"action":"mode","mode":"auto"}""", ChatMode.Order("passa ad auto"));
        AssertJson("""{"action":"mode","mode":"manual","chatMode":"plan"}""", ChatMode.Order("modalità manuale"));
        AssertJson("""{"action":"mode","mode":"manual","chatMode":"plan"}""", ChatMode.Order("modalita manuale"));
        AssertJson("""{"action":"mode","mode":"manual","chatMode":"plan"}""", ChatMode.Order("passa a manuale"));

        Assert.Equal("reject", ChatMode.Order("modalità pipeline")!["action"]!.GetValue<string>());
        Assert.Equal("reject", ChatMode.Order("modalita pipeline")!["action"]!.GetValue<string>());
        Assert.Equal("reject", ChatMode.Order("passa a pipeline")!["action"]!.GetValue<string>());

        Assert.Null(ChatMode.Order(""));
        Assert.Null(ChatMode.Order("   "));
        Assert.Null(ChatMode.Order(null));

        Assert.Null(ChatMode.SuggestedGoal("Suggested next goal:   \n"));
        Assert.Null(ChatMode.SuggestedGoal(null));

        Assert.Null(ChatMode.Order("How should we plan the database?"));
        Assert.Null(ChatMode.Order("Can you talk about the architecture?"));
    }

    [Fact]
    public void Italian_and_accented_commands_match_JavaScript_word_boundaries()
    {
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("modalità chat"));
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("modalita chat"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("modalità plan"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("modalità piano"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("modalita piano"));
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("passa a chat"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("passa a piano"));
        AssertJson("""{"action":"mode","mode":"auto"}""", ChatMode.Order("passa ad auto"));
        AssertJson("""{"action":"mode","mode":"manual","chatMode":"plan"}""", ChatMode.Order("modalità manuale"));
        AssertJson("""{"action":"mode","mode":"manual","chatMode":"plan"}""", ChatMode.Order("modalita manuale"));
        AssertJson("""{"action":"mode","mode":"manual","chatMode":"plan"}""", ChatMode.Order("passa a manuale"));
        Assert.Equal("reject", ChatMode.Order("modalità pipeline")!["action"]!.GetValue<string>());
        Assert.Equal("reject", ChatMode.Order("modalita pipeline")!["action"]!.GetValue<string>());
        Assert.Equal("reject", ChatMode.Order("passa a pipeline")!["action"]!.GetValue<string>());
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("MODALITÀ CHAT"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("Passa a piano!"));
        AssertJson("""{"action":"mode","mode":"talk","chatMode":"talk"}""", ChatMode.Order("switch to talk"));
        AssertJson("""{"action":"mode","mode":"plan","chatMode":"plan"}""", ChatMode.Order("set to plan"));
        Assert.Null(ChatMode.Order("modalità"));
        Assert.Null(ChatMode.Order("the modalità of this room"));
    }

    static void AssertJson(string expected, JsonObject? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected, actual.ToJsonString());
    }
}
