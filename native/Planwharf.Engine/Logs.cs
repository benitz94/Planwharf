using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

/// <summary>
/// Pure engine operations for normalizing, filtering, bounding, classifying, and formatting
/// Planwharf logs across engine, worker, and lead sources.
/// </summary>
public static class Logs
{
    static readonly string[] DiaryFormats = ["yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss"];
    static readonly Regex ExplicitOffsetSuffix = new(@"(?:[Zz]|[+-]\d{2}(?::?\d{2})?)$", RegexOptions.CultureInvariant);

    /// <summary>The time ranges the owner can choose, up to 24 hours.</summary>
    public static readonly IReadOnlyList<int> RangeOptions = [10, 30, 60, 180, 360, 720, 1440];

    public static bool IsValidRangeMinutes(int minutes) => RangeOptions.Contains(minutes);

    /// <summary>
    /// Parses a structured ISO-8601 source timestamp only when an explicit UTC 'Z' or numeric offset
    /// is present. Offset-less or malformed timestamps return <see cref="TimestampProvenance.Missing"/>
    /// rather than inventing a time zone.
    /// </summary>
    public static (DateTimeOffset? TimestampUtc, TimestampProvenance Provenance) ParseSourceTimestamp(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return (null, TimestampProvenance.Missing);

        if (!ExplicitOffsetSuffix.IsMatch(trimmed))
            return (null, TimestampProvenance.Missing);

        if (!DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return (null, TimestampProvenance.Missing);

        var provenance = trimmed[^1] is 'Z' or 'z'
            ? TimestampProvenance.SourceUtc
            : TimestampProvenance.SourceOffset;
        return (parsed.ToUniversalTime(), provenance);
    }

    /// <summary>
    /// Parses an offset-less engine diary timestamp (<c>yyyy-MM-dd HH:mm:ss.fff</c>) using the injected
    /// <paramref name="localZone"/> (defaulting to <see cref="TimeZoneInfo.Local"/>), handling DST transitions safely.
    /// </summary>
    public static (DateTimeOffset? TimestampUtc, TimestampProvenance Provenance) ParseDiaryTimestamp(
        string? raw,
        TimeZoneInfo? localZone = null)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return (null, TimestampProvenance.Missing);

        if (!DateTime.TryParseExact(trimmed, DiaryFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localWall))
            return (null, TimestampProvenance.Missing);

        var zone = localZone ?? TimeZoneInfo.Local;
        var unspecified = DateTime.SpecifyKind(localWall, DateTimeKind.Unspecified);
        var offset = zone.GetUtcOffset(unspecified);
        var utc = new DateTimeOffset(unspecified, offset).ToUniversalTime();
        return (utc, TimestampProvenance.DiaryLocal);
    }

    /// <summary>
    /// Reuses <see cref="CheckOutcomes.Classify"/> semantics for a command record without modifying check
    /// classification or ever promoting <paramref name="providerExitCode"/> to a command exit code.
    /// </summary>
    public static (string CheckOutcome, EvidenceProvenance EvidenceProvenance, int? CommandExitCode) ClassifyCommand(
        string? command,
        int? observedCommandExitCode,
        int? providerExitCode = null,
        string? output = null,
        string? reportedStatus = null,
        bool timedOut = false,
        bool launchFailed = false,
        string? attemptId = null)
    {
        var raw = new JsonObject
        {
            ["command"] = command ?? "",
            ["provenance"] = observedCommandExitCode.HasValue || timedOut || launchFailed
                ? CheckOutcomes.Observed
                : CheckOutcomes.Reported,
            ["exitCode"] = observedCommandExitCode,
            ["timedOut"] = timedOut,
            ["launchFailed"] = launchFailed
        };
        if (providerExitCode.HasValue)
            raw["providerExitCode"] = providerExitCode.Value;
        if (!string.IsNullOrEmpty(output))
            raw["output"] = output;
        if (!string.IsNullOrEmpty(reportedStatus))
            raw["status"] = reportedStatus;
        if (!string.IsNullOrEmpty(attemptId))
            raw["attemptId"] = attemptId;

        var classified = CheckOutcomes.Classify(raw);
        var outcome = classified["outcome"].Str() ?? CheckOutcomes.Unknown;
        var provenance = classified["provenance"].Str() == CheckOutcomes.Observed
            ? EvidenceProvenance.Observed
            : EvidenceProvenance.Reported;
        var exitCode = provenance == EvidenceProvenance.Observed ? classified["exitCode"].Int() : null;
        return (outcome, provenance, exitCode);
    }

