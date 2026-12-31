using System.Text.RegularExpressions;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public sealed record LogEntryRow(
    string Id,
    LogSourceKind Source,
    string SourceLabel,
    string? ActorLabel,
    bool IsEngineWide,
    string TimestampText,
    string? AttemptId,
    string Message,
    string? Command,
    string? CommandExitText,
    string? ProviderExitText,
    string? Output,
    bool IsCommandFailure,
    bool IsCommandSuccess,
    bool IsReportedOnly,
    LogEntry SourceEntry);

public sealed record LogsPanelState(
    string? ProjectId,
    int RangeMinutes,
    string Source,
    bool Loading,
    string? Error,
    IReadOnlyList<LogEntryRow> Entries,
    int TotalMatched,
    bool Truncated,
    IReadOnlyList<string> Notices,
    string? EmptyMessage,
    string? TruncatedMessage,
    bool CanCopy);

/// <summary>
/// Presentation, filtering, selection, Copy formatting, and safe error helpers for the native Logs panel.
/// </summary>
public static class LogsView
{
    public const int DefaultRangeMinutes = 30;
    public const string DefaultSource = "all";

    /// <summary>The cards drawn at once: more would freeze the window. Copy still takes every entry.</summary>
    public const int MaxShownEntries = 500;

    public static IReadOnlyList<int> RangeOptions => Logs.RangeOptions;
    public static readonly string[] SourceOptions = ["all", "engine", "worker", "lead"];

    static readonly Regex AbsolutePathPattern = new(
        @"(?:[A-Za-z]:\\[^\s""']+|/(?:home|Users|var|tmp|etc|opt|usr|mnt|srv)/[^\s""']+)",
        RegexOptions.CultureInvariant);

    public static int NormalizeRange(int minutes) => Logs.IsValidRangeMinutes(minutes) ? minutes : DefaultRangeMinutes;

    public static string NormalizeSource(string? source) => source?.Trim().ToLowerInvariant() switch
    {
        "engine" => "engine",
        "worker" or "workers" => "worker",
        "lead" => "lead",
        _ => DefaultSource
    };

    public static string RangeText(int minutes) => NormalizeRange(minutes) switch
    {
        60 => Strings.T("Last hour"),
        > 60 and var longer => Strings.Format("Last {0} hours", longer / 60),
        var shorter => Strings.Format("Last {0} minutes", shorter)
    };

    /// <summary>Said when the panel draws fewer entries than Copy takes.</summary>
    public static string? ShownMessage(int count) => count <= MaxShownEntries
        ? null
        : Strings.Format("Only the newest {0} are drawn here. Copy takes all {1}.", MaxShownEntries, count);

    public static string SourceLabel(LogSourceKind source) => source switch
    {
        LogSourceKind.Engine => Strings.T("Engine"),
        LogSourceKind.Worker => Strings.T("Workers"),
        LogSourceKind.Lead => Strings.T("Lead"),
        _ => Strings.T("Engine")
    };

    public static string SourceFilterLabel(string source) => NormalizeSource(source) switch
    {
        "engine" => Strings.T("Engine"),
        "worker" => Strings.T("Workers"),
        "lead" => Strings.T("Lead"),
        _ => Strings.T("All")
    };

    public static string SourceFilterAccessibleName(string source) => NormalizeSource(source) switch
    {
        "engine" => Strings.T("Show Engine logs"),
        "worker" => Strings.T("Show Workers logs"),
        "lead" => Strings.T("Show Lead logs"),
        _ => Strings.T("Show all log sources")
    };

    public static string FormatTimestamp(DateTimeOffset? timestampUtc, TimestampProvenance provenance, TimeZoneInfo? localZone = null)
    {
        if (!timestampUtc.HasValue || provenance == TimestampProvenance.Missing)
            return Strings.T("Timestamp unavailable");

        var local = TimeZoneInfo.ConvertTime(timestampUtc.Value.ToUniversalTime(), localZone ?? TimeZoneInfo.Local);
        return local.ToString("yyyy-MM-dd HH:mm:ss", Strings.Culture);
    }

