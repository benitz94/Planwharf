using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

/// <summary>
/// What only the owner can give: a permission, a program to install, a key, a choice. Two attempts stopped because the
/// compilers were missing, the card showed one request of several and proposed other models, and the next work did not
/// know where the owner had put the tools (owner, 29 December 2026).
/// </summary>
public static class OwnerNeeds
{
    public const string Prefix = "Needs the owner:";
    public const string Kind = "owner-needs";
    public const string Suggestion = "Yes to everything: I allow what is asked, and what I had to install or do is done";
    const int MaxAnswers = 12, MaxPlaces = 4, MaxText = 2000, MaxLatestAnswer = 12000;

    /// <summary>Every request of the steps that did not finish, once each, in the order the workers wrote them.</summary>
    public static List<string> In(IEnumerable<JsonObject> results)
    {
        var found = new List<string>();
        foreach (var result in results.Where(result => Text(result["status"]) != "COMPLETE"))
            foreach (var blocker in (result["blockers"] as JsonArray ?? []).Select(Text))
            {
                var at = blocker.IndexOf(Prefix, StringComparison.OrdinalIgnoreCase);
                if (at < 0 || blocker[..at].Trim(' ', '-', '*', '\t').Length > 0) continue;
                Add(found, blocker[(at + Prefix.Length)..].Trim(' ', '*', '\t'));
            }
        return found;
    }

    /// <summary>The requests the lead named in its answer.</summary>
    public static List<string> Named(JsonNode? list)
    {
        var found = new List<string>();
        foreach (var need in (list as JsonArray ?? []).Select(Text)) Add(found, need);
        return found;
    }

    static void Add(List<string> found, string need)
    {
        if (need.Length > 0 && !found.Contains(need, StringComparer.OrdinalIgnoreCase)) found.Add(need);
    }

    public static string Question(IReadOnlyList<string> needs) =>
        "The crew cannot go on without you. It needs:\n" + string.Join("\n", needs.Select((need, index) => $"{index + 1}. {need}"))
        + "\nIf there is something to install or run, do it first, then answer. You can also write a different answer for each number, or the folder where a program already is.";

    public static JsonObject Decision(string projectId, string megaTaskId, IReadOnlyList<string> needs, string now) => new()
    {
        ["id"] = Kind + "-" + megaTaskId, ["kind"] = Kind, ["projectId"] = projectId, ["megaTaskId"] = megaTaskId,
        ["breaks"] = false, ["at"] = now, ["answer"] = "", ["text"] = Question(needs), ["suggestion"] = Suggestion
    };

    /// <summary>
    /// What the owner already answered in this project, for every worker of every later work, and the messages written to
    /// the lead that say where something is on this computer. "" when there is nothing.
    /// </summary>
    public static string Answers(JsonArray? decisions, JsonArray? asks, string projectId)
    {
        var parts = new List<string>();
        var answered = (decisions ?? []).OfType<JsonObject>()
            .Where(decision => Text(decision["projectId"]) == projectId && Text(decision["answeredBy"]) == "owner" && Text(decision["answer"]).Length > 0)
            // "Accept the work as it is" ends a work: it says nothing to the next one.
            .Where(decision => !Text(decision["id"]).StartsWith("review-loop-", StringComparison.Ordinal))
            .TakeLast(MaxAnswers).ToList();
        foreach (var decision in answered)
        {
            var answer = Text(decision["answer"]);
            var suggestion = Text(decision["suggestion"]);
            if (suggestion.Length > 0 && Yes.IsMatch(answer)) answer += $" ({suggestion})";
            parts.Add($"Asked: {Clip(Text(decision["text"]))}\nThe owner answered: {Clip(answer, decision == answered[^1] ? MaxLatestAnswer : MaxText)}");
        }
        // Asks are newest first. A long message is a pasted log or a goal, which has its own place in the prompt.
        var places = (asks ?? []).OfType<JsonObject>().Where(ask => Text(ask["projectId"]) == projectId)
            .Select(ask => Text(ask["question"])).Where(text => text.Length is > 0 and <= MaxText && Place.IsMatch(text))
            .Distinct().Take(MaxPlaces).Reverse().ToList();
        parts.AddRange(places.Select(text => "The owner wrote to the lead: " + text));
        return parts.Count == 0 ? "" : "What the owner already said in this project, oldest first in each group; a later answer wins. "
            + "Look for programs in the folders named here before you say that they are missing, and do not ask again for what is answered. "
            + "A permission covers only what was asked with it.\n<<<\n" + string.Join("\n\n", parts) + "\n>>>";
    }

    static readonly Regex Yes = new(@"^\W*(?:yes|ok|okay|s[iì]|va bene)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // A folder on this computer: ~/Tools, /home/me/tools, /opt/x, C:\Tools.
    static readonly Regex Place = new(@"(?:^|[\s""'`(«:])(?:~/|/(?:home|opt|usr|mnt|media|srv|snap)/|[A-Za-z]:\\)\S", RegexOptions.CultureInvariant);

    static string Clip(string text, int most = MaxText) => text.Length <= most ? text : text[..most] + " [...]";
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "";
}
