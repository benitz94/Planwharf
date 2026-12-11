// Port of server.cjs pull-request routes: GET /api/prs (766-784), POST /api/prs/fix/stop (797-802),
// and POST /api/prs/fix (804-808). Uses EngineRoutes.PullCommand as the AsyncLocal<PrCommand?> seam.
using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public static partial class EngineRoutes
{
    static partial void AddPullRequestRoutes(IDictionary<string, RouteHandler> table)
    {
        table["GET /api/prs"] = PullRequestsGet;
        table["POST /api/prs/fix"] = PullRequestFix;
        table["POST /api/prs/fix/stop"] = PullRequestFixStop;
    }

    static async Task<EngineReply> PullRequestsGet(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var projectId = query.Get("projectId") ?? "";
        var notebook = await ReadNotebookAsync(services, cancellationToken).ConfigureAwait(false);
        var item = ProjectsOf(notebook).FirstOrDefault(entry => Text(entry["project"]?["id"]) == projectId);
        if (item is null) throw new RouteFailure(404, "Project not found.");

        var folder = StringOrNull(item["project"] as JsonObject, "folder");
        if (string.IsNullOrEmpty(folder))
            return Ok(new JsonObject { ["ok"] = false, ["reason"] = "This project has no folder yet. Set it in Settings." });

        var state = query.Get("state") is { Length: > 0 } rawState ? rawState : "open";
        var author = query.Get("author") is { Length: > 0 } rawAuthor ? rawAuthor : "all";
        var rawOffset = query.Get("offset");
        var offset = rawOffset is { Length: > 0 } && JsSafeInt(rawOffset, out var parsedOffset) ? parsedOffset : 0;

        var context = services.Orchestrator.PullRequestContext(projectId);
        var result = await PrPanel.PullRequestPanelAsync(
            folder,
            run: PullCommand.Value,
            state: state,
            author: author,
            offset: offset,
            works: context["works"],
            fixes: context["fixes"],
            fixing: context["fixing"]).ConfigureAwait(false);
        return Ok(result);
    }

    static async Task<EngineReply> PullRequestFix(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var input = ReadJson(request) as JsonObject;
        var projectId = StringOrNull(input, "projectId");
        var number = input is not null && JsInteger(input["number"], out var parsed) ? parsed : 0;
        var result = await services.Orchestrator.FixPullRequestAsync(projectId, number).ConfigureAwait(false);
        // A 200 means the background request was accepted (or is already active). Completion and
        // publication arrive later through GET /api/prs; they are not the result of this request.
        return Ok(result, result["ok"]?.GetValue<bool>() == true ? 200 : 409);
    }

    static Task<EngineReply> PullRequestFixStop(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var input = ReadJson(request) as JsonObject;
        if (input is null
            || !IsString(input["projectId"], out var projectId)
            || !JsInteger(input["number"], out var number))
            throw new RouteFailure(400, "Project and pull request number required.");

        var result = services.Orchestrator.StopPullRequestFix(projectId, number);
        return Task.FromResult(Ok(result, result["ok"]?.GetValue<bool>() == true ? 200 : 409));
    }
}
