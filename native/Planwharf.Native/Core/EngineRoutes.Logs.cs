using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public static partial class EngineRoutes
{
    static partial void AddLogsRoutes(IDictionary<string, RouteHandler> table)
    {
        table["GET /api/logs"] = GetLogsRoute;
    }

    internal static async Task<EngineReply> GetLogsRoute(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var key in query.Keys)
        {
            if (key is not ("projectId" or "minutes" or "source"))
                throw new RouteFailure(400, "Invalid logs query fields.");
        }

        var projectId = query.Get("projectId") ?? "";
        if (string.IsNullOrWhiteSpace(projectId))
            throw new RouteFailure(400, "Select an existing project.");

        var minutes = 30;
        if (query.Has("minutes"))
        {
            var rawMinutes = query.Get("minutes") ?? "";
            minutes = Logs.RangeOptions.FirstOrDefault(option => option.ToString(System.Globalization.CultureInfo.InvariantCulture) == rawMinutes);
            if (minutes == 0) throw new RouteFailure(400, "Invalid logs time range.");
        }

        LogSourceKind? sourceFilter = null;
        if (query.Has("source"))
        {
            var rawSource = (query.Get("source") ?? "").Trim().ToLowerInvariant();
            if (rawSource == "all")
            {
                sourceFilter = null;
            }
            else if (LogWireNames.TryParseSource(rawSource, out var parsedSource))
            {
                sourceFilter = parsedSource;
            }
            else
            {
                throw new RouteFailure(400, "Invalid logs source filter.");
            }
        }

        var notebook = await ReadNotebookAsync(services, cancellationToken).ConfigureAwait(false);
        var project = ProjectsOf(notebook).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
        if (project is null)
            throw new RouteFailure(400, "Project not found.");

        var (parsedNow, _) = Logs.ParseSourceTimestamp(services.Now());
        var nowUtc = parsedNow ?? DateTimeOffset.UtcNow;

        try
        {
            var result = await services.Orchestrator.ReadLogsAsync(
                projectId: projectId,
                rangeMinutes: minutes,
                sourceFilter: sourceFilter,
                nowUtc: nowUtc,
                localZone: services.LocalZone,
                dataFolder: services.DataFolder,
                attemptsFolder: services.AttemptsFolder,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (result.Error is not null)
                throw new RouteFailure(400, result.Error);

            return Ok(result.ToJsonObject());
        }
        catch (Exception failure) when (failure is not (RouteFailure or OperationCanceledException))
        {
            // The Logs page is where the owner looks when something is unclear, so it says what really failed
            // instead of the generic save message (owner, 17 December 2026). The diary keeps the trace.
            Planwharf.Engine.Diary.Log($"route GET /api/logs failed: {failure}");
            throw new RouteFailure(500, LogRedaction.Redact($"Could not read the logs: {failure.GetType().Name}: {failure.Message}"));
        }
    }
}
