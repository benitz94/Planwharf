// Port of engine/pr-check.cjs.
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public sealed record PrCommandResult(int Status, string Stdout = "", string Stderr = "");
public delegate Task<PrCommandResult> PrCommand(string folder, string command, string[] arguments);

public sealed class PrCheck(PrCommand? command = null)
{
    readonly PrCommand run = command ?? RunProcess;
    static readonly string[] Red = ["FAILURE", "TIMED_OUT", "CANCELLED", "ACTION_REQUIRED", "STARTUP_FAILURE", "ERROR"];
    static readonly string[] NotRun = ["CANCELLED", "STARTUP_FAILURE"];

    // Git and gh are deliberately invoked with discrete arguments and an explicit working folder.
    static async Task<PrCommandResult> RunProcess(string folder, string command, string[] arguments)
    {
        var start = new ProcessStartInfo(command) { WorkingDirectory = folder, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Match ProjectWorkspace.gitEnvironment: repair commands run outside a worker's Git overrides.
        foreach (var key in start.Environment.Keys.Cast<string>().Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_CONFIG_COUNT"] = "1";
        start.Environment["GIT_CONFIG_KEY_0"] = "core.longpaths";
        start.Environment["GIT_CONFIG_VALUE_0"] = "true";
        try
        {
            using var process = new Process { StartInfo = start };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new(process.ExitCode, await stdout, await stderr);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        { return new(1, "", error.Message); }
    }

    static JsonNode? Parse(string text)
    {
        try { return JsonNode.Parse(text); } catch { return null; }
    }
    static string Value(JsonNode? node) => node is JsonValue value ? value.ToString() : "";
    static string Field(JsonNode? node, string key) => node is JsonObject obj ? Value(obj[key]) : "";
    static string Conclusion(JsonNode? check)
    {
        var conclusion = Field(check, "conclusion");
        return (conclusion.Length == 0 ? Field(check, "state") : conclusion).ToUpperInvariant();
    }
    static IEnumerable<JsonNode?> Checks(JsonNode? rollup) => rollup is JsonArray array ? array : [];
    public static string[] FailingNames(JsonNode? rollup) => Checks(rollup)
        .Where(check => Red.Contains(Conclusion(check)) && !NotRun.Contains(Conclusion(check)))
        .Select(check => { var name = Field(check, "name"); return (name.Length == 0 ? Field(check, "context") : name).Trim(); })
        .Where(name => name.Length > 0).ToArray();
    public static JsonArray NotRunChecks(JsonNode? rollup)
    {
        var result = new JsonArray();
        foreach (var check in Checks(rollup).Where(check => NotRun.Contains(Conclusion(check))))
        {
            var name = Field(check, "name");
            name = (name.Length == 0 ? Field(check, "context") : name).Trim();
            if (name.Length == 0) continue;
            var url = Field(check, "detailsUrl");
            if (url.Length == 0) url = Field(check, "targetUrl");
            var match = Regex.Match(url, @"/actions/runs/(\d+)", RegexOptions.ECMAScript);
            result.Add((JsonNode)new JsonObject { ["name"] = name, ["runId"] = match.Success ? match.Groups[1].Value : null });
        }
        return result;
    }
    // The failing checks with the GitHub Actions job that ran each, so their logs can be read.
    public static JsonArray FailingJobs(JsonNode? rollup)
    {
        var result = new JsonArray();
        foreach (var check in Checks(rollup).Where(check => Red.Contains(Conclusion(check)) && !NotRun.Contains(Conclusion(check))))
        {
            var name = Field(check, "name");
            name = (name.Length == 0 ? Field(check, "context") : name).Trim();
            if (name.Length == 0) continue;
            var url = Field(check, "detailsUrl");
            if (url.Length == 0) url = Field(check, "targetUrl");
            var match = Regex.Match(url, @"/job/(\d+)", RegexOptions.ECMAScript);
            result.Add((JsonNode)new JsonObject { ["name"] = name, ["jobId"] = match.Success ? match.Groups[1].Value : null });
        }
        return result;
    }

    // The lines of a failed log that name the failure, with the few lines after each (where test runners
    // print what was expected and what came). Passing tests are left out even when their name says "fail".
    static readonly Regex FailureLine = new(@"\b(fail(s|ed|ure|ing)?|errors?|not ok|assert\w*|expected|exception|panic)\b|✖|##\[error\]", RegexOptions.ECMAScript | RegexOptions.IgnoreCase);
    // A fetch that lists branches named fix/failing-... is not a failure either.
    static readonly Regex PassingLine = new(@"^\s*(passed\b|pass\b|ok \d|✔|\*?\s*\[new (branch|tag)\]|[+-]?\s*[0-9a-f]{7,}\.\.[0-9a-f]{7,}\s)", RegexOptions.ECMAScript | RegexOptions.IgnoreCase);
    static readonly Regex ZeroLine = new(@"^\W*(fail|error)s?\s*[:=]?\s*0\b", RegexOptions.ECMAScript | RegexOptions.IgnoreCase);
    public static string FailureExcerpt(string? log, int maxLines = 60, int maxChars = 6000)
    {
        // `gh run view --log-failed` starts each line with the job and step names, then a timestamp.
        var lines = Regex.Split(log ?? "", "\r?\n").Select(line => Regex.Replace(Regex.Replace(line, "^[^\t]*\t[^\t]*\t", ""),
            @"^\uFEFF?\d{4}-\d\d-\d\dT[\d:.]+Z ?", "").TrimEnd()).ToArray();
        var keep = new SortedSet<int>();
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (!FailureLine.IsMatch(line) || PassingLine.IsMatch(line) || ZeroLine.IsMatch(line)) continue;
            for (var next = index; next < Math.Min(lines.Length, index + 5); next++) keep.Add(next);
        }
        var picked = new List<string>();
        int size = 0, last = -2;
        foreach (var index in keep)
        {
            var line = (index > last + 1 && picked.Count > 0 ? "...\n" : "") + lines[index];
            if (picked.Count >= maxLines || size + line.Length > maxChars) { picked.Add("... (cut; read the whole log)"); break; }
            picked.Add(line); size += line.Length + 1; last = index;
        }
        return string.Join("\n", picked).Trim();
    }

    // Read the log of each failing check (four at most) so the model is told what failed, not only its name.
    public async Task<JsonArray> ReadFailingLogs(string folder, JsonNode? jobs)
    {
        var result = new JsonArray();
        foreach (var job in Checks(jobs).Take(4))
        {
            var name = Field(job, "name");
            var jobId = Field(job, "jobId");
            if (jobId.Length == 0) { result.Add((JsonNode)new JsonObject { ["name"] = name, ["jobId"] = null, ["excerpt"] = "" }); continue; }
            var read = await Run(folder, "gh", "run", "view", "--job", jobId, "--log-failed");
            result.Add((JsonNode)new JsonObject { ["name"] = name, ["jobId"] = jobId, ["excerpt"] = read.Status == 0 ? FailureExcerpt(read.Stdout) : "" });
        }
        return result;
    }

    static JsonObject Error(string reason) => new() { ["ok"] = false, ["reason"] = reason };
    static string FirstLine(string text) => Regex.Split(text.Trim(), "\r?\n")[0];
    static JsonArray Lines(string text)
    {
        var result = new JsonArray();
        foreach (var line in Regex.Split(text, "\r?\n").Where(line => line.Length > 0)) result.Add((JsonNode?)JsonValue.Create(line));
        return result;
    }
    static JsonArray Strings(IEnumerable<string> values) { var result = new JsonArray(); foreach (var value in values) result.Add((JsonNode?)JsonValue.Create(value)); return result; }
    static JsonObject CommandError(string operation, PrCommandResult result, bool keep = false)
    {
        var detail = FirstLine(result.Stderr.Length > 0 ? result.Stderr : $"{operation} failed.");
        var error = Error($"Could not {operation}: {detail}");
        if (keep) error["kept"] = true;
        return error;
    }
    static JsonObject Keep(JsonObject result, string worktree)
    {
        result["kept"] = true;
        result["worktree"] = Path.GetFullPath(worktree);
        return result;
    }
    static bool ValidRef(string text)
    {
        return Regex.IsMatch(text, @"^[A-Za-z0-9][A-Za-z0-9._/-]*$", RegexOptions.ECMAScript)
            && !text.Contains("..", StringComparison.Ordinal)
            && !text.Contains("@{", StringComparison.Ordinal)
            && !text.EndsWith('/') && !text.EndsWith('.') && !text.Contains("//", StringComparison.Ordinal);
    }
    static string RepositoryName(JsonNode? value)
    {
        if (value is JsonValue scalar) return scalar.ToString();
        if (value is not JsonObject objectValue) return "";
        var nameWithOwner = Field(value, "nameWithOwner");
        if (nameWithOwner.Length > 0) return nameWithOwner;
        var owner = Field(objectValue["owner"], "login");
        var name = Field(value, "name");
        return owner.Length > 0 && name.Length > 0 ? owner + "/" + name : "";
    }
    static string NormalizeRepositoryUrl(string value)
    {
        value = value.Trim();
        if (value.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
            value = value[(value.IndexOf(':') + 1)..];
        else if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            value = uri.AbsolutePath.Trim('/');
        if (value.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
        return value.Trim('/');
    }
    static string RepositoryHost(string value)
    {
        value = value.Trim();
        if (value.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
        {
            var colon = value.IndexOf(':');
            return colon > 4 ? value[4..colon] : value;
        }
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri.Authority : "";
    }
    Task<PrCommandResult> Run(string folder, string command, params string[] args) => run(folder, command, args);

    public async Task<JsonObject> ListPrs(string folder)
    {
        var listed = await Run(folder, "gh", "pr", "list", "--state", "open", "--json", "number,title,mergeable,headRefName,statusCheckRollup,url");
        if (listed.Status != 0) return Error(FirstLine(listed.Stderr.Length > 0 ? listed.Stderr : "Could not read pull requests."));
        var prs = Parse(listed.Stdout.Length > 0 ? listed.Stdout : "[]");
        if (prs is not JsonArray array) return Error("Pull request list was not readable.");
        var mapped = new JsonArray();
        foreach (var pr in array)
        {
            if (pr is not JsonObject item) return Error("Pull request list was not readable.");
            mapped.Add((JsonNode)new JsonObject { ["number"] = item["number"]?.DeepClone(), ["title"] = item["title"]?.DeepClone(),
                ["branch"] = item["headRefName"]?.DeepClone(), ["url"] = item["url"]?.DeepClone(),
                ["conflicts"] = Field(pr, "mergeable") == "CONFLICTING", ["failing"] = Strings(FailingNames(item["statusCheckRollup"])) });
        }
        return new() { ["ok"] = true, ["prs"] = mapped };
    }

    public async Task<JsonObject> ResolveConflicts(string folder, int number)
    {
        var view = await Run(folder, "gh", "pr", "view", number.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", "headRefName,baseRefName,mergeable");
        if (view.Status != 0) return Error("Pull request not found.");
        var pr = Parse(view.Stdout);
        if (pr is not JsonObject) return Error("Pull request was not readable.");
        if (Field(pr, "mergeable") != "CONFLICTING") return new() { ["ok"] = true, ["changed"] = false, ["reason"] = "No conflicts." };
        var checkout = await Run(folder, "gh", "pr", "checkout", number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (checkout.Status != 0) return Error("Could not check out the pull request.");
        var fetched = await Run(folder, "git", "fetch", "origin", Field(pr, "baseRefName"));
        if (fetched.Status != 0) return CommandError("fetch the base branch", fetched);
        var merged = await Run(folder, "git", "merge", "origin/" + Field(pr, "baseRefName"), "--no-edit");
        if (merged.Status != 0)
        {
            var aborted = await Run(folder, "git", "merge", "--abort");
            if (aborted.Status != 0) return CommandError("abort the conflicted merge", aborted, keep: true);
            // Source asks for conflicts after abort; Git may already have cleared this list.
            var files = await Run(folder, "git", "diff", "--name-only", "--diff-filter=U");
            if (files.Status != 0) return CommandError("inspect merge conflicts", files, keep: true);
            return new() { ["ok"] = false, ["reason"] = "Conflicts need a decision.", ["files"] = Lines(files.Stdout) };
        }
        var pushed = await Run(folder, "git", "push");
        return pushed.Status == 0
            ? new() { ["ok"] = true, ["changed"] = true, ["reason"] = "Merged the base branch and pushed." }
            : new() { ["ok"] = false, ["kept"] = true,
                ["reason"] = "Merged, but the push failed. The commit is saved locally.",
                ["error"] = FirstLine(pushed.Stderr.Length > 0 ? pushed.Stderr : "Push failed.") };
    }

    public async Task<JsonObject> PrepareFix(string folder, int number, string worktree)
    {
        var view = await Run(folder, "gh", "pr", "view", number.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", "headRefName,baseRefName,mergeable,statusCheckRollup,state,headRepository,headRepositoryOwner");
        if (view.Status != 0) return Error("Pull request not found.");
        var pr = Parse(view.Stdout);
        if (pr is not JsonObject) return Error("Pull request was not readable.");
        var state = Field(pr, "state");
        if (state.Length > 0 && state.ToUpperInvariant() != "OPEN") return Error("The pull request is not open.");
        var branch = Field(pr, "headRefName");
        var baseBranch = Field(pr, "baseRefName");
        if (baseBranch.Length == 0) baseBranch = "main";
        if (!ValidRef(branch) || !ValidRef(baseBranch)) return Error("The pull request branch has an unusual name.");
        var repository = RepositoryName(pr["headRepository"]);
        if (repository.Length == 0)
        {
            var owner = Field(pr["headRepositoryOwner"], "login");
            var name = Field(pr["headRepository"], "name");
            if (owner.Length > 0 && name.Length > 0) repository = owner + "/" + name;
        }
        if (repository.Length == 0) return Error("The pull request head repository could not be verified.");
        if (repository.Length > 0)
        {
            var remote = await Run(folder, "git", "remote", "get-url", "origin");
            if (remote.Status != 0) return CommandError("read the origin repository", remote);
            if (!string.Equals(NormalizeRepositoryUrl(remote.Stdout), NormalizeRepositoryUrl(repository), StringComparison.OrdinalIgnoreCase))
                return Error("The pull request is from an unsupported repository; refusing to publish to origin.");
            var pushRemote = await Run(folder, "git", "remote", "get-url", "--push", "--all", "origin");
            if (pushRemote.Status != 0) return CommandError("read the publication repository", pushRemote);
            var pushUrls = Regex.Split(pushRemote.Stdout.Trim(), "\\r?\\n");
            if (pushUrls.Length != 1
                || !string.Equals(RepositoryHost(pushUrls[0]), RepositoryHost(remote.Stdout), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(NormalizeRepositoryUrl(pushUrls[0]), NormalizeRepositoryUrl(repository), StringComparison.OrdinalIgnoreCase))
                return Error("The origin push destination does not match the pull request repository.");
        }
        var rollup = ((JsonObject)pr)["statusCheckRollup"];
        var failing = FailingNames(rollup);
        var prepared = await PrepareWorktree(folder, branch, baseBranch, failing, worktree);
        if (prepared["ok"]?.ToString() != "true") return prepared;
        prepared["notRun"] = NotRunChecks(rollup);
        prepared["logs"] = failing.Length > 0 ? await ReadFailingLogs(folder, FailingJobs(rollup)) : new JsonArray();
        return prepared;
    }

    public async Task<JsonObject> PrepareWorktree(string folder, string branch, string baseBranch, IEnumerable<string> failing, string worktree)
    {
        var fetched = await Run(folder, "git", "fetch", "origin", $"+refs/heads/{branch}:refs/remotes/origin/{branch}", $"+refs/heads/{baseBranch}:refs/remotes/origin/{baseBranch}");
        if (fetched.Status != 0) return Error("Could not fetch the pull request branch.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(worktree))!);
        var added = await Run(folder, "git", "worktree", "add", "--detach", worktree, "origin/" + branch);
        if (added.Status != 0) return Error("Could not make a copy of the folder for the fix.");
        var beforeRead = await Run(worktree, "git", "rev-parse", "HEAD");
        if (beforeRead.Status != 0 || beforeRead.Stdout.Trim().Length == 0)
            return Keep(CommandError("read the pull request HEAD", beforeRead, keep: true), worktree);
        var before = beforeRead.Stdout.Trim();
        var merged = await Run(worktree, "git", "merge", "origin/" + baseBranch, "--no-edit");
        var conflicts = new JsonArray();
        if (merged.Status != 0)
        {
            var conflictRead = await Run(worktree, "git", "diff", "--name-only", "--diff-filter=U");
            if (conflictRead.Status != 0) return Keep(CommandError("inspect merge conflicts", conflictRead, keep: true), worktree);
            conflicts = Lines(conflictRead.Stdout);
        }
        if (merged.Status != 0 && conflicts.Count == 0) { await RemoveWorktree(folder, worktree); return Error("The base branch could not be merged."); }
        return new() { ["ok"] = true, ["branch"] = branch, ["base"] = baseBranch, ["before"] = before,
            ["conflicts"] = conflicts, ["failing"] = Strings(failing) };
    }

    public async Task<JsonObject> FinishFix(string folder, string worktree, JsonObject fix, int number)
    {
        var conflicts = fix["conflicts"] is JsonArray array ? array.Select(Value).ToArray() : [];
        var unmergedRead = await Run(worktree, "git", "diff", "--name-only", "--diff-filter=U");
        if (unmergedRead.Status != 0) return Keep(CommandError("inspect unresolved conflicts", unmergedRead, keep: true), worktree);
        var unmerged = Lines(unmergedRead.Stdout);
        if (unmerged.Count > 0) return Keep(Error("Conflicts are still open in: " + string.Join(", ", unmerged.Select(Value)) + "."), worktree);
        var markerArguments = new[] { "grep", "-l", "-E", "^(<<<<<<< |>>>>>>> )", "--" }.Concat(conflicts.Length > 0 ? conflicts : ["."]).ToArray();
        var markers = await Run(worktree, "git", markerArguments);
        if (markers.Status is not (0 or 1)) return Keep(CommandError("inspect conflict markers", markers, keep: true), worktree);
        if (markers.Status == 0 && markers.Stdout.Trim().Length > 0)
            return Keep(Error("Conflict markers are left in: " + string.Join(", ", Regex.Split(markers.Stdout.Trim(), "\r?\n")) + "."), worktree);
        var gitDirRead = await Run(worktree, "git", "rev-parse", "--git-dir");
        if (gitDirRead.Status != 0 || gitDirRead.Stdout.Trim().Length == 0)
            return Keep(CommandError("read the worktree Git directory", gitDirRead, keep: true), worktree);
        var gitDir = gitDirRead.Stdout.Trim();
        if (gitDir.Length > 0 && File.Exists(Path.GetFullPath(Path.Combine(worktree, gitDir, "MERGE_HEAD"))))
        {
            var staged = await Run(worktree, "git", "add", "-A");
            if (staged.Status != 0) return Keep(CommandError("stage the merge", staged, keep: true), worktree);
            var committed = await Run(worktree, "git", "commit", "--no-edit");
            if (committed.Status != 0) return Keep(CommandError("commit the merge", committed, keep: true), worktree);
        }
        var status = await Run(worktree, "git", "status", "--porcelain");
        if (status.Status != 0) return Keep(CommandError("read the worktree changes", status, keep: true), worktree);
        if (status.Stdout.Trim().Length > 0)
        {
            var staged = await Run(worktree, "git", "add", "-A");
            if (staged.Status != 0) return Keep(CommandError("stage the fix", staged, keep: true), worktree);
            var committed = await Run(worktree, "git", "commit", "-m", $"Fix pull request #{number}");
            if (committed.Status != 0) return Keep(CommandError("commit the fix", committed, keep: true), worktree);
        }
        var headRead = await Run(worktree, "git", "rev-parse", "HEAD");
        if (headRead.Status != 0 || headRead.Stdout.Trim().Length == 0)
            return Keep(CommandError("read the repaired HEAD", headRead, keep: true), worktree);
        var head = headRead.Stdout.Trim();
        if (head == Field(fix, "before")) return new() { ["ok"] = true, ["changed"] = false, ["outcome"] = "no-change", ["reason"] = "Nothing needed changing." };
        // No force push: a concurrent update refuses the push and leaves the local commit intact.
        var branch = Field(fix, "branch");
        if (!ValidRef(branch)) return Error("The pull request branch is not publishable.");
        var pushed = await Run(worktree, "git", "push", "origin", "HEAD:refs/heads/" + branch);
        if (pushed.Status != 0)
        {
            var why = Regex.Split(pushed.Stderr.Trim(), "\r?\n").Where(line => line.Length > 0).LastOrDefault() ?? "the remote refused it";
            return new() { ["ok"] = false, ["kept"] = true, ["worktree"] = Path.GetFullPath(worktree),
                ["outcome"] = "push-refused", ["reason"] = "The push was refused: " + why + " The commit is saved locally." };
        }
        return new() { ["ok"] = true, ["changed"] = true, ["outcome"] = "published", ["reason"] = "Pushed to " + branch + "." };
    }

    public async Task RemoveWorktree(string folder, string worktree)
    {
        await Run(folder, "git", "worktree", "remove", "--force", worktree);
        await Run(folder, "git", "worktree", "prune");
    }

    public async Task<JsonObject> RerunNotRun(string folder, JsonNode? notRun)
    {
        var runs = Checks(notRun).Select(check => Field(check, "runId")).Where(id => id.Length > 0).Distinct().ToArray();
        var done = 0;
        foreach (var runId in runs)
            if ((await Run(folder, "gh", "run", "rerun", runId, "--failed")).Status == 0) done++;
        return new() { ["asked"] = runs.Length, ["rerun"] = done };
    }
}