    public static LogEntryRow ToRow(LogEntry entry, TimeZoneInfo? localZone = null)
    {
        var clean = Logs.NormalizeEntry(entry);
        var sourceLabel = SourceLabel(clean.Source);
        var actorLabel = !string.IsNullOrWhiteSpace(clean.Actor)
            && !string.Equals(clean.Actor, sourceLabel, StringComparison.OrdinalIgnoreCase)
            && !(clean.Source == LogSourceKind.Worker && string.Equals(clean.Actor, "Worker", StringComparison.OrdinalIgnoreCase))
            ? clean.Actor
            : null;

        string? commandExitText = null;
        if (clean.CommandExitCode.HasValue)
            commandExitText = Strings.Format("Command exit: {0}", clean.CommandExitCode.Value);
        else if (clean.EvidenceProvenance == EvidenceProvenance.Reported)
            commandExitText = Strings.T("Command exit: not recorded (reported only)");

        string? providerExitText = clean.ProviderExitCode.HasValue
            ? Strings.Format("Provider exit: {0}", clean.ProviderExitCode.Value)
            : null;

        var isFailure = clean.CommandExitCode is not null and not 0
            || clean.CheckOutcome is CheckOutcomes.Failed or CheckOutcomes.DidNotRun or CheckOutcomes.TimedOut;
        var isSuccess = clean.CommandExitCode == 0
            && clean.CheckOutcome is null or CheckOutcomes.Passed;
        var isReportedOnly = clean.EvidenceProvenance == EvidenceProvenance.Reported && !clean.CommandExitCode.HasValue;

        return new LogEntryRow(
            Id: clean.Id,
            Source: clean.Source,
            SourceLabel: sourceLabel,
            ActorLabel: actorLabel,
            IsEngineWide: clean.Scope == "engine",
            TimestampText: FormatTimestamp(clean.TimestampUtc, clean.TimestampProvenance, localZone),
            AttemptId: string.IsNullOrWhiteSpace(clean.AttemptId) ? null : LogRedaction.Redact(clean.AttemptId),
            Message: clean.Message,
            Command: string.IsNullOrWhiteSpace(clean.Command) ? null : clean.Command,
            CommandExitText: commandExitText,
            ProviderExitText: providerExitText,
            Output: string.IsNullOrWhiteSpace(clean.Output) ? null : clean.Output,
            IsCommandFailure: isFailure,
            IsCommandSuccess: isSuccess,
            IsReportedOnly: isReportedOnly,
            SourceEntry: clean);
    }

    public static LogsPanelState BuildState(
        string? projectId,
        int rangeMinutes,
        string source,
        LogsResult? result,
        bool loading,
        string? error,
        TimeZoneInfo? localZone = null)
    {
        var normalizedRange = NormalizeRange(rangeMinutes);
        var normalizedSource = NormalizeSource(source);
        var matchingResult = !string.IsNullOrWhiteSpace(projectId)
            && result != null
            && string.Equals(result.ProjectId, projectId, StringComparison.Ordinal)
            ? result
            : null;
        var sanitizedError = SanitizeErrorText(error ?? matchingResult?.Error);

        if (string.IsNullOrWhiteSpace(projectId))
        {
            return new LogsPanelState(
                ProjectId: projectId,
                RangeMinutes: normalizedRange,
                Source: normalizedSource,
                Loading: false,
                Error: sanitizedError ?? Strings.T("Select an existing project."),
                Entries: [],
                TotalMatched: 0,
                Truncated: false,
                Notices: [],
                EmptyMessage: null,
                TruncatedMessage: null,
                CanCopy: false);
        }

        if (sanitizedError != null)
        {
            return new LogsPanelState(
                ProjectId: projectId,
                RangeMinutes: normalizedRange,
                Source: normalizedSource,
                Loading: false,
                Error: Strings.Format("Could not load logs: {0}", sanitizedError),
                Entries: [],
                TotalMatched: 0,
                Truncated: false,
                Notices: [],
                EmptyMessage: null,
                TruncatedMessage: null,
                CanCopy: false);
        }

        if (loading && result == null)
        {
            return new LogsPanelState(
                ProjectId: projectId,
                RangeMinutes: normalizedRange,
                Source: normalizedSource,
                Loading: true,
                Error: null,
                Entries: [],
                TotalMatched: 0,
                Truncated: false,
                Notices: [],
                EmptyMessage: null,
                TruncatedMessage: null,
                CanCopy: false);
        }

        var rows = (matchingResult?.Entries ?? [])
            .Select(entry => ToRow(entry, localZone))
            .ToArray();

        var notices = new List<string>();
        if (matchingResult != null)
        {
            if (matchingResult.MissingSources.Count > 0)
            {
                var missing = string.Join(", ", matchingResult.MissingSources.Select(s => SanitizeErrorText(s) ?? "").Where(s => s.Length > 0));
                if (missing.Length > 0)
                    notices.Add(Strings.Format("Unavailable log sources: {0}", missing));
            }

            foreach (var warning in matchingResult.Warnings)
            {
                var cleanWarning = SanitizeErrorText(warning);
                if (!string.IsNullOrWhiteSpace(cleanWarning) && !notices.Contains(cleanWarning, StringComparer.Ordinal))
                    notices.Add(cleanWarning);
            }

            if (matchingResult.UntimestampedCount > 0 && !notices.Any(n => n.Contains("no timestamp", StringComparison.OrdinalIgnoreCase)))
            {
                var note = matchingResult.UntimestampedCount == 1
                    ? Strings.T("1 older record had no timestamp and is not shown in this timed range.")
                    : Strings.Format("{0} older records had no timestamp and are not shown in this timed range.", matchingResult.UntimestampedCount);
                notices.Add(note);
            }
        }

        var truncated = matchingResult?.Truncated == true;
        var totalMatched = matchingResult?.TotalMatched ?? rows.Length;
        string? truncatedMessage = truncated
            ? Strings.Format("Showing the newest {0} of {1} matching entries.", rows.Length, totalMatched)
            : null;

        string? emptyMessage = null;
        if (!loading && rows.Length == 0)
        {
            emptyMessage = normalizedSource == DefaultSource
                ? Strings.T("No log entries in the selected range.")
                : Strings.T("No log entries match this filter.");
        }

        return new LogsPanelState(
            ProjectId: projectId,
            RangeMinutes: normalizedRange,
            Source: normalizedSource,
            Loading: loading,
            Error: null,
            Entries: rows,
            TotalMatched: totalMatched,
            Truncated: truncated,
            Notices: notices,
            EmptyMessage: emptyMessage,
            TruncatedMessage: truncatedMessage,
            CanCopy: !loading && rows.Length > 0);
    }

