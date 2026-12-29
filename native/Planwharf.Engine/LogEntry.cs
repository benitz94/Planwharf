using System.Globalization;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

/// <summary>Bounded read, field, entry, and payload limits for Planwharf logs.</summary>
public static class LogsLimits
{
    public const int MaxReadBytesPerFile = 2 * 1024 * 1024;
    public const int MaxLineBytes = 64 * 1024;
    public const int MaxMessageChars = 4_096;
    public const int MaxCommandChars = 8_192;
    public const int MaxOutputChars = 2_048;
    public const int MaxEntriesReturned = 500;
    public const int MaxResponseBytes = 512 * 1024;
    /// <summary>Ranges longer than an hour hold more, or their first hours would never be there.</summary>
    public const int MaxEntriesLongRange = 5_000;
    public const int MaxResponseBytesLongRange = 4 * 1024 * 1024;
}

/// <summary>Origin category of a normalized log entry.</summary>
public enum LogSourceKind
{
    Engine = 0,
    Worker = 1,
    Lead = 2
}

/// <summary>How a log entry's timestamp was obtained.</summary>
public enum TimestampProvenance
{
    SourceUtc,
    SourceOffset,
    DiaryLocal,
    CapturedReceipt,
    Missing
}

/// <summary>Whether a command outcome came from observed execution or a claim/metadata.</summary>
public enum EvidenceProvenance
{
    Observed,
    Reported,
    Metadata,
    Missing
}

