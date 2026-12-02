// In-process routes and app-side seams for OS opening, app info/heartbeat/quit/windows,
// native update checks, redirects, and static assets from AppRoot.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public static partial class EngineRoutes
{
    // Test seams. Production leaves every one unset: OS open uses Process.Start with UseShellExecute = true,
    // updates call NativeUpdater.CheckAsync, and quit/window/heartbeat report the default app-side state.
    internal static readonly AsyncLocal<Action<string, string>?> OpenTarget = new();
    internal static readonly AsyncLocal<Action?> QuitApp = new();
    internal static readonly AsyncLocal<Func<string, bool>?> OpenWindow = new();
    internal static readonly AsyncLocal<Func<JsonObject, JsonObject>?> AppHeartbeat = new();
    internal static readonly AsyncLocal<Func<JsonObject>?> AppViews = new();
    internal static readonly AsyncLocal<Func<CancellationToken, Task<NativeRelease?>>?> UpdateCheck = new();

    static readonly ConditionalWeakTable<IEngineServices, AppUpdateState> UpdateStates = new();

    static readonly Dictionary<string, (string FileName, string ContentType)> StaticFiles = new(StringComparer.Ordinal)
    {
        ["/"] = ("chat.html", "text/html"),
        ["/chat.css"] = ("chat.css", "text/css"),
        ["/chat-ui.js"] = ("chat-ui.js", "text/javascript"),
        ["/work-summary.js"] = ("work-summary.js", "text/javascript"),
        ["/icon.svg"] = ("icon.svg", "image/svg+xml"),
        ["/ship.svg"] = ("ship.svg", "image/svg+xml")
    };

    static partial void AddAppRoutes(IDictionary<string, RouteHandler> table)
    {
        table["POST /api/open"] = OpenProjectTarget;
        table["POST /api/skills/open"] = OpenSkillsTarget;
        table["GET /api/app"] = AppInfo;
        table["POST /api/app/heartbeat"] = AppHeartbeatRoute;
        table["POST /api/app/quit"] = AppQuit;
        table["POST /api/planwharf/window"] = PlanwharfWindow;
        table["POST /api/orchestrator/window"] = OrchestratorWindow;
        table["GET /api/app/updates"] = AppUpdatesGet;
        table["POST /api/app/updates/check"] = AppUpdatesCheck;
        table["POST /api/app/updates/install"] = AppUpdatesInstall;
        table["GET /"] = RootOrStatic;
        table["GET /advanced"] = RedirectToRoot;
        table["GET /index.html"] = RedirectToRoot;
        table["GET /orchestrator.html"] = RedirectToRoot;
        table["GET /chat.css"] = StaticFileRoute;
        table["GET /chat-ui.js"] = StaticFileRoute;
        table["GET /work-summary.js"] = StaticFileRoute;
        table["GET /icon.svg"] = StaticFileRoute;
        table["GET /ship.svg"] = StaticFileRoute;
    }

    static async Task<EngineReply> OpenProjectTarget(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId)
            || !IsString(input["target"], out var target)
            || target is not ("folder" or "github")
            || !OnlyKeys(input, "projectId", "target"))
            throw new RouteFailure(400, "Invalid data.");

        var current = await ReadNotebookAsync(services, cancellationToken).ConfigureAwait(false);
        var project = ProjectsOf(current).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
        if (project is null) throw new RouteFailure(400, "Project not found.");

        var meta = project["project"] as JsonObject;
        if (target == "folder")
        {
            var folder = StringOrNull(meta, "folder");
            if (string.IsNullOrEmpty(folder)) throw new RouteFailure(400, "No folder for this project.");
            try
            {
                await ServerSettings.AssertFolderAsync(folder).ConfigureAwait(false);
            }
            catch (ServerSettingsException error)
            {
                throw new RouteFailure(error.StatusCode, error.Message);
            }
            InvokeOpen("folder", folder);
        }
        else
        {
            var github = StringOrNull(meta, "github");
            if (string.IsNullOrEmpty(github)) throw new RouteFailure(400, "No GitHub for this project.");
            if (!Plan.IsGithubUrl(github))
                throw new RouteFailure(400, "Repository must be an HTTPS GitHub or Gitea owner/repository URL.");
            InvokeOpen("url", github);
        }

        return Ok(new JsonObject { ["ok"] = true });
    }

    static Task<EngineReply> OpenSkillsTarget(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["cli"], out var cli)
            || !IsString(input["what"], out var what)
            || !OnlyKeys(input, "cli", "what"))
            throw new RouteFailure(400, "Invalid data.");

        var target = Skills.PathToOpen(cli, what, SkillsHome.Value);
        if (target is null) throw new RouteFailure(404, "Nothing to open there.");

        InvokeOpen(target.Folder ? "folder" : "text", target.File);
        return Task.FromResult(Ok(new JsonObject { ["ok"] = true, ["path"] = target.File }));
    }

    static void InvokeOpen(string kind, string target)
    {
        if (OpenTarget.Value is { } seam)
        {
            seam(kind, target);
            return;
        }
        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = target,
            UseShellExecute = true
        });
    }

    static Task<EngineReply> AppInfo(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var views = AppViews.Value?.Invoke() ?? new JsonObject();
        return Task.FromResult(Ok(new JsonObject
        {
            ["version"] = services.AppVersion,
            ["planFile"] = Path.GetFullPath(services.PlanFile),
            ["attemptsDir"] = Path.GetFullPath(services.AttemptsFolder),
            ["pid"] = Environment.ProcessId,
            ["views"] = views
        }));
    }

    static Task<EngineReply> AppHeartbeatRoute(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var input = ReadJson(request) as JsonObject;
        if (input is null
            || !IsString(input["view"], out var view)
            || view is not ("planwharf" or "orchestrator")
            || !IsString(input["id"], out var id)
            || id.Length > 100)
            throw new RouteFailure(400, "Invalid view.");

        if (AppHeartbeat.Value is { } seam)
            return Task.FromResult(Ok(seam(input)));

        return Task.FromResult(Ok(new JsonObject
        {
            ["views"] = new JsonObject(),
            ["focus"] = false
        }));
    }

    static Task<EngineReply> AppQuit(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        if (QuitApp.Value is not { } quit)
            throw new RouteFailure(409, "Quit this server with Ctrl+C.");
        quit();
        return Task.FromResult(Ok(new JsonObject { ["ok"] = true }));
    }

    static Task<EngineReply> PlanwharfWindow(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var opened = false;
        if (OpenWindow.Value is { } seam)
        {
            try { opened = seam("planwharf"); }
            catch { opened = false; }
        }
        return Task.FromResult(Ok(new JsonObject
        {
            ["ok"] = true,
            ["url"] = null,
            ["opened"] = opened
        }));
    }

    static Task<EngineReply> OrchestratorWindow(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request));
        if (input.Count != 0) throw new RouteFailure(400, "Invalid data.");
        var opened = false;
        if (OpenWindow.Value is { } seam)
        {
            try { opened = seam("orchestrator"); }
            catch { opened = false; }
        }
        return Task.FromResult(Ok(new JsonObject
        {
            ["ok"] = true,
            ["url"] = null,
            ["opened"] = opened
        }));
    }

    static async Task<EngineReply> AppUpdatesGet(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var state = UpdateStates.GetValue(services, static _ => new AppUpdateState());
        var activeTasks = await CountActiveTasksAsync(services, cancellationToken).ConfigureAwait(false);
        return Ok(state.Snapshot(services.AppRoot, activeTasks));
    }

    static async Task<EngineReply> AppUpdatesCheck(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid update check.");
        if (input.Count != 0) throw new RouteFailure(400, "Invalid update check.");

        var state = UpdateStates.GetValue(services, static _ => new AppUpdateState());
        var check = UpdateCheck.Value ?? (ct => NativeUpdater.CheckAsync(NativeUpdater.SharedHttp, ct));
        var snapshot = await state.CheckAsync(services, check, cancellationToken).ConfigureAwait(false);
        var activeTasks = await CountActiveTasksAsync(services, cancellationToken).ConfigureAwait(false);
        snapshot["activeTasks"] = activeTasks;
        return Ok(snapshot);
    }

    static async Task<EngineReply> AppUpdatesInstall(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var input = ReadJson(request) as JsonObject;
        if (input is null
            || !OnlyKeys(input, "confirmRunning")
            || (input.ContainsKey("confirmRunning") && !IsBool(input["confirmRunning"], out _)))
            throw new RouteFailure(400, "Invalid update request.");

        var confirmRunning = IsBool(input["confirmRunning"], out var confirmed) && confirmed;
        return await services.InWriteQueueAsync(async () =>
        {
            // As app-updates.cjs: with no update checked and installable the request fails before running work
            // is counted (Node answers 500). The native app installs through NativeUpdater, so here an update is
            // never installable.
            var state = UpdateStates.GetValue(services, static _ => new AppUpdateState());
            if (!state.CanInstall) throw new InvalidOperationException();
            var activeTasks = await CountActiveTasksAsync(services, cancellationToken).ConfigureAwait(false);
            if (activeTasks > 0 && !confirmRunning)
                return Ok(new JsonObject { ["requiresConfirmation"] = true }, 409);

            throw new RouteFailure(409, "Native app updates are installed in Settings via NativeUpdater.");
        }, cancellationToken).ConfigureAwait(false);
    }

    static async Task<int> CountActiveTasksAsync(IEngineServices services, CancellationToken ct)
    {
        var plan = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
        var state = await services.Orchestrator.SnapshotAsync(cancellationToken: ct).ConfigureAwait(false);
        var runningTasks = 0;
        foreach (var project in ProjectsOf(plan))
        {
            if (project["tasks"] is not JsonArray tasks) continue;
            foreach (var task in tasks.OfType<JsonObject>())
                if (Text(task["status"]) == "running") runningTasks++;
        }
        var activeResearches = state.Researches.Count(row => row.Status is "watching" or "needs_approval");
        return runningTasks + activeResearches + (state.Asking ? 1 : 0);
    }

    static Task<EngineReply> RedirectToRoot(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
        => Task.FromResult(RedirectRootReply());

    static Task<EngineReply> RootOrStatic(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        if (query.Has("watch") || query.Has("view") || query.Has("window"))
            return Task.FromResult(RedirectRootReply());
        return ServeStaticFileAsync("/", services, cancellationToken);
    }

    static Task<EngineReply> StaticFileRoute(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        var (path, _) = Split(request.Path);
        return ServeStaticFileAsync(path, services, cancellationToken);
    }

    static EngineReply RedirectRootReply()
        => new(302, "", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Location"] = "/"
        });

    static async Task<EngineReply> ServeStaticFileAsync(string path, IEngineServices services, CancellationToken ct)
    {
        if (!StaticFiles.TryGetValue(path, out var entry) || string.IsNullOrEmpty(services.AppRoot))
            throw new RouteFailure(404, "Resource unavailable.");

        var fullPath = Path.Combine(services.AppRoot, entry.FileName);
        if (!File.Exists(fullPath)) throw new RouteFailure(404, "Resource unavailable.");

        var content = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct).ConfigureAwait(false);
        return new EngineReply(200, content, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = entry.ContentType + "; charset=utf-8",
            ["Cache-Control"] = "no-store"
        });
    }

    sealed class AppUpdateState
    {
        readonly object _gate = new();
        string _state = "unchecked";
        string? _currentVersion;
        string? _latestVersion;
        bool _available;
        bool _canInstall;
        string? _releaseUrl;
        string? _reason;
        string? _checkedAt;
        Task<JsonObject>? _pendingCheck;
        public bool CanInstall { get { lock (_gate) return _canInstall; } }

        public JsonObject Snapshot(string? appRoot, int activeTasks)
        {
            lock (_gate)
            {
                return BuildJson(appRoot, activeTasks);
            }
        }

        public async Task<JsonObject> CheckAsync(
            IEngineServices services,
            Func<CancellationToken, Task<NativeRelease?>> checkImpl,
            CancellationToken ct)
        {
            Task<JsonObject> running;
            lock (_gate)
            {
                if (_pendingCheck is { IsCompleted: false })
                {
                    running = _pendingCheck;
                }
                else
                {
                    _state = "checking";
                    running = RunCheckAsync(services, checkImpl);
                    _pendingCheck = running;
                }
            }
            var result = await running.WaitAsync(ct).ConfigureAwait(false);
            return (JsonObject)result.DeepClone();
        }

        async Task<JsonObject> RunCheckAsync(
            IEngineServices services,
            Func<CancellationToken, Task<NativeRelease?>> checkImpl)
        {
            var currentVersion = services.AppVersion;
            try
            {
                var release = await checkImpl(CancellationToken.None).ConfigureAwait(false);
                lock (_gate)
                {
                    _currentVersion = currentVersion;
                    _canInstall = false;
                    _reason = "Desktop app: download the new installer from the release page.";
                    if (release is not null)
                    {
                        _latestVersion = release.Tag;
                        _releaseUrl = release.PageUrl;
                        _available = string.IsNullOrEmpty(currentVersion) || NativeUpdater.Newer(release.Tag, currentVersion);
                        _state = _available ? "available" : "current";
                    }
                    else
                    {
                        _latestVersion = null;
                        _releaseUrl = null;
                        _available = false;
                        _state = "current";
                    }
                    _checkedAt = services.Now();
                    return BuildJson(services.AppRoot, activeTasks: 0);
                }
            }
            catch (Exception error)
            {
                lock (_gate)
                {
                    _currentVersion = currentVersion;
                    _latestVersion = null;
                    _releaseUrl = null;
                    _available = false;
                    _canInstall = false;
                    _state = "error";
                    _reason = error.Message;
                    return BuildJson(services.AppRoot, activeTasks: 0);
                }
            }
            finally
            {
                lock (_gate)
                {
                    _pendingCheck = null;
                }
            }
        }

        JsonObject BuildJson(string? appRoot, int activeTasks) => new()
        {
            ["state"] = _state,
            ["currentVersion"] = _currentVersion,
            ["latestVersion"] = _latestVersion,
            ["available"] = _available,
            ["canInstall"] = _canInstall,
            ["releaseUrl"] = _releaseUrl,
            ["reason"] = _reason,
            ["checkedAt"] = _checkedAt,
            ["lastUpdateError"] = ReadLastUpdateError(appRoot),
            ["activeTasks"] = activeTasks
        };

        static string? ReadLastUpdateError(string? appRoot)
        {
            if (string.IsNullOrEmpty(appRoot)) return null;
            try
            {
                var file = Path.Combine(appRoot, ".planwharf-update-result.json");
                if (!File.Exists(file)) return null;
                var node = JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) as JsonObject;
                if (node is null) return null;
                if (node["ok"] is JsonValue okVal && okVal.TryGetValue<bool>(out var ok) && ok) return null;
                return node["error"] is JsonValue errVal && errVal.TryGetValue<string>(out var error) ? error : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