    /// <summary>
    /// Returns an immutable normalized copy of <paramref name="entry"/> with all externally visible
    /// text fields redacted before bounding.
    /// </summary>
    public static LogEntry NormalizeEntry(LogEntry entry)
    {
        var scope = entry.Scope == "engine" && entry.ProjectId is null ? "engine" : "project";
        var message = LogRedaction.RedactAndBound(entry.Message, LogsLimits.MaxMessageChars, out var msgTrunc);
        var cmdTrunc = false;
        var command = entry.Command is null
            ? null
            : LogRedaction.RedactAndBound(entry.Command, LogsLimits.MaxCommandChars, out cmdTrunc);
        var outTrunc = false;
        var output = entry.Output is null
            ? null
            : LogRedaction.RedactAndBound(entry.Output, LogsLimits.MaxOutputChars, out outTrunc);
        var actor = entry.Actor is null ? null : LogRedaction.Redact(entry.Actor);
        var timestampRaw = entry.TimestampRaw is null ? null : LogRedaction.Redact(entry.TimestampRaw);

        var hasTimestamp = entry.TimestampUtc.HasValue && entry.TimestampProvenance != TimestampProvenance.Missing;
        var timestampUtc = hasTimestamp ? entry.TimestampUtc!.Value.ToUniversalTime() : (DateTimeOffset?)null;
        var provenance = hasTimestamp ? entry.TimestampProvenance : TimestampProvenance.Missing;

        // A provider exit is never a command exit; enforce invariant if an un-normalized entry blurred them.
        var commandExit = entry.EvidenceProvenance == EvidenceProvenance.Reported
            ? null
            : entry.CommandExitCode;

        return entry with
        {
            Scope = scope,
            Actor = actor,
            TimestampUtc = timestampUtc,
            TimestampRaw = timestampRaw,
            TimestampProvenance = provenance,
            Message = message,
            Command = command,
            CommandExitCode = commandExit,
            Output = output,
            Truncated = entry.Truncated || msgTrunc || cmdTrunc || outTrunc
        };
    }

