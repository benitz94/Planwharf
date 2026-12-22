using System.Text.Json.Nodes;

namespace Planwharf.Engine;

/// <summary>
/// The owner's own words behind a goal agreed in the chat. The goal line is the lead's summary, and it was all the crew
/// saw: "create the program, the example CSV and the requested tests" lost what the owner had asked for, so the worker
/// invented another program and every check passed (owner, 22 December 2026).
/// </summary>
public static class OwnerRequest
{
    const int MaxMessages = 4, MaxText = 6000;

    /// <summary>
    /// The messages that led to the goal and the plan the lead answered with, or "" when the goal does not come from the
    /// chat. Asks are newest first, as the store keeps them. Messages of earlier goals are left out.
    /// </summary>
    public static string For(JsonArray? asks, string projectId, JsonArray? revisions)
    {
        var goals = (revisions ?? []).OfType<JsonObject>().Select(revision => Text(revision["direction"])).Where(goal => goal.Length > 0).ToList();
        if (goals.Count == 0) return "";
        var goal = goals[^1];
        var mine = (asks ?? []).OfType<JsonObject>().Where(ask => Text(ask["projectId"]) == projectId && ask["diagnostic"] is null).ToList();
        var start = mine.FindIndex(ask => GoalOf(ask) == goal);
        if (start < 0) return "";
        var chat = Text(mine[start]["chatSessionId"]);
        var messages = mine.Skip(start)
            .TakeWhile((ask, index) => index == 0 || GoalOf(ask) is not { } earlier || earlier == goal || !goals.Contains(earlier))
            .Where(ask => Text(ask["chatSessionId"]) == chat)
            .Select(ask => Text(ask["question"])).Where(text => text.Length > 0)
            .Take(MaxMessages).Reverse().ToList();
        if (messages.Count == 0) return "";
        var parts = new List<string> { "What the owner asked in the chat, in their own words, oldest first. The goal above is only its summary: names, formats and rules given here count, and a later message wins over an earlier one." };
        parts.AddRange(messages.Select(message => $"<<<\n{Clip(message)}\n>>>"));
        var plan = ChatMode.WithoutAddition(ChatMode.WithoutSuggestion(Text(mine[start]["answer"])));
        if (plan.Length > 0) parts.Add($"What the lead answered:\n<<<\n{Clip(plan)}\n>>>");
        return string.Join("\n", parts);
    }

    static string? GoalOf(JsonObject ask) => ChatMode.SuggestedGoal(Text(ask["answer"])) ?? ChatMode.Addition(Text(ask["answer"]));

    // A pasted log can be very long: its start and its end say the most.
    static string Clip(string text) => text.Length <= MaxText ? text : text[..(MaxText / 2)] + "\n[...]\n" + text[^(MaxText / 2)..];

    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "";
}
