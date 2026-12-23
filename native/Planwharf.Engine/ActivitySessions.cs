// Port of engine/activity-sessions.cjs.
using System.Text;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public static class ActivitySessions
{
    public const int SessionLimit = 24;
    public const int EventLimit = 50;
    public const int TailBytes = 32768;

    private static string? Text(string? value) =>
        !string.IsNullOrEmpty(value) ? ActivityEvents.Sanitize(value, 160) : null;

    private static string? Timestamp(string? value) =>
        DateTimeOffset.TryParse(value, out _) ? value : null;

    public static string ReadRecordedTail(string? file, string? root)
    {
        if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(root)) return "";
        try
        {
            var baseDir = Path.GetFullPath(root);
            var target = Path.GetFullPath(file);
            var relative = Path.GetRelativePath(baseDir, target);
            if (string.IsNullOrEmpty(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar) || Path.IsPathRooted(relative))
                return "";

            if (!File.Exists(target)) return "";
            var fi = new FileInfo(target);
            var size = fi.Length;
            var length = (int)Math.Min(size, TailBytes);
            var start = size - length;

            using var fs = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[length];
            var bytesRead = fs.Read(buffer, 0, length);
            var tail = Encoding.UTF8.GetString(buffer, 0, bytesRead);

            if (start > 0)
            {
                var idx = tail.IndexOf('\n');
                tail = idx >= 0 ? tail[(idx + 1)..] : "";
            }
            return tail;
        }
        catch
        {
            return "";
        }
    }

    static readonly Lock ReadGate = new();
    static readonly Dictionary<(string Kind, string Context, string Tail), JsonNode> Read = [];

    static T ReadOnce<T>(string kind, string tail, JsonObject context, Func<T> read) where T : JsonNode
    {
        var key = (kind, context.ToJsonString(), tail);
        lock (ReadGate)
            if (Read.TryGetValue(key, out var known)) return (T)known.DeepClone();
        var found = read();
        lock (ReadGate)
        {
            if (Read.Count >= 200) Read.Clear();
            Read[key] = found.DeepClone();
        }
        return found;
    }

    public static JsonObject? AssignmentSession(JsonObject options)
    {
        var projectId = options["projectId"].Str();
        var row = options["row"] as JsonObject ?? new JsonObject();
        var part = options["part"] as JsonObject ?? new JsonObject();
        var execution = options["execution"] as JsonObject ?? new JsonObject();
        var tail = options["tail"].Str() ?? "";
        bool historical = options["historical"].Bool() == true;
        int index = options["index"].Int() ?? 0;

        if (string.IsNullOrEmpty(projectId)) return null;
        var partProjectId = part["projectId"].Str();
        if (!string.IsNullOrEmpty(partProjectId) && partProjectId != projectId) return null;

        var megaTaskId = part["megaTaskId"].Str() ?? row["megaTaskId"].Str();
        var megaTasks = (execution["megaTasks"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var mega = megaTasks.FirstOrDefault(m => m["id"].Str() == megaTaskId && m["projectId"].Str() == projectId);
        if (!string.IsNullOrEmpty(megaTaskId) && mega == null) return null;

        var subTaskId = part["subTaskId"].Str();
        var subTasks = (execution["subTasks"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var sub = subTasks.FirstOrDefault(s => s["id"].Str() == subTaskId && s["megaTaskId"].Str() == megaTaskId);
        if (!string.IsNullOrEmpty(subTaskId) && sub == null) return null;

        var attemptId = part["attemptId"].Str();
        var results = (execution["results"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var candidate = (mega != null && sub != null && !string.IsNullOrEmpty(attemptId))
            ? results.FirstOrDefault(r => r["attemptId"].Str() == attemptId &&
                                         r["megaTaskId"].Str() == mega["id"].Str() &&
                                         r["subTaskId"].Str() == sub["id"].Str())
            : null;

        var partProv = part["providerId"].Str() ?? part["provider"].Str();
        var partCli = part["cli"].Str();
        var partModelId = part["modelId"].Str();

        JsonObject? result = null;
        if (candidate != null)
        {
            var candProj = candidate["projectId"].Str();
            var candProv = candidate["provider"].Str();
            var candCli = candidate["cli"].Str();
            var candAssigned = candidate["assignedModelId"].Str();

            bool matchProj = string.IsNullOrEmpty(candProj) || candProj == projectId;
            bool matchProv = string.IsNullOrEmpty(partProv) || partProv == candProv;
            bool matchCli = string.IsNullOrEmpty(partCli) || partCli == candCli;
            bool matchModel = string.IsNullOrEmpty(partModelId) || string.IsNullOrEmpty(candAssigned) || partModelId == candAssigned;

            if (matchProj && matchProv && matchCli && matchModel)
                result = candidate;
        }

        var provider = partProv ?? result?["provider"].Str();
        var model = partCli ?? result?["cli"].Str();
        var adapter = part["adapter"].Str() ?? (provider is "codex" or "grok" or "antigravity" or "claude" ? provider : null);

        bool validated = false;
        if (result != null && !string.IsNullOrEmpty(provider) && !string.IsNullOrEmpty(model) &&
            result["provider"].Str() == provider &&
            result["cli"].Str() == model &&
            result["evidenceKind"].Str() != "TECHNICAL" &&
            sub != null)
        {
            var identity = new JsonObject
            {
                ["resultId"] = "R-" + attemptId,
                ["attemptId"] = attemptId,
                ["megaTaskId"] = megaTaskId,
                ["subTaskId"] = sub["id"].Str()
            };
            var exitCode = result["exitCode"] is JsonNode ecNode ? ecNode.Int() ?? 0 : 0;
            validated = WorkerResult.ValidateResult(result, identity) && (result["status"].Str() != "COMPLETE" || exitCode == 0);
        }

        var role = sub != null ? ModelRoles.AssignmentRole(sub) : (part["role"].Str() is "worker" or "reviewer" ? part["role"].Str() : null);
        var eventsCtx = new JsonObject
        {
            ["provider"] = provider ?? "unknown",
            ["adapter"] = adapter ?? "unknown",
            ["model"] = model ?? ""
        };

        // The log of a finished step does not change: it was read again for every step at every reading of the work.
        var finished = historical || part["observedAlive"].Bool() != true;
        var allEvents = finished ? ReadOnce("events", tail, eventsCtx, () => new JsonArray(Activity.ActivityEventsList(tail, eventsCtx).Select(e => (JsonNode)e.DeepClone()).ToArray()))
            .OfType<JsonObject>().Select(e => (JsonObject)e.DeepClone()).ToList() : Activity.ActivityEventsList(tail, eventsCtx);
        var events = allEvents.Count > EventLimit ? allEvents.Skip(allEvents.Count - EventLimit).ToList() : allEvents.ToList();

        bool alive = !historical && part["observedAlive"].Bool() == true;
        var pidNode = part["pid"];
        int pid = (pidNode is JsonNode pNode && pNode.Int() is int pInt) ? pInt : 0;
        string processState = historical ? "recorded" : (alive ? "running" : (part["observedAlive"].Bool() == false && pid > 0 ? "ended" : "unknown"));

        string status = part["stoppedByUser"].Bool() == true ? "stopped" :
                        alive ? (role == "reviewer" ? "reviewing" : "running") :
                        (validated && result?["status"].Str() == "COMPLETE") ? "completed" :
                        (validated && result?["status"].Str() == "FAILED") ? "failed" :
                        (validated && result?["status"].Str() == "BLOCKED") ? "waiting" :
                        row["status"].Str() == "checkpointed" ? "checkpointed" :
                        sub?["status"].Str() == "PENDING" ? "pending" :
                        sub?["status"].Str() == "BLOCKED" ? "waiting" :
                        (result?["status"].Str() == "FAILED" || sub?["status"].Str() == "FAILED" || row["status"].Str() == "failed") ? "failed" : "unknown";

        var warnings = new List<string>();
        if (string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(model)) warnings.Add("Exact provider/model identity was not retained for this assignment.");
        if (string.IsNullOrEmpty(attemptId)) warnings.Add("Exact attempt identity was not retained for this assignment.");
        if (string.IsNullOrEmpty(role)) warnings.Add("Assignment role was not retained.");
        if (events.Count == 0) warnings.Add("No readable assignment output is retained in this view.");
        if (!validated) warnings.Add("No matching backend-validated structured result is recorded.");
        if (candidate != null && result == null) warnings.Add("Recorded result identity does not match this assignment.");
        if (string.IsNullOrEmpty(adapter)) warnings.Add("Adapter identity was not retained; detailed protocol capability is unknown.");

        var idComposite = $"{Uri.EscapeDataString(projectId)}:{Uri.EscapeDataString(megaTaskId ?? "legacy")}:{Uri.EscapeDataString(attemptId ?? "unrecorded-" + index)}";

        var technicalCtx = new JsonObject
        {
            ["provider"] = provider ?? "unknown",
            ["adapter"] = adapter ?? "unknown"
        };
        var technicalEv = finished ? ReadOnce("evidence", tail, technicalCtx, () => ActivityEvidence.TechnicalEvidence(tail, technicalCtx)) : ActivityEvidence.TechnicalEvidence(tail, technicalCtx);

        var latestConfirmed = events.LastOrDefault(e => e["provenance"].Str() == "observed");
        var reportedOutcomes = events.Where(e => e["provenance"].Str() == "reported" &&
            e["classification"].Str() is "test" or "build" or "warning").TakeLast(5).ToList();

        var sessionObj = new JsonObject
        {
            ["id"] = idComposite,
            ["projectId"] = Text(projectId),
            ["jobId"] = Text(mega?["taskId"].Str() ?? row["jobId"].Str()),
            ["megaTaskId"] = Text(megaTaskId),
            ["subTaskId"] = Text(part["subTaskId"].Str()),
            ["attemptId"] = Text(attemptId),
            ["recordedSessionId"] = Text(part["sessionId"].Str() ?? row["sessionId"].Str() ?? row["authorizedSessionId"].Str()),
            ["role"] = role,
            ["provider"] = Text(provider),
            ["adapter"] = Text(adapter),
            ["model"] = Text(model),
            ["modelId"] = Text(part["modelId"].Str() ?? result?["assignedModelId"].Str()),
            ["startedAt"] = Timestamp(part["startedAt"].Str() ?? result?["startedAt"].Str()),
            ["completedAt"] = (validated && sub?["resultId"].Str() == result?["resultId"].Str()) ? Timestamp(sub?["completedAt"].Str()) : null,
            ["reportedResultAt"] = Timestamp(result?["createdAt"].Str()),
            ["processState"] = processState,
            ["state"] = status,
            ["historical"] = historical,
            ["validatedResultStatus"] = validated ? result?["status"].Str() : null,
            ["recordedResultStatus"] = Text(result?["status"].Str()),
            ["exitCode"] = result?["exitCode"] is JsonNode exitNode ? exitNode.Int() : null,
            ["capabilities"] = Activity.ActivityCapabilities(new JsonObject { ["adapter"] = adapter ?? "unknown" }),
            ["latestActivity"] = events.Count > 0 ? (JsonNode)events[^1].DeepClone() : null,
            ["latestConfirmedActivity"] = latestConfirmed != null ? (JsonNode)latestConfirmed.DeepClone() : null,
            ["reportedOutcomes"] = new JsonArray(reportedOutcomes.Select(o => (JsonNode)o.DeepClone()).ToArray()),
            ["technicalEvidence"] = technicalEv,
            ["events"] = new JsonArray(events.Select(e => (JsonNode)e.DeepClone()).ToArray()),
            ["warnings"] = new JsonArray(warnings.Select(w => (JsonNode)JsonValue.Create(w)!).ToArray())
        };

        return sessionObj;
    }

    public static IReadOnlyList<JsonObject> ProjectActivitySessions(JsonObject options)
    {
        var projectId = options["projectId"].Str() ?? "";
        var current = (options["current"] as JsonArray)?.OfType<JsonObject>().Take(SessionLimit).ToList() ?? new List<JsonObject>();
        var sessions = new List<JsonObject>(current);
        var knownAttempts = sessions.Select(s => s["attemptId"].Str()).Where(a => !string.IsNullOrEmpty(a)).ToHashSet(StringComparer.Ordinal);

        void Add(JsonObject? s)
        {
            if (s == null || sessions.Count >= SessionLimit) return;
            var aId = s["attemptId"].Str();
            if (!string.IsNullOrEmpty(aId) && knownAttempts.Contains(aId)) return;
            sessions.Add(s);
            if (!string.IsNullOrEmpty(aId)) knownAttempts.Add(aId);
        }

        var history = (options["history"] as JsonArray)?.OfType<JsonObject>().Where(r => r["id"].Str() == projectId).TakeLast(SessionLimit).Reverse().ToList() ?? new List<JsonObject>();
        var execution = options["execution"] as JsonObject ?? new JsonObject();

        foreach (var record in history)
        {
            var dispatch = (record["dispatch"] as JsonArray)?.OfType<JsonObject>().Take(SessionLimit).ToList() ?? new List<JsonObject>();
            for (int i = 0; i < dispatch.Count; i++)
            {
                if (sessions.Count >= SessionLimit) break;
                var part = dispatch[i];
                var sessionOpt = new JsonObject
                {
                    ["projectId"] = projectId,
                    ["row"] = record.DeepClone(),
                    ["part"] = part.DeepClone(),
                    ["execution"] = execution.DeepClone(),
                    ["historical"] = true,
                    ["index"] = i,
                    ["tail"] = ""
                };
                Add(AssignmentSession(sessionOpt));
            }
        }

        return sessions;
    }

    public static JsonObject PagedProjectActivitySessions(JsonObject options)
    {
        var projectId = options["projectId"].Str() ?? "";
        var row = options["row"] as JsonObject ?? new JsonObject();
        var currentParts = (options["currentParts"] as JsonArray ?? row["dispatch"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var history = (options["history"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var execution = options["execution"] as JsonObject ?? new JsonObject();

        int limit = options["limit"].Int() ?? SessionLimit;
        limit = Math.Min(SessionLimit, Math.Max(1, limit));
        int offset = options["offset"].Int() ?? 0;
        offset = Math.Max(0, offset);

        var metadata = new List<(JsonObject part, JsonObject record, bool historical, int index)>();
        var known = new HashSet<string>(StringComparer.Ordinal);

        var megas = (execution["megaTasks"] as JsonArray)?.OfType<JsonObject>().Where(m => m["projectId"].Str() == projectId).ToDictionary(m => m["id"].Str() ?? "", m => m, StringComparer.Ordinal) ?? new Dictionary<string, JsonObject>();
        var subs = (execution["subTasks"] as JsonArray)?.OfType<JsonObject>().ToDictionary(s => s["id"].Str() ?? "", s => s, StringComparer.Ordinal) ?? new Dictionary<string, JsonObject>();

        void Add(JsonObject part, JsonObject record, bool historical, int index)
        {
            if (string.IsNullOrEmpty(projectId)) return;
            var pProj = part["projectId"].Str();
            if (!string.IsNullOrEmpty(pProj) && pProj != projectId) return;

            var megaTaskId = part["megaTaskId"].Str() ?? record["megaTaskId"].Str();
            if (!string.IsNullOrEmpty(megaTaskId) && !megas.ContainsKey(megaTaskId)) return;

            var subTaskId = part["subTaskId"].Str();
            if (!string.IsNullOrEmpty(subTaskId) && subs.TryGetValue(subTaskId, out var sub) && sub["megaTaskId"].Str() != megaTaskId) return;

            var attemptId = part["attemptId"].Str();
            var key = !string.IsNullOrEmpty(attemptId) ? $"{megaTaskId ?? "null"}:{subTaskId ?? "null"}:{attemptId}" : "legacy-" + index;
            if (known.Contains(key)) return;
            known.Add(key);
            metadata.Add((part, record, historical, index));
        }

        int idx = 0;
        var rowProj = row["projectId"].Str();
        var rowId = row["id"].Str();
        if ((string.IsNullOrEmpty(rowProj) || rowProj == projectId) && (string.IsNullOrEmpty(rowId) || rowId == projectId))
        {
            foreach (var part in currentParts) Add(part, row, false, idx++);
        }

        foreach (var record in history.Where(r => r["id"].Str() == projectId).Reverse())
        {
            if (record["dispatch"] is JsonArray dArr)
            {
                foreach (var part in dArr.OfType<JsonObject>()) Add(part, record, true, idx++);
            }
        }

        if (execution["results"] is JsonArray resArr)
        {
            foreach (var result in resArr.OfType<JsonObject>().Where(r => megas.ContainsKey(r["megaTaskId"].Str() ?? "") && (string.IsNullOrEmpty(r["projectId"].Str()) || r["projectId"].Str() == projectId)).Reverse())
            {
                var copy = (JsonObject)result.DeepClone();
                copy["modelId"] = result["assignedModelId"]?.DeepClone();
                copy.Remove("logPath");
                Add(copy, new JsonObject(), true, idx++);
            }
        }

        var pagedSlice = metadata.Skip(offset).Take(limit).ToList();
        var sessions = new JsonArray();
        foreach (var item in pagedSlice)
        {
            var logPath = item.part["logPath"].Str();
            var sessionOpt = new JsonObject
            {
                ["projectId"] = projectId,
                ["row"] = item.record.DeepClone(),
                ["part"] = item.part.DeepClone(),
                ["historical"] = item.historical,
                ["index"] = item.index,
                ["execution"] = execution.DeepClone(),
                ["tail"] = ""
            };
            var sess = AssignmentSession(sessionOpt);
            if (sess != null) sessions.Add((JsonNode)sess);
        }

        return new JsonObject
        {
            ["sessions"] = sessions,
            ["total"] = metadata.Count,
            ["offset"] = offset,
            ["limit"] = limit
        };
    }
}
