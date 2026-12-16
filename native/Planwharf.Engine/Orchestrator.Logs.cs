using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    static readonly UTF8Encoding LogsUtf8 = new(encoderShouldEmitUTF8Identifier: false);
    readonly object _leadReceiptLock = new();

    /// <summary>
    /// Reads bounded, redacted, project-isolated logs across Engine, Worker, and Lead sources.
    /// </summary>
    public async Task<LogsResult> ReadLogsAsync(
        string projectId,
        int rangeMinutes = 30,
        LogSourceKind? sourceFilter = null,
        DateTimeOffset? nowUtc = null,
        TimeZoneInfo? localZone = null,
        string? dataFolder = null,
        string? attemptsFolder = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = _options.ReadPlan is not null
            ? await _options.ReadPlan(cancellationToken).ConfigureAwait(false)
            : null;
        return ReadLogs(
            projectId,
            rangeMinutes,
            sourceFilter,
            nowUtc,
            localZone,
            plan,
            dataFolder,
            attemptsFolder,
            cancellationToken);
    }

    /// <summary>
    /// Synchronous variant of <see cref="ReadLogsAsync"/> when the <see cref="NotebookPlan"/> is already loaded.
    /// </summary>
    public LogsResult ReadLogs(
        string projectId,
        int rangeMinutes = 30,
        LogSourceKind? sourceFilter = null,
        DateTimeOffset? nowUtc = null,
        TimeZoneInfo? localZone = null,
        NotebookPlan? plan = null,
        string? dataFolder = null,
        string? attemptsFolder = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var effectiveNow = nowUtc ?? ParseClockUtc(_now());
        var effectiveAttempts = !string.IsNullOrWhiteSpace(attemptsFolder)
            ? attemptsFolder
            : (_dir ?? "");
        var effectiveData = !string.IsNullOrWhiteSpace(dataFolder)
            ? dataFolder
            : ResolveDataFolderFromAttempts(effectiveAttempts);

        var storeSnapshot = _state.WithStore(() => CloneLogsStoreSlice(Store, projectId));
        var query = new LogsQuery(
            ProjectId: projectId ?? "",
            RangeMinutes: rangeMinutes,
            SourceFilter: sourceFilter,
            NowUtc: effectiveNow,
            LocalZone: localZone);

        return LogsReader.Read(
            query,
            new LogsSourceContext(effectiveData, effectiveAttempts, plan, storeSnapshot),
            cancellationToken);
    }

    internal void RecordLeadReceipt(
        string? projectId,
        JsonObject? model,
        string role,
        string eventKind,
        string message,
        string? command = null,
        int? processExit = null,
        string? status = null,
        string? megaTaskId = null,
        string? output = null)
    {
        if (string.IsNullOrWhiteSpace(_dir) || string.IsNullOrWhiteSpace(projectId))
            return;

        var provider = model is null ? null : (Text(model["providerId"]) is { Length: > 0 } p ? p : Text(model["provider"]));
        var modelId = model is null ? null : Text(model["id"]);
        var cli = model is null ? null : Text(model["cli"]);

        var record = new JsonObject
        {
            ["receivedAt"] = _now(),
            ["projectId"] = projectId,
            ["role"] = string.IsNullOrWhiteSpace(role) ? "orchestrator" : role,
            ["event"] = eventKind,
            ["provider"] = string.IsNullOrWhiteSpace(provider) ? null : provider,
            ["model"] = string.IsNullOrWhiteSpace(cli) ? null : cli,
            ["modelId"] = string.IsNullOrWhiteSpace(modelId) ? null : modelId,
            ["megaTaskId"] = string.IsNullOrWhiteSpace(megaTaskId) ? null : megaTaskId,
            ["status"] = string.IsNullOrWhiteSpace(status) ? null : status,
            ["processExit"] = processExit,
            ["message"] = LogRedaction.RedactAndBound(message, LogsLimits.MaxMessageChars, out _)
        };
        if (!string.IsNullOrWhiteSpace(command))
            record["command"] = LogRedaction.RedactAndBound(command, LogsLimits.MaxCommandChars, out _);
        if (!string.IsNullOrWhiteSpace(output))
            record["output"] = LogRedaction.RedactAndBound(output, LogsLimits.MaxOutputChars, out _);

        AppendLeadReceiptRecord(_dir, record, _leadReceiptLock);
    }

    internal void RecordLeadTurnReceipt(
        string? projectId,
        JsonObject? model,
        OrchestratorLeadQuestions.LeadSpokenResponse spoken,
        string eventKind)
    {
        if (string.IsNullOrWhiteSpace(_dir) || string.IsNullOrWhiteSpace(projectId))
            return;

        var diagMsg = Text(spoken.Diagnostic?["message"]);
        var status = !string.IsNullOrEmpty(spoken.Failure) ? "FAILED" : "COMPLETE";
        var msg = !string.IsNullOrEmpty(spoken.Failure)
            ? $"Lead {eventKind} failed ({spoken.Failure})"
                + (!string.IsNullOrEmpty(diagMsg) ? $": {diagMsg}" : !string.IsNullOrEmpty(spoken.Error) ? $": {spoken.Error}" : "")
            : $"Lead {eventKind} completed ({spoken.Ms ?? 0} ms)";

        RecordLeadReceipt(
            projectId: projectId,
            model: model,
            role: "orchestrator",
            eventKind: eventKind,
            message: msg,
            processExit: spoken.ProcessExit,
            status: status);
    }

    public static void AppendLeadReceiptRecord(string attemptsOrLogsRoot, JsonObject record, object gate)
    {
        try
        {
            var logsDir = Path.GetFileName(attemptsOrLogsRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) == "logs"
                ? attemptsOrLogsRoot
                : Path.Combine(attemptsOrLogsRoot, "logs");
            Directory.CreateDirectory(logsDir);
            var file = Path.Combine(logsDir, "lead.receipts.jsonl");
            var line = record.ToJsonString() + "\n";
            var bytes = LogsUtf8.GetBytes(line);
            lock (gate)
            {
                if (!File.Exists(file))
                {
                    var opts = new FileStreamOptions
                    {
                        Mode = FileMode.CreateNew,
                        Access = FileAccess.Write,
                        Share = FileShare.ReadWrite
                    };
                    if (!OperatingSystem.IsWindows())
                        opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    using var created = new FileStream(file, opts);
                }
                using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                stream.Write(bytes);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static DateTimeOffset ParseClockUtc(string? nowText)
    {
        var (ts, _) = Logs.ParseSourceTimestamp(nowText);
        return ts ?? DateTimeOffset.UtcNow;
    }

    static string ResolveDataFolderFromAttempts(string attemptsFolder)
    {
        if (string.IsNullOrWhiteSpace(attemptsFolder)) return "";
        var trimmed = attemptsFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(Path.GetFileName(trimmed), ".attempts-plan", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(trimmed) ?? trimmed
            : trimmed;
    }

    static JsonObject CloneLogsStoreSlice(JsonObject store, string projectId)
    {
        var slice = new JsonObject();
        if (store["execution"] is JsonObject exec)
        {
            slice["execution"] = new JsonObject
            {
                ["megaTasks"] = exec["megaTasks"]?.DeepClone() ?? new JsonArray(),
                ["subTasks"] = exec["subTasks"]?.DeepClone() ?? new JsonArray(),
                ["results"] = exec["results"]?.DeepClone() ?? new JsonArray(),
                ["timeline"] = exec["timeline"]?.DeepClone() ?? new JsonArray()
            };
        }
        if (store["projects"] is JsonObject projects && !string.IsNullOrWhiteSpace(projectId)
            && projects[projectId] is JsonObject row)
        {
            slice["projects"] = new JsonObject
            {
                [projectId] = new JsonObject
                {
                    ["jobId"] = row["jobId"]?.DeepClone(),
                    ["megaTaskId"] = row["megaTaskId"]?.DeepClone(),
                    ["log"] = row["log"]?.DeepClone(),
                    ["dispatch"] = row["dispatch"]?.DeepClone()
                }
            };
        }
        if (store["workerHistory"] is JsonArray hist)
            slice["workerHistory"] = hist.DeepClone();
        if (store["researches"] is JsonArray researches)
            slice["researches"] = researches.DeepClone();
        if (store["asks"] is JsonArray asks)
            slice["asks"] = asks.DeepClone();
        return slice;
    }
}
