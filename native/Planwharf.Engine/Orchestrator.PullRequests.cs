using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    /// <summary>Attaches a pull-request number to the active or newest piece of project work.</summary>
    public JsonObject RememberPullRequest(string projectId, int number, string? url = null)
    {
        if (string.IsNullOrWhiteSpace(projectId) || number <= 0)
            return PullRequestError("Pull request number required.");

        var row = EntryRow(projectId);
        var execution = Store["execution"] as JsonObject;
        var megas = (execution?["megaTasks"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(item => PullRequestText(item["projectId"]) == projectId)
            .ToList();
        var currentId = PullRequestText(row["megaTaskId"]);
        var mega = megas.FirstOrDefault(item => PullRequestText(item["id"]) == currentId)
            ?? megas.OrderByDescending(item => PullRequestText(item["createdAt"]), StringComparer.Ordinal).FirstOrDefault();
        if (mega is null) return PullRequestError("No work to attach.");

        mega["pullRequest"] = number;
        if (!string.IsNullOrEmpty(url)) mega["pullRequestUrl"] = url[..Math.Min(300, url.Length)];
        Persist();
        return new JsonObject { ["ok"] = true, ["megaTaskId"] = mega["id"]?.DeepClone(), ["number"] = number };
    }

    /// <summary>Returns the panel's project-scoped pull-request work, history, and active fixes.</summary>
    public JsonObject PullRequestContext(string projectId)
    {
        var labels = Roster(projectId).OfType<JsonObject>()
            .Where(item => PullRequestText(item["id"]).Length > 0)
            .ToDictionary(item => PullRequestText(item["id"]), item =>
                string.IsNullOrEmpty(PullRequestText(item["label"])) ? PullRequestText(item["id"]) : PullRequestText(item["label"]),
                StringComparer.Ordinal);
        string Label(JsonNode? id)
        {
            var value = PullRequestText(id);
            return labels.TryGetValue(value, out var label) ? label : value;
        }

        var execution = Store["execution"] as JsonObject;
        var megas = (execution?["megaTasks"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(item => PullRequestText(item["projectId"]) == projectId && PullRequestInt(item["pullRequest"]) is not null)
            .ToList();
        var subtasks = execution?["subTasks"] as JsonArray ?? [];
        var works = new JsonArray();
        foreach (var mega in megas)
        {
            var work = new JsonObject
            {
                ["number"] = PullRequestInt(mega["pullRequest"]),
                ["goal"] = PullRequestFirstLine(PullRequestText(mega["goal"] is null ? mega["title"] : mega["goal"])),
                ["startedAt"] = mega["approvedAt"]?.DeepClone() ?? mega["createdAt"]?.DeepClone(),
                ["completedAt"] = mega["completedAt"]?.DeepClone(),
                ["lead"] = Label(mega["orchestratorModelId"]),
                ["steps"] = new JsonArray()
            };
            var stepRows = (JsonArray)work["steps"]!;
            foreach (var sub in subtasks.OfType<JsonObject>().Where(item => PullRequestText(item["megaTaskId"]) == PullRequestText(mega["id"])))
                stepRows.Add((JsonNode)new JsonObject { ["title"] = PullRequestText(sub["title"]), ["model"] = Label(sub["assignedModelId"]) });
            works.Add((JsonNode)work);
        }

        var fixes = new JsonArray();
        foreach (var fix in (Store["pullRequestFixes"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(item => PullRequestText(item["projectId"]) == projectId))
        {
            fixes.Add((JsonNode)new JsonObject
            {
                ["number"] = PullRequestInt(fix["number"]), ["result"] = fix["result"]?.DeepClone(),
                ["text"] = PullRequestText(fix["text"]), ["at"] = fix["at"]?.DeepClone()
            });
        }

        var fixing = new JsonArray();
        foreach (var pair in PullRequestFixes.Where(pair => pair.Key.StartsWith(projectId + "#", StringComparison.Ordinal)))
        {
            var value = pair.Value;
            fixing.Add((JsonNode)new JsonObject
            {
                ["number"] = int.TryParse(pair.Key[(projectId.Length + 1)..], out var number) ? number : null,
                ["startedAt"] = value["startedAt"]?.DeepClone(), ["text"] = PullRequestText(value["text"]),
                ["model"] = PullRequestText(value["model"]), ["stage"] = PullRequestText(value["stage"]),
                ["activity"] = PullRequestText(value["activity"])
            });
        }

        return new JsonObject { ["works"] = works, ["fixes"] = fixes, ["fixing"] = fixing };
    }

    static JsonObject PullRequestError(string reason) => new() { ["ok"] = false, ["reason"] = reason };

    static string PullRequestText(JsonNode? value)
        => value is JsonValue json && json.TryGetValue<string>(out var text) ? text : value?.ToString() ?? "";

    static int? PullRequestInt(JsonNode? value)
        => value is JsonValue json && json.TryGetValue<int>(out var number) ? number : null;

    static string PullRequestFirstLine(string value)
        => value.Split(["\r\n", "\n"], StringSplitOptions.None)[0];

    static string PullRequestClipFixNote(string? text)
    {
        var value = text ?? "";
        if (value.Length <= 300) return value;
        const string marker = "The commit is saved locally.";
        var at = value.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return value[..300];
        var tail = value[at..];
        if (tail.Length >= 300) return tail[..300];
        var headLength = 300 - tail.Length - 1;
        var head = value[..at][..Math.Min(at, Math.Max(0, headLength))];
        head = PullRequestTrimTrailingWord(head).TrimEnd();
        return head.Length > 0 ? head + "…" + tail : tail;
    }

    static string PullRequestTrimTrailingWord(string value)
    {
        var end = value.Length;
        while (end > 0 && char.IsWhiteSpace(value[end - 1])) end--;
        while (end > 0 && !char.IsWhiteSpace(value[end - 1])) end--;
        return value[..end];
    }

    void PullRequestMarkFix(string projectId, int number, string result, string text)
    {
        if (Store["pullRequestFixes"] is not JsonArray fixes)
        {
            fixes = new JsonArray();
            Store["pullRequestFixes"] = fixes;
        }
        var row = fixes.OfType<JsonObject>().FirstOrDefault(item => PullRequestText(item["projectId"]) == projectId && PullRequestInt(item["number"]) == number);
        if (row is null)
        {
            row = new JsonObject { ["projectId"] = projectId, ["number"] = number };
            fixes.Add((JsonNode)row);
        }
        row["result"] = result;
        row["text"] = PullRequestClipFixNote(text);
        row["at"] = Now();
    }
}
