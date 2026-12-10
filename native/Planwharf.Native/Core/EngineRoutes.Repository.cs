// Port of server.cjs POST /api/repository/commit (lines 624-735).
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public static partial class EngineRoutes
{
    // Tests replace git and gh. Production leaves both unset and runs a real Process.
    internal static readonly AsyncLocal<Func<IReadOnlyList<string>, bool, Task<ProcessResult>>?> CommitGitCommand = new();
    internal static readonly AsyncLocal<Func<IReadOnlyList<string>, Task<ProcessResult>>?> CommitGhCommand = new();

    internal static void AddRepositoryRoutes(IDictionary<string, RouteHandler> table)
    {
        table["POST /api/repository/commit"] = RepositoryCommit;
    }

    internal static async Task<EngineReply> RepositoryCommit(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RepositoryCommitCore(request, services, cancellationToken).ConfigureAwait(false);
        }
        catch (RouteFailure failure)
        {
            return Error(failure.Status, failure.Message);
        }
    }

    static async Task<EngineReply> RepositoryCommitCore(
        EngineRequest request,
        IEngineServices services,
        CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId)
            || !IsString(input["message"], out var rawMessage)
            || !OnlyKeys(input, "projectId", "message", "push"))
            throw new RouteFailure(400, "Invalid data.");
        var message = rawMessage.Trim();
        if (message.Length == 0) throw new RouteFailure(400, "Write a commit message.");
        var push = JsTruthy(input["push"]);

        // Git runs outside the notebook queue: a long push must not hold other actions.
        var current = await ReadNotebookAsync(services, cancellationToken).ConfigureAwait(false);
        var item = ProjectsOf(current).FirstOrDefault(entry => Text(entry["project"]?["id"]) == projectId);
        if (item is null) throw new RouteFailure(404, "Project not found.");
        var state = await services.Orchestrator.SnapshotAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (state.Projects.Any(row => row.Id == projectId && row.Status == "watching"))
            throw new RouteFailure(409, "The crew is still working on this project. Commit when it has finished.");
        var folder = ProjectWorkspace.LinkedWorkspace(StringOrNull(item["project"] as JsonObject, "folder"));
        if (folder is null) throw new RouteFailure(400, "The project folder is not available.");

        Task<ProcessResult> Git(IReadOnlyList<string> args, bool asPush = false)
        {
            if (CommitGitCommand.Value is { } seam) return seam(args, asPush);
            return RunCommitProcessAsync("git", folder, args, hideWindow: !asPush, setGitPrompt: !asPush, timed: true);
        }

        var inside = await Git(["rev-parse", "--is-inside-work-tree"]).ConfigureAwait(false);
        if (inside.Status != 0 || inside.Stdout.Trim() != "true")
            throw new RouteFailure(400, "This project folder is not a git repository.");
        var branch = (await Git(["rev-parse", "--abbrev-ref", "HEAD"]).ConfigureAwait(false)).Stdout.Trim();
        var changes = (await Git(["status", "--porcelain"]).ConfigureAwait(false)).Stdout.Trim().Length > 0;
        if (!changes && !push)
            throw new RouteFailure(400, "Nothing to commit: the project folder has no changes.");

        string? commit = null;
        string? identityNote = null;
        if (changes)
        {
            identityNote = await EnsureGitIdentityAsync(folder, Git).ConfigureAwait(false);
            var added = await Git(["add", "-A"]).ConfigureAwait(false);
            if (added.Status != 0) throw new RouteFailure(400, "git add failed: " + GitSaid(added));
            var committed = await Git(["commit", "-m", message]).ConfigureAwait(false);
            if (committed.Status != 0) throw new RouteFailure(400, "git commit failed: " + GitSaid(committed));
            commit = (await Git(["rev-parse", "--short", "HEAD"]).ConfigureAwait(false)).Stdout.Trim();
        }

        if (!push) return Ok(WithNote(CommitReply(commit, branch, pushed: false), identityNote));
        var pushedReply = await RepositoryPushAsync(services, projectId, item, state, folder, Git, message, commit, branch).ConfigureAwait(false);
        if (identityNote is null || pushedReply.StatusCode != 200) return pushedReply;
        return pushedReply with { Body = WithNote(JsonNode.Parse(pushedReply.Body)!.AsObject(), identityNote).ToJsonString() };
    }

    static JsonObject WithNote(JsonObject reply, string? note)
    {
        if (note is not null) reply["note"] = note;
        return reply;
    }

    // A new computer has no git author, and git then refuses every commit ("Author identity unknown"). Planwharf sets
    // it once, for this user, from the GitHub account the computer is signed in to: its login and its private noreply
    // address, so the real email stays hidden. A name or email already set is left as it is (owner, 10 December 2026).
    // Returns the line to show, or null when nothing was missing.
    internal static async Task<string?> EnsureGitIdentityAsync(string folder, Func<IReadOnlyList<string>, bool, Task<ProcessResult>> git)
    {
        var name = (await git(["config", "user.name"], false).ConfigureAwait(false)).Stdout.Trim();
        var email = (await git(["config", "user.email"], false).ConfigureAwait(false)).Stdout.Trim();
        if (name.Length > 0 && email.Length > 0) return null;

        Task<ProcessResult> Gh(IReadOnlyList<string> args)
        {
            if (CommitGhCommand.Value is { } seam) return seam(args);
            return RunCommitProcessAsync("gh", folder, args, hideWindow: true, setGitPrompt: false, timed: true);
        }
        const string Missing = "Git does not know who you are on this computer, so it cannot commit.";
        ProcessResult account;
        try { account = await Gh(["api", "user", "--jq", ".login"]).ConfigureAwait(false); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            throw new RouteFailure(400, Missing + " Install the GitHub CLI (gh) and run: gh auth login. Then press Commit again.");
        }
        var login = account.Status == 0 ? account.Stdout.Trim() : "";
        var noreply = login.Length > 0 ? await PushEmail.GithubNoreplyAsync(Gh).ConfigureAwait(false) : null;
        if (login.Length == 0 || noreply is null)
            throw new RouteFailure(400, Missing + " Sign in to GitHub with: gh auth login. Then press Commit again.");

        var set = new List<string>();
        if (name.Length == 0)
        {
            if ((await git(["config", "--global", "user.name", login], false).ConfigureAwait(false)).Status != 0)
                throw new RouteFailure(400, Missing + " Planwharf could not set your name in git.");
            set.Add(login);
        }
        if (email.Length == 0)
        {
            if ((await git(["config", "--global", "user.email", noreply], false).ConfigureAwait(false)).Status != 0)
                throw new RouteFailure(400, Missing + " Planwharf could not set your email in git.");
            set.Add(noreply);
        }
        return "Git had no author on this computer: Planwharf set it from your GitHub account (" + string.Join(", ", set) + ").";
    }

    static async Task<EngineReply> RepositoryPushAsync(
        IEngineServices services,
        string projectId,
        JsonObject item,
        OrchestratorStateSnapshot state,
        string folder,
        Func<IReadOnlyList<string>, bool, Task<ProcessResult>> git,
        string message,
        string? commit,
        string branch)
    {
        var done = commit is not null ? "Committed " + commit + ", but" : "Nothing new to commit, and";
        if (branch.Length == 0 || branch == "HEAD")
            throw new RouteFailure(400, done + " not pushed: the folder is not on a branch.");

        var defaultBranch = "";
        if (branch != "main")
        {
            var remoteHead = await git(["ls-remote", "--symref", "origin", "HEAD"], false).ConfigureAwait(false);
            if (remoteHead.Status == 0)
            {
                var symref = remoteHead.Stdout.Split(["\r\n", "\n"], StringSplitOptions.None)
                    .FirstOrDefault(line => line.StartsWith("ref:", StringComparison.Ordinal));
                var match = symref is null ? null : DefaultHead.Match(symref);
                if (match is { Success: true }) defaultBranch = match.Groups[1].Value;
            }
        }
        if (branch == "main" || defaultBranch == branch)
            throw new RouteFailure(400, "This is main: Planwharf does not push it. Push it yourself if you mean to.");

        var pushed = await git(["push", "-u", "origin", "HEAD"], true).ConfigureAwait(false);
        if (pushed.Status != 0 && PushEmail.PrivateEmailRefused(pushed.Stderr + "\n" + pushed.Stdout))
        {
            Task<ProcessResult> Gh(IReadOnlyList<string> args)
            {
                if (CommitGhCommand.Value is { } seam) return seam(args);
                return RunCommitProcessAsync("gh", folder, args, hideWindow: true, setGitPrompt: false, timed: false);
            }
            var email = await PushEmail.GithubNoreplyAsync(Gh).ConfigureAwait(false);
            if (email is null)
                throw new RouteFailure(400, "GitHub refused a private email address in the commits. " + PushEmail.HowTo);
            var fixedEmail = await PushEmail.UseNoreplyAsync(args => git(args, false), email).ConfigureAwait(false);
            if (!fixedEmail.Ok)
                throw new RouteFailure(400, fixedEmail.Reason + " " + PushEmail.HowTo);
            pushed = await git(["push", "-u", "origin", "HEAD"], true).ConfigureAwait(false);
        }
        if (pushed.Status != 0) throw new RouteFailure(400, FormatPushFailure(pushed));

        var pr = await OpenPullRequestAsync(folder, projectId, item, state, message, commit, branch, defaultBranch).ConfigureAwait(false);
        if (pr.Number is int number && number > 0)
            services.Orchestrator.RememberPullRequest(projectId, number, pr.Url);
        return Ok(CommitReply(commit, branch, pushed: true, pr.Url, pr.Number));
    }

    static async Task<(string Url, int? Number)> OpenPullRequestAsync(
        string folder,
        string projectId,
        JsonObject item,
        OrchestratorStateSnapshot state,
        string message,
        string? commit,
        string branch,
        string defaultBranch)
    {
        Task<ProcessResult> Gh(IReadOnlyList<string> args)
        {
            if (CommitGhCommand.Value is { } seam) return seam(args);
            return RunCommitProcessAsync("gh", folder, args, hideWindow: true, setGitPrompt: false, timed: false);
        }

        var prUrl = "";
        var existing = await Gh(["pr", "view", "--json", "url,number"]).ConfigureAwait(false);
        if (existing.Status == 0 && existing.Stdout.Trim().Length > 0)
        {
            try
            {
                var viewed = JsonNode.Parse(existing.Stdout);
                prUrl = viewed?["url"] is JsonValue url ? Text(url).Trim() : "";
            }
            catch (System.Text.Json.JsonException)
            {
                prUrl = existing.Stdout.Trim();
            }
        }
        else
        {
            var row = state.Projects.FirstOrDefault(entry => entry.Id == projectId);
            var revisions = item["revisions"] as JsonArray;
            var lastDirection = revisions is { Count: > 0 } && revisions[^1] is JsonObject last
                ? Text(last["direction"])
                : "";
            var goal = FirstLine(row?.MegaTask?.Title) is { Length: > 0 } titleFromWork
                ? titleFromWork
                : FirstLine(lastDirection);
            var said = commit is not null && message.Length > 0 && !string.Equals(message, "push", StringComparison.OrdinalIgnoreCase)
                ? FirstLine(message)
                : "";
            var steps = (row?.SubTasks ?? []).Select(sub => sub.Title).ToList();
            var title = (said.Length > 0 ? said : PlanFile.PullRequestTitle(goal, steps));
            if (title.Length == 0) title = branch;
            if (title.Length > 120) title = title[..120];
            var done = new List<string>();
            foreach (var result in row?.Results ?? [])
            {
                if (result.Summary.Length == 0 || JsTruthy(result.Raw?["modelChange"])) continue;
                done.Add("- " + FirstLine(result.Summary, 300));
            }
            var crew = PlanFile.CrewSection(CrewFrom(row), CrewModels(state));
            var parts = new List<string>();
            if (goal.Length > 0) parts.Add("## Goal\n\n" + goal);
            if (done.Count > 0) parts.Add("## What was done\n\n" + string.Join("\n", done));
            if (crew.Length > 0) parts.Add(crew);
            parts.Add("Opened by Planwharf from the push button.");
            var prBody = string.Join("\n\n", parts);
            var created = await Gh(["pr", "create", "--base", defaultBranch.Length > 0 ? defaultBranch : "main", "--head", branch, "--title", title, "--body", prBody]).ConfigureAwait(false);
            if (created.Status == 0) prUrl = created.Stdout.Trim();
        }

        var numberMatch = PullNumber.Match(prUrl);
        int? prNumber = null;
        if (numberMatch.Success
            && int.TryParse(numberMatch.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
            prNumber = parsed;
        return (prUrl, prNumber);
    }

    static PlanFile.CrewRow CrewFrom(ProjectSnapshot? row)
    {
        if (row is null) return new PlanFile.CrewRow();
        var crew = row.Crew.Select(member => new PlanFile.CrewMember(member.Role, member.Name)).ToList();
        var subTasks = row.SubTasks.Select(sub => new PlanFile.CrewSubTask(sub.Id, sub.Title, Text(sub.Raw?["assignedModelId"]))).ToList();
        var results = new List<PlanFile.CrewResult>();
        foreach (var result in row.Results)
        {
            var subTaskId = Text(result.Raw?["subTaskId"]);
            var modelId = Text(result.Raw?["modelId"]);
            if (subTaskId.Length == 0 && modelId.Length == 0) continue;
            results.Add(new PlanFile.CrewResult(subTaskId, modelId));
        }
        return new PlanFile.CrewRow(row.LeadLabel, crew, subTasks, results);
    }

    static IReadOnlyList<PlanFile.CrewModel> CrewModels(OrchestratorStateSnapshot state)
        => state.Models.Select(model => new PlanFile.CrewModel(model.Id, model.Label)).ToList();

    static string FirstLine(string? text, int max = int.MaxValue)
    {
        var line = (text ?? "").Split(["\r\n", "\n"], StringSplitOptions.None)[0].Trim();
        return line.Length <= max ? line : line[..max];
    }

    static string FormatPushFailure(ProcessResult pushed)
    {
        var lines = (pushed.Stderr + "\n" + pushed.Stdout)
            .Split(["\r\n", "\n"], StringSplitOptions.None)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0
                && !line.Contains("HEAD:", StringComparison.Ordinal)
                && !ToRemote.IsMatch(line)
                && !HintLine.IsMatch(line))
            .ToList();
        var rejected = lines.FirstOrDefault(line => RejectedLine.IsMatch(line));
        var behind = BehindLine.IsMatch(rejected ?? "")
            ? " GitHub has newer commits on this branch: the work here is behind it."
            : "";
        var first = (rejected ?? (lines.Count > 0 ? lines[0] : "")) + behind;
        return (first.Length > 0 ? first + "\n" : "") + "Push failed. The commit is saved; nothing was sent.";
    }

    static readonly Regex DefaultHead = new(@"^ref:\s+refs/heads/(\S+)\s+HEAD\b", RegexOptions.ECMAScript | RegexOptions.CultureInvariant);
    static readonly Regex PullNumber = new(@"\/pull\/(\d+)\s*$", RegexOptions.ECMAScript | RegexOptions.CultureInvariant);
    static readonly Regex ToRemote = new(@"^To \S+$", RegexOptions.ECMAScript | RegexOptions.CultureInvariant);
    static readonly Regex HintLine = new(@"^hint:", RegexOptions.ECMAScript | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    static readonly Regex RejectedLine = new(@"rejected|non-fast-forward|fetch first|error:|fatal:|denied|GH\d{3}", RegexOptions.ECMAScript | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    static readonly Regex BehindLine = new(@"non-fast-forward|fetch first", RegexOptions.ECMAScript | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    static JsonObject CommitReply(string? commit, string branch, bool pushed, string? prUrl = null, int? prNumber = null)
    {
        var body = new JsonObject
        {
            ["ok"] = true,
            ["commit"] = commit,
            ["branch"] = branch,
            ["pushed"] = pushed
        };
        if (prUrl is not null) body["prUrl"] = prUrl;
        if (prNumber is int number) body["prNumber"] = number;
        return body;
    }

    static bool JsTruthy(JsonNode? node)
    {
        if (node is null) return false;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var flag)) return flag;
            if (value.TryGetValue<string>(out var text)) return text.Length > 0;
            if (value.TryGetValue<double>(out var number)) return number != 0 && !double.IsNaN(number);
            if (value.TryGetValue<long>(out var whole)) return whole != 0;
        }
        return true;
    }

    static string GitSaid(ProcessResult result)
    {
        var text = (string.IsNullOrEmpty(result.Stderr) ? result.Stdout : result.Stderr).Trim();
        return text.Length <= 500 ? text : text[..500];
    }

    static async Task<ProcessResult> RunCommitProcessAsync(
        string command,
        string folder,
        IReadOnlyList<string> args,
        bool hideWindow,
        bool setGitPrompt,
        bool timed)
    {
        var start = new ProcessStartInfo(command)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = hideWindow,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        if (setGitPrompt) start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        try
        {
            using var process = new Process { StartInfo = start };
            process.Start();
            process.StandardInput.Close();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (timed)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                try
                {
                    await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(entireProcessTree: true); } catch { /* the timeout message is enough */ }
                    try { await process.WaitForExitAsync().ConfigureAwait(false); } catch { }
                    var timedOut = await stderrTask.ConfigureAwait(false) + "\nTimed out after 3 minutes.";
                    return new ProcessResult(process.HasExited ? process.ExitCode : 1, await stdoutTask.ConfigureAwait(false), timedOut);
                }
            }
            else
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            return new ProcessResult(process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new ProcessResult(1, "", error.Message);
        }
    }
}