    public static string BuildCopyPayload(
        IReadOnlyList<LogEntryRow> visibleEntries,
        IReadOnlyCollection<string>? selectedIds,
        out int copiedCount,
        out bool usedSelection,
        string? projectName = null,
        string state = "")
    {
        if (visibleEntries.Count == 0)
        {
            copiedCount = 0;
            usedSelection = false;
            return "";
        }

        var rawEntries = visibleEntries.Select(row => row.SourceEntry).ToArray();
        var visibleSelected = selectedIds is { Count: > 0 }
            ? visibleEntries.Where(row => selectedIds.Contains(row.Id)).Select(row => row.Id).ToHashSet(StringComparer.Ordinal)
            : null;

        usedSelection = visibleSelected is { Count: > 0 };
        var chosen = Logs.SelectEntriesForCopy(rawEntries, usedSelection ? visibleSelected : null);
        copiedCount = chosen.Count;
        var text = Logs.FormatCopyText(chosen, Strings.Culture);
        // Pasted logs say which project they belong to (owner, 18 December 2026).
        return string.IsNullOrWhiteSpace(projectName) || text.Length == 0
            ? text
            : Strings.Format("Project: {0}", projectName.Trim()) + "\n" + (state.Length > 0 ? state + "\n" : "") + "\n" + text;
    }

    // How the project stands now, above the copied entries: the entries say what happened, and a stopped project has
    // none that say why it does not go on (owner's Nakama, 31 December 2026).
    public static string ProjectState(ProjectView project, string version)
    {
        static string Short(string text) => PlainLines.Flat(text) is { Length: > 600 } flat ? flat[..600] + "\u2026" : PlainLines.Flat(text);
        var lines = new List<string> { "Planwharf " + version, Strings.Format("Now: {0}", project.Status) };
        void Add(string label, string? text) { if (!string.IsNullOrWhiteSpace(text)) lines.Add(Strings.Format(label, Short(text))); }
        Add("Button: {0}", project.ActionText);
        Add("Hint: {0}", project.Hint);
        if (project.Work is { } work)
        {
            Add("Work: {0}", $"{work.Title} ({work.Status}, {work.Done}/{work.Total})");
            Add("Next: {0}", work.NextAction);
            Add("Waiting: {0}", work.Waiting);
            lines.AddRange(work.Steps.Select(step => $"- {step.Status}: {Short(step.Title)} ({step.Role}, {step.Model})"));
        }
        if (project.Messages.LastOrDefault() is { } last) Add("Last message: {0}", last.Who + ": " + last.Text);
        return LogRedaction.Redact(string.Join("\n", lines)) ?? "";
    }

    public static string CopyButtonLabel(int visibleCount, int selectedCount)
    {
        if (visibleCount <= 0) return Strings.T("Copy");
        return selectedCount > 0
            ? Strings.Format("Copy selected ({0})", selectedCount)
            : Strings.Format("Copy ({0})", visibleCount);
    }

    public static string CopyFeedbackMessage(bool success, int copiedCount, bool usedSelection)
    {
        if (!success) return Strings.T("Could not copy logs to the clipboard.");
        return usedSelection
            ? Strings.Format("Copied {0} selected log entries.", copiedCount)
            : Strings.Format("Copied {0} log entries.", copiedCount);
    }

    public static string SafeErrorMessage(Exception error)
    {
        var line = (error.Message ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var clean = SanitizeErrorText(line);
        return string.IsNullOrWhiteSpace(clean) ? Strings.T("Unable to load logs.") : clean;
    }

    static string? SanitizeErrorText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var firstLine = value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var redacted = LogRedaction.Redact(firstLine).Trim();
        if (redacted.Length == 0) return null;
        redacted = AbsolutePathPattern.Replace(redacted, "[path]");
        return redacted.Length > 320 ? redacted[..320] + "…" : redacted;
    }
}
