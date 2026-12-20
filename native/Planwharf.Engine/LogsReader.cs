using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

/// <summary>
/// Trusted file roots and in-memory state passed to <see cref="LogsReader"/>.
/// Callers never supply arbitrary file paths; every file path is derived from trusted
/// roots or validated against them with containment and reparse-point checks.
/// </summary>
public sealed record LogsSourceContext(
    string DataFolder,
    string AttemptsFolder,
    NotebookPlan? Plan,
    JsonObject? Store,
    string? ProjectName = null);

/// <summary>
/// Reads and normalizes retained Engine, Worker, and Lead log evidence from trusted
/// Planwharf files and orchestrator state without mutating historical files.
/// </summary>
public static partial class LogsReader
{
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    static readonly Regex DiaryLinePrefix = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}(?:\.\d{3})?) (?<msg>.*)$",
        RegexOptions.CultureInvariant);
    static readonly Regex SafeIdPattern = new(@"^[A-Za-z0-9_-]{1,120}$", RegexOptions.CultureInvariant);

    public static LogsResult Read(
        LogsQuery query,
        LogsSourceContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var projectName = ResolveProjectName(query.ProjectId, context);
        if (string.IsNullOrWhiteSpace(query.ProjectId) || !Logs.IsValidRangeMinutes(query.RangeMinutes))
            return Logs.Query(query, [], projectName);

        var otherMarkers = CollectOtherProjectMarkers(query.ProjectId, context.Plan);
        var entries = new List<LogEntry>();
        var missingSources = new List<string>();
        var warnings = new List<string>();
        var malformedCount = 0;
        var sequence = 0L;

        if (query.SourceFilter is null or LogSourceKind.Engine)
        {
            try
            {
                ReadEngineSources(
                    query,
                    context,
                    otherMarkers,
                    entries,
                    missingSources,
                    warnings,
                    ref malformedCount,
                    ref sequence,
                    cancellationToken);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                // One broken source must not hide the others: say which one and why (owner, 17 December 2026).
                warnings.Add(Unreadable("engine", failure));
            }
        }

        if (query.SourceFilter is null or LogSourceKind.Worker)
        {
            try
            {
                ReadWorkerSources(
                    query,
                    context,
                    entries,
                    missingSources,
                    warnings,
                    ref malformedCount,
                    ref sequence,
                    cancellationToken);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                // One broken source must not hide the others: say which one and why (owner, 17 December 2026).
                warnings.Add(Unreadable("worker", failure));
            }
        }

        if (query.SourceFilter is null or LogSourceKind.Lead)
        {
            try
            {
                ReadLeadSources(
                    query,
                    context,
                    entries,
                    missingSources,
                    warnings,
                    ref malformedCount,
                    ref sequence,
                    cancellationToken);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                // One broken source must not hide the others: say which one and why (owner, 17 December 2026).
                warnings.Add(Unreadable("lead", failure));
            }
        }

        return Logs.Query(
            query,
            entries,
            projectName,
            malformedCount: malformedCount,
            missingSources: missingSources,
            warnings: warnings);
    }

    // A field inside a node that may be text, a number or a list instead of an object: null then, never an error.
    static JsonNode? At(JsonNode? node, string key) => node is JsonObject obj ? obj[key] : null;

    static string Unreadable(string source, Exception failure) =>
        $"Could not read the {source} logs: {failure.GetType().Name}: {failure.Message}";

    static string ResolveProjectName(string projectId, LogsSourceContext context)
    {
        if (!string.IsNullOrWhiteSpace(context.ProjectName))
            return context.ProjectName;
        var project = (context.Plan?.Projects ?? []).FirstOrDefault(p => string.Equals(p.Id, projectId, StringComparison.Ordinal));
        return !string.IsNullOrWhiteSpace(project?.Name) ? project!.Name! : projectId;
    }

    static IReadOnlyList<string> CollectOtherProjectMarkers(string projectId, NotebookPlan? plan)
    {
        var markers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in plan?.Projects ?? [])
        {
            if (string.Equals(project.Id, projectId, StringComparison.Ordinal))
                continue;
            if (!string.IsNullOrWhiteSpace(project.Id))
                markers.Add(project.Id.Trim());
            if (!string.IsNullOrWhiteSpace(project.Name) && project.Name!.Trim().Length >= 3)
                markers.Add(project.Name.Trim());
            if (!string.IsNullOrWhiteSpace(project.Folder))
            {
                var folder = project.Folder!.Trim();
                markers.Add(folder);
                markers.Add(folder.Replace('\\', '/'));
            }
        }
        return markers.Where(m => m.Length > 0).ToArray();
    }

    static bool ReferencesOtherProject(string text, IReadOnlyList<string> otherMarkers)
    {
        if (string.IsNullOrEmpty(text) || otherMarkers.Count == 0)
            return false;
        var normalized = text.Replace('\\', '/');
        foreach (var marker in otherMarkers)
        {
            if (marker.Contains('/', StringComparison.Ordinal) || marker.Contains('\\', StringComparison.Ordinal))
            {
                if (normalized.Contains(marker.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    return true;
                continue;
            }
            if (ContainsWholeToken(text, marker))
                return true;
        }
        return false;
    }

    static bool ContainsWholeToken(string text, string token)
    {
        var index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var beforeOk = index == 0 || !IsTokenChar(text[index - 1]);
            var afterIndex = index + token.Length;
            var afterOk = afterIndex >= text.Length || !IsTokenChar(text[afterIndex]);
            if (beforeOk && afterOk)
                return true;
            index += token.Length;
        }
        return false;
    }

    static bool IsTokenChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '-';

    static void ReadEngineSources(
        LogsQuery query,
        LogsSourceContext context,
        IReadOnlyList<string> otherMarkers,
        List<LogEntry> entries,
        List<string> missingSources,
        List<string> warnings,
        ref int malformedCount,
        ref long sequence,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 1. Engine-wide diary (native-csharp.log)
        if (!string.IsNullOrWhiteSpace(context.DataFolder) && !IsUninitializedDirectory(context.DataFolder))
        {
            var diaryPath = ResolveTrustedFile(context.DataFolder, "native-csharp.log");
            if (diaryPath is not null)
            {
                var read = ReadBoundedLines(diaryPath, ct);
                if (read.Missing)
                {
                    // Missing diary is normal before first C# connection start or in isolated unit fixtures.
                }
                else if (read.Error is not null)
                {
                    missingSources.Add($"Engine diary unavailable: {read.Error}");
                }
                else
                {
                    if (read.Tailed)
                        warnings.Add("Engine diary was truncated to the newest 2 MiB.");
                    AppendDiaryEntries(read, query.LocalZone, otherMarkers, entries, ref sequence);
                }
            }
            else
            {
                missingSources.Add("Engine diary path rejected by containment check.");
            }
        }

        // 2. Retained project timeline events & projects[projectId].log (deduplicating NOTE entries).
        var store = context.Store;
        if (store is null) return;

        var seenNotes = new HashSet<(string At, string Text)>();
        if (At(store["execution"], "timeline") is JsonArray timeline)
        {
            var idx = 0;
            foreach (var item in timeline)
            {
                ct.ThrowIfCancellationRequested();
                idx++;
                if (item is not JsonObject ev)
                {
                    malformedCount++;
                    continue;
                }
                if (!string.Equals(Str(ev["projectId"]), query.ProjectId, StringComparison.Ordinal))
                    continue;

                var type = Str(ev["type"]) ?? "EVENT";
                var summary = Str(ev["summary"]) ?? type;
                var createdAt = Str(ev["createdAt"]);
                var (tsUtc, tsProv) = Logs.ParseSourceTimestamp(createdAt);
                var refObj = ev["reference"] as JsonObject;
                var megaId = Str(refObj?["megaTaskId"]);
                var subId = Str(refObj?["subTaskId"]);
                var attemptId = Str(refObj?["attemptId"]);
                var id = Str(ev["id"]) is { Length: > 0 } evId ? $"eng-ev-{evId}" : $"eng-ev-{idx}";

                if (string.Equals(type, "NOTE", StringComparison.Ordinal) && createdAt is not null)
                    seenNotes.Add((createdAt, summary));

                var message = string.IsNullOrWhiteSpace(summary) ? type : $"{type}: {summary}";
                entries.Add(new LogEntry(
                    Id: id,
                    Source: LogSourceKind.Engine,
                    Scope: "project",
                    ProjectId: query.ProjectId,
                    JobId: null,
                    MegaTaskId: megaId,
                    SubTaskId: subId,
                    AttemptId: attemptId,
                    Actor: "Engine",
                    Provider: Str(refObj?["provider"]),
                    Model: Str(refObj?["cli"]),
                    TimestampUtc: tsUtc,
                    TimestampRaw: createdAt,
                    TimestampProvenance: tsProv,
                    Message: message,
                    Command: null,
                    CommandExitCode: null,
                    ProviderExitCode: null,
                    CheckOutcome: null,
                    EvidenceProvenance: EvidenceProvenance.Metadata,
                    Truncated: false,
                    Sequence: ++sequence));
            }
        }

        var row = (store["projects"] as JsonObject)?[query.ProjectId] as JsonObject;
        if (row?["log"] is JsonArray projectLog)
        {
            var idx = 0;
            foreach (var item in projectLog)
            {
                ct.ThrowIfCancellationRequested();
                idx++;
                if (item is not JsonObject line)
                {
                    malformedCount++;
                    continue;
                }
                var at = Str(line["at"]);
                var text = Str(line["text"]) ?? "";
                var truncatedNote = text.Length > 2000 ? text[..2000] : text;
                if (at is not null && (seenNotes.Contains((at, text)) || seenNotes.Contains((at, truncatedNote))))
                    continue;

                var (tsUtc, tsProv) = Logs.ParseSourceTimestamp(at);
                entries.Add(new LogEntry(
                    Id: $"eng-note-{idx}",
                    Source: LogSourceKind.Engine,
                    Scope: "project",
                    ProjectId: query.ProjectId,
                    JobId: Str(row["jobId"]),
                    MegaTaskId: Str(row["megaTaskId"]),
                    SubTaskId: null,
                    AttemptId: null,
                    Actor: "Engine",
                    Provider: null,
                    Model: null,
                    TimestampUtc: tsUtc,
                    TimestampRaw: at,
                    TimestampProvenance: tsProv,
                    Message: text,
                    Command: null,
                    CommandExitCode: null,
                    ProviderExitCode: null,
                    CheckOutcome: null,
                    EvidenceProvenance: EvidenceProvenance.Metadata,
                    Truncated: false,
                    Sequence: ++sequence));
            }
        }
    }

    static void AppendDiaryEntries(
        BoundedReadResult read,
        TimeZoneInfo? localZone,
        IReadOnlyList<string> otherMarkers,
        List<LogEntry> entries,
        ref long sequence)
    {
        var pendingIdx = -1;
        for (var i = 0; i < read.Lines.Count; i++)
        {
            var line = read.Lines[i];
            if (line.Oversized)
            {
                pendingIdx = -1;
                entries.Add(new LogEntry(
                    Id: $"eng-diary-oversized-{i + 1}",
                    Source: LogSourceKind.Engine,
                    Scope: "engine",
                    ProjectId: null,
                    JobId: null,
                    MegaTaskId: null,
                    SubTaskId: null,
                    AttemptId: null,
                    Actor: "Engine",
                    Provider: null,
                    Model: null,
                    TimestampUtc: null,
                    TimestampRaw: null,
                    TimestampProvenance: TimestampProvenance.Missing,
                    Message: $"[Omitted oversized diary line ({line.ByteLength} bytes)]",
                    Command: null,
                    CommandExitCode: null,
                    ProviderExitCode: null,
                    CheckOutcome: null,
                    EvidenceProvenance: EvidenceProvenance.Metadata,
                    Truncated: true,
                    Sequence: ++sequence));
                continue;
            }

            if (string.IsNullOrWhiteSpace(line.Text))
                continue;

            var match = DiaryLinePrefix.Match(line.Text);
            if (match.Success)
            {
                var rawTs = match.Groups["ts"].Value;
                var msg = match.Groups["msg"].Value;
                if (ReferencesOtherProject(msg, otherMarkers))
                {
                    pendingIdx = -1;
                    continue;
                }

                var (tsUtc, tsProv) = Logs.ParseDiaryTimestamp(rawTs, localZone);
                entries.Add(new LogEntry(
                    Id: $"eng-diary-{i + 1}",
                    Source: LogSourceKind.Engine,
                    Scope: "engine",
                    ProjectId: null,
                    JobId: null,
                    MegaTaskId: null,
                    SubTaskId: null,
                    AttemptId: null,
                    Actor: "Engine",
                    Provider: null,
                    Model: null,
                    TimestampUtc: tsUtc,
                    TimestampRaw: rawTs,
                    TimestampProvenance: tsProv,
                    Message: msg,
                    Command: null,
                    CommandExitCode: null,
                    ProviderExitCode: null,
                    CheckOutcome: null,
                    EvidenceProvenance: EvidenceProvenance.Metadata,
                    Truncated: false,
                    Sequence: ++sequence));
                pendingIdx = entries.Count - 1;
            }
            else
            {
                if (ReferencesOtherProject(line.Text, otherMarkers))
                    continue;

                if (pendingIdx >= 0 && entries[pendingIdx].Message.Length + 1 + line.Text.Length <= LogsLimits.MaxMessageChars)
                {
                    var prev = entries[pendingIdx];
                    entries[pendingIdx] = prev with { Message = prev.Message + "\n" + line.Text };
                }
                else
                {
                    pendingIdx = -1;
                    entries.Add(new LogEntry(
                        Id: $"eng-diary-{i + 1}",
                        Source: LogSourceKind.Engine,
                        Scope: "engine",
                        ProjectId: null,
                        JobId: null,
                        MegaTaskId: null,
                        SubTaskId: null,
                        AttemptId: null,
                        Actor: "Engine",
                        Provider: null,
                        Model: null,
                        TimestampUtc: null,
                        TimestampRaw: null,
                        TimestampProvenance: TimestampProvenance.Missing,
                        Message: line.Text,
                        Command: null,
                        CommandExitCode: null,
                        ProviderExitCode: null,
                        CheckOutcome: null,
                        EvidenceProvenance: EvidenceProvenance.Metadata,
                        Truncated: false,
                        Sequence: ++sequence));
                }
            }
        }
    }

    static void ReadLeadSources(
        LogsQuery query,
        LogsSourceContext context,
        List<LogEntry> entries,
        List<string> missingSources,
        List<string> warnings,
        ref int malformedCount,
        ref long sequence,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 1. invocations.jsonl (orchestrator / supervisor rows matching projectId)
        if (!string.IsNullOrWhiteSpace(context.AttemptsFolder) && !IsUninitializedDirectory(context.AttemptsFolder))
        {
            var invPath = ResolveTrustedFile(context.AttemptsFolder, "invocations.jsonl");
            if (invPath is null)
            {
                missingSources.Add("Lead invocations path rejected by containment check.");
            }
            else
            {
                var read = ReadBoundedLines(invPath, ct);
                if (read.Error is not null)
                {
                    missingSources.Add($"Lead invocations unavailable: {read.Error}");
                }
                else if (!read.Missing)
                {
                    if (read.Tailed)
                        warnings.Add("Lead invocations log was truncated to the newest 2 MiB.");
                    // invocations.jsonl is append-only (Start writes RUNNING, Finish appends updated record with same id).
                    // Keep the latest record per invocation id while preserving order.
                    var latestById = new Dictionary<string, (JsonObject Row, int LineNo)>(StringComparer.Ordinal);
                    var anonRows = new List<(JsonObject Row, int LineNo)>();
                    var order = new List<string>();
                    for (var i = 0; i < read.Lines.Count; i++)
                    {
                        var line = read.Lines[i];
                        if (line.Oversized)
                        {
                            malformedCount++;
                            continue;
                        }
                        if (string.IsNullOrWhiteSpace(line.Text)) continue;
                        var obj = TryParseJsonObject(line.Text);
                        if (obj is null)
                        {
                            malformedCount++;
                            continue;
                        }
                        var id = Str(obj["id"]);
                        if (string.IsNullOrEmpty(id))
                        {
                            anonRows.Add((obj, i + 1));
                            continue;
                        }
                        if (!latestById.ContainsKey(id)) order.Add(id);
                        latestById[id] = (obj, i + 1);
                    }

                    foreach (var id in order)
                        AppendLeadInvocation(latestById[id].Row, latestById[id].LineNo, query.ProjectId, entries, ref sequence);
                    foreach (var (row, lineNo) in anonRows)
                        AppendLeadInvocation(row, lineNo, query.ProjectId, entries, ref sequence);
                }
            }

            // 2. Captured lead stream/diagnostic receipts (logs/lead.receipts.jsonl and optional logs/lead-<projectId>.receipts.jsonl)
            ReadLeadReceiptsFile(context.AttemptsFolder, Path.Combine("logs", "lead.receipts.jsonl"), "lead-rcpt", query.ProjectId, entries, missingSources, warnings, ref malformedCount, ref sequence, ct);
            if (SafeIdPattern.IsMatch(query.ProjectId))
                ReadLeadReceiptsFile(context.AttemptsFolder, Path.Combine("logs", $"lead-{query.ProjectId}.receipts.jsonl"), "lead-proj-rcpt", query.ProjectId, entries, missingSources, warnings, ref malformedCount, ref sequence, ct);
        }

        // 3. Retained store.asks records matching projectId (never expose unredacted secrets)
        if (context.Store?["asks"] is JsonArray asks)
        {
            var idx = 0;
            foreach (var item in asks)
            {
                ct.ThrowIfCancellationRequested();
                idx++;
                if (item is not JsonObject ask)
                {
                    malformedCount++;
                    continue;
                }
                if (!string.Equals(Str(ask["projectId"]), query.ProjectId, StringComparison.Ordinal))
                    continue;

                var at = Str(ask["at"]) ?? Str(ask["createdAt"]);
                var (tsUtc, tsProv) = Logs.ParseSourceTimestamp(at);
                var modelId = Str(ask["orchestratorId"]);
                var order = Str(ask["order"]);
                var diagMsg = Str(At(ask["diagnostic"], "message"));
                var err = Str(ask["error"]);
                var fail = Str(ask["failure"]);
                var summaryParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(order))
                    summaryParts.Add($"Lead order: {order}");
                else
                    summaryParts.Add("Lead chat turn");
                if (!string.IsNullOrWhiteSpace(fail))
                    summaryParts.Add($"failure={fail}");
                if (!string.IsNullOrWhiteSpace(diagMsg))
                    summaryParts.Add(diagMsg);
                else if (!string.IsNullOrWhiteSpace(err))
                    summaryParts.Add(err);
                else if (Str(ask["question"]) is { Length: > 0 } q)
                    summaryParts.Add($"Q: {ClipLine(q, 160)}");

                var actor = !string.IsNullOrWhiteSpace(modelId) ? $"Lead · {modelId}" : "Lead";
                entries.Add(new LogEntry(
                    Id: $"lead-ask-{idx}",
                    Source: LogSourceKind.Lead,
                    Scope: "project",
                    ProjectId: query.ProjectId,
                    JobId: null,
                    MegaTaskId: null,
                    SubTaskId: null,
                    AttemptId: null,
                    Actor: actor,
                    Provider: null,
                    Model: modelId,
                    TimestampUtc: tsUtc,
                    TimestampRaw: at,
                    TimestampProvenance: tsProv,
                    Message: string.Join(" · ", summaryParts),
                    Command: null,
                    CommandExitCode: null,
                    ProviderExitCode: null,
                    CheckOutcome: null,
                    EvidenceProvenance: EvidenceProvenance.Metadata,
                    Truncated: false,
                    Sequence: ++sequence));
            }
        }
    }

    static void AppendLeadInvocation(
        JsonObject row,
        int lineNo,
        string projectId,
        List<LogEntry> entries,
        ref long sequence)
    {
        var role = Str(row["role"]);
        if (role is not ("orchestrator" or "supervisor"))
            return;
        if (!string.Equals(Str(row["projectId"]), projectId, StringComparison.Ordinal))
            return;

        var rawTs = Str(row["endTime"]) ?? Str(row["timestamp"]) ?? Str(row["startTime"]);
        var (tsUtc, tsProv) = Logs.ParseSourceTimestamp(rawTs);
        var provider = Str(row["provider"]);
        var model = Str(row["model"]) ?? Str(row["modelId"]);
        var status = Str(row["status"]) ?? "UNKNOWN";
        var reason = Str(row["reason"]);
        var processExit = Int(row["processExit"]);
        var roleLabel = role == "supervisor" ? "Supervisor" : "Lead";
        var actor = !string.IsNullOrWhiteSpace(model) ? $"{roleLabel} · {model}" : roleLabel;
        var msg = string.IsNullOrWhiteSpace(reason)
            ? $"{roleLabel} invocation {status}"
            : $"{roleLabel} invocation {status}: {reason}";
        var id = Str(row["id"]) is { Length: > 0 } rowId ? $"lead-inv-{rowId}" : $"lead-inv-{lineNo}";

        entries.Add(new LogEntry(
            Id: id,
            Source: LogSourceKind.Lead,
            Scope: "project",
            ProjectId: projectId,
            JobId: null,
            MegaTaskId: Str(row["megaTaskId"]),
            SubTaskId: Str(row["subTaskId"]),
            AttemptId: Str(row["attemptId"]),
            Actor: actor,
            Provider: provider,
            Model: model,
            TimestampUtc: tsUtc,
            TimestampRaw: rawTs,
            TimestampProvenance: tsProv,
            Message: msg,
            Command: null,
            CommandExitCode: null,
            ProviderExitCode: processExit,
            CheckOutcome: null,
            EvidenceProvenance: EvidenceProvenance.Metadata,
            Truncated: false,
            Sequence: ++sequence));
    }

    static void ReadLeadReceiptsFile(
        string attemptsFolder,
        string relativePath,
        string idPrefix,
        string projectId,
        List<LogEntry> entries,
        List<string> missingSources,
        List<string> warnings,
        ref int malformedCount,
        ref long sequence,
        CancellationToken ct)
    {
        var path = ResolveTrustedFile(attemptsFolder, relativePath);
        if (path is null)
        {
            missingSources.Add("Lead stream receipts path rejected by containment check.");
            return;
        }
        var read = ReadBoundedLines(path, ct);
        if (read.Missing) return;
        if (read.Error is not null)
        {
            missingSources.Add($"Lead stream receipts unavailable: {read.Error}");
            return;
        }
        if (read.Tailed)
            warnings.Add("Lead stream receipts were truncated to the newest 2 MiB.");

        for (var i = 0; i < read.Lines.Count; i++)
        {
            var line = read.Lines[i];
            if (line.Oversized) { malformedCount++; continue; }
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            var obj = TryParseJsonObject(line.Text);
            if (obj is null) { malformedCount++; continue; }
            if (!string.Equals(Str(obj["projectId"]), projectId, StringComparison.Ordinal))
                continue;

            var rawTs = Str(obj["receivedAt"]) ?? Str(obj["timestamp"]);
            var (tsUtc, tsProv) = Logs.ParseSourceTimestamp(rawTs);
            if (tsProv != TimestampProvenance.Missing && Str(obj["receivedAt"]) is not null && Str(obj["timestamp"]) is null)
                tsProv = TimestampProvenance.CapturedReceipt;

            var provider = Str(obj["provider"]);
            var model = Str(obj["model"]) ?? Str(obj["modelId"]);
            var roleLabel = Str(obj["role"]) == "supervisor" ? "Supervisor" : "Lead";
            var actor = !string.IsNullOrWhiteSpace(model) ? $"{roleLabel} · {model}" : roleLabel;
            var command = Str(obj["command"]);
            var processExit = Int(obj["processExit"]);
            var msg = Str(obj["message"]) ?? Str(obj["event"]) ?? "Lead stream event";
            var output = Str(obj["output"]);

            string? checkOutcome = null;
            var evProv = EvidenceProvenance.Metadata;
            if (!string.IsNullOrWhiteSpace(command))
            {
                (checkOutcome, evProv, _) = Logs.ClassifyCommand(
                    command,
                    observedCommandExitCode: null,
                    providerExitCode: processExit,
                    output: output,
                    reportedStatus: Str(obj["status"]));
            }

            entries.Add(new LogEntry(
                Id: $"{idPrefix}-{i + 1}",
                Source: LogSourceKind.Lead,
                Scope: "project",
                ProjectId: projectId,
                JobId: null,
                MegaTaskId: Str(obj["megaTaskId"]),
                SubTaskId: null,
                AttemptId: null,
                Actor: actor,
                Provider: provider,
                Model: model,
                TimestampUtc: tsUtc,
                TimestampRaw: rawTs,
                TimestampProvenance: tsProv,
                Message: msg,
                Command: command,
                CommandExitCode: null,
                ProviderExitCode: processExit,
                CheckOutcome: checkOutcome,
                EvidenceProvenance: evProv,
                Truncated: false,
                Sequence: ++sequence,
                Output: output));
        }
    }

    sealed class AttemptMeta
    {
        public required string AttemptId { get; init; }
        public string? JobId { get; set; }
        public string? MegaTaskId { get; set; }
        public string? SubTaskId { get; set; }
        public string? ModelId { get; set; }
        public string? Actor { get; set; }
        public string? Provider { get; set; }
        public string? Model { get; set; }
        public string? LogPath { get; set; }
        public string? ExitPath { get; set; }
        public string? ResultPath { get; set; }
        public string? StartedAt { get; set; }
        public string? FinishedAt { get; set; }
        public int? ProviderExitCode { get; set; }
        public JsonObject? ResultObject { get; set; }
        public List<JsonObject> HistoricalChecks { get; } = [];
    }

    static void ReadWorkerSources(
        LogsQuery query,
        LogsSourceContext context,
        List<LogEntry> entries,
        List<string> missingSources,
        List<string> warnings,
        ref int malformedCount,
        ref long sequence,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var attempts = new Dictionary<string, AttemptMeta>(StringComparer.Ordinal);
        var order = new List<string>();
        AttemptMeta EnsureAttempt(string attemptId)
        {
            if (!attempts.TryGetValue(attemptId, out var meta))
            {
                meta = new AttemptMeta { AttemptId = attemptId };
                attempts[attemptId] = meta;
                order.Add(attemptId);
            }
            return meta;
        }

        var store = context.Store;
        var megaIds = new HashSet<string>(StringComparer.Ordinal);
        var megaToJob = new Dictionary<string, string>(StringComparer.Ordinal);
        if (At(store?["execution"], "megaTasks") is JsonArray megas)
        {
            foreach (var mega in megas.OfType<JsonObject>())
            {
                if (!string.Equals(Str(mega["projectId"]), query.ProjectId, StringComparison.Ordinal))
                    continue;
                var megaId = Str(mega["id"]);
                if (string.IsNullOrEmpty(megaId)) continue;
                megaIds.Add(megaId);
                if (Str(mega["taskId"]) is { Length: > 0 } jobId)
                    megaToJob[megaId] = jobId;
            }
        }

        if (At(store?["execution"], "subTasks") is JsonArray subs)
        {
            foreach (var sub in subs.OfType<JsonObject>())
            {
                var megaId = Str(sub["megaTaskId"]);
                if (string.IsNullOrEmpty(megaId) || !megaIds.Contains(megaId))
                    continue;
                var subId = Str(sub["id"]);
                var jobId = megaToJob.GetValueOrDefault(megaId);
                var modelId = Str(sub["assignedModelId"]);
                var provider = Str(sub["provider"]) ?? Str(sub["proposedProvider"]);
                var model = Str(sub["cli"]) ?? Str(sub["proposedCli"]);

                foreach (var aidNode in sub["attemptIds"] as JsonArray ?? [])
                {
                    var aid = Str(aidNode);
                    if (string.IsNullOrEmpty(aid)) continue;
                    var meta = EnsureAttempt(aid);
                    meta.JobId ??= jobId;
                    meta.MegaTaskId ??= megaId;
                    meta.SubTaskId ??= subId;
                    meta.ModelId ??= modelId;
                    meta.Provider ??= provider;
                    meta.Model ??= model;
                }

                if (sub["historicalCheckEntries"] is JsonArray hist)
                {
                    foreach (var check in hist.OfType<JsonObject>())
                    {
                        var aid = Str(check["attemptId"]) ?? Str((check["rawEvidence"] as JsonObject)?["attemptId"]);
                        if (string.IsNullOrEmpty(aid)) continue;
                        var meta = EnsureAttempt(aid);
                        meta.JobId ??= jobId;
                        meta.MegaTaskId ??= megaId;
                        meta.SubTaskId ??= subId;
                        meta.HistoricalChecks.Add(check);
                    }
                }
            }
        }

        if (At(store?["execution"], "results") is JsonArray results)
        {
            foreach (var res in results.OfType<JsonObject>())
            {
                var megaId = Str(res["megaTaskId"]);
                var resProj = Str(res["projectId"]);
                var mine = !string.IsNullOrEmpty(megaId) ? megaIds.Contains(megaId) : string.Equals(resProj, query.ProjectId, StringComparison.Ordinal);
                if (!mine) continue;

                var aid = Str(res["attemptId"]);
                if (string.IsNullOrEmpty(aid)) continue;
                var meta = EnsureAttempt(aid);
                meta.MegaTaskId ??= megaId;
                meta.SubTaskId ??= Str(res["subTaskId"]);
                meta.JobId ??= !string.IsNullOrEmpty(megaId) ? megaToJob.GetValueOrDefault(megaId) : null;
                meta.ModelId ??= Str(res["assignedModelId"]) ?? Str(res["modelId"]);
                meta.Provider ??= Str(res["provider"]);
                meta.Model ??= Str(res["cli"]);
                meta.LogPath ??= Str(res["logPath"]);
                meta.ExitPath ??= Str(res["exitPath"]);
                meta.ResultPath ??= Str(res["evidencePath"]);
                meta.StartedAt ??= Str(res["startedAt"]);
                meta.FinishedAt ??= Str(res["createdAt"]);
                meta.ProviderExitCode ??= Int(res["exitCode"]);
                meta.ResultObject = res;
            }
        }

        var row = (store?["projects"] as JsonObject)?[query.ProjectId] as JsonObject;
        CollectDispatchAttempts(row?["dispatch"] as JsonArray, query.ProjectId, megaToJob, EnsureAttempt);
        if (store?["workerHistory"] is JsonArray history)
        {
            foreach (var item in history.OfType<JsonObject>())
            {
                if (!string.Equals(Str(item["id"]), query.ProjectId, StringComparison.Ordinal))
                    continue;
                CollectDispatchAttempts(item["dispatch"] as JsonArray, query.ProjectId, megaToJob, EnsureAttempt);
            }
        }
        if (store?["researches"] is JsonArray researches)
        {
            foreach (var r in researches.OfType<JsonObject>())
            {
                if (!string.Equals(Str(r["projectId"]), query.ProjectId, StringComparison.Ordinal))
                    continue;
                var aid = Str(r["attemptId"]);
                if (string.IsNullOrEmpty(aid)) continue;
                var meta = EnsureAttempt(aid);
                meta.MegaTaskId ??= Str(r["megaTaskId"]);
                meta.ModelId ??= Str(r["modelId"]);
                meta.LogPath ??= Str(r["logPath"]);
                meta.ExitPath ??= Str(r["exitPath"]);
                meta.ResultPath ??= Str(r["resultPath"]);
                meta.StartedAt ??= Str(r["startedAt"]);
            }
        }

        // Read attempts.json strictly scoped to this project (including its research megaTasks).
        if (!string.IsNullOrWhiteSpace(context.AttemptsFolder) && !IsUninitializedDirectory(context.AttemptsFolder))
        {
            var attemptsPath = ResolveTrustedFile(context.AttemptsFolder, "attempts.json");
            if (attemptsPath is null)
            {
                missingSources.Add("Attempts store path rejected by containment check.");
            }
            else if (File.Exists(attemptsPath))
            {
                try
                {
                    var bytes = ReadBoundedBytes(attemptsPath, out _);
                    if (JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')) is JsonObject attemptsObj
                        && attemptsObj["attempts"] is JsonArray arr)
                    {
                        foreach (var item in arr.OfType<JsonObject>())
                        {
                            var itemProj = Str(item["projectId"]);
                            var itemMega = Str(item["megaTaskId"]);
                            var isResearchMine = itemProj is not null && itemProj.StartsWith("research:", StringComparison.Ordinal)
                                && megaIds.Contains(itemProj["research:".Length..]);
                            if (!string.Equals(itemProj, query.ProjectId, StringComparison.Ordinal) && !isResearchMine)
                                continue;

                            var aid = Str(item["id"]);
                            if (string.IsNullOrEmpty(aid)) continue;
                            var meta = EnsureAttempt(aid);
                            meta.MegaTaskId ??= itemMega;
                            meta.SubTaskId ??= Str(item["subTaskId"]) ?? Str(item["taskId"]);
                            meta.ModelId ??= Str(item["modelId"]);
                            meta.ResultPath ??= Str(item["resultPath"]);
                            meta.ProviderExitCode ??= Int(item["exitCode"]);
                        }
                    }
                    else
                    {
                        malformedCount++;
                    }
                }
                catch (JsonException) { malformedCount++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    missingSources.Add("Attempts store unavailable.");
                }
            }

            // Enrich worker attempts from invocations.jsonl (metadata-only worker start/end/processExit)
            var invPath = ResolveTrustedFile(context.AttemptsFolder, "invocations.jsonl");
            if (invPath is not null && File.Exists(invPath))
            {
                var invRead = ReadBoundedLines(invPath, ct);
                if (!invRead.Missing && invRead.Error is null)
                {
                    foreach (var line in invRead.Lines)
                    {
                        if (line.Oversized || string.IsNullOrWhiteSpace(line.Text)) continue;
                        var obj = TryParseJsonObject(line.Text);
                        if (obj is null || Str(obj["role"]) != "worker") continue;
                        if (!string.Equals(Str(obj["projectId"]), query.ProjectId, StringComparison.Ordinal)) continue;
                        var aid = Str(obj["attemptId"]);
                        if (string.IsNullOrEmpty(aid)) continue;
                        var meta = EnsureAttempt(aid);
                        meta.MegaTaskId ??= Str(obj["megaTaskId"]);
                        meta.SubTaskId ??= Str(obj["subTaskId"]);
                        meta.ModelId ??= Str(obj["modelId"]);
                        meta.Provider ??= Str(obj["provider"]);
                        meta.Model ??= Str(obj["model"]);
                        meta.StartedAt ??= Str(obj["startTime"]) ?? Str(obj["timestamp"]);
                        meta.FinishedAt = Str(obj["endTime"]) ?? meta.FinishedAt;
                        meta.ProviderExitCode = Int(obj["processExit"]) ?? meta.ProviderExitCode;
                        meta.ExitPath ??= Str(obj["exitPath"]);
                        meta.ResultPath ??= Str(obj["resultPath"]);
                    }
                }
            }
        }

        foreach (var aid in order)
        {
            ct.ThrowIfCancellationRequested();
            var meta = attempts[aid];
            ReadSingleWorkerAttempt(meta, query, context, entries, missingSources, warnings, ref malformedCount, ref sequence, ct);
        }
    }

    static void CollectDispatchAttempts(
        JsonArray? dispatch,
        string projectId,
        Dictionary<string, string> megaToJob,
        Func<string, AttemptMeta> ensureAttempt)
    {
        if (dispatch is null) return;
        foreach (var part in dispatch.OfType<JsonObject>())
        {
            var aid = Str(part["attemptId"]);
            if (string.IsNullOrEmpty(aid)) continue;
            var meta = ensureAttempt(aid);
            var megaId = Str(part["megaTaskId"]);
            meta.MegaTaskId ??= megaId;
            meta.SubTaskId ??= Str(part["subTaskId"]);
            if (!string.IsNullOrEmpty(megaId))
                meta.JobId ??= megaToJob.GetValueOrDefault(megaId);
            meta.ModelId ??= Str(part["modelId"]);
            meta.Actor ??= FormatWorkerActor(Str(part["label"]), meta.ModelId, Str(part["cli"]));
            meta.Provider ??= Str(part["provider"]);
            meta.Model ??= Str(part["cli"]);
            meta.LogPath ??= Str(part["logPath"]);
            meta.ExitPath ??= Str(part["exitPath"]);
            meta.ResultPath ??= Str(part["structuredResultPath"]) ?? Str(part["resultPath"]);
            meta.StartedAt ??= Str(part["startedAt"]);
        }
    }

    static void ReadSingleWorkerAttempt(
        AttemptMeta meta,
        LogsQuery query,
        LogsSourceContext context,
        List<LogEntry> entries,
        List<string> missingSources,
        List<string> warnings,
        ref int malformedCount,
        ref long sequence,
        CancellationToken ct)
    {
        var actor = meta.Actor ?? FormatWorkerActor(null, meta.ModelId, meta.Model);
        string? exitCreatedAt = null;
        int? exitProviderCode = meta.ProviderExitCode;
        var emittedExitEntry = false;

        // 1. Read exit.json if available and contained
        string? trustedExitPath = null;
        if (!string.IsNullOrWhiteSpace(meta.ExitPath))
        {
            trustedExitPath = ResolveTrustedCandidatePath(meta.ExitPath, context.DataFolder, context.AttemptsFolder);
            if (trustedExitPath is null)
                missingSources.Add($"Worker exit path for {meta.AttemptId} rejected by containment check.");
        }
        else if (!string.IsNullOrWhiteSpace(context.AttemptsFolder) && SafeIdPattern.IsMatch(meta.AttemptId))
        {
            trustedExitPath = ResolveTrustedFile(context.AttemptsFolder, Path.Combine("results", meta.AttemptId + ".exit.json"));
        }

        if (trustedExitPath is not null && File.Exists(trustedExitPath))
        {
            try
            {
                var bytes = ReadBoundedBytes(trustedExitPath, out _);
                if (JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')) is JsonObject exitObj)
                {
                    var exitAttempt = Str(exitObj["attemptId"]);
                    if (string.IsNullOrEmpty(exitAttempt) || string.Equals(exitAttempt, meta.AttemptId, StringComparison.Ordinal))
                    {
                        exitProviderCode = Int(exitObj["exitCode"]) ?? exitProviderCode;
                        exitCreatedAt = Str(exitObj["createdAt"]);
                        meta.Provider ??= Str(exitObj["provider"]);
                        meta.Model ??= Str(exitObj["model"]);
                        var timedOut = Bool(exitObj["timedOut"]);
                        var launchFailed = Bool(exitObj["launchFailed"]);
                        var errText = Str(exitObj["error"]);
                        var sigText = Str(exitObj["signal"]);
                        var (tsUtc, tsProv) = Logs.ParseSourceTimestamp(exitCreatedAt ?? meta.FinishedAt);

                        string? checkOutcome = null;
                        var evProv = EvidenceProvenance.Metadata;
                        if (timedOut || launchFailed)
                        {
                            (checkOutcome, evProv, _) = Logs.ClassifyCommand(
                                "(worker process)",
                                observedCommandExitCode: null,
                                providerExitCode: exitProviderCode,
                                output: errText,
                                timedOut: timedOut,
                                launchFailed: launchFailed,
                                attemptId: meta.AttemptId);
                        }

                        var exitMsg = timedOut
                            ? $"Worker process timed out{(string.IsNullOrEmpty(errText) ? "" : ": " + errText)}"
                            : launchFailed
                                ? $"Worker process failed to launch{(string.IsNullOrEmpty(errText) ? "" : ": " + errText)}"
                                : exitProviderCode.HasValue
                                    ? $"Worker exited (provider exit {exitProviderCode.Value}){(string.IsNullOrEmpty(sigText) ? "" : " signal " + sigText)}"
                                    : "Worker exit recorded";

                        entries.Add(new LogEntry(
                            Id: $"wrk-exit-{meta.AttemptId}",
                            Source: LogSourceKind.Worker,
                            Scope: "project",
                            ProjectId: query.ProjectId,
                            JobId: meta.JobId,
                            MegaTaskId: meta.MegaTaskId,
                            SubTaskId: meta.SubTaskId,
                            AttemptId: meta.AttemptId,
                            Actor: actor,
                            Provider: meta.Provider,
                            Model: meta.Model,
                            TimestampUtc: tsUtc,
                            TimestampRaw: exitCreatedAt ?? meta.FinishedAt,
                            TimestampProvenance: tsProv,
                            Message: exitMsg,
                            Command: null,
                            CommandExitCode: null,
                            ProviderExitCode: exitProviderCode,
                            CheckOutcome: checkOutcome,
                            EvidenceProvenance: evProv,
                            Truncated: false,
                            Sequence: ++sequence));
                        emittedExitEntry = true;
                    }
                }
                else
                {
                    malformedCount++;
                }
            }
            catch (JsonException) { malformedCount++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                missingSources.Add($"Worker exit metadata unavailable for {meta.AttemptId}.");
            }
        }

        if (!emittedExitEntry && (meta.StartedAt is not null || meta.FinishedAt is not null || exitProviderCode.HasValue))
        {
            var rawTs = meta.FinishedAt ?? meta.StartedAt;
            var (tsUtc, tsProv) = Logs.ParseSourceTimestamp(rawTs);
            var status = Str(meta.ResultObject?["status"]);
            var summary = Str(meta.ResultObject?["summary"]);
            var msg = !string.IsNullOrWhiteSpace(summary)
                ? $"Attempt {meta.AttemptId} ({status ?? "finished"}): {summary}"
                : $"Attempt {meta.AttemptId} {(status ?? "recorded")}";
            entries.Add(new LogEntry(
                Id: $"wrk-att-{meta.AttemptId}",
                Source: LogSourceKind.Worker,
                Scope: "project",
                ProjectId: query.ProjectId,
                JobId: meta.JobId,
                MegaTaskId: meta.MegaTaskId,
                SubTaskId: meta.SubTaskId,
                AttemptId: meta.AttemptId,
                Actor: actor,
                Provider: meta.Provider,
                Model: meta.Model,
                TimestampUtc: tsUtc,
                TimestampRaw: rawTs,
                TimestampProvenance: tsProv,
                Message: msg,
                Command: null,
                CommandExitCode: null,
                ProviderExitCode: exitProviderCode,
                CheckOutcome: null,
                EvidenceProvenance: EvidenceProvenance.Metadata,
                Truncated: false,
                Sequence: ++sequence));
        }

        // 2. Read worker stream log + optional receipt sidecar
        var streamCommandsSeen = new HashSet<(string Command, int? ExitCode)>();
        string? trustedLogPath = null;
        if (!string.IsNullOrWhiteSpace(meta.LogPath))
        {
            trustedLogPath = ResolveTrustedCandidatePath(meta.LogPath, context.DataFolder, context.AttemptsFolder);
            if (trustedLogPath is null)
                missingSources.Add($"Worker log path for {meta.AttemptId} rejected by containment check.");
        }
        else if (!string.IsNullOrWhiteSpace(context.AttemptsFolder) && SafeIdPattern.IsMatch(meta.AttemptId))
        {
            trustedLogPath = ResolveTrustedFile(context.AttemptsFolder, Path.Combine("logs", meta.AttemptId + ".log"));
        }

        if (trustedLogPath is not null)
        {
            var receipts = ReadWorkerReceipts(trustedLogPath, context.DataFolder, context.AttemptsFolder, ref malformedCount, ct);
            var read = ReadBoundedLines(trustedLogPath, ct);
            if (read.Error is not null)
            {
                missingSources.Add($"Worker log unavailable for {meta.AttemptId}: {read.Error}");
            }
            else if (!read.Missing)
            {
                if (read.Tailed)
                    warnings.Add($"Worker log for {meta.AttemptId} was truncated to the newest 2 MiB.");

                for (var i = 0; i < read.Lines.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var line = read.Lines[i];
                    if (line.Oversized)
                    {
                        malformedCount++;
                        entries.Add(new LogEntry(
                            Id: $"wrk-stream-{meta.AttemptId}-oversized-{i + 1}",
                            Source: LogSourceKind.Worker,
                            Scope: "project",
                            ProjectId: query.ProjectId,
                            JobId: meta.JobId,
                            MegaTaskId: meta.MegaTaskId,
                            SubTaskId: meta.SubTaskId,
                            AttemptId: meta.AttemptId,
                            Actor: actor,
                            Provider: meta.Provider,
                            Model: meta.Model,
                            TimestampUtc: null,
                            TimestampRaw: null,
                            TimestampProvenance: TimestampProvenance.Missing,
                            Message: $"[Omitted oversized stream record ({line.ByteLength} bytes)]",
                            Command: null,
                            CommandExitCode: null,
                            ProviderExitCode: null,
                            CheckOutcome: null,
                            EvidenceProvenance: EvidenceProvenance.Missing,
                            Truncated: true,
                            Sequence: ++sequence));
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(line.Text))
                        continue;

                    var matchedReceipt = receipts.Match(line.Text, read.Tailed ? -1 : i + 1);
                    var entry = ParseWorkerStreamLine(
                        line.Text,
                        i + 1,
                        matchedReceipt,
                        meta,
                        query.ProjectId,
                        actor,
                        ref malformedCount,
                        ref sequence);
                    if (entry is null) continue;
                    entries.Add(entry);
                    if (!string.IsNullOrWhiteSpace(entry.Command) && entry.TimestampUtc.HasValue)
                        streamCommandsSeen.Add((entry.Command, entry.CommandExitCode));
                }
            }
        }

        // 3. Correlate CheckOutcomes command records not already captured with timestamps in the stream
        var checkRecords = new List<JsonObject>();
        if (At(meta.ResultObject?["checkOutcomes"], "entries") is JsonArray resChecks)
            checkRecords.AddRange(resChecks.OfType<JsonObject>());
        checkRecords.AddRange(meta.HistoricalChecks);

        var checkIdx = 0;
        foreach (var check in checkRecords)
        {
            checkIdx++;
            var raw = check["rawEvidence"] as JsonObject ?? check;
            var command = Str(check["command"]) ?? Str(raw["command"]);
            if (string.IsNullOrWhiteSpace(command)) continue;
            if (command == "(worker process)" && emittedExitEntry) continue;

            var cmdExit = Int(check["exitCode"]) ?? Int(raw["exitCode"]);
            var reportedStatus = Str(check["outcome"]) ?? Str(raw["status"]) ?? Str(raw["state"]);
            var output = Str(raw["output"]) ?? Str(raw["evidence"]);
            var timedOut = Bool(raw["timedOut"]);
            var launchFailed = Bool(raw["launchFailed"]);
            var explicitObserved = Str(check["provenance"]) == CheckOutcomes.Observed || Str(raw["provenance"]) == CheckOutcomes.Observed;
            var (outcome, evProv, safeCmdExit) = Logs.ClassifyCommand(
                command,
                observedCommandExitCode: explicitObserved ? cmdExit : null,
                providerExitCode: exitProviderCode,
                output: output,
                reportedStatus: reportedStatus,
                timedOut: timedOut,
                launchFailed: launchFailed,
                attemptId: meta.AttemptId);

            if (streamCommandsSeen.Contains((command, safeCmdExit)))
                continue;

            var rawTs = Str(raw["timestamp"]) ?? Str(raw["sourceTimestamp"]) ?? Str(raw["createdAt"])
                ?? Str(meta.ResultObject?["createdAt"]) ?? exitCreatedAt;
            var (tsUtc, tsProv) = Logs.ParseSourceTimestamp(rawTs);
            var msg = safeCmdExit.HasValue
                ? $"Check {outcome} (exit {safeCmdExit.Value})"
                : evProv == EvidenceProvenance.Observed
                    ? $"Check {outcome}"
                    : $"Check {outcome} (reported only)";

            entries.Add(new LogEntry(
                Id: $"wrk-chk-{meta.AttemptId}-{checkIdx}",
                Source: LogSourceKind.Worker,
                Scope: "project",
                ProjectId: query.ProjectId,
                JobId: meta.JobId,
                MegaTaskId: meta.MegaTaskId,
                SubTaskId: meta.SubTaskId,
                AttemptId: meta.AttemptId,
                Actor: actor,
                Provider: meta.Provider,
                Model: meta.Model,
                TimestampUtc: tsUtc,
                TimestampRaw: rawTs,
                TimestampProvenance: tsProv,
                Message: msg,
                Command: command,
                CommandExitCode: safeCmdExit,
                ProviderExitCode: null,
                CheckOutcome: outcome,
                EvidenceProvenance: evProv,
                Truncated: false,
                Sequence: ++sequence,
                Output: output));
        }
    }

    sealed class WorkerReceiptIndex
    {
        readonly Dictionary<string, Queue<(string ReceivedAt, string? Stream)>> _byHash = new(StringComparer.Ordinal);
        readonly Dictionary<int, (string ReceivedAt, string? Stream)> _bySeq = [];

        public void Add(int seq, string receivedAt, string? stream, string? lineHash)
        {
            if (!string.IsNullOrEmpty(lineHash))
            {
                if (!_byHash.TryGetValue(lineHash, out var q))
                {
                    q = new Queue<(string, string?)>();
                    _byHash[lineHash] = q;
                }
                q.Enqueue((receivedAt, stream));
            }
            if (seq > 0 && !_bySeq.ContainsKey(seq))
                _bySeq[seq] = (receivedAt, stream);
        }

        public (string ReceivedAt, string? Stream)? Match(string rawLine, int lineNumber)
        {
            var hash = ComputeLineHash(rawLine);
            if (_byHash.TryGetValue(hash, out var q) && q.Count > 0)
                return q.Dequeue();
            if (lineNumber > 0 && _bySeq.TryGetValue(lineNumber, out var bySeq))
                return bySeq;
            return null;
        }
    }

    public static string ReceiptPathForLog(string logPath) =>
        logPath.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
            ? logPath[..^4] + ".receipts.jsonl"
            : logPath + ".receipts.jsonl";

    public static string ComputeLineHash(string line) =>
        Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(line)));

    static WorkerReceiptIndex ReadWorkerReceipts(
        string trustedLogPath,
        string dataFolder,
        string attemptsFolder,
        ref int malformedCount,
        CancellationToken ct)
    {
        var index = new WorkerReceiptIndex();
        var candidate = ReceiptPathForLog(trustedLogPath);
        var trusted = ResolveTrustedCandidatePath(candidate, dataFolder, attemptsFolder);
        if (trusted is null) return index;

        var read = ReadBoundedLines(trusted, ct);
        if (read.Missing || read.Error is not null) return index;

        var seqFallback = 0;
        foreach (var line in read.Lines)
        {
            if (line.Oversized) { malformedCount++; continue; }
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            var obj = TryParseJsonObject(line.Text);
            if (obj is null) { malformedCount++; continue; }

            seqFallback++;
            var receivedAt = Str(obj["receivedAt"]);
            if (string.IsNullOrWhiteSpace(receivedAt)) continue;
            var seq = Int(obj["seq"]) ?? seqFallback;
            var stream = Str(obj["stream"]);
            var lineHash = Str(obj["lineHash"]);
            if (string.IsNullOrEmpty(lineHash) && Str(obj["line"]) is { } rawLine)
                lineHash = ComputeLineHash(rawLine);
            index.Add(seq, receivedAt, stream, lineHash);
        }
        return index;
    }

    static LogEntry? ParseWorkerStreamLine(
        string rawLine,
        int lineNumber,
        (string ReceivedAt, string? Stream)? receipt,
        AttemptMeta meta,
        string projectId,
        string actor,
        ref int malformedCount,
        ref long sequence)
    {
        static (DateTimeOffset? TsUtc, string? TsRaw, TimestampProvenance Prov) ResolveTime(
            JsonObject? obj,
            (string ReceivedAt, string? Stream)? rcpt)
        {
            var raw = Str(obj?["timestamp"]) ?? Str(obj?["at"]) ?? Str(obj?["createdAt"]);
            var (ts, prov) = Logs.ParseSourceTimestamp(raw);
            if (ts.HasValue) return (ts, raw, prov);
            if (rcpt is { ReceivedAt: { Length: > 0 } r })
            {
                var (rts, rprov) = Logs.ParseSourceTimestamp(r);
                if (rts.HasValue) return (rts, r, TimestampProvenance.CapturedReceipt);
            }
            return (null, null, TimestampProvenance.Missing);
        }

        var trimmed = rawLine.TrimStart();
        var looksJson = trimmed.StartsWith('{') || trimmed.StartsWith('[');
        var obj = TryParseJsonObject(rawLine);
        if (obj is null)
        {
            var (tsUtc, tsRaw, tsProv) = ResolveTime(null, receipt);
            if (looksJson)
            {
                malformedCount++;
                return new LogEntry(
                    Id: $"wrk-stream-{meta.AttemptId}-{lineNumber}",
                    Source: LogSourceKind.Worker,
                    Scope: "project",
                    ProjectId: projectId,
                    JobId: meta.JobId,
                    MegaTaskId: meta.MegaTaskId,
                    SubTaskId: meta.SubTaskId,
                    AttemptId: meta.AttemptId,
                    Actor: actor,
                    Provider: meta.Provider,
                    Model: meta.Model,
                    TimestampUtc: tsUtc,
                    TimestampRaw: tsRaw,
                    TimestampProvenance: tsProv,
                    Message: "Malformed structured worker stream record.",
                    Command: null,
                    CommandExitCode: null,
                    ProviderExitCode: null,
                    CheckOutcome: null,
                    EvidenceProvenance: EvidenceProvenance.Missing,
                    Truncated: false,
                    Sequence: ++sequence);
            }

            return new LogEntry(
                Id: $"wrk-stream-{meta.AttemptId}-{lineNumber}",
                Source: LogSourceKind.Worker,
                Scope: "project",
                ProjectId: projectId,
                JobId: meta.JobId,
                MegaTaskId: meta.MegaTaskId,
                SubTaskId: meta.SubTaskId,
                AttemptId: meta.AttemptId,
                Actor: actor,
                Provider: meta.Provider,
                Model: meta.Model,
                TimestampUtc: tsUtc,
                TimestampRaw: tsRaw,
                TimestampProvenance: tsProv,
                Message: receipt?.Stream == "stderr" ? $"[stderr] {rawLine}" : rawLine,
                Command: null,
                CommandExitCode: null,
                ProviderExitCode: null,
                CheckOutcome: null,
                EvidenceProvenance: EvidenceProvenance.Metadata,
                Truncated: false,
                Sequence: ++sequence);
        }

        var (entryTsUtc, entryTsRaw, entryTsProv) = ResolveTime(obj, receipt);
        var rowType = Str(obj["type"]);
        var evName = Str(obj["event"]);

        if (evName == "provider-launch")
        {
            var p = Str(obj["provider"]) ?? meta.Provider;
            var m = Str(obj["model"]) ?? meta.Model;
            return new LogEntry(
                Id: $"wrk-stream-{meta.AttemptId}-{lineNumber}",
                Source: LogSourceKind.Worker,
                Scope: "project",
                ProjectId: projectId,
                JobId: meta.JobId,
                MegaTaskId: meta.MegaTaskId,
                SubTaskId: meta.SubTaskId,
                AttemptId: meta.AttemptId,
                Actor: actor,
                Provider: p,
                Model: m,
                TimestampUtc: entryTsUtc,
                TimestampRaw: entryTsRaw,
                TimestampProvenance: entryTsProv,
                Message: $"Worker provider launched ({p}/{m})",
                Command: null,
                CommandExitCode: null,
                ProviderExitCode: null,
                CheckOutcome: null,
                EvidenceProvenance: EvidenceProvenance.Metadata,
                Truncated: false,
                Sequence: ++sequence);
        }

        // Codex command_execution
        if (obj["item"] is JsonObject item && Str(item["type"]) == "command_execution"
            && rowType is "item.started" or "item.completed" or "item.updated")
        {
            var command = Str(item["command"]);
            var output = Str(item["aggregated_output"]);
            var exitCode = Int(item["exit_code"]);
            var (outcome, evProv, safeExit) = Logs.ClassifyCommand(
                command,
                observedCommandExitCode: exitCode,
                output: output,
                reportedStatus: rowType == "item.started" ? "unknown" : null,
                attemptId: meta.AttemptId);
            var msg = safeExit.HasValue
                ? $"Command {outcome} (exit {safeExit.Value})"
                : rowType == "item.started"
                    ? "Command started"
                    : "Command reported (no exit code)";
            return new LogEntry(
                Id: $"wrk-stream-{meta.AttemptId}-{lineNumber}",
                Source: LogSourceKind.Worker,
                Scope: "project",
                ProjectId: projectId,
                JobId: meta.JobId,
                MegaTaskId: meta.MegaTaskId,
                SubTaskId: meta.SubTaskId,
                AttemptId: meta.AttemptId,
                Actor: actor,
                Provider: meta.Provider,
                Model: meta.Model,
                TimestampUtc: entryTsUtc,
                TimestampRaw: entryTsRaw,
                TimestampProvenance: entryTsProv,
                Message: msg,
                Command: command,
                CommandExitCode: safeExit,
                ProviderExitCode: null,
                CheckOutcome: outcome,
                EvidenceProvenance: evProv,
                Truncated: false,
                Sequence: ++sequence,
                Output: output);
        }

        // Grok tool_result
        if (TryExtractGrokCommand(obj) is { } grokCmd)
        {
            var command = Str(grokCmd["command"]);
            var output = Str(grokCmd["output_for_prompt"]);
            var exitCode = Int(grokCmd["exit_code"]);
            var timedOut = Bool(grokCmd["timed_out"]);
            var (outcome, evProv, safeExit) = Logs.ClassifyCommand(
                command,
                observedCommandExitCode: exitCode,
                output: output,
                timedOut: timedOut,
                attemptId: meta.AttemptId);
            var msg = timedOut
                ? "Command timed out"
                : safeExit.HasValue
                    ? $"Command {outcome} (exit {safeExit.Value})"
                    : "Command reported (no exit code)";
            return new LogEntry(
                Id: $"wrk-stream-{meta.AttemptId}-{lineNumber}",
                Source: LogSourceKind.Worker,
                Scope: "project",
                ProjectId: projectId,
                JobId: meta.JobId,
                MegaTaskId: meta.MegaTaskId,
                SubTaskId: meta.SubTaskId,
                AttemptId: meta.AttemptId,
                Actor: actor,
                Provider: meta.Provider,
                Model: meta.Model,
                TimestampUtc: entryTsUtc,
                TimestampRaw: entryTsRaw,
                TimestampProvenance: entryTsProv,
                Message: msg,
                Command: command,
                CommandExitCode: safeExit,
                ProviderExitCode: null,
                CheckOutcome: outcome,
                EvidenceProvenance: evProv,
                Truncated: false,
                Sequence: ++sequence,
                Output: output);
        }

        // Claude tool_use
        if (TryExtractClaudeTool(obj) is { } claudeTool)
        {
            var toolName = Str(claudeTool["name"]) ?? "tool";
            var cmd = toolName is "Bash" or "PowerShell" ? Str((claudeTool["input"] as JsonObject)?["command"]) : null;
            var (outcome, _, _) = Logs.ClassifyCommand(cmd ?? toolName, observedCommandExitCode: null, reportedStatus: "unknown", attemptId: meta.AttemptId);
            return new LogEntry(
                Id: $"wrk-stream-{meta.AttemptId}-{lineNumber}",
                Source: LogSourceKind.Worker,
                Scope: "project",
                ProjectId: projectId,
                JobId: meta.JobId,
                MegaTaskId: meta.MegaTaskId,
                SubTaskId: meta.SubTaskId,
                AttemptId: meta.AttemptId,
                Actor: actor,
                Provider: meta.Provider,
                Model: meta.Model,
                TimestampUtc: entryTsUtc,
                TimestampRaw: entryTsRaw,
                TimestampProvenance: entryTsProv,
                Message: $"Tool call reported: {toolName}",
                Command: cmd,
                CommandExitCode: null,
                ProviderExitCode: null,
                CheckOutcome: cmd is not null ? outcome : null,
                EvidenceProvenance: EvidenceProvenance.Reported,
                Truncated: false,
                Sequence: ++sequence);
        }

        // Antigravity step_update tool call
        if (obj["step_update"] is JsonObject step && Str(step["step_type"]) is "tool" or "tool_call")
        {
            var toolName = Str(step["tool_name"]) ?? Str((step["tool_info"] as JsonObject)?["name"]) ?? "tool";
            var parameters = (step["tool_info"] as JsonObject)?["parameters"] as JsonObject ?? step["parameters"] as JsonObject;
            var cmd = toolName is "run_command" or "exec_command" or "command_execution" or "shell" or "terminal" or "bash"
                ? Str(parameters?["CommandLine"]) ?? Str(parameters?["command"]) ?? Str(parameters?["cmd"])
                : null;
            var (outcome, _, _) = Logs.ClassifyCommand(cmd ?? toolName, observedCommandExitCode: null, reportedStatus: "unknown", attemptId: meta.AttemptId);
            return new LogEntry(
                Id: $"wrk-stream-{meta.AttemptId}-{lineNumber}",
                Source: LogSourceKind.Worker,
                Scope: "project",
                ProjectId: projectId,
                JobId: meta.JobId,
                MegaTaskId: meta.MegaTaskId,
                SubTaskId: meta.SubTaskId,
                AttemptId: meta.AttemptId,
                Actor: actor,
                Provider: meta.Provider,
                Model: meta.Model,
                TimestampUtc: entryTsUtc,
                TimestampRaw: entryTsRaw,
                TimestampProvenance: entryTsProv,
                Message: $"Step tool call reported: {toolName}",
                Command: cmd,
                CommandExitCode: null,
                ProviderExitCode: null,
                CheckOutcome: cmd is not null ? outcome : null,
                EvidenceProvenance: EvidenceProvenance.Reported,
                Truncated: false,
                Sequence: ++sequence);
        }

        // Generic structured event (error, turn.failed, agent_message, result)
        var summaryMsg = Str(At(obj["error"], "message"))
            ?? Str(obj["error"])
            ?? Str(obj["message"])
            ?? (obj["item"] as JsonObject is { } genItem ? Str(genItem["text"]) : null)
            ?? Str(At(obj["result"], "error"))
            ?? Str(obj["result"]);
        // A row with no text of its own (Claude's stream_event deltas, system, user, rate_limit_event) said only its
        // type, hundreds of times a minute, and buried the tool calls in copied logs (owner, 20 December 2026).
        if (string.IsNullOrWhiteSpace(summaryMsg)) return null;
        return new LogEntry(
            Id: $"wrk-stream-{meta.AttemptId}-{lineNumber}",
            Source: LogSourceKind.Worker,
            Scope: "project",
            ProjectId: projectId,
            JobId: meta.JobId,
            MegaTaskId: meta.MegaTaskId,
            SubTaskId: meta.SubTaskId,
            AttemptId: meta.AttemptId,
            Actor: actor,
            Provider: meta.Provider,
            Model: meta.Model,
            TimestampUtc: entryTsUtc,
            TimestampRaw: entryTsRaw,
            TimestampProvenance: entryTsProv,
            Message: summaryMsg,
            Command: null,
            CommandExitCode: null,
            ProviderExitCode: null,
            CheckOutcome: null,
            EvidenceProvenance: EvidenceProvenance.Metadata,
            Truncated: false,
            Sequence: ++sequence);
    }

    static JsonObject? TryExtractGrokCommand(JsonObject row)
    {
        if (Str(row["type"]) != "user" || (row["message"] as JsonObject)?["content"] is not JsonArray content)
            return null;
        foreach (var part in content.OfType<JsonObject>())
        {
            if (Str(part["type"]) != "tool_result") continue;
            var text = Str(part["content"])
                ?? (part["content"] as JsonArray)?.OfType<JsonObject>().Select(block => Str(block["text"])).FirstOrDefault(v => v is not null);
            if (string.IsNullOrEmpty(text)) continue;
            var parsed = TryParseJsonObject(text);
            if (parsed is not null && parsed.ContainsKey("command") && parsed.ContainsKey("exit_code"))
                return parsed;
        }
        return null;
    }

    static JsonObject? TryExtractClaudeTool(JsonObject row)
    {
        var block = row["content_block"] as JsonObject ?? (row["event"] as JsonObject)?["content_block"] as JsonObject;
        if (block is not null && Str(block["type"]) == "tool_use")
            return block;
        if (Str(row["type"]) == "assistant" && (row["message"] as JsonObject)?["content"] is JsonArray contentArr)
        {
            foreach (var part in contentArr.OfType<JsonObject>())
            {
                if (Str(part["type"]) == "tool_use")
                    return part;
            }
        }
        return null;
    }

    static string FormatWorkerActor(string? label, string? modelId, string? model)
    {
        var name = !string.IsNullOrWhiteSpace(label) ? label
            : !string.IsNullOrWhiteSpace(modelId) ? modelId
            : model;
        return string.IsNullOrWhiteSpace(name) ? "Worker" : $"Worker · {name}";
    }

    static readonly Regex WindowsReservedName = new(
        @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static bool IsUninitializedDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return false;
        if (Directory.Exists(path) || File.Exists(path))
            return false;
        try
        {
            return Directory.ResolveLinkTarget(path, returnFinalTarget: false) is null;
        }
        catch (IOException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string? ResolveTrustedFile(string rootFolder, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(rootFolder) || string.IsNullOrWhiteSpace(relativePath))
            return null;
        var normalizedRel = relativePath.Replace('\\', '/');
        if (Path.IsPathRooted(relativePath) || normalizedRel.StartsWith('/'))
            return null;
        var segments = normalizedRel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return null;
        foreach (var part in segments)
        {
            if (part is "." or ".." || part.Contains(':', StringComparison.Ordinal) || part.EndsWith('.') || part.EndsWith(' ') || WindowsReservedName.IsMatch(part))
                return null;
        }

        var rootCanonical = ProjectWorkspace.LinkedWorkspace(rootFolder);
        if (rootCanonical is null)
        {
            // Root directory may not exist yet (normal for an empty project). Only return null safely if parent doesn't exist.
            return null;
        }

        var candidate = Path.GetFullPath(Path.Combine([rootCanonical, .. segments]));
        return VerifyContainedAndSafe(rootCanonical, candidate);
    }

    internal static string? ResolveTrustedCandidatePath(string? candidatePath, string? dataFolder, string? attemptsFolder)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
            return null;

        if (!Path.IsPathRooted(candidatePath))
        {
            if (!string.IsNullOrWhiteSpace(attemptsFolder))
            {
                var underAttempts = ResolveTrustedFile(attemptsFolder, candidatePath);
                if (underAttempts is not null) return underAttempts;
            }
            if (!string.IsNullOrWhiteSpace(dataFolder))
                return ResolveTrustedFile(dataFolder, candidatePath);
            return null;
        }

        string?[] roots = [attemptsFolder, dataFolder];
        foreach (var rawRoot in roots)
        {
            if (string.IsNullOrWhiteSpace(rawRoot)) continue;
            var rootCanonical = ProjectWorkspace.LinkedWorkspace(rawRoot);
            if (rootCanonical is null) continue;
            var fullCandidate = ThroughRealFolder(Path.GetFullPath(candidatePath));
            if (!ProjectWorkspace.Within(rootCanonical, fullCandidate))
                continue;
            var verified = VerifyContainedAndSafe(rootCanonical, fullCandidate);
            if (verified is not null)
                return verified;
        }
        return null;
    }

    // The root is compared in resolved form (on macOS /var is a link to /private/var), so the candidate is too:
    // its nearest existing folder is resolved and the rest of the path is kept as written.
    static string ThroughRealFolder(string fullPath)
    {
        var rest = new List<string>();
        var probe = fullPath;
        while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe))
        {
            rest.Insert(0, Path.GetFileName(probe));
            probe = Path.GetDirectoryName(probe);
        }
        if (string.IsNullOrEmpty(probe)) return fullPath;
        var real = ProjectWorkspace.LinkedWorkspace(probe);
        return real is null ? fullPath : Path.Combine([real, .. rest]);
    }

    static string? VerifyContainedAndSafe(string rootCanonical, string fullCandidate)
    {
        try
        {
            if (!ProjectWorkspace.Within(rootCanonical, fullCandidate))
                return null;

            var parent = Path.GetDirectoryName(fullCandidate);
            if (string.IsNullOrEmpty(parent)) return null;
            if (Directory.Exists(parent))
            {
                var canonicalParent = ProjectWorkspace.LinkedWorkspace(parent);
                if (canonicalParent is null || !ProjectWorkspace.Within(rootCanonical, canonicalParent))
                    return null;
                fullCandidate = Path.Combine(canonicalParent, Path.GetFileName(fullCandidate));
            }
            else
            {
                // Walk up to nearest existing ancestor and verify it stays inside rootCanonical without escaping links.
                var probe = parent;
                while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe))
                    probe = Path.GetDirectoryName(probe);
                if (string.IsNullOrEmpty(probe)) return null;
                var canonicalAncestor = ProjectWorkspace.LinkedWorkspace(probe);
                if (canonicalAncestor is null || !ProjectWorkspace.Within(rootCanonical, canonicalAncestor))
                    return null;
            }

            if (File.Exists(fullCandidate))
            {
                var info = new FileInfo(fullCandidate);
                if ((info.Attributes & FileAttributes.Directory) != 0)
                    return null;
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is null || !ProjectWorkspace.Within(rootCanonical, target.FullName))
                        return null;
                    fullCandidate = target.FullName;
                }
            }
            return fullCandidate;
        }
        catch
        {
            return null;
        }
    }

    readonly record struct BoundedLine(string Text, int ByteLength, bool Oversized);
    sealed record BoundedReadResult(IReadOnlyList<BoundedLine> Lines, bool Tailed, bool Missing, string? Error);

    static byte[] ReadBoundedBytes(string path, out bool tailed)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var length = stream.Length;
        tailed = length > LogsLimits.MaxReadBytesPerFile;
        var toRead = (int)Math.Min(length, LogsLimits.MaxReadBytesPerFile);
        if (tailed)
            stream.Seek(length - toRead, SeekOrigin.Begin);

        var buffer = new byte[toRead];
        var offset = 0;
        while (offset < toRead)
        {
            var read = stream.Read(buffer, offset, toRead - offset);
            if (read == 0) break;
            offset += read;
        }
        return offset == buffer.Length ? buffer : buffer[..offset];
    }

    static BoundedReadResult ReadBoundedLines(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var bytes = ReadBoundedBytes(path, out var tailed);
            var startIndex = 0;
            if (tailed)
            {
                var firstNewline = Array.IndexOf(bytes, (byte)'\n');
                if (firstNewline < 0)
                    return new BoundedReadResult([], true, false, null);
                startIndex = firstNewline + 1;
            }

            var lines = new List<BoundedLine>();
            var pos = startIndex;
            while (pos < bytes.Length)
            {
                ct.ThrowIfCancellationRequested();
                var nl = Array.IndexOf(bytes, (byte)'\n', pos);
                var end = nl >= 0 ? nl : bytes.Length;
                var lineLen = end - pos;
                if (lineLen > 0 && bytes[pos + lineLen - 1] == (byte)'\r')
                    lineLen--;

                if (lineLen > LogsLimits.MaxLineBytes)
                    lines.Add(new BoundedLine("", lineLen, Oversized: true));
                else if (lineLen > 0)
                    lines.Add(new BoundedLine(Utf8.GetString(bytes, pos, lineLen), lineLen, Oversized: false));
                else
                    lines.Add(new BoundedLine("", 0, Oversized: false));

                pos = nl >= 0 ? nl + 1 : bytes.Length;
            }
            return new BoundedReadResult(lines, tailed, false, null);
        }
        catch (FileNotFoundException)
        {
            return new BoundedReadResult([], false, true, null);
        }
        catch (DirectoryNotFoundException)
        {
            return new BoundedReadResult([], false, true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new BoundedReadResult([], false, false, "Could not read log file.");
        }
    }

    static JsonObject? TryParseJsonObject(string text)
    {
        try { return JsonNode.Parse(text.TrimStart('\uFEFF')) as JsonObject; }
        catch { return null; }
    }

    static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static int? Int(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && int.TryParse(v.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;

    static bool Bool(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    static string ClipLine(string text, int maxChars)
    {
        var flat = Regex.Replace(text, @"\s+", " ").Trim();
        return flat.Length <= maxChars ? flat : flat[..(maxChars - 1)] + "…";
    }
}