    /// <summary>
    /// Filters, orders, redacts, and bounds <paramref name="entries"/> against <paramref name="query"/>
    /// using injected time and project isolation without mutating inputs.
    /// </summary>
    public static LogsResult Query(
        LogsQuery query,
        IEnumerable<LogEntry> entries,
        string projectName = "",
        int malformedCount = 0,
        IEnumerable<string>? missingSources = null,
        IEnumerable<string>? warnings = null,
        int? maxEntries = null,
        int? maxResponseBytes = null)
    {
        var longRange = query.RangeMinutes > 60;
        var nowUtc = query.NowUtc.ToUniversalTime();
        var sourceLabel = query.SourceFilter.HasValue ? LogWireNames.ToWire(query.SourceFilter.Value) : "all";
        var cleanMissing = (missingSources ?? []).Select(LogRedaction.Redact).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var cleanWarnings = (warnings ?? []).Select(LogRedaction.Redact).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();

        if (string.IsNullOrWhiteSpace(query.ProjectId))
        {
            return new LogsResult(
                ProjectId: "",
                ProjectName: LogRedaction.Redact(projectName),
                RangeMinutes: query.RangeMinutes,
                Source: sourceLabel,
                WindowStartUtc: nowUtc,
                WindowEndUtc: nowUtc,
                Entries: [],
                TotalMatched: 0,
                Truncated: false,
                UntimestampedCount: 0,
                FutureExcludedCount: 0,
                MalformedCount: Math.Max(0, malformedCount),
                MissingSources: cleanMissing,
                Warnings: cleanWarnings,
                Error: "Select an existing project.");
        }

        if (!IsValidRangeMinutes(query.RangeMinutes))
        {
            return new LogsResult(
                ProjectId: query.ProjectId,
                ProjectName: LogRedaction.Redact(projectName),
                RangeMinutes: query.RangeMinutes,
                Source: sourceLabel,
                WindowStartUtc: nowUtc,
                WindowEndUtc: nowUtc,
                Entries: [],
                TotalMatched: 0,
                Truncated: false,
                UntimestampedCount: 0,
                FutureExcludedCount: 0,
                MalformedCount: Math.Max(0, malformedCount),
                MissingSources: cleanMissing,
                Warnings: cleanWarnings,
                Error: "Invalid logs time range.");
        }

        var windowStartUtc = nowUtc - TimeSpan.FromMinutes(query.RangeMinutes);
        var windowEndUtc = nowUtc;
        var matched = new List<LogEntry>();
        var untimestampedCount = 0;
        var futureExcludedCount = 0;

        foreach (var rawEntry in entries)
        {
            if (!BelongsToProjectOrEngineScope(rawEntry, query.ProjectId))
                continue;

            if (query.SourceFilter.HasValue && rawEntry.Source != query.SourceFilter.Value)
                continue;

            if (!rawEntry.TimestampUtc.HasValue || rawEntry.TimestampProvenance == TimestampProvenance.Missing)
            {
                untimestampedCount++;
                continue;
            }

            var tsUtc = rawEntry.TimestampUtc.Value.ToUniversalTime();
            if (tsUtc > windowEndUtc)
            {
                futureExcludedCount++;
                continue;
            }

            if (tsUtc < windowStartUtc)
                continue;

            matched.Add(NormalizeEntry(rawEntry));
        }

        matched.Sort(CompareChronological);

        var totalMatched = matched.Count;
        var effectiveMaxEntries = Math.Max(0, maxEntries ?? (longRange ? LogsLimits.MaxEntriesLongRange : LogsLimits.MaxEntriesReturned));
        var truncated = false;
        IReadOnlyList<LogEntry> bounded = matched;

        if (matched.Count > effectiveMaxEntries)
        {
            bounded = matched.GetRange(matched.Count - effectiveMaxEntries, effectiveMaxEntries);
            truncated = true;
        }

        if (untimestampedCount > 0)
        {
            var note = untimestampedCount == 1
                ? "1 older record had no timestamp and is not shown in this timed range."
                : $"{untimestampedCount} older records had no timestamp and are not shown in this timed range.";
            if (!cleanWarnings.Contains(note, StringComparer.Ordinal))
                cleanWarnings.Add(note);
        }

        var result = new LogsResult(
            ProjectId: query.ProjectId,
            ProjectName: LogRedaction.Redact(projectName),
            RangeMinutes: query.RangeMinutes,
            Source: sourceLabel,
            WindowStartUtc: windowStartUtc,
            WindowEndUtc: windowEndUtc,
            Entries: bounded,
            TotalMatched: totalMatched,
            Truncated: truncated,
            UntimestampedCount: untimestampedCount,
            FutureExcludedCount: futureExcludedCount,
            MalformedCount: Math.Max(0, malformedCount),
            MissingSources: cleanMissing,
            Warnings: cleanWarnings);

        return EnforceResponseByteCap(result, Math.Max(0, maxResponseBytes ?? (longRange ? LogsLimits.MaxResponseBytesLongRange : LogsLimits.MaxResponseBytes)));
    }

    /// <summary>
    /// Selects entries for Copy: empty <paramref name="selectedIds"/> selects all <paramref name="visibleEntries"/>,
    /// otherwise only matching entries in their existing chronological order.
    /// </summary>
    public static IReadOnlyList<LogEntry> SelectEntriesForCopy(
        IReadOnlyList<LogEntry> visibleEntries,
        IReadOnlyCollection<string>? selectedIds)
    {
        if (visibleEntries.Count == 0)
            return [];

        if (selectedIds is null || selectedIds.Count == 0)
            return visibleEntries.ToArray();

        var selected = selectedIds is HashSet<string> set && Equals(set.Comparer, StringComparer.Ordinal)
            ? set
            : new HashSet<string>(selectedIds, StringComparer.Ordinal);

        return visibleEntries.Where(entry => selected.Contains(entry.Id)).ToArray();
    }

    /// <summary>
    /// Formats selected (or all visible) log entries into plain text suitable for clipboard Copy,
    /// guaranteeing redaction on every field without HTML-escaping angle brackets.
    /// </summary>
    public static string FormatCopyText(
        IReadOnlyList<LogEntry> visibleEntries,
        IReadOnlyCollection<string>? selectedIds,
        CultureInfo? culture = null) =>
        FormatCopyText(SelectEntriesForCopy(visibleEntries, selectedIds), culture);