/// <summary>Normalized, redacted log entry shared by the engine, route transport, and native UI.</summary>
public sealed record LogEntry(
    string Id,
    LogSourceKind Source,
    string Scope,
    string? ProjectId,
    string? JobId,
    string? MegaTaskId,
    string? SubTaskId,
    string? AttemptId,
    string? Actor,
    string? Provider,
    string? Model,
    DateTimeOffset? TimestampUtc,
    string? TimestampRaw,
    TimestampProvenance TimestampProvenance,
    string Message,
    string? Command,
    int? CommandExitCode,
    int? ProviderExitCode,
    string? CheckOutcome,
    EvidenceProvenance EvidenceProvenance,
    bool Truncated,
    long Sequence,
    string? Output = null)
{
    /// <summary>Serializes this entry to an AOT-compatible JSON object matching the GET /api/logs schema.</summary>
    public JsonObject ToJsonObject()
    {
        var obj = new JsonObject
        {
            ["id"] = Id,
            ["source"] = LogWireNames.ToWire(Source),
            ["scope"] = Scope,
            ["projectId"] = ProjectId,
            ["jobId"] = JobId,
            ["megaTaskId"] = MegaTaskId,
            ["subTaskId"] = SubTaskId,
            ["attemptId"] = AttemptId,
            ["actor"] = Actor,
            ["provider"] = Provider,
            ["model"] = Model,
            ["timestampUtc"] = TimestampUtc.HasValue ? LogWireNames.FormatUtc(TimestampUtc.Value) : null,
            ["timestampRaw"] = TimestampRaw,
            ["timestampProvenance"] = LogWireNames.ToWire(TimestampProvenance),
            ["message"] = Message,
            ["command"] = Command,
            ["commandExitCode"] = CommandExitCode,
            ["providerExitCode"] = ProviderExitCode,
            ["checkOutcome"] = CheckOutcome,
            ["evidenceProvenance"] = LogWireNames.ToWire(EvidenceProvenance),
            ["truncated"] = Truncated,
            ["sequence"] = Sequence
        };
        if (Output is not null)
            obj["output"] = Output;
        return obj;
    }

    /// <summary>Parses a <see cref="LogEntry"/> from a JSON object without reflection.</summary>
    public static LogEntry? FromJsonObject(JsonObject? obj)
    {
        if (obj is null) return null;
        var id = obj["id"].Str();
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (!LogWireNames.TryParseSource(obj["source"].Str(), out var source)) return null;

        var scope = obj["scope"].Str() == "engine" ? "engine" : "project";
        var tsRaw = obj["timestampRaw"].Str();
        DateTimeOffset? tsUtc = null;
        if (obj["timestampUtc"].Str() is { Length: > 0 } tsStr &&
            DateTimeOffset.TryParse(tsStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            tsUtc = parsed.ToUniversalTime();
        }

        var tsProv = LogWireNames.TryParseTimestampProvenance(obj["timestampProvenance"].Str(), out var p)
            ? p
            : TimestampProvenance.Missing;
        var evProv = LogWireNames.TryParseEvidenceProvenance(obj["evidenceProvenance"].Str(), out var ep)
            ? ep
            : EvidenceProvenance.Missing;

        var sequence = 0L;
        if (obj["sequence"] is JsonValue seqVal && seqVal.TryGetValue<long>(out var seqLong))
            sequence = seqLong;

        return new LogEntry(
            Id: id,
            Source: source,
            Scope: scope,
            ProjectId: obj["projectId"].Str(),
            JobId: obj["jobId"].Str(),
            MegaTaskId: obj["megaTaskId"].Str(),
            SubTaskId: obj["subTaskId"].Str(),
            AttemptId: obj["attemptId"].Str(),
            Actor: obj["actor"].Str(),
            Provider: obj["provider"].Str(),
            Model: obj["model"].Str(),
            TimestampUtc: tsUtc,
            TimestampRaw: tsRaw,
            TimestampProvenance: tsProv,
            Message: obj["message"].Str() ?? "",
            Command: obj["command"].Str(),
            CommandExitCode: obj["commandExitCode"].Int(),
            ProviderExitCode: obj["providerExitCode"].Int(),
            CheckOutcome: obj["checkOutcome"].Str(),
            EvidenceProvenance: evProv,
            Truncated: obj["truncated"].Bool() ?? false,
            Sequence: sequence,
            Output: obj["output"].Str());
    }
}

/// <summary>Query parameters for filtering logs in a time range with an injected clock.</summary>
public sealed record LogsQuery(
    string ProjectId,
    int RangeMinutes,
    LogSourceKind? SourceFilter,
    DateTimeOffset NowUtc,
    TimeZoneInfo? LocalZone = null);

/// <summary>Bounded, redacted query result returned by the engine and serialized by GET /api/logs.</summary>
public sealed record LogsResult(
    string ProjectId,
    string ProjectName,
    int RangeMinutes,
    string Source,
    DateTimeOffset WindowStartUtc,
    DateTimeOffset WindowEndUtc,
    IReadOnlyList<LogEntry> Entries,
    int TotalMatched,
    bool Truncated,
    int UntimestampedCount,
    int FutureExcludedCount,
    int MalformedCount,
    IReadOnlyList<string> MissingSources,
    IReadOnlyList<string> Warnings,
    string? Error = null)
{
    /// <summary>Serializes this result to an AOT-compatible JSON object matching GET /api/logs.</summary>
    public JsonObject ToJsonObject()
    {
        var entriesArray = new JsonArray();
        foreach (var entry in Entries)
            entriesArray.Add((JsonNode)entry.ToJsonObject());

        var missingArray = new JsonArray();
        foreach (var missing in MissingSources)
            missingArray.Add((JsonNode?)JsonValue.Create(LogRedaction.Redact(missing)));

        var warningsArray = new JsonArray();
        foreach (var warning in Warnings)
            warningsArray.Add((JsonNode?)JsonValue.Create(LogRedaction.Redact(warning)));

        var obj = new JsonObject
        {
            ["ok"] = Error is null,
            ["projectId"] = ProjectId,
            ["projectName"] = LogRedaction.Redact(ProjectName),
            ["rangeMinutes"] = RangeMinutes,
            ["source"] = Source,
            ["windowStartUtc"] = LogWireNames.FormatUtc(WindowStartUtc),
            ["windowEndUtc"] = LogWireNames.FormatUtc(WindowEndUtc),
            ["totalMatched"] = TotalMatched,
            ["truncated"] = Truncated,
            ["untimestampedCount"] = UntimestampedCount,
            ["futureExcludedCount"] = FutureExcludedCount,
            ["malformedCount"] = MalformedCount,
            ["missingSources"] = missingArray,
            ["warnings"] = warningsArray,
            ["entries"] = entriesArray
        };

        if (Error is not null)
            obj["error"] = LogRedaction.Redact(Error);

        return obj;
    }

    public string ToJsonString() => ToJsonObject().ToJsonString();

    /// <summary>Parses a <see cref="LogsResult"/> from a JSON object without reflection.</summary>
    public static LogsResult? FromJsonObject(JsonObject? obj)
    {
        if (obj is null) return null;
        if (!DateTimeOffset.TryParse(obj["windowStartUtc"].Str(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var start))
            return null;
        if (!DateTimeOffset.TryParse(obj["windowEndUtc"].Str(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var end))
            return null;

        var entries = new List<LogEntry>();
        if (obj["entries"] is JsonArray entryArray)
        {
            foreach (var item in entryArray.OfType<JsonObject>())
            {
                if (LogEntry.FromJsonObject(item) is { } parsed)
                    entries.Add(parsed);
            }
        }

        var missing = (obj["missingSources"] as JsonArray ?? [])
            .Select(n => n.Str())
            .Where(s => s is not null)
            .Cast<string>()
            .ToArray();

        var warnings = (obj["warnings"] as JsonArray ?? [])
            .Select(n => n.Str())
            .Where(s => s is not null)
            .Cast<string>()
            .ToArray();

        return new LogsResult(
            ProjectId: obj["projectId"].Str() ?? "",
            ProjectName: obj["projectName"].Str() ?? "",
            RangeMinutes: obj["rangeMinutes"].Int() ?? 30,
            Source: obj["source"].Str() ?? "all",
            WindowStartUtc: start.ToUniversalTime(),
            WindowEndUtc: end.ToUniversalTime(),
            Entries: entries,
            TotalMatched: obj["totalMatched"].Int() ?? entries.Count,
            Truncated: obj["truncated"].Bool() ?? false,
            UntimestampedCount: obj["untimestampedCount"].Int() ?? 0,
            FutureExcludedCount: obj["futureExcludedCount"].Int() ?? 0,
            MalformedCount: obj["malformedCount"].Int() ?? 0,
            MissingSources: missing,
            Warnings: warnings,
            Error: obj["error"].Str());
    }
}

/// <summary>Wire-name conversions and timestamp formatting helpers for log contracts.</summary>
public static class LogWireNames
{
    public static string ToWire(LogSourceKind source) => source switch
    {
        LogSourceKind.Engine => "engine",
        LogSourceKind.Worker => "worker",
        LogSourceKind.Lead => "lead",
        _ => "engine"
    };

    public static bool TryParseSource(string? value, out LogSourceKind source)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "engine":
                source = LogSourceKind.Engine;
                return true;
            case "worker":
                source = LogSourceKind.Worker;
                return true;
            case "lead":
                source = LogSourceKind.Lead;
                return true;
            default:
                source = default;
                return false;
        }
    }

    public static string ToWire(TimestampProvenance provenance) => provenance switch
    {
        TimestampProvenance.SourceUtc => "source-utc",
        TimestampProvenance.SourceOffset => "source-offset",
        TimestampProvenance.DiaryLocal => "diary-local",
        TimestampProvenance.CapturedReceipt => "captured-receipt",
        _ => "missing"
    };

    public static bool TryParseTimestampProvenance(string? value, out TimestampProvenance provenance)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "source-utc":
                provenance = TimestampProvenance.SourceUtc;
                return true;
            case "source-offset":
                provenance = TimestampProvenance.SourceOffset;
                return true;
            case "diary-local":
                provenance = TimestampProvenance.DiaryLocal;
                return true;
            case "captured-receipt":
                provenance = TimestampProvenance.CapturedReceipt;
                return true;
            case "missing":
                provenance = TimestampProvenance.Missing;
                return true;
            default:
                provenance = TimestampProvenance.Missing;
                return false;
        }
    }

    public static string ToWire(EvidenceProvenance provenance) => provenance switch
    {
        EvidenceProvenance.Observed => "observed",
        EvidenceProvenance.Reported => "reported",
        EvidenceProvenance.Metadata => "metadata",
        _ => "missing"
    };

    public static bool TryParseEvidenceProvenance(string? value, out EvidenceProvenance provenance)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "observed":
                provenance = EvidenceProvenance.Observed;
                return true;
            case "reported":
                provenance = EvidenceProvenance.Reported;
                return true;
            case "metadata":
                provenance = EvidenceProvenance.Metadata;
                return true;
            case "missing":
                provenance = EvidenceProvenance.Missing;
                return true;
            default:
                provenance = EvidenceProvenance.Missing;
                return false;
        }
    }

    public static string FormatUtc(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        return utc.UtcTicks % TimeSpan.TicksPerMillisecond == 0
            ? utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
            : utc.ToString("O", CultureInfo.InvariantCulture);
    }
}