    /// <summary>
    /// Formats <paramref name="entries"/> into plain text suitable for clipboard Copy,
    /// guaranteeing redaction on every field without HTML-escaping angle brackets.
    /// </summary>
    public static string FormatCopyText(IEnumerable<LogEntry> entries, CultureInfo? culture = null)
    {
        var fmtCulture = culture ?? CultureInfo.InvariantCulture;
        var blocks = new List<string>();

        foreach (var entry in entries)
        {
            var sb = new StringBuilder();
            var tsText = entry.TimestampUtc.HasValue && entry.TimestampProvenance != TimestampProvenance.Missing
                ? entry.TimestampUtc.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", fmtCulture)
                : "Timestamp unavailable";

            var sourceLabel = entry.Source switch
            {
                LogSourceKind.Engine => "Engine",
                LogSourceKind.Worker => "Workers",
                LogSourceKind.Lead => "Lead",
                _ => "Engine"
            };
            var actor = LogRedaction.Redact(entry.Actor);
            var scopeTag = entry.Scope == "engine" ? " [Engine-wide]" : "";
            var actorPart = string.IsNullOrWhiteSpace(actor) || string.Equals(actor, sourceLabel, StringComparison.OrdinalIgnoreCase)
                ? sourceLabel
                : $"{sourceLabel} ({actor})";
            var attemptPart = !string.IsNullOrWhiteSpace(entry.AttemptId)
                ? $" [{LogRedaction.Redact(entry.AttemptId)}]"
                : "";

            sb.Append('[')
              .Append(tsText)
              .Append("] ")
              .Append(actorPart)
              .Append(scopeTag)
              .Append(attemptPart)
              .Append(' ')
              .Append(LogRedaction.Redact(entry.Message));

            if (!string.IsNullOrWhiteSpace(entry.Command))
            {
                sb.Append('\n').Append("  Command: ").Append(LogRedaction.Redact(entry.Command));
                if (entry.CommandExitCode.HasValue)
                    sb.Append('\n').Append("  Command exit: ").Append(entry.CommandExitCode.Value.ToString(CultureInfo.InvariantCulture));
                else if (entry.EvidenceProvenance == EvidenceProvenance.Reported)
                    sb.Append('\n').Append("  Command exit: not recorded (reported only)");
            }
            else if (entry.CommandExitCode.HasValue)
            {
                sb.Append('\n').Append("  Command exit: ").Append(entry.CommandExitCode.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (entry.ProviderExitCode.HasValue)
                sb.Append('\n').Append("  Provider exit: ").Append(entry.ProviderExitCode.Value.ToString(CultureInfo.InvariantCulture));

            if (!string.IsNullOrWhiteSpace(entry.CheckOutcome))
                sb.Append('\n').Append("  Check outcome: ").Append(LogRedaction.Redact(entry.CheckOutcome));

            if (!string.IsNullOrWhiteSpace(entry.Output))
                sb.Append('\n').Append("  Output: ").Append(LogRedaction.Redact(entry.Output));

            blocks.Add(sb.ToString());
        }

        return string.Join("\n\n", blocks);
    }

    static bool BelongsToProjectOrEngineScope(LogEntry entry, string projectId) =>
        entry.Scope == "engine"
            ? entry.ProjectId is null
            : string.Equals(entry.ProjectId, projectId, StringComparison.Ordinal);

    static int CompareChronological(LogEntry left, LogEntry right)
    {
        var leftTicks = left.TimestampUtc!.Value.UtcTicks;
        var rightTicks = right.TimestampUtc!.Value.UtcTicks;
        var cmp = leftTicks.CompareTo(rightTicks);
        if (cmp != 0) return cmp;

        cmp = ((int)left.Source).CompareTo((int)right.Source);
        if (cmp != 0) return cmp;

        cmp = left.Sequence.CompareTo(right.Sequence);
        if (cmp != 0) return cmp;

        cmp = StringComparer.Ordinal.Compare(left.AttemptId ?? "", right.AttemptId ?? "");
        if (cmp != 0) return cmp;

        return StringComparer.Ordinal.Compare(left.Id, right.Id);
    }

    static LogsResult EnforceResponseByteCap(LogsResult result, int maxResponseBytes)
    {
        if (Encoding.UTF8.GetByteCount(result.ToJsonString()) <= maxResponseBytes)
            return result;

        // Trim oldest entries while keeping the newest suffix that fits within maxResponseBytes.
        var entries = result.Entries;
        var low = 0;
        var high = entries.Count;
        var bestCount = 0;

        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            var candidateEntries = mid == 0
                ? Array.Empty<LogEntry>()
                : entries.Skip(entries.Count - mid).ToArray();
            var candidate = result with { Entries = candidateEntries, Truncated = true };
            if (Encoding.UTF8.GetByteCount(candidate.ToJsonString()) <= maxResponseBytes)
            {
                bestCount = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        var kept = bestCount == 0
            ? Array.Empty<LogEntry>()
            : entries.Skip(entries.Count - bestCount).ToArray();
        return result with { Entries = kept, Truncated = true };
    }
}
