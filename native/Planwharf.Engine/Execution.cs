// Port of engine/execution.cjs.
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

// Durable records remain JsonObjects: unknown fields, explicit nulls and legacy shapes belong
// to the store, not to a second serialized model. Collaborators share this exact store instance.
// MegaTasks own approval/session, timing, repository and integration state; SubTasks own exact
// assigned/proposed/actual model identity, dependencies, attempts and takeover state. Results
// retain technical evidence and structured identity. Checkpoints retain revision, fingerprint
// and interrupted attempts. Do not populate missing record fields while loading old stores.
public sealed class ExecutionData
{
    public JsonObject Node { get; }
    public ExecutionData(JsonObject store)
    {
        if (store["execution"] is not JsonObject) store["execution"] = new JsonObject();
        Node = (JsonObject)store["execution"]!;
        foreach (var key in new[] { "megaTasks", "subTasks", "results", "checkpoints", "timeline", "decisions" })
            if (Node[key] is not JsonArray) Node[key] = new JsonArray();
        if (!Execution.Truthy(Node["observations"])) Node["observations"] = new JsonObject();
    }
    public JsonArray MegaTasks => (JsonArray)Node["megaTasks"]!;
    public JsonArray SubTasks => (JsonArray)Node["subTasks"]!;
    public JsonArray Results => (JsonArray)Node["results"]!;
    public JsonArray Checkpoints => (JsonArray)Node["checkpoints"]!;
    public JsonArray Timeline => (JsonArray)Node["timeline"]!;
    public JsonArray Decisions => (JsonArray)Node["decisions"]!;
    // JavaScript preserves any truthy legacy observations value, so this is deliberately not
    // narrowed to JsonObject. Callers can distinguish missing properties with ContainsKey.
    public JsonNode? Observations => Node["observations"];
}

public sealed record ExecutionFileStat(long Size, bool IsFile, bool IsSymbolicLink);
public interface IExecutionFiles
{
    byte[] Read(string path);
    void Append(string path, byte[] bytes);
    void Write(string path, byte[] bytes);
    void CreateDirectory(string path);
    string? LinkedWorkspace(string? path);
    string RealDirectory(string path);
    ExecutionFileStat Stat(string path);
}

public sealed class ExecutionFiles : IExecutionFiles
{
    public byte[] Read(string path) => File.ReadAllBytes(path);
    public void Append(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(bytes);
    }
    public void Write(string path, byte[] bytes) => File.WriteAllBytes(path, bytes);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public string? LinkedWorkspace(string? path) => ProjectWorkspace.LinkedWorkspace(path);
    public string RealDirectory(string path) => ProjectWorkspace.LinkedWorkspace(path) ?? throw new IOException("Directory unavailable.");
    public ExecutionFileStat Stat(string path)
    {
        var file = new FileInfo(path);
        var attrs = file.Attributes;
        return new(file.Length, (attrs & FileAttributes.Directory) == 0, (attrs & FileAttributes.ReparsePoint) != 0);
    }
}

// No process or Git default is used by construction. Dispatch collaborators must be supplied
// by the composition root; inspection never implicitly starts a worker.
public interface IExecutionAttempts
{
    JsonObject Claim(JsonObject input);
    JsonObject AttachResult(JsonObject input);
    JsonObject CloseAttempt(JsonObject input);
}

public sealed class ExecutionOptions
{
    // RowFor returns the live mutable row in Store. Persist synchronously saves that same
    // store; it must not enqueue a later save. Inspect receives a canonical linked folder.
    public required JsonObject Store { get; init; }
    public required AttemptEngine Attempts { get; init; }
    // The host may supply the same callback seam as createExecutionBridge in JavaScript.
    public IExecutionAttempts? AttemptAdapter { get; init; }
    internal JsonObject ClaimAttempt(JsonObject input) => AttemptAdapter?.Claim(input) ?? Attempts.Claim(input);
    internal JsonObject AttachAttemptResult(JsonObject input) => AttemptAdapter?.AttachResult(input) ?? Attempts.AttachResult(input);
    internal JsonObject CloseAttempt(JsonObject input) => AttemptAdapter?.CloseAttempt(input) ?? Attempts.CloseAttempt(input);
    public required string Directory { get; init; }
    public required Func<string, string?, JsonObject> RowFor { get; init; }
    public required Func<string, JsonObject> Inspect { get; init; }
    public required Func<IReadOnlyList<JsonObject>> Models { get; init; }
    // The models of one project's team, as roster() inside the project's team scope in orchestrator.js. A model
    // is enabled only where the team gives it a role, so the shared team turned every crew model away
    // ("model not eligible", owner, 5 December 2026).
    public Func<string, IReadOnlyList<JsonObject>>? ProjectModels { get; init; }
    public required Func<string> Now { get; init; }
    public required Action Persist { get; init; }
    public required Func<string?> LeadId { get; init; }
    public string? SessionId { get; init; }
    public Func<JsonObject, JsonObject>? SpawnWorker { get; init; }
    // Job 75a: a message when the project's tools stop the launch, else null. Research is exempt.
    public Func<string, string?, string?>? PrerequisiteBlock { get; init; }
    // Hosts must implement owned-process identity/tree checks here. No OS process fallback
    // is implicit; dispatch/recovery slices must enforce availability at their action boundary.
    public Func<int, bool>? IsProcessAlive { get; init; }
    public Func<int, bool>? KillWorker { get; init; }
    public Func<JsonObject?, JsonObject, JsonObject?>? ResolveWorker { get; init; }
    public Func<JsonObject, JsonObject, bool>? WorkerEligible { get; init; }
    public Func<JsonObject?, JsonObject, JsonObject?>? ExplainNoWorker { get; init; }
    public Action<string, string>? OnRefusal { get; init; }
    public Func<JsonObject, IReadOnlyList<string>, JsonObject?>? Replacement { get; init; }
    public Func<string, string>? LeadLabel { get; init; }
    public Func<string, JsonObject?, bool>? IsAutoDecide { get; init; }
    public Action<string, JsonObject>? FreezeSavingMode { get; init; }
    public Func<string> NewId { get; init; } = () => Guid.NewGuid().ToString();
    public IExecutionFiles Files { get; init; } = new ExecutionFiles();
    public Worktrees.GitRunner? Git { get; init; }
    public Func<string, string, string, string, string, int, Worktrees.Part?>? CreateWorktree { get; init; }
    public PlanFile? Plan { get; init; }
    // The owner's own words behind the goal (OwnerRequest), for every worker of the job.
    public Func<JsonObject, string>? OwnerRequest { get; init; }
    // What the owner already answered in this project (OwnerNeeds), for every worker of every work.
    public Func<string, string>? OwnerAnswers { get; init; }
    public Func<string, bool>? SafeGitWorkspace { get; init; }
    // Whoever starts, stops, checks or changes the steps does it alone. A model switch stopped a worker while the regular
    // check read the same step: the check took it for a worker that ended by itself, and the work was planned again while
    // the new model was still working (owner's log, 31 December 2026).
    public Func<Func<JsonObject>, JsonObject>? Alone { get; init; }
}

public sealed partial class ExecutionBridge
{
    public ExecutionOptions Options { get; }
    public ExecutionData Data { get; }
    public ExecutionBridge(ExecutionOptions options)
    {
        Options = options;
        Data = new ExecutionData(options.Store);
    }
    // The number of a part's branch (<work branch>--part-N) is unique in the project, not only in its work: a
    // work that continues a stopped one must not take a branch the earlier parts' worktrees still hold (job 45:
    // "'port/45-phase5--part-1' is already used by worktree", 2026-11-25). A branch that exists is skipped; the
    // number stays with the part, so the part finds its worktree again when it runs again. Port of partIndex.
    int PartIndex(JsonObject mega, JsonObject sub, Worktrees? trees, string? folder, string? workBranch)
    {
        if (sub["worktreeIndex"] is JsonValue saved && saved.TryGetValue<int>(out var kept)) return kept;
        var projectId = Execution.Text(mega["projectId"]);
        var projectMegas = Data.MegaTasks.OfType<JsonObject>().Where(other => Execution.Text(other["projectId"]) == projectId).ToList();
        var megaIds = projectMegas.Select(other => Execution.Text(other["id"])).ToHashSet(StringComparer.Ordinal);
        var taken = projectMegas.SelectMany(other => (other["worktreeParts"] as JsonArray ?? []).OfType<JsonObject>())
            .Select(part => System.Text.RegularExpressions.Regex.Match(Execution.Text(part["branch"]), @"--part-(\d+)$"))
            .Select(match => match.Success && int.TryParse(match.Groups[1].Value, out var n) ? n : 0)
            .Concat(Data.SubTasks.OfType<JsonObject>().Where(other => megaIds.Contains(Execution.Text(other["megaTaskId"])))
                .Select(other => other["worktreeIndex"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0));
        var index = Math.Max(SubTasks(mega).ToList().FindIndex(s => ReferenceEquals(s, sub)) + 1, taken.Select(n => n + 1).DefaultIfEmpty(0).Max());
        if (trees is { } git && folder is { } root && workBranch is { } branch)
        {
            bool Exists(int number)
            {
                try { git.Git(root, "show-ref", "--verify", "--quiet", "refs/heads/" + git.BranchFor(branch, number)); return true; }
                catch (InvalidOperationException) { return false; }
            }
            for (var tries = 0; tries < 200 && Exists(index); tries++) index++;
        }
        sub["worktreeIndex"] = index;
        return index;
    }

    IReadOnlyList<JsonObject> SubTasks(JsonObject mega) => Data.SubTasks.OfType<JsonObject>()
        .Where(sub => JsonNode.DeepEquals(sub["megaTaskId"], mega["id"])).ToArray();

    // A failed or blocked step says why, so the owner does not see only the worker's own summary.
    static string FailureWhy(JsonObject result, bool complete)
    {
        if (complete) return "";
        var summary = Execution.Text(result["summary"]);
        var why = string.Join(" ", (result["blockers"] as JsonArray ?? []).Select(Execution.Text)
            .Select(text => text.Trim()).Where(text => text.Length > 0 && !summary.Contains(text, StringComparison.Ordinal)).Distinct());
        return why.Length == 0 ? "" : " Why: " + why;
    }

    public void Event(string projectId, string type, string summary, JsonObject? reference = null, string? key = null)
    {
        if (!string.IsNullOrEmpty(key) && Data.Timeline.OfType<JsonObject>().Any(row => Execution.Text(row["key"]) == key)) return;
        var entry = new JsonObject { ["id"] = "EV-" + Options.NewId(), ["projectId"] = projectId,
            ["type"] = type, ["summary"] = summary };
        if (reference is not null) entry["reference"] = reference.DeepClone();
        entry["createdAt"] = Options.Now();
        if (!string.IsNullOrEmpty(key)) entry["key"] = key;
        Data.Timeline.Add((JsonNode)entry);
    }

    public void Observe(JsonObject item)
    {
        var projectId = Execution.Text(item["project"]?["id"]);
        // What is already in the timeline, read once. It was read again for every note at every reading: half a second
        // with 1000 notes, while everything else waited (owner, 23 December 2026).
        var known = Data.Timeline.OfType<JsonObject>().Select(row => Execution.Text(row["key"])).ToHashSet(StringComparer.Ordinal);
        foreach (var revision in (item["revisions"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = Execution.Text(revision["id"]);
            if (!known.Add($"revision:{projectId}:{id}")) continue;
            var title = Execution.Text(revision["title"]);
            if (title.Length == 0) title = Execution.Text(revision["direction"]);
            Event(projectId, "PLAN_REVISION", $"Living Plan R{id}: {title}",
                new JsonObject { ["planRevisionId"] = revision["id"]?.DeepClone() }, $"revision:{projectId}:{id}");
        }
        foreach (var note in (item["home"]?["notes"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = Execution.Text(note["id"]);
            if (!known.Add($"note:{projectId}:{id}")) continue;
            Event(projectId, "USER_NOTE", Execution.Text(note["text"]),
                new JsonObject { ["noteId"] = note["id"]?.DeepClone() }, $"note:{projectId}:{id}");
        }
    }

    public JsonObject? Find(string projectId, string jobId) => Data.MegaTasks.OfType<JsonObject>()
        .FirstOrDefault(mega => Execution.Text(mega["projectId"]) == projectId && Execution.Text(mega["taskId"]) == jobId);

    public JsonObject Target(string projectId, string megaTaskId) => Data.MegaTasks.OfType<JsonObject>()
        .FirstOrDefault(mega => Execution.Text(mega["id"]) == megaTaskId && Execution.Text(mega["projectId"]) == projectId)
        ?? throw new InvalidOperationException("MegaTask does not belong to the target project.");

    public JsonObject View(string projectId)
    {
        var megas = Data.MegaTasks.OfType<JsonObject>().Where(m => Execution.Text(m["projectId"]) == projectId).ToArray();
        var ids = megas.Select(m => Execution.Text(m["id"])).ToHashSet(StringComparer.Ordinal);
        static JsonArray Copy(IEnumerable<JsonObject> rows) => new(rows.Select(row => (JsonNode?)row.DeepClone()).ToArray());
        return new JsonObject { ["megaTasks"] = Copy(megas),
            ["subTasks"] = Copy(Data.SubTasks.OfType<JsonObject>().Where(s => ids.Contains(Execution.Text(s["megaTaskId"])))),
            ["results"] = Copy(Data.Results.OfType<JsonObject>().Where(r => ids.Contains(Execution.Text(r["megaTaskId"])))),
            ["checkpoints"] = Copy(Data.Checkpoints.OfType<JsonObject>().Where(c => Execution.Text(c["projectId"]) == projectId)),
            ["timeline"] = Copy(Data.Timeline.OfType<JsonObject>().Where(e => Execution.Text(e["projectId"]) == projectId)) };
    }

    static string JobFingerprint(JsonObject job)
    {
        var data = new JsonArray(job["id"]?.DeepClone(), job["title"]?.DeepClone(), job["detail"]?.DeepClone(),
            job["revision_id"]?.DeepClone());
        if (Execution.Truthy(job["goldModel"])) data.Add(job["goldModel"]?.DeepClone());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToJsonString(Execution.Json))));
    }

    JsonObject? Model(string id, string projectId) => ModelsIn(projectId).FirstOrDefault(m => Execution.Text(m["id"]) == id);
    IReadOnlyList<JsonObject> ModelsIn(string projectId) =>
        projectId.Length > 0 && Options.ProjectModels is not null ? Options.ProjectModels(projectId) : Options.Models();
    static JsonArray CopyStrings(JsonArray? source) => new((source ?? []).Select(n => n?.DeepClone()).ToArray());
    static JsonArray StringArray(IEnumerable<string> source) => new(source.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
    bool IsResearch(JsonObject job, IReadOnlyList<JsonObject> parts) => Execution.Text(job["kind"]) == "research" ||
        parts.All(part => Execution.Text(part["type"]) == "RESEARCH");

    public JsonObject Propose(JsonObject item, JsonObject job, IReadOnlyList<JsonObject> parts)
    {
        var project = item["project"] as JsonObject ?? throw new InvalidOperationException("Project unavailable.");
        var projectId = Execution.Text(project["id"]);
        var existing = Find(projectId, Execution.Text(job["id"]));
        if (existing is not null)
        {
            if (Execution.Text(existing["jobFingerprint"]) != JobFingerprint(job))
                throw new InvalidOperationException("MegaTask job identity changed. Prepare a new objective.");
            if (!existing.ContainsKey("timing"))
            {
                existing["timing"] = Execution.Truthy(job["timing"]) ? job["timing"]?.DeepClone() : JsonValue.Create("discretion");
                existing["deadlineAt"] = Execution.Text(job["timing"]) == "deadline" ? job["deadlineAt"]?.DeepClone() : null;
            }
            return existing;
        }
        if (parts.Count == 0)
        {
            var gold = job["goldModel"] as JsonObject;
            throw new InvalidOperationException(gold is null ? "No eligible workers for the proposed MegaTask." :
                $"Gold model {Execution.Text(gold["provider"])}/{Execution.Text(gold["cli"])} ({Execution.Text(gold["id"])}) is unavailable, disabled or blocked by quota. No substitute will be used.");
        }
        var id = "MT-" + Options.NewId();
        var folder = Execution.Text(project["folder"]);
        var linked = Options.Files.LinkedWorkspace(folder);
        var facts = linked is null ? new JsonObject { ["error"] = "Relink a real local project folder before implementation.",
            ["git"] = false, ["dirty"] = new JsonArray(), ["names"] = new JsonArray(), ["fileCount"] = 0 } : Options.Inspect(linked);
        if (!Execution.Truthy(project["folder"]) && !IsResearch(job, parts))
            throw new InvalidOperationException("Set a local source folder before proposing implementation work.");
        if (Execution.Truthy(facts["error"]) && !IsResearch(job, parts))
            throw new InvalidOperationException(Execution.Text(facts["error"]));
        var revisions = item["revisions"] as JsonArray;
        var last = revisions?.LastOrDefault() as JsonObject;
        var mega = new JsonObject { ["id"] = id, ["projectId"] = projectId, ["taskId"] = job["id"]?.DeepClone(),
            ["planRevisionId"] = job["revision_id"]?.DeepClone(), ["title"] = job["title"]?.DeepClone(),
            ["goal"] = Execution.Truthy(job["detail"]) ? job["detail"]?.DeepClone() : last?["direction"]?.DeepClone(),
            ["createdAt"] = Options.Now(), ["approvedAt"] = null, ["status"] = "READY_FOR_APPROVAL",
            ["orchestratorModelId"] = Options.LeadId(), ["currentCheckpointId"] = null, ["completedAt"] = null,
            ["jobFingerprint"] = JobFingerprint(job), ["detached"] = Execution.Truthy(job["detached"]),
            ["repoBefore"] = Execution.RepoState(folder, facts, Options.Files),
            ["nextAction"] = "Review the proposed slices and approve this MegaTask.", ["pauseRequested"] = false,
            ["timing"] = Execution.Truthy(job["timing"]) ? job["timing"]?.DeepClone() : JsonValue.Create("discretion"),
            ["deadlineAt"] = Execution.Text(job["timing"]) == "deadline" ? job["deadlineAt"]?.DeepClone() : null };
        var ids = parts.Select((_, i) => $"{id}-ST-{i + 1:00}").ToArray();
        var subs = new List<JsonObject>();
        for (var index = 0; index < parts.Count; index++)
        {
            var part = parts[index]; var model = Model(Execution.Text(part["modelId"]), projectId);
            var dependencies = part["dependsOn"] is JsonArray positions
                ? positions.Select(p => { var n = p?.GetValue<int>() ?? -1; return n >= 0 && n < ids.Length ? ids[n] : ""; }).ToArray()
                : part["dependencies"] is JsonArray explicitIds ? explicitIds.Select(Execution.Text).ToArray()
                : index > 0 ? [ids[index - 1]] : [];
            var sub = new JsonObject { ["id"] = ids[index], ["megaTaskId"] = id,
                ["title"] = (part["slice"] ?? part["title"])?.DeepClone(),
                ["detail"] = (part["detail"] ?? part["slice"] ?? job["detail"])?.DeepClone(),
                ["status"] = "PENDING", ["assignedModelId"] = part["modelId"]?.DeepClone(),
                ["attemptIds"] = new JsonArray(), ["resultId"] = null, ["createdAt"] = Options.Now(), ["completedAt"] = null,
                ["type"] = Execution.Truthy(part["type"]) ? part["type"]?.DeepClone() : JsonValue.Create(Execution.Text(job["kind"]) == "research" ? "RESEARCH" : Execution.Text(job["kind"]) == "audit" ? "AUDIT" : "IMPLEMENTATION"),
                ["dependencies"] = StringArray(dependencies), ["proposedProvider"] = model?["provider"]?.DeepClone(),
                ["proposedCli"] = model?["cli"]?.DeepClone(), ["provider"] = null, ["cli"] = null };
            if (job["goldModel"] is JsonObject gold) sub["goldModel"] = gold.DeepClone();
            if (part["scope"] is JsonArray { Count: > 0 } scope) sub["scope"] = WithEvidence(CopyStrings(scope), Execution.Text(sub["detail"]));
            if (Execution.Truthy(part["size"])) sub["size"] = part["size"]?.DeepClone();
            subs.Add(sub);
        }
        foreach (var (sub, index) in subs.Select((s, i) => (s, i)))
            if (((JsonArray)sub["dependencies"]!).Any(d => Array.IndexOf(ids, Execution.Text(d)) >= index || Array.IndexOf(ids, Execution.Text(d)) < 0))
                throw new InvalidOperationException("Dependencies must reference an earlier SubTask in the same MegaTask.");
        Data.MegaTasks.Add((JsonNode)mega); foreach (var sub in subs) Data.SubTasks.Add((JsonNode)sub);
        mega["blockers"] = StringArray(ProposalBlockers(mega));
        if (((JsonArray)mega["blockers"]!).Count > 0)
            mega["nextAction"] = "Resolve the proposal blockers before approval: " + string.Join(" ", ((JsonArray)mega["blockers"]!).Select(Execution.Text));
        if (!Execution.Truthy(job["detached"])) Options.RowFor(projectId, id)["megaTaskId"] = id;
        Event(projectId, "MEGATASK_PROPOSED", $"{Execution.Text(mega["title"])}: {subs.Count} proposed slice(s).", new JsonObject { ["megaTaskId"] = id });
        Options.Persist();
        return mega;
    }

    static readonly Regex EvidencePath = new(@"(?<![\w./-])((?:docs/(?:images|design)/[\w./-]*[\w/])|(?:[\w-][\w./-]*\.(?:png|jpe?g|webp|gif)))(?![\w/-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A step told to save screenshots or other evidence may write where its own instructions say, even when the
    // lead's file list for it left that folder out (owner, 17 December 2026: job 80a's screenshot step was told to
    // save in docs/images/job80a, had a three-file scope, and stopped without saving them).
    public static JsonArray WithEvidence(JsonArray scope, string detail)
    {
        static string Clean(string path) => path.Replace('\\', '/').Trim().TrimEnd('/', '.');
        var have = scope.Select(Execution.Text).Select(Clean).Where(path => path.Length > 0).ToList();
        foreach (Match match in EvidencePath.Matches(detail ?? ""))
        {
            var path = Clean(match.Groups[1].Value);
            if (path.Length == 0 || path.StartsWith('/') || path.Contains("..", StringComparison.Ordinal)) continue;
            if (have.Any(own => path == own || path.StartsWith(own + "/", StringComparison.Ordinal))) continue;
            have.Add(path); scope.Add((JsonNode?)JsonValue.Create(path));
        }
        return scope;
    }

    IReadOnlyList<string> ProposalBlockers(JsonObject mega)
    {
        if (Options.SpawnWorker is null)
            return ["The worker launcher is unavailable. Start Planwharf through its desktop launcher."];
        var blockers = new List<string>();
        foreach (var sub in SubTasks(mega))
        {
            var assigned = Execution.Text(sub["assignedModelId"]);
            var worker = Model(assigned, Execution.Text(mega["projectId"]));
            var candidate = Options.ResolveWorker is null ? worker : Options.ResolveWorker(worker, sub);
            if (candidate is null || !Execution.Truthy(candidate["enabled"]) || candidate["available"]?.ToJsonString() == "false" ||
                (Options.WorkerEligible is not null && !Options.WorkerEligible(candidate, sub)))
            {
                var reason = Options.ExplainNoWorker?.Invoke(worker, sub);
                if (!Execution.Truthy(reason?["waiting"]))
                    blockers.Add(Execution.Truthy(reason?["message"]) ? Execution.Text(reason?["message"]) :
                        $"Worker {assigned} is unavailable or has insufficient remaining quota.");
                continue;
            }
            if ((Execution.Text(candidate["id"]) == Execution.Text(worker?["id"]) &&
                (!JsonNode.DeepEquals(worker?["provider"], sub["proposedProvider"]) || !JsonNode.DeepEquals(worker?["cli"], sub["proposedCli"]))) ||
                (worker is null && Execution.Text(candidate["id"]) == assigned))
            {
                blockers.Add($"Provider/model configuration changed for {assigned}; review a new proposal.");
                continue;
            }
            if (Execution.Text(sub["type"]) == "RESEARCH" && ProviderAdapters.AdapterFor(candidate)?.SourceProtectedResearch != true)
                blockers.Add($"Source-protected research is not supported by {Execution.Text(worker?["provider"])}.");
        }
        return blockers;
    }

    public JsonObject Approve(string projectId, string megaTaskId, JsonNode? policy = null)
    {
        var mega = Target(projectId, megaTaskId);
        if (Execution.Text(mega["status"]) != "READY_FOR_APPROVAL")
            throw new InvalidOperationException("Only a proposed MegaTask can be approved.");
        var blockers = ProposalBlockers(mega);
        mega["blockers"] = StringArray(blockers);
        if (blockers.Count > 0)
        {
            Options.Persist();
            throw new InvalidOperationException(string.Join(" ", blockers));
        }
        mega["approvedAt"] = Options.Now(); mega["status"] = "RUNNING";
        mega["approvedMegaTaskId"] = mega["id"]?.DeepClone();
        mega["authorizedSessionId"] = Options.SessionId;
        mega["approvedBy"] = Execution.Truthy(policy) ? "autonomy" : "owner";
        Event(projectId, "MEGATASK_APPROVED", Execution.Truthy(policy) ?
            $"Approved {Execution.Text(mega["title"])} by the project autonomy setting." :
            $"Approved {Execution.Text(mega["title"])}.", new JsonObject { ["megaTaskId"] = megaTaskId });
        Options.Persist();
        return mega;
    }

    JsonObject? ReadJson(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return null;
            var bytes = Options.Files.Read(path);
            if (bytes.Length > 1024 * 1024) return null;
            return JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')) as JsonObject;
        }
        catch { return null; }
    }

    static JsonObject Identity(JsonObject mega, JsonObject sub, string attemptId) => new()
    {
        ["megaTaskId"] = mega["id"]?.DeepClone(), ["subTaskId"] = sub["id"]?.DeepClone(),
        ["attemptId"] = attemptId, ["resultId"] = "R-" + attemptId,
        ["provider"] = sub["provider"]?.DeepClone(), ["cli"] = sub["cli"]?.DeepClone()
    };

    static int? IntegerValue(JsonNode? value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.Number &&
        int.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    static bool BoolFlag(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<bool>(out var flag) && flag;

    static bool Integer(JsonNode? value) => value is JsonValue v && v.TryGetValue<double>(out var n) &&
        double.IsFinite(n) && Math.Truncate(n) == n;

    string ReadTailText(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return "";
            var bytes = Options.Files.Read(path);
            if (bytes.Length <= ActivityEvidence.LIMITS.TailBytes * 2) return Encoding.UTF8.GetString(bytes);
            var start = Math.Max(0, bytes.Length - (ActivityEvidence.LIMITS.TailBytes + 4096));
            var newline = Array.IndexOf(bytes, (byte)'\n', start);
            var offset = newline >= 0 && newline + 1 < bytes.Length ? newline + 1 : start;
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }
        catch { return ""; }
    }

    JsonObject? CommandEvidence(string logPath, JsonObject context, JsonObject? result)
    {
        if (logPath.Length == 0) return null;
        var adapter = Execution.Text(Execution.Truthy(context["adapter"]) ? context["adapter"] : context["provider"]);
        JsonObject? recent = null;
        if (adapter != "claude")
        {
            var tail = ReadTailText(logPath);
            recent = tail.Length > 0 ? ActivityEvidence.TechnicalEvidence(tail, context) : null;
            if (adapter is not ("antigravity" or "codex" or "grok") || recent is null || result is null) return recent;
        }
        string log;
        try { log = Encoding.UTF8.GetString(Options.Files.Read(logPath)); }
        catch { return recent; }
        var checks = StructuredFinal.TestClaims(result).OfType<JsonObject>().Select(claim => Execution.Text(claim["command"]));
        var when = ReceivedAt(logPath);
        if (recent is null) return ActivityEvidence.ClaudeCheckEvidence(log, checks, when);
        var whole = (JsonArray)(adapter switch
        {
            "codex" => ActivityEvidence.CodexCheckEvidence(log, checks, when),
            "grok" => ActivityEvidence.GrokCheckEvidence(log, checks, when),
            _ => ActivityEvidence.AntigravityCheckEvidence(log, checks, when)
        })["entries"]!;
        if (recent["entries"] is not JsonArray seen) recent["entries"] = seen = [];
        foreach (var entry in whole) seen.Add(entry!.DeepClone());
        return recent;
    }

    // When each line of a worker's log came, from the times that Planwharf keeps beside it. Read only when one is asked for.
    Func<string, string?> ReceivedAt(string logPath)
    {
        Dictionary<string, string>? times = null;
        return line =>
        {
            if (times is null)
            {
                times = new(StringComparer.Ordinal);
                try
                {
                    foreach (var row in Encoding.UTF8.GetString(Options.Files.Read(LogsReader.ReceiptPathForLog(logPath))).Split('\n'))
                        if (row.Length > 0 && JsonNode.Parse(row) is JsonObject receipt) times[Execution.Text(receipt["lineHash"])] = Execution.Text(receipt["receivedAt"]);
                }
                catch { /* the times read so far, or none */ }
            }
            return times.Count > 0 && times.TryGetValue(LogsReader.ComputeLineHash(line), out var at) ? at : null;
        };
    }

    JsonObject? ReadVerifiedExit(JsonObject? sub, JsonObject? part)
    {
        var exit = ReadJson(Execution.Text(part?["exitPath"]));
        if (exit is null || part is null || !JsonNode.DeepEquals(exit["attemptId"], part["attemptId"])) return null;
        if (Execution.Truthy(exit["provider"]) && !JsonNode.DeepEquals(exit["provider"], sub?["provider"] ?? part["provider"])) return null;
        if (Execution.Truthy(exit["model"]) && !JsonNode.DeepEquals(exit["model"], sub?["cli"] ?? part["cli"])) return null;
        return exit;
    }

    JsonObject TechnicalContext(JsonObject mega, JsonObject? sub, JsonObject? part)
    {
        var context = new JsonObject();
        var model = sub is null ? null : Model(Execution.Text(sub["assignedModelId"]), Execution.Text(mega["projectId"]));
        var adapter = model?["adapter"] ?? part?["adapter"] ?? sub?["adapter"];
        var provider = part?["provider"] ?? sub?["provider"] ?? sub?["proposedProvider"] ?? model?["provider"];
        if (Execution.Truthy(adapter)) context["adapter"] = adapter!.DeepClone();
        if (Execution.Truthy(provider)) context["provider"] = provider!.DeepClone();
        return context;
    }

    static void CopyLinkIfMissing(JsonObject target, string key, JsonNode? value)
    {
        if (Execution.Truthy(value) && (!target.ContainsKey(key) || target[key] is null))
            target[key] = value!.DeepClone();
    }

    static void EnrichEvidenceLinks(JsonObject checks, JsonObject? source, string? subTaskId)
    {
        foreach (var entry in (checks["entries"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var raw = entry["rawEvidence"] as JsonObject ?? entry;
            if (source is not null)
                foreach (var key in new[] { "attemptId", "resultId", "evidencePath", "logPath", "exitPath" })
                    CopyLinkIfMissing(raw, key, source[key]);
            if (!string.IsNullOrEmpty(subTaskId))
                CopyLinkIfMissing(raw, "subTaskId", JsonValue.Create(subTaskId));
        }
    }

    JsonObject DeriveAttemptCheckOutcomes(JsonObject mega, JsonObject sub, JsonObject? part, JsonObject? result)
    {
        var exitObj = ReadVerifiedExit(sub, part);
        var exitCode = IntegerValue(result?["exitCode"]) ?? IntegerValue(exitObj?["exitCode"]);
        var logPath = Execution.Text(result?["logPath"] ?? part?["logPath"]);
        var technical = CommandEvidence(logPath, TechnicalContext(mega, sub, part), result);
        var attemptId = Execution.Text(result?["attemptId"] ?? part?["attemptId"]);

        JsonObject classified;
        if (result is not null)
        {
            classified = WorkerResult.ClassifyChecks(result, exitCode, technical);
        }
        else
        {
            var evidence = new List<JsonObject>();
            if (exitCode is { } code && code != 0)
                evidence.Add(new JsonObject
                {
                    ["command"] = "(worker process)",
                    ["attemptId"] = attemptId.Length > 0 ? attemptId : null,
                    ["status"] = code == 127 ? "NOT_RUN" : "FAILED",
                    ["evidence"] = "exit code " + code.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["exitCode"] = code,
                    ["provenance"] = CheckOutcomes.Observed
                });
            if (technical is not null)
            {
                var context = new JsonObject();
                if (attemptId.Length > 0) context["attemptId"] = attemptId;
                var stream = (JsonObject)technical.DeepClone();
                foreach (var entry in (stream["entries"] as JsonArray ?? []).OfType<JsonObject>())
                    if (IntegerValue(entry["exitCode"]).HasValue)
                        entry["provenance"] = CheckOutcomes.Observed;
                foreach (var command in CheckOutcomes.ExtractCommands(stream, context).OfType<JsonObject>())
                    evidence.Add(command);
            }
            classified = CheckOutcomes.Aggregate(evidence);
        }

        if (exitObj is not null && (BoolFlag(exitObj, "timedOut") || BoolFlag(exitObj, "launchFailed")))
        {
            var entries = (classified["entries"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            entries.Add(new JsonObject
            {
                ["command"] = "(worker process)",
                ["attemptId"] = attemptId.Length > 0 ? attemptId : null,
                ["provenance"] = CheckOutcomes.Observed,
                ["timedOut"] = BoolFlag(exitObj, "timedOut"),
                ["launchFailed"] = BoolFlag(exitObj, "launchFailed"),
                ["evidence"] = Execution.Text(exitObj["error"])
            });
            classified = CheckOutcomes.Aggregate(entries);
        }

        var links = new JsonObject();
        if (result is not null)
            foreach (var key in new[] { "attemptId", "resultId", "evidencePath", "logPath", "exitPath" })
                CopyLinkIfMissing(links, key, result[key]);
        if (part is not null)
        {
            CopyLinkIfMissing(links, "attemptId", part["attemptId"]);
            if (Execution.Truthy(part["attemptId"])) CopyLinkIfMissing(links, "resultId", JsonValue.Create("R-" + Execution.Text(part["attemptId"])));
            CopyLinkIfMissing(links, "evidencePath", part["structuredResultPath"]);
            CopyLinkIfMissing(links, "logPath", part["logPath"]);
            CopyLinkIfMissing(links, "exitPath", part["exitPath"]);
        }
        EnrichEvidenceLinks(classified, links, Execution.Text(sub["id"]));
        return CheckOutcomes.Recompute(classified);
    }

    JsonObject CaptureAttemptHistory(JsonObject mega, JsonObject sub, JsonObject part)
    {
        var checks = DeriveAttemptCheckOutcomes(mega, sub, part, null);
        var newEntries = (checks["entries"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (newEntries.Count > 0)
        {
            var attemptId = Execution.Text(part["attemptId"]);
            sub["historicalCheckEntries"] ??= new JsonArray();
            var history = (JsonArray)sub["historicalCheckEntries"]!;
            if (attemptId.Length == 0 || !history.OfType<JsonObject>().Any(e => Execution.Text(e["attemptId"]) == attemptId))
                foreach (var entry in newEntries) history.Add((JsonNode)entry.DeepClone());
        }
        return checks;
    }

    JsonObject RecomputeResultCheckOutcomes(JsonObject result, JsonObject mega, JsonObject? sub)
    {
        var checks = ResultCheckOutcomes(result, mega, sub);
        // Said by the step's place in the work, never by the worker.
        var verifies = sub is not null && StepRole(sub) == "Verify";
        foreach (var raw in (checks["entries"] as JsonArray ?? []).OfType<JsonObject>().Select(entry => entry["rawEvidence"]).OfType<JsonObject>())
            if (verifies) raw[CheckOutcomes.Verification] = true; else raw.Remove(CheckOutcomes.Verification);
        return CheckOutcomes.Recompute(checks);
    }

    // One more each time a worker's log is understood better, so checks saved as unmet are read once more.
    const int CheckReader = 7;

    JsonObject ResultCheckOutcomes(JsonObject result, JsonObject mega, JsonObject? sub)
    {
        var subTaskId = Execution.Text(result["subTaskId"] ?? sub?["id"]);
        // Checks saved while the exits of an Antigravity, Codex or Grok worker were missed are read once more from its log.
        var context = TechnicalContext(mega, sub, result);
        JsonObject? technical = null;
        if (LogStillToRead(result, context))
        {
            technical = CommandEvidence(Execution.Text(result["logPath"]), context, result);
            if (technical is not null) result["checksReadAgain"] = CheckReader;
        }
        if (technical is null && result["checkOutcomes"] is JsonObject stored)
        {
            var copy = (JsonObject)stored.DeepClone();
            EnrichEvidenceLinks(copy, result, subTaskId);
            return CheckOutcomes.Recompute(copy);
        }
        technical ??= CommandEvidence(Execution.Text(result["logPath"]), context, result);
        var classified = WorkerResult.ClassifyChecks(result, IntegerValue(result["exitCode"]), technical);
        EnrichEvidenceLinks(classified, result, subTaskId);
        return CheckOutcomes.Recompute(classified);
    }

    void RecomputeMegaCheckOutcomes(JsonObject mega)
    {
        var subs = SubTasks(mega);
        var results = Data.Results.OfType<JsonObject>().Where(r => JsonNode.DeepEquals(r["megaTaskId"], mega["id"])).ToList();
        var hasHistorical = subs.Any(s => s["historicalCheckEntries"] is JsonArray { Count: > 0 });
        var status = Execution.Text(mega["status"]);
        if (results.Count == 0 && !hasHistorical && !mega.ContainsKey("checkOutcomes") && status is not ("COMPLETE" or "FAILED"))
            return;

        // The same checks were put together again four times or more in every turn, a second apart, while nothing in them
        // had changed (owner, 30 December 2026). Only what already came out unchanged once is left as it is.
        var state = ChecksState(mega, subs, results);
        if (_checksSettled.TryGetValue(mega, out var settled) && settled.AsSpan().SequenceEqual(state)) return;
        var changed = false;
        foreach (var r in results)
        {
            var sub = subs.FirstOrDefault(s => JsonNode.DeepEquals(s["id"], r["subTaskId"]));
            var recomputed = RecomputeResultCheckOutcomes(r, mega, sub);
            if (JsonNode.DeepEquals(r["checkOutcomes"], recomputed)) continue;
            r["checkOutcomes"] = recomputed;
            changed = true;
        }

        var collectedAttemptIds = results.Select(r => Execution.Text(r["attemptId"])).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        var emittedHistorical = new HashSet<string>(StringComparer.Ordinal);
        var allEntries = new List<JsonObject>();

        void EmitHistoricalForSub(JsonObject? sub, string? beforeAttemptId)
        {
            if (sub is null || sub["historicalCheckEntries"] is not JsonArray hist) return;
            var attemptOrder = (sub["attemptIds"] as JsonArray ?? []).Select(Execution.Text).ToList();
            var cutoff = string.IsNullOrEmpty(beforeAttemptId) ? int.MaxValue : attemptOrder.IndexOf(beforeAttemptId);
            if (cutoff < 0) cutoff = int.MaxValue;
            var newlyEmitted = new List<string>();
            foreach (var entry in hist.OfType<JsonObject>())
            {
                var entryAttempt = Execution.Text(entry["attemptId"]);
                if (entryAttempt.Length > 0 && (collectedAttemptIds.Contains(entryAttempt) || emittedHistorical.Contains(entryAttempt))) continue;
                var pos = entryAttempt.Length > 0 ? attemptOrder.IndexOf(entryAttempt) : -1;
                if (pos >= 0 && pos >= cutoff) continue;
                allEntries.Add(entry);
                if (entryAttempt.Length > 0) newlyEmitted.Add(entryAttempt);
            }
            foreach (var emitted in newlyEmitted) emittedHistorical.Add(emitted);
        }

        foreach (var r in results)
        {
            var sub = subs.FirstOrDefault(s => JsonNode.DeepEquals(s["id"], r["subTaskId"]));
            EmitHistoricalForSub(sub, Execution.Text(r["attemptId"]));
            if (r["checkOutcomes"]?["entries"] is JsonArray entries)
                foreach (var entry in entries.OfType<JsonObject>()) allEntries.Add(entry);
        }
        foreach (var sub in subs) EmitHistoricalForSub(sub, null);
        // The process of an earlier attempt that ended badly, when a later one finished the step: the crew already left it
        // out, and the finished-work card still named it (owner's attempt-331, 24 December 2026).
        allEntries = CheckOutcomes.WithoutSupersededWorkerProcesses(allEntries, subs);

        // Planwharf's own run of the project's tests, made after the work was finished.
        if (allEntries.Count > 0 && status == "COMPLETE" && mega[CheckOutcomes.OwnRun] is JsonObject own
            && CheckOutcomes.NormalizeCheckResult(own)["entries"] is JsonArray ownEntries)
            foreach (var entry in ownEntries.OfType<JsonObject>()) allEntries.Add(entry);

        var megaChecks = allEntries.Count == 0 && results.Count == 0 && !hasHistorical && mega["checkOutcomes"] is JsonObject storedMega
            ? CheckOutcomes.Recompute(storedMega)
            : CheckOutcomes.Aggregate(allEntries);
        if (!JsonNode.DeepEquals(mega["checkOutcomes"], megaChecks))
        {
            mega["checkOutcomes"] = megaChecks;
            changed = true;
        }
        // A result whose log is still to be read again is looked at every time.
        if (changed || results.Any(r => LogStillToRead(r, TechnicalContext(mega, subs.FirstOrDefault(s => JsonNode.DeepEquals(s["id"], r["subTaskId"])), r)))) _checksSettled.Remove(mega);
        else _checksSettled.AddOrUpdate(mega, state);
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, byte[]> _checksSettled = [];

    // Everything the checks of a piece of work are put together from, and what came out.
    static byte[] ChecksState(JsonObject mega, IReadOnlyList<JsonObject> subs, IReadOnlyList<JsonObject> results)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(1 << 16);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            mega.WriteTo(writer);
            foreach (var row in subs.Concat(results)) row.WriteTo(writer);
            writer.WriteEndArray();
        }
        return System.Security.Cryptography.SHA256.HashData(buffer.WrittenSpan);
    }

    static bool LogStillToRead(JsonObject result, JsonObject context) => result["checkOutcomes"] is JsonObject saved
        && !(result["checksReadAgain"] is JsonValue read && read.TryGetValue<int>(out var reader) && reader >= CheckReader)
        && CheckOutcomes.HasUnmetRequiredChecks(saved) && Execution.Text(context["adapter"] ?? context["provider"]) is "antigravity" or "codex" or "grok"
        // A worker that was stopped or did not start stays so: its log does not tell.
        && !(saved["entries"] as JsonArray ?? []).OfType<JsonObject>().Any(entry => Execution.Text(entry["command"]) == "(worker process)");

    JsonObject? ValidatedResult(JsonObject mega, JsonObject sub, JsonObject part)
    {
        var identity = Identity(mega, sub, Execution.Text(part["attemptId"]));
        var result = ReadJson(Execution.Text(part["structuredResultPath"]));
        var exit = ReadJson(Execution.Text(part["exitPath"]));
        if (!WorkerResult.ValidateResult(result, identity) || exit is null ||
            !JsonNode.DeepEquals(exit["attemptId"], identity["attemptId"]) || !Integer(exit["exitCode"]) ||
            (Execution.Truthy(identity["provider"]) && !JsonNode.DeepEquals(identity["provider"], exit["provider"])) ||
            (Execution.Truthy(identity["cli"]) && !JsonNode.DeepEquals(identity["cli"], exit["model"])) ||
            (Execution.Text(result!["status"]) == "COMPLETE" && exit["exitCode"]!.ToString() != "0")) return null;
        if (!Execution.Truthy(result!["createdAt"]) && exit.ContainsKey("createdAt")) result["createdAt"] = exit["createdAt"]?.DeepClone();
        result["exitCode"] = exit["exitCode"]?.DeepClone(); result["evidencePath"] = part["structuredResultPath"]?.DeepClone();
        return result;
    }

    JsonObject Technical(JsonObject mega, JsonObject sub, JsonObject part, string status, string summary, JsonObject? partial = null)
    {
        var result = Identity(mega, sub, Execution.Text(part["attemptId"]));
        var exit = ReadJson(Execution.Text(part["exitPath"]));
        result["status"] = status; result["summary"] = summary;
        result["filesChanged"] = partial?["filesChanged"]?.DeepClone() ?? new JsonArray();
        result["tests"] = partial?["tests"]?.DeepClone() ?? new JsonArray();
        result["blockers"] = new JsonArray(JsonValue.Create(summary));
        foreach (var blocker in partial?["blockers"] as JsonArray ?? []) result["blockers"]!.AsArray().Add(blocker?.DeepClone());
        result["nextAction"] = "Review the evidence and resume the remaining work from an explicit checkpoint.";
        result["createdAt"] = Options.Now(); result["exitCode"] = exit is not null &&
            JsonNode.DeepEquals(exit["attemptId"], part["attemptId"]) && JsonNode.DeepEquals(exit["provider"], sub["provider"]) &&
            JsonNode.DeepEquals(exit["model"], sub["cli"]) && Integer(exit["exitCode"]) ? exit["exitCode"]?.DeepClone() : null;
        result["evidenceKind"] = "TECHNICAL"; result["evidencePath"] = part["logPath"]?.DeepClone();
        return result;
    }

    static string Slash(JsonNode? file) => Regex.Replace(Execution.Text(file).Replace('\\', '/'), @"^\./|/+$", "");
    static bool InScope(string file, IEnumerable<string> scope) => scope.Any(entry => file == entry || file.StartsWith(entry + "/", StringComparison.Ordinal));
    Worktrees.GitReply? GitReply(string folder, IReadOnlyList<string> args, int timeout = 4000, int bytes = 8 * 1024 * 1024) =>
        Options.Git?.Invoke(new Worktrees.GitCall(folder, args, timeout, bytes));

    static readonly string[] ReadingTools = ["Read", "Grep", "Glob", "LS", "TodoWrite", "StructuredOutput"];
    static readonly string[] EditingTools = ["Edit", "Write", "MultiEdit", "NotebookEdit"];

    // The files that the worker's own log proves it opened and never changed. One tool or shell command that could have
    // changed them unseen, and none is proved.
    static HashSet<string> OnlyRead(string log, IReadOnlyCollection<string> files)
    {
        var read = new HashSet<string>(StringComparer.Ordinal); var edited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in log.Split('\n'))
        {
            if (!line.Contains("\"tool_use\"", StringComparison.Ordinal)) continue;
            JsonObject? row;
            try { row = JsonNode.Parse(line) as JsonObject; } catch (System.Text.Json.JsonException) { return []; }
            if (Execution.Text(row?["type"]) != "assistant" || (row!["message"] as JsonObject)?["content"] is not JsonArray content) continue;
            foreach (var tool in content.OfType<JsonObject>().Where(part => Execution.Text(part["type"]) == "tool_use"))
            {
                var name = Execution.Text(tool["name"]); var input = tool["input"] as JsonObject;
                var path = Slash(input?["file_path"] ?? input?["notebook_path"]);
                var named = files.Where(file => path == file || path.EndsWith("/" + file, StringComparison.Ordinal));
                if (name == "Read") read.UnionWith(named);
                else if (EditingTools.Contains(name)) { if (path.Length == 0) return []; edited.UnionWith(named); }
                else if (name == "Bash" ? !Regex.IsMatch(Execution.Text(input?["command"]), @"\A(?:git (?:status|log|diff|show)|ls|cat|head|tail|wc|grep)(?: (?!--output)[\w./:=@~^-]+)*\z") : !ReadingTools.Contains(name)) return [];
            }
        }
        read.ExceptWith(edited);
        return read;
    }

    JsonObject ScopeCheck(JsonObject mega, JsonObject sub, JsonObject part, JsonObject result)
    {
        if (Execution.Text(result["status"]) != "COMPLETE" || sub["scope"] is not JsonArray { Count: > 0 } own) return result;
        var all = SubTasks(mega); var earlier = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Stack<string>((sub["dependencies"] as JsonArray ?? []).Select(Execution.Text));
        while (queue.TryPop(out var id))
        {
            if (!earlier.Add(id)) continue;
            foreach (var parent in all.FirstOrDefault(s => Execution.Text(s["id"]) == id)?["dependencies"] as JsonArray ?? []) queue.Push(Execution.Text(parent));
        }
        var busy = all.Where(s => !ReferenceEquals(s, sub) && !earlier.Contains(Execution.Text(s["id"])))
            .SelectMany(s => (s["scope"] as JsonArray ?? []).Select(Slash)).ToArray();
        var continued = Data.MegaTasks.OfType<JsonObject>().Where(m => JsonNode.DeepEquals(m["projectId"], mega["projectId"]) &&
            !JsonNode.DeepEquals(m["id"], mega["id"]) && Execution.Text(m["status"]).ToUpperInvariant() == "CANCELLED").Select(m => Execution.Text(m["id"])).ToHashSet();
        var scope = own.Select(Slash).Concat(all.Where(s => earlier.Contains(Execution.Text(s["id"])) && Execution.Text(s["status"]) == "COMPLETE")
            .SelectMany(s => (s["scope"] as JsonArray ?? []).Select(Slash))).Concat(Data.Results.OfType<JsonObject>()
            .Where(r => Execution.Text(r["status"]) == "COMPLETE" && continued.Contains(Execution.Text(r["megaTaskId"])))
            .SelectMany(r => (r["filesChanged"] as JsonArray ?? []).Select(Slash)).Where(file => !InScope(file, busy))).ToArray();
        var outside = new List<string>();
        void Add(string file) { if (file.Length > 0 && !InScope(file, scope) && !outside.Contains(file, StringComparer.Ordinal)) outside.Add(file); }
        foreach (var file in result["filesChanged"] as JsonArray ?? []) Add(Slash(file));
        // Small models also list files they only read. Git is still asked below about what really changed.
        if (outside.Count > 0 && OnlyRead(ReadText(Execution.Text(part["logPath"])), outside) is { Count: > 0 } read)
        {
            outside.RemoveAll(read.Contains);
            result = (JsonObject)result.DeepClone();
            result["filesChanged"] = StringArray(result["filesChanged"]!.AsArray().Select(Execution.Text).Where(file => !read.Contains(Slash(JsonValue.Create(file)))));
        }
        var others = all.Where(s => !ReferenceEquals(s, sub)).ToArray();
        var alone = !others.Any(s => Execution.Text(s["status"]) == "RUNNING" || (Execution.Truthy(s["finishedAt"]) &&
            Execution.Truthy(part["startedAt"]) && string.CompareOrdinal(Execution.Text(s["finishedAt"]), Execution.Text(part["startedAt"])) > 0));
        if (alone || Execution.Truthy(part["branch"]))
        {
            var before = (mega["repoBefore"]?["dirtyFiles"] as JsonArray ?? []).Select(n =>
            {
                var record = Execution.Text(n); var prefix = Regex.IsMatch(record, @"^[MADRCU?!] \S", RegexOptions.ECMAScript) ? 2 : 3;
                return Slash(JsonValue.Create((record.Length >= prefix ? record[prefix..] : "").Split(" -> ").Last().Trim('"')));
            }).ToHashSet();
            var owned = others.Where(s => Execution.Text(s["status"]) == "COMPLETE").SelectMany(s => (s["scope"] as JsonArray ?? []).Select(Slash)).ToArray();
            var folder = Options.Files.LinkedWorkspace(Execution.Text(part["folder"]));
            var listed = folder is null ? null : GitReply(folder, ["status", "--porcelain", "-z", "--untracked-files=all"], 15000, 16 * 1024 * 1024);
            if (listed?.Status == 0)
            {
                var rows = listed.Stdout.Split('\0');
                for (var i = 0; i < rows.Length; i++)
                {
                    var row = rows[i]; if (row.Length < 4) continue;
                    var file = Slash(JsonValue.Create(row[3..]));
                    if (!before.Contains(file) && !InScope(file, owned)) Add(file);
                    if (row[0] is 'R' or 'C') i++;
                }
            }
            if (Execution.Truthy(part["branch"]) && Execution.Truthy(part["baseHead"]))
            {
                try
                {
                    if (Options.Git is null) throw new IOException("Git unavailable");
                    foreach (var file in new Worktrees(Options.Git).Git(Execution.Text(part["folder"]), "diff", "--name-only", Execution.Text(part["baseHead"]) + "..HEAD").Split('\n').Select(s => s.TrimEnd('\r')).Where(s => s.Length > 0)) Add(file);
                }
                catch { outside.Add("(commit inspection unavailable)"); }
            }
        }
        if (earlier.Count > 0) outside.RemoveAll(file => !InScope(file, busy));
        if (outside.Count == 0) { sub.Remove("scopeViolation"); return result; }
        sub["scopeViolation"] = StringArray(outside.Take(20));
        var names = string.Join(", ", outside.Take(20));
        var copy = (JsonObject)result.DeepClone(); copy["status"] = "BLOCKED";
        copy["blockers"]!.AsArray().Add((JsonNode?)JsonValue.Create("Changed files outside its scope: " + names + "."));
        copy["summary"] = $"Stopped: changed files outside its scope ({names}). {Execution.Text(result["summary"])}";
        return copy;
    }

    void RecordOutcome(JsonObject mega, JsonObject sub, JsonObject? part, JsonObject? result, bool accepted, int fixedFiles,
        bool switched = false, string? refusal = null, JsonObject? checkOutcomes = null, int? ownFixed = null)
    {
        var record = new JsonObject { ["model"] = sub["assignedModelId"]?.DeepClone(), ["role"] = StepRole(sub),
            ["size"] = sub["size"]?.DeepClone(), ["kind"] = (sub["type"] ?? mega["kind"])?.DeepClone(),
            ["switch"] = switched, ["refusal"] = refusal, ["accepted"] = accepted, ["fixed"] = fixedFiles,
            ["startedAt"] = part?["startedAt"]?.DeepClone(), ["endedAt"] = sub["finishedAt"]?.DeepClone() ?? JsonValue.Create(Options.Now()) };
        if (ownFixed is not null) record["ownFixed"] = ownFixed;
        if (result is not null)
            foreach (var key in new[] { "tests", "testsReported", "testsPassed" })
                if (result.ContainsKey(key)) record[key] = result[key]?.DeepClone();
        var checks = checkOutcomes ?? result?["checkOutcomes"] as JsonObject;
        if (checks is not null)
        {
            var recomputed = CheckOutcomes.Recompute(checks);
            record["checkOutcomes"] = recomputed;
            record["testsObserved"] = recomputed["testsObserved"]?.DeepClone();
            if (recomputed["observed"] is JsonObject obs)
            {
                record["observedPassed"] = obs[CheckOutcomes.Passed]?.DeepClone();
                record["observedFailed"] = obs[CheckOutcomes.Failed]?.DeepClone();
                record["observedDidNotRun"] = obs[CheckOutcomes.DidNotRun]?.DeepClone();
                record["observedTimedOut"] = obs[CheckOutcomes.TimedOut]?.DeepClone();
                record["observedSkipped"] = obs[CheckOutcomes.Skipped]?.DeepClone();
                record["observedUnknown"] = obs[CheckOutcomes.Unknown]?.DeepClone();
            }
            record["effectiveOutcome"] = recomputed["outcome"]?.DeepClone();
        }
        else
        {
            record["checkOutcomes"] = null;
        }
        if (part is not null && Execution.Truthy(part["structuredResultPath"]))
            record["quota"] = ReadJson(Execution.Text(part["structuredResultPath"]) + ".usage.json");
        TellStoppedCommands(mega, part);
        Execution.AppendStepOutcome(Options.Directory, record, Options.Files);
    }

    void TellStoppedCommands(JsonObject mega, JsonObject? part)
    {
        if (part is null || !Execution.Truthy(part["structuredResultPath"]) || ReadJson(Execution.Text(part["structuredResultPath"]) + Runner.StoppedCommands)?["stops"] is not JsonArray stops) return;
        var attempt = Execution.Text(part["attemptId"]);
        for (var at = 0; at < stops.Count; at++)
            if (stops[at] is JsonObject stop)
                Event(Execution.Text(mega["projectId"]), "COMMAND_STOPPED", "Planwharf stopped one command, and the rest went on: " + Execution.Text(stop["said"]) + "."
                    + (Execution.Text(stop["command"]) is { Length: > 0 } command ? " Command: " + (command.Length > 200 ? command[..200] + "…" : command) : ""),
                    new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["attemptId"] = attempt }, $"stopped:{attempt}:{at}");
    }

    void RecordAccepted(JsonObject mega, JsonObject sub, JsonObject? part, JsonObject? result, bool accepted, int fixedFiles, int? ownFixed = null)
    {
        mega["recordedOutcomeSubIds"] ??= new JsonArray();
        mega["recordedOutcomeSubIds"]!.AsArray().Add(sub["id"]?.DeepClone());
        RecordOutcome(mega, sub, part, result, accepted, fixedFiles, ownFixed: ownFixed);
    }

    // How many files of this build the check changed: a fix in another model's part, or a new test, is not its mistake.
    static int? OwnFixed(JsonObject? build, JsonObject check)
    {
        static HashSet<string> Files(JsonObject? result) => (result?["filesChanged"] as JsonArray ?? []).Select(file => Execution.Text(file).Replace('\\', '/').TrimStart('.', '/')).Where(file => file.Length > 0).ToHashSet();
        var made = Files(build);
        return made.Count == 0 ? null : Files(check).Count(made.Contains);
    }

    void CollectDecisions(JsonObject mega, JsonObject result)
    {
        foreach (var line in Execution.Text(result["summary"]).Split('\n'))
        {
            var at = line.IndexOf("needs your decision:", StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var raw = line[(at + "needs your decision:".Length)..].Trim();
            var text = raw.Split('|')[0].Trim();
            if (raw.Length == 0 || Data.Decisions.OfType<JsonObject>().Any(d => JsonNode.DeepEquals(d["projectId"], mega["projectId"]) &&
                JsonNode.DeepEquals(d["megaTaskId"], mega["id"]) && Execution.Text(d["text"]) == text)) continue;
            // The JavaScript engine stopped here on an unbound name, so the question never reached the owner and the
            // step was never closed. Repaired on 29 December 2026.
            var parts = raw.Split('|').Select(part => part.Trim()).ToList();
            var suggestion = parts.FirstOrDefault(part => part.StartsWith("suggestion:", StringComparison.OrdinalIgnoreCase)) is { } said
                ? said["suggestion:".Length..].Trim() : "";
            var breaks = parts.Any(part => System.Text.RegularExpressions.Regex.IsMatch(part, @"^breaks:\s*yes", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            var projectId = Execution.Text(mega["projectId"]);
            var auto = Options.IsAutoDecide?.Invoke(projectId, null) == true;
            var asks = breaks && !auto;
            var decision = new JsonObject { ["id"] = Execution.Text(result["resultId"]) + ":" + Data.Decisions.Count,
                ["projectId"] = projectId, ["megaTaskId"] = mega["id"]?.DeepClone(), ["text"] = text, ["suggestion"] = suggestion,
                ["breaks"] = breaks, ["at"] = Options.Now(), ["answer"] = asks ? "" : suggestion.Length > 0 ? suggestion : auto ? "yes" : "accepted",
                ["answeredBy"] = asks ? null : auto ? $"Decided by {Options.LeadLabel?.Invoke(projectId) ?? "Lead"}" : "system",
                ["answeredAt"] = asks ? null : Options.Now() };
            if (auto)
            {
                decision["autoReason"] = suggestion.Length > 0 ? $"Followed recommended suggestion: {suggestion}" : "Safe default accepted.";
                Event(projectId, "DECISION_AUTO_ANSWERED", $"{Execution.Text(decision["answeredBy"])}: {text} -> {Execution.Text(decision["answer"])}",
                    new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["decisionId"] = decision["id"]?.DeepClone(), ["breaks"] = breaks });
            }
            Data.Decisions.Add((JsonNode)decision);
        }
    }

    // Collection mutates the shared store before attempt IO, just as JavaScript does. A failed
    // attempt write is observable; it must not silently replay result/log accounting on retry.
    void Collect(JsonObject mega, JsonObject sub, JsonObject part, JsonObject result)
    {
        if (Data.Results.OfType<JsonObject>().Any(r => JsonNode.DeepEquals(r["resultId"], result["resultId"]))) return;
        result = ScopeCheck(mega, sub, part, result);
        if (Execution.Text(sub["type"]) == "INTEGRATION" && Execution.Text(result["status"]) == "COMPLETE")
        {
            try
            {
                if (Options.Git is null) throw new IOException("Git unavailable");
                var trees = new Worktrees(Options.Git);
                foreach (var branch in (mega["worktreeParts"] as JsonArray ?? []).OfType<JsonObject>().Where(p =>
                    (mega["activeGroup"] as JsonArray ?? []).Any(id => JsonNode.DeepEquals(id, p["subId"]))))
                    trees.Git(Execution.Text(part["projectFolder"]), "merge-base", "--is-ancestor", Execution.Text(branch["branch"]), "HEAD");
                if (trees.Git(Execution.Text(part["projectFolder"]), "status", "--porcelain").Length > 0) throw new IOException("Work branch has uncommitted changes");
                mega["integratedSubIds"] = StringArray((mega["integratedSubIds"] as JsonArray ?? []).Concat(mega["activeGroup"] as JsonArray ?? []).Select(Execution.Text).Distinct());
                mega["activeGroup"] = null; mega["awaitingIntegration"] = false;
            }
            catch (Exception error)
            {
                result = (JsonObject)result.DeepClone(); result["status"] = "BLOCKED";
                result["summary"] = "Integration is unfinished: " + error.Message;
                result["blockers"]!.AsArray().Add((JsonNode?)JsonValue.Create(error.Message));
            }
        }
        sub["finishedAt"] = Execution.Truthy(part["processEndedAt"]) ? part["processEndedAt"]!.DeepClone() : JsonValue.Create(Options.Now());
        result = (JsonObject)result.DeepClone();
        if (Execution.Truthy(part["processEndedAt"])) result["processEndedAt"] = part["processEndedAt"]!.DeepClone();
        part.Remove("processEndedAt");
        foreach (var key in new[] { "assignedModelId", "provider", "cli" }) result[key] = sub[key]?.DeepClone();
        result["pid"] = part["pid"]?.DeepClone(); result["startedAt"] = part["startedAt"]?.DeepClone();
        CopyLinkIfMissing(result, "attemptId", part["attemptId"]);
        if (Execution.Truthy(result["attemptId"])) CopyLinkIfMissing(result, "resultId", JsonValue.Create("R-" + Execution.Text(result["attemptId"])));
        CopyLinkIfMissing(result, "evidencePath", part["structuredResultPath"]);
        CopyLinkIfMissing(result, "logPath", part["logPath"]);
        CopyLinkIfMissing(result, "exitPath", part["exitPath"]);
        result["checkOutcomes"] = DeriveAttemptCheckOutcomes(mega, sub, part, result);
        Data.Results.Add((JsonNode)result); sub["resultId"] = result["resultId"]?.DeepClone(); sub["status"] = result["status"]?.DeepClone();
        RecomputeMegaCheckOutcomes(mega);
        CollectDecisions(mega, result);
        part["validatedResultStatus"] = result["status"]?.DeepClone(); part["recordedSubTaskStatus"] = sub["status"]?.DeepClone();
        var complete = Execution.Text(result["status"]) == "COMPLETE";
        sub["completedAt"] = complete ? Options.Now() : null;
        Options.AttachAttemptResult(new JsonObject { ["attemptId"] = part["attemptId"]?.DeepClone(),
            ["resultPath"] = part["structuredResultPath"]?.DeepClone(), ["status"] = result["status"]?.DeepClone(), ["exitCode"] = result["exitCode"]?.DeepClone() });
        Options.CloseAttempt(new JsonObject { ["attemptId"] = part["attemptId"]?.DeepClone(), ["reason"] = Execution.Text(result["status"]).ToLowerInvariant() });
        TellStoppedCommands(mega, part);
        Event(Execution.Text(mega["projectId"]), complete ? "SUBTASK_COMPLETED" : Execution.Truthy(result["modelChange"]) ? "SUBTASK_REASSIGNED" : "SUBTASK_FAILED",
            $"{Execution.Text(sub["title"])}: {Execution.Text(result["summary"])}{FailureWhy(result, complete)}", new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(),
                ["subTaskId"] = sub["id"]?.DeepClone(), ["resultId"] = result["resultId"]?.DeepClone() });
        if (complete && Execution.Text(sub["type"]) != "RESEARCH")
        {
            try
            {
                var folder = Execution.Text(part["projectFolder"]);
                try { SaveStep(mega, sub, part, folder); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException) { /* the files stay in the folder */ }
                var commit = Execution.Truthy(part["branch"]) && Options.Git is not null ? Execution.Text(part["branch"]) + " " +
                    new Worktrees(Options.Git).Git(Execution.Text(part["folder"]), "rev-parse", "--short", "HEAD") : Options.Plan?.CommitNote(folder) ?? "";
                Options.Plan?.TickStep(folder, new PlanStep(Title: Execution.Text(sub["title"]), Role: StepRole(sub), Model: Execution.Text(part["label"]), Commit: commit));
            }
            catch { /* the step result is already saved */ }
        }
        try
        {
            Execution.AppendStepTime(Options.Directory, TimeLeft.StepRecord(new JsonObject { ["role"] = StepRole(sub),
                ["model"] = sub["assignedModelId"]?.DeepClone(), ["size"] = sub["size"]?.DeepClone(),
                ["files"] = (result["filesChanged"] as JsonArray)?.Count ?? 0, ["startedAt"] = part["startedAt"]?.DeepClone(),
                ["endedAt"] = sub["finishedAt"]?.DeepClone(), ["status"] = result["status"]?.DeepClone(), ["modelChange"] = Execution.Truthy(result["modelChange"]) }), Options.Files);
        }
        catch { /* the step result is already saved */ }
        try
        {
            var switched = Execution.Truthy(result["modelChange"]);
            if (switched || !complete) RecordOutcome(mega, sub, part, result, false, 0, switched);
            else if (StepRole(sub) == "Verify")
            {
                var fixedFiles = (result["filesChanged"] as JsonArray)?.Count ?? 0;
                RecordOutcome(mega, sub, part, result, fixedFiles == 0, fixedFiles);
                mega["recordedOutcomeSubIds"] = new JsonArray((mega["recordedOutcomeSubIds"] as JsonArray ?? []).Select(n => n?.DeepClone()).Append(sub["id"]?.DeepClone()).ToArray());
                foreach (var build in SubTasks(mega).Where(s => StepRole(s) == "Build" && Execution.Text(s["status"]) == "COMPLETE"))
                {
                    if (OutcomeRecorded(mega, build)) continue;
                    RecordAccepted(mega, build, PartFor(mega, build), ResultFor(build), fixedFiles == 0, fixedFiles, OwnFixed(ResultFor(build), result));
                }
            }
            else if (!SubTasks(mega).Any(s => StepRole(s) == "Verify")) RecordAccepted(mega, sub, part, result, true, 0);
        }
        catch { /* the step result is already saved */ }
    }

    bool OutcomeRecorded(JsonObject mega, JsonObject sub) => (mega["recordedOutcomeSubIds"] as JsonArray ?? []).Any(id => JsonNode.DeepEquals(id, sub["id"]));
    JsonObject? PartFor(JsonObject mega, JsonObject sub) => (Options.RowFor(Execution.Text(mega["projectId"]), Execution.Text(mega["id"]))["dispatch"] as JsonArray ?? [])
        .OfType<JsonObject>().LastOrDefault(p => JsonNode.DeepEquals(p["subTaskId"], sub["id"]));
    JsonObject? ResultFor(JsonObject sub) => Data.Results.OfType<JsonObject>().LastOrDefault(r => JsonNode.DeepEquals(r["subTaskId"], sub["id"]) && Execution.Text(r["status"]) == "COMPLETE") ??
        Data.Results.OfType<JsonObject>().LastOrDefault(r => JsonNode.DeepEquals(r["subTaskId"], sub["id"]));

    bool RerouteRefusal(JsonObject mega, JsonObject sub, JsonObject part)
    {
        if (Options.OnRefusal is null || Options.Replacement is null || Number(sub["refusalReroutes"]) >= 2) return false;
        var reason = ProviderRefusal.RefusalReason(ReadText(Execution.Text(part["logPath"])));
        if (reason is null) return false;
        var attemptChecks = CaptureAttemptHistory(mega, sub, part);
        try { RecordOutcome(mega, sub, part, null, false, 0, refusal: reason, checkOutcomes: attemptChecks); } catch { }
        var from = Execution.Text(sub["assignedModelId"]);
        Options.OnRefusal(from, reason);
        var next = Options.Replacement(sub, [from]);
        if (next is null) return false;
        Options.CloseAttempt(new JsonObject { ["attemptId"] = part["attemptId"]?.DeepClone(), ["reason"] = "provider refused" });
        sub["status"] = "PENDING"; sub["refusalReroutes"] = Number(sub["refusalReroutes"]) + 1;
        SwitchModel(sub, next, from); part["alive"] = false; part["refused"] = reason;
        Event(Execution.Text(mega["projectId"]), "MODEL_REFUSAL_FALLBACK", $"{from} refused the slice ({reason}). Reassigned to {Execution.Text(next["id"])}.",
            new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["subTaskId"] = sub["id"]?.DeepClone(), ["fromModelId"] = from, ["modelId"] = next["id"]?.DeepClone() });
        Options.Persist(); return true;
    }

    string ReadText(string path) { try { return Encoding.UTF8.GetString(Options.Files.Read(path)); } catch { return ""; } }
    static double Number(JsonNode? node) => double.TryParse(node?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;
    static void SwitchModel(JsonObject sub, JsonObject next, string from)
    {
        sub["fallbackFrom"] = from; sub["assignedModelId"] = next["id"]?.DeepClone();
        sub["proposedProvider"] = next["provider"]?.DeepClone(); sub["proposedCli"] = next["cli"]?.DeepClone();
    }

    bool RerouteNoVerdict(JsonObject mega, JsonObject sub, JsonObject part)
    {
        var plan = Execution.NoVerdictPlan(Number(sub["noVerdictTries"]));
        if (plan == "stop") return false;
        var text = ReadText(Execution.Text(part["logPath"]));
        var attemptChecks = CaptureAttemptHistory(mega, sub, part);
        Options.CloseAttempt(new JsonObject { ["attemptId"] = part["attemptId"]?.DeepClone(), ["reason"] = "no verdict" });
        sub["takeover"] = new JsonObject { ["fromModelId"] = sub["assignedModelId"]?.DeepClone(), ["at"] = Options.Now(),
            ["filesChanged"] = new JsonArray(), ["tests"] = new JsonArray(),
            ["summary"] = "The previous attempt ended without a result. Continue from the folder; do not start over.",
            ["logTail"] = text.Length > 1500 ? text[^1500..] : text };
        part["alive"] = false;
        var from = Execution.Text(sub["assignedModelId"]);
        if (plan == "retry-same")
        {
            sub["status"] = "PENDING"; sub["noVerdictTries"] = 1; sub["resultId"] = null;
            Event(Execution.Text(mega["projectId"]), "MODEL_NO_VERDICT_RETRY", from + " ended without a result. Same model tries once more.",
                new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["subTaskId"] = sub["id"]?.DeepClone(), ["modelId"] = from });
            Options.Persist(); return true;
        }
        var next = Options.Replacement?.Invoke(sub, new[] { from }.Concat((sub["noVerdictFrom"] as JsonArray ?? []).Select(Execution.Text)).ToArray());
        if (next is null) return false;
        try { RecordOutcome(mega, sub, part, null, false, 0, switched: true, checkOutcomes: attemptChecks); } catch { }
        sub["status"] = "PENDING"; sub["noVerdictTries"] = 2; sub["resultId"] = null;
        sub["noVerdictFrom"] = new JsonArray((sub["noVerdictFrom"] as JsonArray ?? []).Select(n => n?.DeepClone()).Append(JsonValue.Create(from)).ToArray());
        SwitchModel(sub, next, from);
        Event(Execution.Text(mega["projectId"]), "MODEL_NO_VERDICT_SWITCH", from + " ended without a result twice. Reassigned to " + Execution.Text(next["id"]) + ".",
            new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["subTaskId"] = sub["id"]?.DeepClone(), ["fromModelId"] = from, ["modelId"] = next["id"]?.DeepClone() });
        Options.Persist(); return true;
    }

    JsonObject? Delivery(JsonObject mega, JsonObject sub, JsonObject part, bool requireExit)
    {
        var exit = ReadJson(Execution.Text(part["exitPath"]));
        if (requireExit && (exit is null || !JsonNode.DeepEquals(exit["attemptId"], part["attemptId"]) || !Integer(exit["exitCode"]) ||
            (Execution.Truthy(exit["provider"]) && !JsonNode.DeepEquals(exit["provider"], sub["provider"])) ||
            (Execution.Truthy(exit["model"]) && !JsonNode.DeepEquals(exit["model"], sub["cli"])))) return null;
        var folder = Options.Files.LinkedWorkspace(Execution.Text(part["folder"]));
        // A commit that Planwharf made before this step started is no delivery of this step.
        var before = Execution.Text(part["baseHead"] ?? part["savedHead"] ?? mega["repoBefore"]?["repoHead"]);
        if (folder is null || before.Length == 0 || Options.Git is null ||
            Options.Files.LinkedWorkspace(Execution.Text(part["projectFolder"])) is null ||
            !(Options.SafeGitWorkspace?.Invoke(Execution.Text(part["projectFolder"])) ?? (ProjectWorkspace.SafeGitWorkspace(Execution.Text(part["projectFolder"])) is not null))) return null;
        var after = GitReply(folder, ["--no-optional-locks", "-C", folder, "rev-parse", "HEAD"])?.Stdout.Trim() ?? "";
        if (!Regex.IsMatch(after, "^[a-f0-9]{40,64}$", RegexOptions.ECMAScript) || after == before) return null;
        var listed = GitReply(folder, ["--no-optional-locks", "-C", folder, "diff", "--name-only", before + ".." + after]);
        var names = listed?.Status == 0 ? listed.Stdout.Trim().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries) : [];
        if (requireExit) return Execution.DeliveredWithoutVerdict(new JsonObject { ["folder"] = folder, ["before"] = before,
            ["after"] = after, ["exitCode"] = exit?["exitCode"]?.DeepClone(), ["scope"] = sub["scope"]?.DeepClone(), ["names"] = StringArray(names) });
        // JavaScript's older committedSince fallback accepts a commit without exit evidence.
        return names.Length == 0 ? null : new JsonObject { ["filesChanged"] = StringArray(names.Take(40)),
            ["summary"] = "Delivered on disk: the step committed before the process ended, with no result file." };
    }

    // The files of a finished step become a commit on the work's branch. While another step works in the same folder its
    // files are half done, so the last one to finish saves them all.
    void SaveStep(JsonObject mega, JsonObject sub, JsonObject part, string folder)
    {
        if (Options.Plan is null || Execution.Truthy(part["branch"]) || SubTasks(mega).Any(other => !ReferenceEquals(other, sub) && Execution.Text(other["status"]) == "RUNNING")) return;
        var title = Regex.Replace(Execution.Text(sub["title"]), @"\s+", " ").Trim();
        if (title.Length > 72) title = title[..72] is var cut && cut.LastIndexOf(' ') is > 36 and var space ? cut[..space] : title[..72];
        var body = string.Join("\n", new[] { Regex.Replace(Execution.Text(mega["title"]), @"\s+", " ").Trim(), StepRole(sub) + ": " + Execution.Text(part["label"]) }.Where(line => line.Length > 0));
        var (commit, reason) = Options.Plan.SaveStep(folder, title.Length > 0 ? title : "Work by the crew", body);
        var links = new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["subTaskId"] = sub["id"]?.DeepClone() };
        if (commit.Length > 0)
        {
            mega["savedHead"] = commit;
            Event(Execution.Text(mega["projectId"]), "STEP_SAVED", $"Saved on this computer as commit {commit[..7]}. Nothing was sent to GitHub.", links);
        }
        else if (reason.Length > 0) Event(Execution.Text(mega["projectId"]), "STEP_NOT_SAVED", "The files of this step are not saved in git: " + reason, links);
    }

    static string SavedSteps(JsonObject mega) => !Execution.Truthy(mega["savedHead"]) || Execution.Text(mega["repoBefore"]?["repoHead"]) is not { Length: > 0 } start ? ""
        : $"\n\nPlanwharf saved the finished steps of this work as commits, so \"git diff\" alone does not show them: \"git diff {start}\" shows all the changes of this work.";

    bool ReportExists(JsonObject result, JsonObject part)
    {
        try
        {
            var report = Execution.Text(result["reportPath"]);
            if (Path.GetFullPath(report) != Path.Combine(Path.GetFullPath(Execution.Text(part["folder"])), "report.md")) return false;
            var stat = Options.Files.Stat(report);
            return stat.IsFile && !stat.IsSymbolicLink && stat.Size > 0;
        }
        catch { return false; }
    }

    public IReadOnlyList<JsonObject> Reconcile(JsonObject mega)
    {
        var row = Options.RowFor(Execution.Text(mega["projectId"]), Execution.Text(mega["id"]));
        foreach (var sub in SubTasks(mega).Where(s => Execution.Text(s["status"]) == "RUNNING"))
        {
            var attempt = (sub["attemptIds"] as JsonArray)?.LastOrDefault();
            var part = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(p =>
                JsonNode.DeepEquals(p["subTaskId"], sub["id"]) && JsonNode.DeepEquals(p["attemptId"], attempt));
            if (part is null) { sub["status"] = "FAILED"; continue; }
            if (!Execution.Truthy(part["pid"]))
            {
                var receipt = ReadJson(Execution.Text(part["exitPath"]) + ".process.json");
                if (receipt is not null && JsonNode.DeepEquals(receipt["attemptId"], part["attemptId"]) && Integer(receipt["pid"])) part["pid"] = receipt["pid"]?.DeepClone();
            }
            var alive = Execution.Truthy(part["pid"]) && (Options.IsProcessAlive?.Invoke((int)Number(part["pid"])) ?? false);
            part["observedAlive"] = alive; part["alive"] = alive;
            if (alive) continue;
            // It may have ended long before now, while Planwharf was closed.
            var now = Options.Now();
            var ended = InvocationLedger.ProcessEnd(Execution.Text(part["exitPath"]), Execution.Text(part["logPath"]), Execution.Text(part["startedAt"]), now);
            if (ended != now) part["processEndedAt"] = ended;
            var result = ValidatedResult(mega, sub, part);
            var valid = result is not null && (Execution.Text(sub["type"]) != "RESEARCH" || Execution.Text(result["status"]) != "COMPLETE" || ReportExists(result, part));
            if (!valid && RerouteRefusal(mega, sub, part)) continue;
            if (!valid)
            {
                var delivered = Delivery(mega, sub, part, true) ?? Delivery(mega, sub, part, false);
                if (delivered is not null) { Collect(mega, sub, part, Technical(mega, sub, part, "COMPLETE", Execution.Text(delivered["summary"]), delivered)); continue; }
                if (RerouteNoVerdict(mega, sub, part)) continue;
                Collect(mega, sub, part, Technical(mega, sub, part, "FAILED", "Worker process ended without a valid structured result and exit evidence."));
                continue;
            }
            Collect(mega, sub, part, result!);
        }
        var dispatch = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        row["workerAlive"] = dispatch.Any(p => Execution.Truthy(p["alive"]));
        var monitoring = row["monitoring"] as JsonObject ?? new JsonObject();
        monitoring["workers"] = dispatch.Count(p => Execution.Truthy(p["pid"])); monitoring["alive"] = dispatch.Count(p => Execution.Truthy(p["alive"]));
        if (row["monitoring"] is not JsonObject) row["monitoring"] = monitoring;
        RecomputeMegaCheckOutcomes(mega);
        return SubTasks(mega);
    }

    static string StepRole(JsonObject sub) => Execution.Text(sub["type"]) == "AUDIT" ? "Review" :
        Execution.Text(sub["type"]) == "RESEARCH" ? "Research" :
        Execution.Text(sub["title"]).StartsWith("Verify the work independently", StringComparison.Ordinal) ? "Verify" : "Build";

    public JsonObject Replan(string projectId, string megaTaskId, IReadOnlyList<JsonObject> parts, string why = "")
    {
        var mega = Target(projectId, megaTaskId);
        if (Execution.Text(mega["status"]) != "READY_FOR_APPROVAL")
            throw new InvalidOperationException("Only a proposal that has not started can be split again.");
        var old = SubTasks(mega);
        if (old.Any(sub => Execution.Text(sub["status"]) != "PENDING" || (sub["attemptIds"] as JsonArray)?.Count > 0))
            throw new InvalidOperationException("A step of this proposal already ran.");
        var ids = parts.Select((_, i) => $"{megaTaskId}-ST-{i + 1:00}").ToArray();
        var type = Execution.Text(old.FirstOrDefault()?["type"]); if (type.Length == 0) type = "IMPLEMENTATION";
        var subs = new List<JsonObject>();
        for (var index = 0; index < parts.Count; index++)
        {
            var part = parts[index]; var modelId = Execution.Text(part["modelId"]); var model = Model(modelId, projectId);
            if (model is null) throw new InvalidOperationException("Model not present: " + modelId);
            var dependencies = new List<string>();
            foreach (var parent in (part["dependsOn"] as JsonArray ?? []))
            {
                var position = parent?.GetValue<int>() ?? -1;
                if (position < 0 || position >= index)
                    throw new InvalidOperationException("Dependencies must reference an earlier SubTask in the same MegaTask.");
                dependencies.Add(ids[position]);
            }
            var sub = new JsonObject { ["id"] = ids[index], ["megaTaskId"] = megaTaskId,
                ["title"] = part["slice"]?.DeepClone(), ["detail"] = (part["detail"] ?? part["slice"])?.DeepClone(),
                ["status"] = "PENDING", ["assignedModelId"] = modelId, ["attemptIds"] = new JsonArray(), ["resultId"] = null,
                ["createdAt"] = Options.Now(), ["completedAt"] = null,
                ["type"] = Execution.Truthy(part["type"]) ? part["type"]?.DeepClone() : JsonValue.Create(type),
                ["dependencies"] = StringArray(dependencies), ["proposedProvider"] = model["provider"]?.DeepClone(),
                ["proposedCli"] = model["cli"]?.DeepClone(), ["provider"] = null, ["cli"] = null };
            if (part["scope"] is JsonArray { Count: > 0 } scope) sub["scope"] = WithEvidence(CopyStrings(scope), Execution.Text(sub["detail"]));
            if (Execution.Truthy(part["size"])) sub["size"] = part["size"]?.DeepClone();
            subs.Add(sub);
        }
        for (var i = Data.SubTasks.Count - 1; i >= 0; i--)
            if (Data.SubTasks[i] is JsonObject row && Execution.Text(row["megaTaskId"]) == megaTaskId) Data.SubTasks.RemoveAt(i);
        foreach (var sub in subs) Data.SubTasks.Add((JsonNode)sub);
        mega["blockers"] = StringArray(ProposalBlockers(mega));
        Event(projectId, "MEGATASK_PROPOSED", Execution.SplitSummary(subs, id => Execution.Text(Model(id, projectId)?["label"]) is { Length: > 0 } label ? label : id, why),
            new JsonObject { ["megaTaskId"] = megaTaskId });
        Options.Persist();
        return Paint(mega);
    }

    /// <summary>
    /// Job 74b contract: cancels an unstarted proposal whose whole goal was judged too big, so the caller can
    /// propose a distinct replacement (a different job id, e.g. part 1) through <see cref="Propose"/>.
    /// Unlike <see cref="Replan"/>, which only rewrites the SubTasks of the same goal, this ends the MegaTask.
    /// Requirements: the MegaTask belongs to <paramref name="projectId"/>, is READY_FOR_APPROVAL, was never approved,
    /// and none of its SubTasks has an attempt, a result or a non-PENDING status; when
    /// <paramref name="expectedTaskId"/> is given it must equal the proposal's job id (stale guard).
    /// Effects: status CANCELLED, <c>cancelledReason</c> = "GOAL_SPLIT", exactly one MEGATASK_CANCELLED event naming the
    /// split (keyed, so a retry adds nothing); the MegaTask, SubTasks (with model ids, provider/CLI, Gold) and older
    /// events stay as history. A repeat call on a MegaTask already cancelled by this operation returns it unchanged.
    /// It never launches anything and never touches another MegaTask.
    /// </summary>
    public JsonObject CancelForGoalSplit(string projectId, string megaTaskId, string? expectedTaskId = null, string detail = "")
        => CancelForGoalReplacement(projectId, megaTaskId, expectedTaskId, detail, false);

    /// <summary>Same unstarted-proposal checks as a split, with GOAL_WHOLE cancellation evidence.
    /// Never stops an active worker or removes completed work. Same-request retries are no-ops.</summary>
    public JsonObject CancelForWholeGoal(string projectId, string megaTaskId, string expectedTaskId)
        => CancelForGoalReplacement(projectId, megaTaskId, expectedTaskId, "", true);

    JsonObject CancelForGoalReplacement(string projectId, string megaTaskId, string? expectedTaskId, string detail, bool wholeGoal)
    {
        var reason = wholeGoal ? "GOAL_WHOLE" : "GOAL_SPLIT";
        var mega = Target(projectId, megaTaskId);
        if (expectedTaskId is not null && Execution.Text(mega["taskId"]) != expectedTaskId)
            throw new InvalidOperationException(Strings.T("The proposal is for a different goal than the one being split."));
        if (Execution.Text(mega["status"]) == "CANCELLED")
        {
            if (Execution.Text(mega["cancelledReason"]) == reason) return mega;
            throw new InvalidOperationException(Strings.T("Only a proposal that has not started can be replaced by a goal split."));
        }
        if (Execution.Text(mega["status"]) != "READY_FOR_APPROVAL" || Execution.Truthy(mega["approvedAt"]) ||
            Execution.Truthy(mega["approvedMegaTaskId"]) || Execution.Truthy(mega["completedAt"]))
            throw new InvalidOperationException(Strings.T("Only a proposal that has not started can be replaced by a goal split."));
        if (SubTasks(mega).Any(sub => Execution.Text(sub["status"]) != "PENDING" || (sub["attemptIds"] as JsonArray)?.Count > 0 ||
                Execution.Truthy(sub["resultId"])) ||
            Data.Results.OfType<JsonObject>().Any(r => Execution.Text(r["megaTaskId"]) == megaTaskId))
            throw new InvalidOperationException("A step of this proposal already ran.");
        mega["status"] = "CANCELLED"; mega["cancelledReason"] = reason;
        mega["nextAction"] = wholeGoal ? "Replaced by the original whole goal." : "Replaced by the first part of the split goal.";
        Event(projectId, "MEGATASK_CANCELLED",
            wholeGoal ? $"Replaced {Execution.Text(mega["title"])} because the owner requested the original whole goal."
                : $"Replaced {Execution.Text(mega["title"])} because the goal was split into parts.{(detail.Length > 0 ? " " + detail : "")}",
            new JsonObject { ["megaTaskId"] = megaTaskId }, $"goal-split-cancel:{projectId}:{megaTaskId}");
        Paint(mega);
        Options.Persist();
        return mega;
    }

    public JsonObject Reassign(string projectId, string megaTaskId, IReadOnlyList<string> modelIds, string why = "")
    {
        var mega = Target(projectId, megaTaskId);
        if (Execution.Text(mega["status"]) != "READY_FOR_APPROVAL")
            throw new InvalidOperationException("Only a proposed MegaTask can be reassigned.");
        var subs = SubTasks(mega);
        if (modelIds.Count != subs.Count) throw new InvalidOperationException("One model per slice is required.");
        var chosen = new List<JsonObject>();
        for (var i = 0; i < modelIds.Count; i++)
        {
            var model = Model(modelIds[i], projectId);
            if (model is null || !Execution.Truthy(model["enabled"]) || model["available"]?.ToJsonString() == "false" ||
                (Options.WorkerEligible is not null && !Options.WorkerEligible(model, subs[i])))
                throw new InvalidOperationException($"Model {modelIds[i]} cannot take slice {i + 1}.");
            chosen.Add(model);
        }
        if (subs.Select((s, i) => Execution.Text(s["assignedModelId"]) == Execution.Text(chosen[i]["id"])).All(x => x)) return mega;
        for (var i = 0; i < subs.Count; i++)
        {
            subs[i]["assignedModelId"] = chosen[i]["id"]?.DeepClone();
            subs[i]["proposedProvider"] = chosen[i]["provider"]?.DeepClone();
            subs[i]["proposedCli"] = chosen[i]["cli"]?.DeepClone();
        }
        mega["blockers"] = StringArray(ProposalBlockers(mega));
        var assignment = string.Join(" · ", subs.Select((sub, i) => $"{StepRole(sub)}: {Execution.Text(chosen[i]["label"] ?? chosen[i]["id"])}"));
        Event(projectId, "MEGATASK_ASSIGNED", $"Lead assigned {assignment}.{(why.Length > 0 ? " Why: " + why : "")}",
            new JsonObject { ["megaTaskId"] = megaTaskId });
        Paint(mega); Options.Persist();
        return mega;
    }

    public JsonObject Paint(JsonObject mega)
    {
        var row = Options.RowFor(Execution.Text(mega["projectId"]), Execution.Text(mega["id"]));
        var subs = SubTasks(mega);
        if (Execution.Text(mega["status"]) == "CANCELLED")
        {
            if (!Execution.Truthy(row["megaTaskId"]) || JsonNode.DeepEquals(row["megaTaskId"], mega["id"]))
            {
                row["jobId"] = null; row["megaTaskId"] = null; row["megaTask"] = null;
                row["subTasks"] = new JsonArray(); row["dispatch"] = new JsonArray(); row["status"] = "idle";
                row.Remove("checkOutcomes");
            }
            return row;
        }
        RecomputeMegaCheckOutcomes(mega);
        row["jobId"] = mega["taskId"]?.DeepClone(); row["jobTitle"] = mega["title"]?.DeepClone();
        row["jobFingerprint"] = mega["jobFingerprint"]?.DeepClone(); row["jobRevisionId"] = mega["planRevisionId"]?.DeepClone();
        if (!mega.ContainsKey("planRevisionId")) row.Remove("jobRevisionId");
        row["megaTaskId"] = mega["id"]?.DeepClone(); row["megaTask"] = mega.DeepClone();
        if (mega["checkOutcomes"] is JsonObject checks) row["checkOutcomes"] = checks.DeepClone();
        else row.Remove("checkOutcomes");
        row["subTasks"] = new JsonArray(subs.Select(s => (JsonNode?)s.DeepClone()).ToArray());
        row["status"] = Execution.Text(mega["status"]) switch { "READY_FOR_APPROVAL" => "needs_approval", "RUNNING" => "watching",
            "PAUSED" => "checkpointed", "COMPLETE" => "complete", "FAILED" => "failed", _ => "idle" };
        // Stopped work always shows its own saved point: without it neither Resume nor Drop this work is offered.
        if (Execution.Text(mega["status"]) is "PAUSED" or "FAILED" && Execution.Truthy(mega["currentCheckpointId"]) && row["checkpoint"] is not JsonObject
            && Data.Checkpoints.OfType<JsonObject>().LastOrDefault(cp => JsonNode.DeepEquals(cp["id"], mega["currentCheckpointId"])) is { } savedPoint)
            row["checkpoint"] = savedPoint.DeepClone();
        row["doing"] = $"{Execution.Text(mega["title"])}: {subs.Count(s => Execution.Text(s["status"]) == "COMPLETE")}/{subs.Count} slices complete.";
        if (Execution.Truthy(mega["deadlineError"])) row["doing"] = Execution.Text(row["doing"]) + " Deadline reached. " + Execution.Text(mega["deadlineError"]);
        row["workerActivity"] = row["doing"]?.DeepClone();
        row["next"] = ExecutionNext.GetExecutionNext(mega, Data.Node);
        row["waitingFor"] = Execution.Text(mega["status"]) switch { "READY_FOR_APPROVAL" => $"Approval of MegaTask {Execution.Text(mega["id"])}",
            "PAUSED" => "Resume an explicit checkpoint", "COMPLETE" => "Nothing. Structured results are complete.", _ => "Structured worker results" };
        row["workerLabel"] = string.Join(" + ", (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(part => Execution.Truthy(part["pid"])) .Select(part => Execution.Text(part["label"])));
        if (Execution.Text(row["workerLabel"]).Length == 0) row["workerLabel"] = null;
        row["plan"] = StringArray(new[] { "MegaTask: " + Execution.Text(mega["title"]), "Objective: " + Execution.Text(mega["goal"]),
            "Latest git: " + (Execution.Text(mega["repoBefore"]?["repoHead"]) is { Length: > 0 } head ? head : "Not applicable") }
            .Concat(subs.Select(sub => $"{Execution.Text(sub["title"])} — {Execution.Text(sub["assignedModelId"])}; " +
                ((sub["dependencies"] as JsonArray)?.Count > 0 ? "after " + string.Join(", ", ((JsonArray)sub["dependencies"]!).Select(id =>
                    Execution.Text(subs.FirstOrDefault(p => JsonNode.DeepEquals(p["id"], id))?["title"]))) : "parallel-ready") +
                $"; {Execution.Text(sub["status"])}")));
        row["approved"] = Execution.Truthy(mega["approvedAt"]);
        return row;
    }

    bool DeadlineDue(JsonObject mega)
    {
        if (Execution.Text(mega["timing"]) != "deadline" || Execution.Truthy(mega["deadlineHonoredAt"])) return false;
        if (Execution.Truthy(mega["deadlineReachedAt"])) return true;
        return DateTimeOffset.TryParse(Execution.Text(mega["deadlineAt"]), out var due) &&
            DateTimeOffset.TryParse(Options.Now(), out var now) && now >= due;
    }

    static bool DependsOnComplete(JsonObject sub, ExecutionData data) =>
        (sub["dependencies"] as JsonArray ?? []).All(id => data.SubTasks.OfType<JsonObject>().Any(parent =>
            JsonNode.DeepEquals(parent["id"], id) && Execution.Text(parent["status"]) == "COMPLETE"));

    IReadOnlyList<JsonObject> ParallelBuilds(JsonObject mega)
    {
        if (mega["activeGroup"] is JsonArray { Count: > 0 } active)
            return SubTasks(mega).Where(s => active.Any(id => JsonNode.DeepEquals(id, s["id"]))).ToArray();
        var ready = SubTasks(mega).Where(s => Execution.Text(s["status"]) == "PENDING" &&
            Execution.Text(s["type"]) == "IMPLEMENTATION" && StepRole(s) == "Build" && DependsOnComplete(s, Data) &&
            (s["dependencies"] as JsonArray ?? []).All(id =>
                !(mega["worktreeParts"] as JsonArray ?? []).OfType<JsonObject>().Any(p => JsonNode.DeepEquals(p["subId"], id)) ||
                (mega["integratedSubIds"] as JsonArray ?? []).Any(integrated => JsonNode.DeepEquals(integrated, id)))).ToArray();
        return ready.Length > 1 ? ready : [];
    }

    bool AllIntegrated(JsonObject mega) => (mega["activeGroup"] as JsonArray)?.Count is null or 0 &&
        (mega["worktreeParts"] as JsonArray ?? []).OfType<JsonObject>().All(p =>
            (mega["integratedSubIds"] as JsonArray ?? []).Any(id => JsonNode.DeepEquals(id, p["subId"])));

    JsonObject CurrentRepo(JsonObject item, JsonObject mega)
    {
        var folder = Options.Files.LinkedWorkspace(Execution.Text(item["project"]?["folder"]));
        var facts = folder is null ? new JsonObject { ["error"] = "Relink a real local project folder before implementation.", ["git"] = false, ["dirty"] = new JsonArray() } : Options.Inspect(folder);
        var repo = Execution.RepoState(Execution.Text(item["project"]?["folder"]), facts, Options.Files);
        var before = Execution.Text(mega["repoBefore"]?["repoHead"]); var after = Execution.Text(repo["repoHead"]);
        var commits = new JsonArray();
        if (folder is not null && before != after && Regex.IsMatch(before, "^[a-f0-9]{40,64}$", RegexOptions.ECMAScript) &&
            Regex.IsMatch(after, "^[a-f0-9]{40,64}$", RegexOptions.ECMAScript) &&
            (Options.SafeGitWorkspace?.Invoke(folder) ?? (ProjectWorkspace.SafeGitWorkspace(folder) is not null)))
        {
            var root = GitReply(folder, ["--no-optional-locks", "-C", folder, "rev-parse", "--show-toplevel"], bytes: 65536);
            if (root?.Status == 0 && Options.Files.LinkedWorkspace(root.Stdout.Trim()) == folder)
            {
                var listed = GitReply(folder, ["--no-optional-locks", "-C", folder, "rev-list", "--max-count=1000", before + ".." + after], bytes: 256 * 1024);
                commits = listed?.Status == 0 ? StringArray(listed.Stdout.Trim().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(id => Regex.IsMatch(id, "^[a-f0-9]{40,64}$", RegexOptions.ECMAScript))) : new JsonArray(after);
            }
        }
        repo["commitIds"] = commits;
        repo["sourceChangesObserved"] = Execution.Truthy(repo["gitReadable"]) && Execution.Truthy(repo["fingerprint"]) && Execution.Truthy(mega["repoBefore"]?["fingerprint"])
            ? JsonValue.Create(!JsonNode.DeepEquals(repo["fingerprint"], mega["repoBefore"]?["fingerprint"])) : null;
        return repo;
    }

    JsonObject Checkpoint(JsonObject item, JsonObject job, JsonObject mega, string reason, IReadOnlyList<string>? interrupted = null)
    {
        var subs = SubTasks(mega); var repo = CurrentRepo(item, mega);
        var cp = new JsonObject { ["id"] = "CP-" + Options.NewId(), ["projectId"] = mega["projectId"]?.DeepClone(),
            ["megaTaskId"] = mega["id"]?.DeepClone(), ["createdAt"] = Options.Now(), ["reason"] = reason,
            ["planRevisionId"] = mega["planRevisionId"]?.DeepClone(), ["repoHead"] = repo["repoHead"]?.DeepClone(),
            ["repoState"] = repo.DeepClone(), ["dirtyFiles"] = repo["dirtyFiles"]?.DeepClone(),
            ["completedSubTaskIds"] = StringArray(subs.Where(s => Execution.Text(s["status"]) == "COMPLETE").Select(s => Execution.Text(s["id"]))),
            ["pendingSubTaskIds"] = StringArray(subs.Where(s => Execution.Text(s["status"]) is "PENDING" or "BLOCKED").Select(s => Execution.Text(s["id"]))),
            ["failedSubTaskIds"] = StringArray(subs.Where(s => Execution.Text(s["status"]) == "FAILED").Select(s => Execution.Text(s["id"]))),
            ["activeAttemptIds"] = StringArray((interrupted ?? []).Concat((mega["interruptedAttemptIds"] as JsonArray ?? []).Select(Execution.Text)).Distinct()),
            ["resultIds"] = StringArray(subs.Where(s => Execution.Truthy(s["resultId"])).Select(s => Execution.Text(s["resultId"]))),
            ["summary"] = $"{subs.Count(s => Execution.Text(s["status"]) == "COMPLETE")}/{subs.Count} slices complete. {reason}.",
            ["nextAction"] = Execution.Truthy(mega["nextAction"]) ? mega["nextAction"]?.DeepClone() : JsonValue.Create("Review remaining work and resume this checkpoint."),
            ["jobId"] = job["id"]?.DeepClone(), ["jobFingerprint"] = JobFingerprint(job), ["at"] = Options.Now() };
        Data.Checkpoints.Add((JsonNode)cp); mega["currentCheckpointId"] = cp["id"]?.DeepClone(); mega["repoAfter"] = repo;
        mega["status"] = "PAUSED"; mega["pauseRequested"] = false;
        Options.RowFor(Execution.Text(mega["projectId"]), Execution.Text(mega["id"]))["checkpoint"] = cp.DeepClone();
        Event(Execution.Text(mega["projectId"]), "CHECKPOINT_SAVED", Execution.Text(cp["summary"]), new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["checkpointId"] = cp["id"]?.DeepClone() });
        Options.Persist(); return cp;
    }

    void Complete(JsonObject item, JsonObject mega)
    {
        mega["status"] = "COMPLETE"; mega["completedAt"] = Options.Now(); mega["repoAfter"] = CurrentRepo(item, mega); mega["deadlineError"] = null;
        mega["nextAction"] = Data.Results.OfType<JsonObject>().LastOrDefault(r => JsonNode.DeepEquals(r["megaTaskId"], mega["id"]))?["nextAction"]?.DeepClone();
        if (!Execution.Truthy(mega["nextAction"])) mega["nextAction"] = "Review the completed results.";
        if (mega["worktreeParts"] is JsonArray { Count: > 0 } parts)
        {
            try
            {
                if (Options.Git is null) throw new IOException("Git unavailable");
                new Worktrees(Options.Git).Cleanup(Execution.Text(item["project"]?["folder"]), Options.Directory, Execution.Text(mega["projectId"]),
                    Execution.Text(mega["id"]), parts.OfType<JsonObject>().Select(p => new Worktrees.Part(Execution.Text(p["folder"]), Execution.Text(p["branch"]), Execution.Text(p["subId"]))).ToArray());
            }
            catch (Exception error) { mega["nextAction"] = "Completed; worktree cleanup needs attention: " + error.Message; }
        }
        Event(Execution.Text(mega["projectId"]), "MEGATASK_COMPLETED", $"Completed {Execution.Text(mega["title"])}. {Execution.Text(mega["repoAfter"]?["disposition"])}.", new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone() });
        try
        {
            foreach (var sub in SubTasks(mega).Where(s => Execution.Text(s["status"]) == "COMPLETE"))
                if (!OutcomeRecorded(mega, sub)) RecordAccepted(mega, sub, PartFor(mega, sub), ResultFor(sub), true, 0);
        }
        catch { }
        try
        {
            var summaries = Data.Results.OfType<JsonObject>().Where(r => JsonNode.DeepEquals(r["megaTaskId"], mega["id"]) && Execution.Text(r["status"]) == "COMPLETE")
                .Select(r => Execution.Text(r["summary"])).Where(text => text.Length > 0).TakeLast(3);
            var summary = string.Join(" ", summaries); if (summary.Length == 0) summary = Execution.Text(mega["title"]);
            var folder = Execution.Text(item["project"]?["folder"]);
            Options.Plan?.Finish(folder, summary, pushed: Options.Plan.Pushed(folder));
        }
        catch { }
        var head = Execution.Text(mega["repoAfter"]?["repoHead"]);
        if (head.Length > 0 && head != Execution.Text(mega["repoBefore"]?["repoHead"]))
            Event(Execution.Text(mega["projectId"]), "GIT_COMMIT_OBSERVED", "Repository HEAD changed: " + head,
                new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["repoHead"] = head }, "commit:" + Execution.Text(mega["projectId"]) + ":" + head);
    }

    JsonObject Alone(Func<JsonObject> work) => Options.Alone is null ? work() : Options.Alone(work);

    public JsonObject Advance(JsonObject item, JsonObject job, IReadOnlyList<JsonObject> parts, bool schedule = true)
        => Alone(() => AdvanceNow(item, job, parts, schedule));

    JsonObject AdvanceNow(JsonObject item, JsonObject job, IReadOnlyList<JsonObject> parts, bool schedule)
    {
        Observe(item);
        var mega = Propose(item, job, parts);
        var subs = Reconcile(mega);
        if (Execution.Text(mega["status"]) == "RUNNING")
        {
            if (subs.All(s => Execution.Text(s["status"]) == "COMPLETE") && AllIntegrated(mega)) Complete(item, mega);
            else if (DeadlineDue(mega))
            {
                if (!schedule) { Paint(mega); Options.Persist(); return Options.RowFor(Execution.Text(mega["projectId"]), Execution.Text(mega["id"])); }
                if (!Execution.Truthy(mega["deadlineReachedAt"]))
                {
                    mega["deadlineReachedAt"] = Options.Now();
                    Event(Execution.Text(mega["projectId"]), "DEADLINE_REACHED",
                        $"Finish by {Execution.Text(mega["deadlineAt"])} reached for {Execution.Text(mega["title"])}.",
                        new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone() }, "deadline:" + Execution.Text(mega["id"]));
                }
                mega["pauseRequested"] = true; Options.Persist();
            }
            else if (subs.Any(s => Execution.Text(s["status"]) == "FAILED"))
            {
                mega["pauseRequested"] = true; mega["nextAction"] = "Review failed results and resume only the remaining work.";
                if (!subs.Any(s => Execution.Text(s["status"]) == "RUNNING")) { Checkpoint(item, job, mega, "worker failure"); mega["status"] = "FAILED"; }
            }
            else if (Execution.Truthy(mega["pauseRequested"]))
            {
                if (!subs.Any(s => Execution.Text(s["status"]) == "RUNNING")) Checkpoint(item, job, mega, "pause after current tasks");
            }
            else if (Execution.Text(mega["authorizedSessionId"]) != Options.SessionId &&
                !subs.Any(s => Execution.Text(s["status"]) == "RUNNING") && subs.Any(s => Execution.Text(s["status"]) != "COMPLETE"))
            {
                mega["nextAction"] = "Resume the remaining work explicitly after backend restart.";
                Checkpoint(item, job, mega, "backend restarted");
            }
            else
            {
                // A shared-folder group has no branches to integrate. Branch integration is
                // performed at this same boundary by the worktree lifecycle slice.
                if (schedule && !Execution.Truthy(mega["awaitingIntegration"]) && mega["activeGroup"] is JsonArray { Count: > 0 } groupIds &&
                    groupIds.All(id => subs.Any(s => JsonNode.DeepEquals(s["id"], id) && Execution.Text(s["status"]) == "COMPLETE")) &&
                    !(mega["worktreeParts"] as JsonArray ?? []).OfType<JsonObject>().Any(p => groupIds.Any(id => JsonNode.DeepEquals(id, p["subId"])))) mega["activeGroup"] = null;
                if (schedule && (mega["activeGroup"] as JsonArray)?.Count is null or 0)
                {
                    var group = ParallelBuilds(mega);
                    if (group.Count > 0) mega["activeGroup"] = StringArray(group.Select(s => Execution.Text(s["id"])));
                }
                foreach (var sub in (schedule ? subs.Where(s => Execution.Text(s["status"]) == "PENDING") : []))
                {
                    if (DeadlineDue(mega)) break;
                    var active = mega["activeGroup"] as JsonArray;
                    if (active is { Count: > 0 } && !active.Any(id => JsonNode.DeepEquals(id, sub["id"])) && Execution.Text(sub["type"]) != "INTEGRATION") continue;
                    if (Execution.Text(sub["type"]) != "INTEGRATION" && (sub["dependencies"] as JsonArray ?? []).Any(id =>
                        (mega["worktreeParts"] as JsonArray ?? []).OfType<JsonObject>().Any(p => JsonNode.DeepEquals(p["subId"], id)) &&
                        !(mega["integratedSubIds"] as JsonArray ?? []).Any(done => JsonNode.DeepEquals(done, id)))) continue;
                    if (StepRole(sub) == "Verify" && subs.Any(other => !ReferenceEquals(other, sub) && StepRole(other) == "Build" && Execution.Text(other["status"]) != "COMPLETE")) continue;
                    if (subs.Count(s => Execution.Text(s["status"]) == "RUNNING") >= Execution.MaxParallel) break;
                    if (DependsOnComplete(sub, Data)) Launch(item, job, mega, sub);
                }
                Reconcile(mega);
                if (Execution.Text(mega["status"]) == "RUNNING" && !DeadlineDue(mega))
                {
                    if (subs.All(s => Execution.Text(s["status"]) == "COMPLETE") && AllIntegrated(mega)) Complete(item, mega);
                    else if (subs.Any(s => Execution.Text(s["status"]) == "BLOCKED") && !subs.Any(s => Execution.Text(s["status"]) == "RUNNING") &&
                        !subs.Any(s => Execution.Text(s["status"]) == "PENDING" && StepRole(s) == "Build" && DependsOnComplete(s, Data))) Checkpoint(item, job, mega, "blocked worker");
                }
            }
        }
        Paint(mega); Options.Persist();
        return Options.RowFor(Execution.Text(mega["projectId"]), Execution.Text(mega["id"]));
    }

    public const int MaxFixRounds = 2;

    /// <summary>The stopped steps of this work that their own worker reported as not right, when the crew can still correct
    /// them: none when a step was stopped, crashed or never ran, when the owner is needed, or when the rounds are used up.</summary>
    public IReadOnlyList<JsonObject> StepsToFix(JsonObject mega)
    {
        if (Number(mega["fixRounds"]) >= MaxFixRounds) return [];
        var stopped = SubTasks(mega).Where(sub => Execution.Text(sub["status"]) is "FAILED" or "BLOCKED").ToList();
        var results = stopped.Select(ResultOf).OfType<JsonObject>().ToList();
        return results.Count < stopped.Count || stopped.Any(sub => StepRole(sub) is not ("Build" or "Verify"))
            || results.Any(result => Execution.Text(result["evidenceKind"]) == "TECHNICAL") || OwnerNeeds.In(results).Count > 0 ? [] : stopped;
    }

    JsonObject? ResultOf(JsonObject sub) => Execution.Truthy(sub["resultId"])
        ? Data.Results.OfType<JsonObject>().LastOrDefault(result => JsonNode.DeepEquals(result["resultId"], sub["resultId"])) : null;

    /// <summary>Gives each step to correct its own report, for the Resume that follows. The second time another model takes it.</summary>
    public int PrepareFix(JsonObject mega, IReadOnlyList<JsonObject> steps)
    {
        var round = (int)Number(mega["fixRounds"]) + 1;
        mega["fixRounds"] = round;
        foreach (var sub in steps)
        {
            var result = ResultOf(sub); var from = Execution.Text(sub["assignedModelId"]);
            var found = (result?["blockers"] as JsonArray ?? []).Select(Execution.Text).Prepend(Execution.Text(result?["summary"])).Where(text => text.Length > 0).Distinct();
            sub["takeover"] = new JsonObject { ["fix"] = true, ["fromModelId"] = from, ["at"] = Options.Now(),
                ["filesChanged"] = result?["filesChanged"]?.DeepClone() ?? new JsonArray(), ["tests"] = result?["tests"]?.DeepClone() ?? new JsonArray(),
                ["summary"] = string.Join("\n", found) };
            if (round > 1 && sub["goldModel"] is null && Options.Replacement?.Invoke(sub, [from]) is { } next) SwitchModel(sub, next, from);
        }
        Options.Persist();
        return round;
    }

    static string TakeoverText(JsonObject sub)
    {
        if (sub["takeover"] is not JsonObject note) return "";
        var lines = Execution.Truthy(note["fix"]) ? new List<string> { "FIX: this step ran before and stopped because the work is not right yet. Its report is below.",
            "Correct now what it found, also where an earlier step of this work wrote it. Keep what works and do not start over. Then run the checks that failed again. Reporting the same problem without correcting it is not enough." }
            : new List<string> { $"HANDOFF: you take over this step from {Execution.Text(note["fromModelId"])}, which was stopped before finishing.",
            "Continue from the current state of the project folder. Do not start over: first look at what is already there (git status and the files below), keep what works, then finish the step." };
        if (note["filesChanged"] is JsonArray { Count: > 0 } files) lines.Add("Files it changed: " + string.Join(", ", files.Select(Execution.Text)));
        if (note["tests"] is JsonArray { Count: > 0 } tests) lines.Add("Tests it reported: " + string.Join("; ", tests.Select(test => test is JsonObject obj ?
            string.Join(" ", new[] { Execution.Text(obj["command"]), Execution.Text(obj["status"]) }.Where(text => text.Length > 0)) : Execution.Text(test))));
        if (Execution.Truthy(note["summary"])) lines.Add("Its last report: " + Execution.Text(note["summary"]));
        if (Execution.Truthy(note["logTail"])) lines.Add("Its last activity (log tail):\n" + Execution.Text(note["logTail"]));
        return string.Join("\n", lines) + "\n\n";
    }

    // A finished step that stops for evidence no worker can make here sends the work round again (job 54 part 3,
    // 2 December 2026: an hour of work reported BLOCKED only for CI on other systems).
    const string NotABlocker = "What you cannot do here is not a blocker: CI on other systems (the Windows, macOS and Linux runs on GitHub), a test the owner runs by hand, a push, a pull request or a merge. A main branch that moved on after this work started is not one either: go on from the commit you have, do not merge or rebase, and say it in your summary. Do not stop or report BLOCKED for them. If your work is done and the checks you can run here pass, finish with status COMPLETE and list them in your summary under \"For the owner to check:\". If you cannot go on without something only the owner can give (a permission, a program to install, a key, a sign-in, a choice), first find out everything that is missing, not only the first thing. Then finish with status BLOCKED and put each request in blockers as an entry of its own that starts with \"Needs the owner:\", in plain words, with the exact command when there is one to run. If a command says python and this computer has only python3, run it with python3: it is the same check. Planwharf ends a command (exit 137) that takes too much memory, starts too many processes or runs too long: change it before you run it again.";

    JsonObject? LocalStepRunning(JsonObject except) => Data.SubTasks.OfType<JsonObject>().FirstOrDefault(other => !ReferenceEquals(other, except)
        && Execution.Text(other["status"]) == "RUNNING" && LocalModels.IsProvider(Execution.Text(other["provider"])));

    void Launch(JsonObject item, JsonObject job, JsonObject mega, JsonObject sub)
    {
        var projectId = Execution.Text(mega["projectId"]); var megaId = Execution.Text(mega["id"]);
        var row = Options.RowFor(projectId, megaId); var assigned = Execution.Text(sub["assignedModelId"]);
        var requested = Model(assigned, projectId);
        if (requested is not null && (!Execution.Truthy(requested["enabled"]) || requested["available"]?.ToJsonString() == "false")) requested = null;
        if (requested is not null && (!JsonNode.DeepEquals(requested["provider"], sub["proposedProvider"]) ||
            !JsonNode.DeepEquals(requested["cli"], sub["proposedCli"])))
        { sub["status"] = "BLOCKED"; mega["nextAction"] = "Review changed provider/model configuration before continuing."; return; }
        var worker = Options.ResolveWorker is null ? requested : Options.ResolveWorker(requested, sub);
        if (worker is not null && Execution.Text(worker["id"]) != assigned)
        {
            var from = assigned; assigned = Execution.Text(worker["id"]);
            sub["fallbackFrom"] = from; sub["assignedModelId"] = assigned;
            sub["proposedProvider"] = worker["provider"]?.DeepClone(); sub["proposedCli"] = worker["cli"]?.DeepClone();
            Event(projectId, "MODEL_USAGE_FALLBACK", $"Switched from {from} to {assigned}: the assigned model is out of quota, disabled or no longer has this role.",
                new JsonObject { ["megaTaskId"] = megaId, ["subTaskId"] = sub["id"]?.DeepClone(), ["fromModelId"] = from, ["modelId"] = assigned });
            Options.Persist();
        }
        if (worker is null || Options.SpawnWorker is null ||
            (Options.WorkerEligible is not null && !Options.WorkerEligible(worker, sub)))
        {
            var why = Options.SpawnWorker is not null ? Options.ExplainNoWorker?.Invoke(requested, sub) : null;
            if (Execution.Truthy(why?["waiting"]))
            { sub["status"] = "PENDING"; sub.Remove("waitingOn"); sub["waitingFor"] = why?["message"]?.DeepClone(); mega["nextAction"] = why?["message"]?.DeepClone(); return; }
            sub["status"] = "BLOCKED"; sub["waitingFor"] = null;
            mega["nextAction"] = Execution.Truthy(why?["message"]) ? why?["message"]?.DeepClone() :
                JsonValue.Create($"Enable the exact worker {assigned}, verify its remaining quota, and resume.");
            return;
        }
        // One graphics card: one local worker at a time, in all the projects. When another project has it, another model of
        // the team takes this step (owner, 22 December 2026). In the same project, or with nobody else free, it waits.
        if (LocalModels.Is(worker) && LocalStepRunning(sub) is { } running)
        {
            var elsewhere = Data.MegaTasks.OfType<JsonObject>().FirstOrDefault(m => JsonNode.DeepEquals(m["id"], running["megaTaskId"]));
            // A Gold step and a research keep the model they were given.
            var free = elsewhere is not null && Execution.Text(elsewhere["projectId"]) != projectId && sub["goldModel"] is null && Execution.Text(sub["type"]) != "RESEARCH"
                ? Options.Replacement?.Invoke(sub, ModelsIn(projectId).Where(LocalModels.Is).Select(m => Execution.Text(m["id"])).ToArray()) : null;
            if (free is not null && !LocalModels.Is(free) && (Options.WorkerEligible is null || Options.WorkerEligible(free, sub)))
            {
                var from = assigned; assigned = Execution.Text(free["id"]); worker = free;
                SwitchModel(sub, free, from);
                Event(projectId, "MODEL_USAGE_FALLBACK", Strings.Format("Switched from {0} to {1}: the local model is working on another project.", from, assigned),
                    new JsonObject { ["megaTaskId"] = megaId, ["subTaskId"] = sub["id"]?.DeepClone(), ["fromModelId"] = from, ["modelId"] = assigned });
                Options.Persist();
            }
        }
        if (LocalModels.Is(worker) && LocalStepRunning(sub) is not null)
        {
            var busy = Strings.T("The local model is busy with another step: this one starts when it finishes.");
            sub["status"] = "PENDING"; sub["waitingOn"] = "local"; sub["waitingFor"] = busy; mega["nextAction"] = busy; return;
        }
        var previousWaiting = Execution.Text(sub["waitingFor"]);
        sub["waitingFor"] = null; sub.Remove("waitingOn");
        if (!JsonNode.DeepEquals(worker["provider"], sub["proposedProvider"]) || !JsonNode.DeepEquals(worker["cli"], sub["proposedCli"]))
        { sub["status"] = "BLOCKED"; mega["nextAction"] = "Review changed provider/model configuration and explicitly reassign this slice on Resume."; return; }
        if (Execution.Text(sub["type"]) == "RESEARCH" && ProviderAdapters.AdapterFor(worker)?.SourceProtectedResearch != true)
        { sub["status"] = "BLOCKED"; mega["nextAction"] = "Source-protected research is not supported by this adapter."; return; }
        // Job 75a: the last safe boundary before a worker starts. Missing or unknown project tools leave the
        // step waiting (no attempt is claimed, nothing is spawned); it starts by itself once the tools are there.
        if (Execution.Text(sub["type"]) != "RESEARCH" && !Execution.Truthy(mega["detached"]) && Options.PrerequisiteBlock is not null
            && Options.PrerequisiteBlock(projectId, item["project"]?["folder"]?.GetValue<string>()) is { Length: > 0 } toolsMissing)
        { sub["status"] = "PENDING"; sub["waitingOn"] = "tools"; sub["waitingFor"] = toolsMissing; mega["nextAction"] = toolsMissing; return; }
        if (!string.IsNullOrEmpty(previousWaiting) && Execution.Text(mega["nextAction"]) == previousWaiting)
            mega["nextAction"] = null;
        var claim = Options.ClaimAttempt(new JsonObject { ["taskId"] = sub["id"]?.DeepClone(),
            ["projectId"] = Execution.Truthy(mega["detached"]) ? "research:" + megaId : projectId,
            ["modelId"] = worker["id"]?.DeepClone(), ["candidates"] = new JsonArray(ModelsIn(projectId).Select(m => (JsonNode?)m.DeepClone()).ToArray()),
            ["megaTaskId"] = megaId, ["subTaskId"] = sub["id"]?.DeepClone(), ["research"] = Execution.Truthy(mega["detached"]) });
        if (!Execution.Truthy(claim["ok"]))
        { sub["status"] = "BLOCKED"; mega["nextAction"] = claim["reason"]?.DeepClone(); return; }
        var attemptId = Execution.Text(claim["attempt"]?["id"]);
        var projectFolder = item["project"]?["folder"]?.GetValue<string>();
        var research = Execution.Text(sub["type"]) == "RESEARCH";
        // Match JavaScript: proposals check the linked folder, but additions bypass that
        // check. The injected launcher remains responsible for accepting a dispatch.
        var folder = research ? Path.Combine(Options.Directory, "research", megaId, attemptId) : projectFolder;
        Worktrees.Part? worktree = null;
        if (!research && folder is not null && Execution.Text(sub["type"]) == "IMPLEMENTATION" && ParallelBuilds(mega).Any(s => ReferenceEquals(s, sub)))
        {
            try
            {
                if (Options.CreateWorktree is not null) worktree = Options.CreateWorktree(folder, Options.Directory, projectId, megaId, Execution.Text(sub["id"]), PartIndex(mega, sub, null, null, null));
                else if (Options.Git is not null)
                {
                    var trees = new Worktrees(Options.Git);
                    if (trees.Repository(folder))
                    {
                        var workBranch = trees.Git(folder, "branch", "--show-current");
                        worktree = trees.Create(folder, Options.Directory, projectId, megaId,
                            Execution.Text(sub["id"]), PartIndex(mega, sub, trees, folder, workBranch), workBranch);
                    }
                }
            }
            catch (Exception error)
            {
                var failedPart = new JsonObject { ["attemptId"] = attemptId, ["exitPath"] = "", ["logPath"] = "", ["structuredResultPath"] = "",
                    ["projectFolder"] = projectFolder, ["folder"] = projectFolder };
                Collect(mega, sub, failedPart, Technical(mega, sub, failedPart, "FAILED", "Worktree creation failed: " + error.Message));
                return;
            }
            if (worktree is not null)
            {
                folder = worktree.Folder;
                mega["worktreeParts"] ??= new JsonArray();
                if (!((JsonArray)mega["worktreeParts"]!).OfType<JsonObject>().Any(p => Execution.Text(p["subId"]) == Execution.Text(sub["id"])))
                    ((JsonArray)mega["worktreeParts"]!).Add((JsonNode)new JsonObject { ["subId"] = sub["id"]?.DeepClone(), ["folder"] = folder, ["branch"] = worktree.Branch });
            }
        }
        if (research) Options.Files.CreateDirectory(folder!);
        var resultPath = research ? Path.Combine(folder!, "result.txt") : Path.Combine(Options.Directory, "results", attemptId + ".txt");
        var structured = research ? Path.Combine(folder!, "result.json") : Path.Combine(Options.Directory, "results", attemptId + ".json");
        var part = new JsonObject { ["projectFolder"] = projectFolder, ["modelId"] = worker["id"]?.DeepClone(),
            ["label"] = worker["label"]?.DeepClone(), ["provider"] = worker["provider"]?.DeepClone(), ["cli"] = worker["cli"]?.DeepClone(),
            ["subTaskId"] = sub["id"]?.DeepClone(), ["megaTaskId"] = megaId, ["attemptId"] = attemptId, ["slice"] = sub["title"]?.DeepClone(),
            ["resultPath"] = resultPath, ["structuredResultPath"] = structured,
            ["exitPath"] = research ? Path.Combine(folder!, "exit.json") : Path.Combine(Options.Directory, "results", attemptId + ".exit.json"),
            ["logPath"] = Path.Combine(Options.Directory, "logs", attemptId + ".log"), ["folder"] = folder,
            ["pid"] = null, ["alive"] = false, ["startedAt"] = Options.Now(), ["sessionId"] = Options.SessionId };
        if (worktree is not null)
        {
            part["branch"] = worktree.Branch;
            if (Options.Git is not null) part["baseHead"] = new Worktrees(Options.Git).Git(folder!, "rev-parse", "HEAD");
        }
        else if (Execution.Truthy(mega["savedHead"])) part["savedHead"] = mega["savedHead"]!.DeepClone();
        Options.Files.CreateDirectory(Path.GetDirectoryName(resultPath)!);
        Options.Files.Write(resultPath, Encoding.UTF8.GetBytes("STATUS: WATCHING\n"));
        Options.AttachAttemptResult(new JsonObject { ["attemptId"] = attemptId, ["resultPath"] = structured });
        Options.FreezeSavingMode?.Invoke(projectId, sub);
        sub["attemptIds"] ??= new JsonArray(); ((JsonArray)sub["attemptIds"]!).Add((JsonNode)JsonValue.Create(attemptId)!);
        sub["status"] = "RUNNING"; sub["provider"] = worker["provider"]?.DeepClone(); sub["cli"] = worker["cli"]?.DeepClone();
        row["dispatch"] ??= new JsonArray();
        var dispatch = (JsonArray)row["dispatch"]!;
        for (var i = dispatch.Count - 1; i >= 0; i--) if (Execution.Text(dispatch[i]?["subTaskId"]) == Execution.Text(sub["id"])) dispatch.RemoveAt(i);
        dispatch.Add((JsonNode)part);
        row["attemptId"] = attemptId; row["modelId"] = worker["id"]?.DeepClone(); row["resultPath"] = resultPath;
        Options.Persist();
        var handoff = new JsonObject { ["megaTask"] = mega.DeepClone(),
            ["subTasks"] = new JsonArray(SubTasks(mega).Select(s => (JsonNode?)s.DeepClone()).ToArray()),
            ["results"] = new JsonArray(Data.Results.OfType<JsonObject>().Where(r => Execution.Text(r["megaTaskId"]) == megaId).Select(r => (JsonNode?)r.DeepClone()).ToArray()),
            ["checkpoint"] = Data.Checkpoints.OfType<JsonObject>().FirstOrDefault(c => Execution.Text(c["id"]) == Execution.Text(mega["currentCheckpointId"]))?.DeepClone(),
            ["notes"] = new JsonArray((item["home"]?["notes"] as JsonArray ?? []).OfType<JsonObject>().Where(n => Execution.Truthy(n["aiRelevant"])).Select(n => (JsonNode?)n.DeepClone()).ToArray()) };
        if (handoff["checkpoint"] is null) handoff.Remove("checkpoint");
        // A step made before this rule, or resumed, gets its evidence folder at launch too.
        if (sub["scope"] is JsonArray { Count: > 0 } planned)
            WithEvidence(planned, Execution.Text(sub["detail"]) + "\n" + (job.ContainsKey("detail") ? job["detail"]?.ToString() ?? "" : ""));
        var scope = sub["scope"] is JsonArray { Count: > 0 } scopes
            ? $"\n\nYour scope: change only these files or folders, relative to {(worktree is null ? "the project folder" : "this worker folder")}: {string.Join(", ", scopes.Select(Execution.Text))}. {(worktree is null ? "Other workers are changing other files in this folder at the same time." : "Other workers have their own folders.")} A change outside your scope stops your part. Tests or checks that fail outside your scope are not yours to fix: if your own work is done and its tests pass, finish with status COMPLETE and list those failures in your summary under \"Outside my scope:\"; the part that wires the work together, or Verify, fixes them."
            : "";
        if (scope.Length > 0 && sub["scopeViolation"] is JsonArray { Count: > 0 } violations)
            scope += $"\nLast time this part was stopped for changing files outside its scope: {string.Join(", ", violations.Select(Execution.Text))}. Do not touch them: if the work needs them, say so in your result and stop.";
        var asked = research ? "" : Options.OwnerRequest?.Invoke(item) ?? "";
        if (asked.Length > 0) asked = "\n\n" + asked + "\nDo only the SubTask below; the request is there so that what you build is what was asked.";
        var answers = research ? "" : Options.OwnerAnswers?.Invoke(projectId) ?? "";
        if (answers.Length > 0) asked += "\n\n" + answers;
        var detail = TakeoverText(sub) + $"{(job.ContainsKey("detail") ? job["detail"]?.ToString() ?? "null" : "undefined")}{asked}\n\nSubTask: {(sub.ContainsKey("detail") ? sub["detail"]?.ToString() ?? "null" : "undefined")}{scope}{(research ? "" : "\n\n" + NotABlocker + SavedSteps(mega))}\n\n" +
            (research ? $"Source project (read only for research): {projectFolder ?? "null"}" : $"Project folder (work here): {folder ?? "null"}") +
            "\n\nDurable handoff:\n" + handoff.ToJsonString(Execution.Json);
        var request = (JsonObject)part.DeepClone();
        request["linkedFolder"] = projectFolder; request["projectId"] = projectId; request["worker"] = worker.DeepClone();
        request["resultId"] = "R-" + attemptId;
        request["job"] = new JsonObject { ["title"] = sub["title"]?.DeepClone(), ["kind"] = research ? "research" :
            Execution.Text(sub["type"]) == "AUDIT" ? "audit" : Execution.Text(job["kind"]), ["detail"] = detail };
        if (!research && Execution.Text(sub["type"]) != "AUDIT" && !job.ContainsKey("kind")) request["job"]!.AsObject().Remove("kind");
        try
        {
            var launched = Options.SpawnWorker!(request);
            if (launched["pid"] is not JsonValue pidValue || !pidValue.TryGetValue<int>(out var pid) || pid <= 0)
                throw new InvalidOperationException("Worker did not start.");
            part["pid"] = pid; part["alive"] = true; part["observedAlive"] = true;
            part["logPath"] = Execution.Truthy(launched["logPath"]) ? launched["logPath"]?.DeepClone() : part["logPath"]?.DeepClone();
            row["workerPid"] = pid; row["workerLog"] = part["logPath"]?.DeepClone();
            var cost = double.TryParse(worker["cost"]?.ToJsonString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var rate) ? rate : 1;
            StepUsage.Add(Options.Store, assigned, cost, Options.Now());
            Event(projectId, "SUBTASK_STARTED", $"{Execution.Text(worker["label"] ?? worker["id"])} started {Execution.Text(sub["title"])}.",
                new JsonObject { ["megaTaskId"] = megaId, ["subTaskId"] = sub["id"]?.DeepClone(), ["attemptId"] = attemptId,
                    ["provider"] = worker["provider"]?.DeepClone(), ["cli"] = worker["cli"]?.DeepClone() });
        }
        catch (Exception error)
        {
            Collect(mega, sub, part, Technical(mega, sub, part, "FAILED", "Worker launch failed: " + error.Message));
        }
        Options.Persist();
    }

    public JsonObject Stop(JsonObject item, JsonObject job, string megaTaskId, bool graceful = false, string reason = "stop")
        => Alone(() => StopNow(item, job, megaTaskId, graceful, reason));

    JsonObject StopNow(JsonObject item, JsonObject job, string megaTaskId, bool graceful, string reason)
    {
        var projectId = Execution.Text(item["project"]?["id"]);
        var mega = Target(projectId, megaTaskId);
        if (Execution.Text(mega["taskId"]) != Execution.Text(job["id"])) throw new InvalidOperationException("MegaTask does not belong to the current job.");
        if (Execution.Text(mega["status"]) != "RUNNING") throw new InvalidOperationException("MegaTask is not running.");
        mega["pauseRequested"] = true;
        if (graceful) { mega["nextAction"] = "Finish active slices, then save a checkpoint."; Paint(mega); Options.Persist(); return mega; }
        Reconcile(mega);
        var active = SubTasks(mega).Where(sub => Execution.Text(sub["status"]) == "RUNNING").ToArray();
        var interrupted = active.Select(sub => (sub["attemptIds"] as JsonArray)?.LastOrDefault()?.GetValue<string>() ?? "").Where(id => id.Length > 0).Distinct().ToArray();
        var prevInterrupted = (mega["interruptedAttemptIds"] as JsonArray ?? []).Select(Execution.Text);
        mega["interruptedAttemptIds"] = StringArray(prevInterrupted.Concat(interrupted).Distinct());
        var failures = new List<string>();
        var row = Options.RowFor(projectId, Execution.Text(mega["id"]));
        foreach (var sub in active)
        {
            var part = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(p => JsonNode.DeepEquals(p["subTaskId"], sub["id"]));
            if (part is null) continue;
            try
            {
                if (Execution.Truthy(part["alive"]))
                {
                    var pid = (int)Number(part["pid"]);
                    var terminated = Options.KillWorker?.Invoke(pid);
                    if ((Options.IsProcessAlive?.Invoke(pid) ?? false) || (terminated != true && Options.IsProcessAlive is null))
                    {
                        failures.Add(pid.ToString());
                        continue;
                    }
                }
            }
            catch (Exception error) { failures.Add($"{part["pid"]}: {error.Message}"); continue; }
            part["alive"] = false; part["observedAlive"] = false;
            var partial = ReadJson(Execution.Text(part["structuredResultPath"]));
            var result = ValidatedResult(mega, sub, part);
            var valid = result is not null && (Execution.Text(sub["type"]) != "RESEARCH" || Execution.Text(result["status"]) != "COMPLETE" || ReportExists(result, part));
            var identity = Identity(mega, sub, Execution.Text(part["attemptId"]));
            var validPartial = partial is not null && WorkerResult.ValidateResult(partial, identity) ? partial : null;
            var tech = Technical(mega, sub, part, "BLOCKED", reason == "deadline" ? "Interrupted at the Finish by deadline; partial evidence retained." : "Interrupted by Stop; partial evidence retained.", validPartial);
            Collect(mega, sub, part, valid ? result! : tech);
        }
        row["workerAlive"] = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().Any(p => Execution.Truthy(p["alive"]));
        var monitoring = row["monitoring"] as JsonObject ?? new JsonObject();
        monitoring["alive"] = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().Count(p => Execution.Truthy(p["alive"]));
        row["monitoring"] = monitoring;
        if (failures.Count > 0)
        {
            Options.Persist();
            throw new InvalidOperationException($"Could not terminate worker process tree(s): {string.Join(", ", failures)}. Scheduling is paused; these processes are still active.");
        }
        mega["deadlineError"] = null;
        if (Execution.Truthy(mega["deadlineReachedAt"]) && !Execution.Truthy(mega["deadlineHonoredAt"]))
            mega["deadlineHonoredAt"] = Options.Now();
        if (reason == "deadline" && SubTasks(mega).All(sub => Execution.Text(sub["status"]) == "COMPLETE"))
        {
            Complete(item, mega); Paint(mega); Options.Persist(); return mega;
        }
        mega["nextAction"] = reason == "deadline" ? "Deadline reached. Review partial results and explicitly resume this checkpoint to continue beyond the original deadline." : "Review remaining slices and resume this checkpoint.";
        Checkpoint(item, job, mega, reason, interrupted); Paint(mega); Options.Persist(); return mega;
    }

    public JsonObject StopWorker(JsonObject item, JsonObject job, string megaTaskId, int pid)
    {
        var projectId = Execution.Text(item["project"]?["id"]);
        var mega = Target(projectId, megaTaskId);
        if (Execution.Text(mega["status"]) != "RUNNING" || Execution.Text(mega["taskId"]) != Execution.Text(job["id"]))
            throw new InvalidOperationException("Worker does not belong to this running MegaTask.");
        var row = Options.RowFor(projectId, Execution.Text(mega["id"]));
        var part = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(p => (int)Number(p["pid"]) == pid && Execution.Truthy(p["alive"]));
        var sub = part is null ? null : SubTasks(mega).FirstOrDefault(s => JsonNode.DeepEquals(s["id"], part["subTaskId"]) && Execution.Text(s["status"]) == "RUNNING");
        if (sub is null || part is null) throw new InvalidOperationException("Worker is no longer active on this project.");
        mega["pauseRequested"] = true; Options.Persist();
        if (Options.KillWorker is null || !Options.KillWorker(pid) || (Options.IsProcessAlive?.Invoke(pid) ?? false))
            throw new InvalidOperationException("Could not terminate the worker process tree. Scheduling is paused.");
        part["alive"] = false; part["observedAlive"] = false;
        var partial = ReadJson(Execution.Text(part["structuredResultPath"]));
        var identity = Identity(mega, sub, Execution.Text(part["attemptId"]));
        var validPartial = partial is not null && WorkerResult.ValidateResult(partial, identity) ? partial : null;
        Collect(mega, sub, part, Technical(mega, sub, part, "BLOCKED", "Worker stopped by you; remaining workers may finish.", validPartial));
        mega["interruptedAttemptIds"] = StringArray((mega["interruptedAttemptIds"] as JsonArray ?? []).Select(Execution.Text).Append(Execution.Text(part["attemptId"])).Distinct());
        mega["nextAction"] = "Finish other active slices, then resume remaining work from the checkpoint.";
        Options.Persist(); return mega;
    }

    public JsonObject DropWork(JsonObject item, string megaTaskId)
        => Alone(() => DropWorkNow(item, megaTaskId));

    JsonObject DropWorkNow(JsonObject item, string megaTaskId)
    {
        var projectId = Execution.Text(item["project"]?["id"]);
        var mega = Target(projectId, megaTaskId);
        if (SubTasks(mega).Any(sub => Execution.Text(sub["status"]) == "RUNNING"))
            throw new InvalidOperationException("Stop every worker before dropping its worktrees.");
        if (mega["worktreeParts"] is JsonArray { Count: > 0 } parts && Options.Git is not null)
        {
            var folder = Execution.Text(item["project"]?["folder"]);
            new Worktrees(Options.Git).Cleanup(folder, Path.GetFullPath(Options.Directory), projectId, Execution.Text(mega["id"]),
                parts.OfType<JsonObject>().Select(p => new Worktrees.Part(Execution.Text(p["folder"]), Execution.Text(p["branch"]), Execution.Text(p["subId"]))).ToArray(), discardBranches: true);
        }
        return mega;
    }

    public void Restore(string projectId, JsonObject incoming)
    {
        var payload = (JsonObject)incoming.DeepClone();
        foreach (var mega in (payload["megaTasks"] as JsonArray ?? []).OfType<JsonObject>())
            if (Execution.Text(mega["projectId"]) == projectId && !Data.MegaTasks.OfType<JsonObject>().Any(item => JsonNode.DeepEquals(item["id"], mega["id"])))
                Data.MegaTasks.Add((JsonNode)mega.DeepClone());
        var known = Data.MegaTasks.OfType<JsonObject>().Where(mega => Execution.Text(mega["projectId"]) == projectId).Select(m => Execution.Text(m["id"])).ToHashSet();
        foreach (var sub in (payload["subTasks"] as JsonArray ?? []).OfType<JsonObject>())
            if (known.Contains(Execution.Text(sub["megaTaskId"])) && !Data.SubTasks.OfType<JsonObject>().Any(item => JsonNode.DeepEquals(item["id"], sub["id"])))
                Data.SubTasks.Add((JsonNode)sub.DeepClone());
        foreach (var result in (payload["results"] as JsonArray ?? []).OfType<JsonObject>())
            if (known.Contains(Execution.Text(result["megaTaskId"])))
            {
                var resultId = Execution.Text(result["resultId"]);
                var dup = resultId.Length > 0
                    ? Data.Results.OfType<JsonObject>().Any(item => Execution.Text(item["resultId"]) == resultId)
                    : Data.Results.OfType<JsonObject>().Any(item => JsonNode.DeepEquals(item, result));
                if (!dup) Data.Results.Add((JsonNode)result.DeepClone());
            }
        foreach (var cp in (payload["checkpoints"] as JsonArray ?? []).OfType<JsonObject>())
            if (Execution.Text(cp["projectId"]) == projectId && !Data.Checkpoints.OfType<JsonObject>().Any(item => JsonNode.DeepEquals(item["id"], cp["id"])))
                Data.Checkpoints.Add((JsonNode)cp.DeepClone());
        foreach (var ev in (payload["timeline"] as JsonArray ?? []).OfType<JsonObject>())
            if (Execution.Text(ev["projectId"]) == projectId &&
                !Data.Timeline.OfType<JsonObject>().Any(item => JsonNode.DeepEquals(item, ev) ||
                    (Execution.Truthy(ev["id"]) && JsonNode.DeepEquals(item["id"], ev["id"]))))
                Data.Timeline.Add((JsonNode)ev.DeepClone());
        foreach (var mega in Data.MegaTasks.OfType<JsonObject>().Where(mega => Execution.Text(mega["projectId"]) == projectId))
            RecomputeMegaCheckOutcomes(mega);
        var last = Data.MegaTasks.OfType<JsonObject>().LastOrDefault(mega => Execution.Text(mega["projectId"]) == projectId);
        if (last is not null)
        {
            var row = Options.RowFor(projectId, Execution.Text(last["id"]));
            var cp = Data.Checkpoints.OfType<JsonObject>().FirstOrDefault(item => JsonNode.DeepEquals(item["id"], last["currentCheckpointId"])) ??
                Data.Checkpoints.OfType<JsonObject>().LastOrDefault(item => JsonNode.DeepEquals(item["megaTaskId"], last["id"]));
            if (cp is not null) row["checkpoint"] = cp.DeepClone();
            Paint(last);
        }
        Options.Persist();
    }

    public JsonObject CheckpointForUpdate(JsonObject item, JsonObject job, string megaTaskId)
    {
        var projectId = Execution.Text(item["project"]?["id"]);
        var mega = Target(projectId, megaTaskId);
        if (Execution.Text(mega["taskId"]) != Execution.Text(job["id"])) throw new InvalidOperationException("Update checkpoint belongs to another task.");
        if (Execution.Text(mega["status"]) == "RUNNING") return Stop(item, job, megaTaskId, false, "application update");
        if (Execution.Text(mega["status"]) == "COMPLETE") return mega;
        if (!Execution.Truthy(mega["currentCheckpointId"])) Checkpoint(item, job, mega, "application update");
        Paint(mega); Options.Persist(); return mega;
    }

    // A plan revision ID is stored as a number, or as its digits in a string by older notebooks.
    static int? RevisionNumber(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<int>(out var number) ? number
        : value.TryGetValue<string>(out var text) && int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        : null;

    public JsonObject Resume(JsonObject item, JsonObject job, JsonObject request)
        => Alone(() => ResumeNow(item, job, request));

    JsonObject ResumeNow(JsonObject item, JsonObject job, JsonObject request)
    {
        var projectId = Execution.Text(item["project"]?["id"]);
        var choices = Data.Checkpoints.OfType<JsonObject>().Where(cp => Execution.Text(cp["projectId"]) == projectId &&
            new[] { "PAUSED", "FAILED" }.Contains(Execution.Text(Data.MegaTasks.OfType<JsonObject>().FirstOrDefault(mega => JsonNode.DeepEquals(mega["id"], cp["megaTaskId"]))?["status"]))).ToArray();
        var reqMegaId = Execution.Text(request["megaTaskId"]);
        var reqCpId = Execution.Text(request["checkpointId"]);
        if ((reqMegaId.Length == 0 || reqCpId.Length == 0) && choices.Length != 1)
            throw new InvalidOperationException("Choose an explicit MegaTask and checkpoint for this project.");
        var defaultCp = choices.FirstOrDefault();
        var targetCpId = reqCpId.Length > 0 ? reqCpId : Execution.Text(defaultCp?["id"]);
        var targetMegaId = reqMegaId.Length > 0 ? reqMegaId : Execution.Text(defaultCp?["megaTaskId"]);
        var cp = choices.FirstOrDefault(c => Execution.Text(c["id"]) == targetCpId && Execution.Text(c["megaTaskId"]) == targetMegaId);
        if (cp is null) throw new InvalidOperationException("Checkpoint does not belong to this project and MegaTask.");
        var mega = Target(projectId, Execution.Text(cp["megaTaskId"]));
        if (Execution.Text(cp["jobFingerprint"]) != JobFingerprint(job))
            throw new InvalidOperationException("Checkpoint belongs to a different job.");
        Reconcile(mega);
        var folder = Execution.Text(item["project"]?["folder"]);
        var linked = Options.Files.LinkedWorkspace(folder);
        var facts = linked is null ? new JsonObject { ["error"] = "Relink a real local project folder before implementation.", ["git"] = false, ["dirty"] = new JsonArray() } : Options.Inspect(linked);
        var current = Execution.RepoState(folder, facts, Options.Files);
        var revisions = item["revisions"] as JsonArray ?? [];
        var lastRevisionId = RevisionNumber(revisions.LastOrDefault()?["id"]) ?? 0;
        var completedSubIds = new JsonArray(SubTasks(mega).Where(sub => Execution.Text(sub["status"]) == "COMPLETE").Select(sub => (JsonNode?)sub["id"]?.DeepClone()).ToArray());
        var diff = ProjectHistory.CheckpointDiff(cp, current, lastRevisionId, completedSubIds);
        var currentComparable = current["comparable"]?.GetValue<bool>() == true;
        var cpRepo = cp["repoState"] as JsonObject ?? new JsonObject();
        var cpComparable = cpRepo["comparable"]?.GetValue<bool>() == true;
        var currentFingerprint = Execution.Text(current["fingerprint"]);
        var cpFingerprint = Execution.Text(cpRepo["fingerprint"]);
        var cpRevisionId = RevisionNumber(cp["planRevisionId"]) ?? -1;
        var confirmChanges = request["confirmChanges"]?.GetValue<bool>() == true;
        if ((!currentComparable || !cpComparable || currentFingerprint != cpFingerprint || lastRevisionId != cpRevisionId) && !confirmChanges)
        {
            var before = (JsonObject)cpRepo.DeepClone(); before["planRevisionId"] = cp["planRevisionId"]?.DeepClone();
            var curr = (JsonObject)current.DeepClone(); curr["planRevisionId"] = lastRevisionId;
            return new JsonObject
            {
                ["ok"] = false, ["requiresConfirmation"] = true,
                ["reason"] = "Repository or Living Plan changed since the checkpoint. Review changes and explicitly confirm before continuing.",
                ["checkpointId"] = cp["id"]?.DeepClone(), ["megaTaskId"] = mega["id"]?.DeepClone(),
                ["diff"] = diff, ["before"] = before, ["current"] = curr
            };
        }
        if (request.ContainsKey("assignments") && request["assignments"] is not null)
        {
            if (request["assignments"] is not JsonObject assignmentsObj)
                throw new InvalidOperationException("Worker assignments must map SubTask IDs to exact model IDs.");
            foreach (var pair in assignmentsObj)
            {
                var sub = SubTasks(mega).FirstOrDefault(s => Execution.Text(s["id"]) == pair.Key && Execution.Text(s["status"]) != "COMPLETE");
                var modelId = Execution.Text(pair.Value);
                if (sub is null || !ModelsIn(Execution.Text(mega["projectId"])).Any(model => Execution.Text(model["id"]) == modelId && Execution.Truthy(model["enabled"]) && model["available"]?.ToJsonString() != "false" && (Options.WorkerEligible is null || Options.WorkerEligible(model, sub))))
                    throw new InvalidOperationException("Invalid remaining SubTask or exact worker model.");
            }
        }
        var assignments = request["assignments"] as JsonObject;
        foreach (var sub in SubTasks(mega))
        {
            if (Execution.Text(sub["status"]) != "COMPLETE")
            {
                sub["status"] = "PENDING"; sub["resultId"] = null;
                var subId = Execution.Text(sub["id"]);
                if (assignments is not null && assignments.ContainsKey(subId))
                {
                    var assignedId = Execution.Text(assignments[subId]);
                    sub["assignedModelId"] = assignedId;
                    var worker = Model(assignedId, Execution.Text(mega["projectId"]));
                    sub["proposedProvider"] = worker?["provider"]?.DeepClone();
                    sub["proposedCli"] = worker?["cli"]?.DeepClone();
                }
            }
        }
        mega["status"] = "RUNNING"; mega["pauseRequested"] = false; mega["interruptedAttemptIds"] = new JsonArray();
        mega["orchestratorModelId"] = Options.LeadId(); mega["currentCheckpointId"] = cp["id"]?.DeepClone();
        mega["authorizedSessionId"] = Options.SessionId; mega["deadlineError"] = null;
        if (Execution.Text(cp["reason"]) == "deadline" && !Execution.Truthy(mega["deadlineHonoredAt"]))
            mega["deadlineHonoredAt"] = Options.Now();
        Event(projectId, "MEGATASK_RESUMED", $"Resumed {Execution.Text(mega["title"])} from {Execution.Text(cp["id"])}.",
            new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["checkpointId"] = cp["id"]?.DeepClone(), ["orchestratorModelId"] = mega["orchestratorModelId"]?.DeepClone() });
        Options.Persist();
        return new JsonObject { ["ok"] = true, ["megaTaskId"] = mega["id"]?.DeepClone(), ["checkpointId"] = cp["id"]?.DeepClone() };
    }

    static string LogTail(string path, IExecutionFiles files, int max = 3000)
    {
        try
        {
            var bytes = files.Read(path);
            var text = Encoding.UTF8.GetString(bytes);
            if (text.Length > max) text = text[^max..];
            var lines = text.Split('\n');
            return string.Join("\n", lines.Skip(1)).Trim();
        }
        catch { return ""; }
    }

    public JsonObject ReassignRemaining(string projectId, string megaTaskId, JsonObject assignments, string why = "", string by = "lead")
        => Alone(() => ReassignRemainingNow(projectId, megaTaskId, assignments, why, by));

    JsonObject ReassignRemainingNow(string projectId, string megaTaskId, JsonObject assignments, string why, string by)
    {
        var mega = Target(projectId, megaTaskId);
        Reconcile(mega);
        var status = Execution.Text(mega["status"]);
        if (status is "COMPLETE" or "CANCELLED")
            throw new InvalidOperationException($"This work is {status.ToLowerInvariant()}: start new work instead.");
        if (assignments is null || assignments.Count == 0)
            throw new InvalidOperationException("Name at least one step and its model.");
        var changes = new List<(JsonObject Sub, JsonObject Model)>();
        foreach (var pair in assignments)
        {
            var sub = SubTasks(mega).FirstOrDefault(s => Execution.Text(s["id"]) == pair.Key && Execution.Text(s["status"]) != "COMPLETE");
            if (sub is null) throw new InvalidOperationException($"Step {pair.Key} is not a remaining step of this work.");
            var modelId = Execution.Text(pair.Value);
            var model = ModelsIn(projectId).FirstOrDefault(m => Execution.Text(m["id"]) == modelId && Execution.Truthy(m["enabled"]) && m["available"]?.ToJsonString() != "false");
            if (model is null || (Options.WorkerEligible is not null && !Options.WorkerEligible(model, sub)))
                throw new InvalidOperationException($"Model {modelId} cannot take \"{Execution.Text(sub["title"])}\": it must be enabled, have this role in Team and have quota.");
            changes.Add((sub, model));
        }
        var row = Options.RowFor(projectId, Execution.Text(mega["id"]));
        foreach (var (sub, model) in changes.Where(c => Execution.Text(c.Sub["status"]) == "RUNNING"))
        {
            var part = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(item => JsonNode.DeepEquals(item["subTaskId"], sub["id"]) && Execution.Truthy(item["alive"]));
            if (part is null) continue;
            var pid = (int)Number(part["pid"]);
            if (Options.KillWorker is null || !Options.KillWorker(pid) || (Options.IsProcessAlive?.Invoke(pid) ?? false))
                throw new InvalidOperationException($"Could not stop the worker of \"{Execution.Text(sub["title"])}\"; its model was not changed.");
            part["alive"] = false; part["observedAlive"] = false;
            var partial = ReadJson(Execution.Text(part["structuredResultPath"]));
            var identity = Identity(mega, sub, Execution.Text(part["attemptId"]));
            var validPartial = partial is not null && WorkerResult.ValidateResult(partial, identity) ? partial : null;
            var tech = Technical(mega, sub, part, "BLOCKED", $"Model changed to {Execution.Text(model["label"] ?? model["id"])}; the step restarts with it.", validPartial);
            tech["modelChange"] = true;
            Collect(mega, sub, part, tech);
            mega["interruptedAttemptIds"] = StringArray((mega["interruptedAttemptIds"] as JsonArray ?? []).Select(Execution.Text).Append(Execution.Text(part["attemptId"])).Distinct());
        }
        foreach (var (sub, model) in changes)
        {
            var last = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().LastOrDefault(item => JsonNode.DeepEquals(item["subTaskId"], sub["id"]));
            if ((sub["attemptIds"] as JsonArray)?.Count > 0 && Execution.Text(sub["assignedModelId"]) != Execution.Text(model["id"]))
            {
                var result = Data.Results.OfType<JsonObject>().LastOrDefault(item => JsonNode.DeepEquals(item["subTaskId"], sub["id"]));
                var tail = last is not null && Execution.Truthy(last["logPath"]) ? LogTail(Execution.Text(last["logPath"]), Options.Files) : "";
                sub["takeover"] = new JsonObject
                {
                    ["fromModelId"] = sub["assignedModelId"]?.DeepClone(),
                    ["at"] = Options.Now(),
                    ["filesChanged"] = result?["filesChanged"]?.DeepClone() ?? new JsonArray(),
                    ["tests"] = result?["tests"]?.DeepClone() ?? new JsonArray(),
                    ["summary"] = result?["summary"]?.DeepClone() ?? JsonValue.Create(""),
                    ["logTail"] = tail
                };
            }
            sub["assignedModelId"] = model["id"]?.DeepClone();
            sub["proposedProvider"] = model["provider"]?.DeepClone();
            sub["proposedCli"] = model["cli"]?.DeepClone();
            if (Execution.Text(sub["status"]) is "BLOCKED" or "RUNNING")
            {
                sub["status"] = "PENDING";
                sub["resultId"] = null;
            }
        }
        if (Execution.Text(mega["status"]) == "READY_FOR_APPROVAL")
            mega["blockers"] = StringArray(ProposalBlockers(mega));
        var who = by == "user" ? "You assigned" : by == "auto" ? "Planwharf switched" : "Lead assigned";
        Event(projectId, "MEGATASK_ASSIGNED", $"{who} {string.Join(" · ", changes.Select(c => $"{StepRole(c.Sub)}: {Execution.Text(c.Model["label"] ?? c.Model["id"])}"))}.{(why.Length > 0 ? " Why: " + why : "")}",
            new JsonObject { ["megaTaskId"] = megaTaskId });
        Paint(mega); Options.Persist();
        return mega;
    }

    public JsonObject AnswerDecision(string projectId, string decisionId, string answer, string who = "owner")
    {
        var decision = Data.Decisions.OfType<JsonObject>().FirstOrDefault(d => Execution.Text(d["projectId"]) == projectId && Execution.Text(d["id"]) == decisionId);
        if (decision is null) return new JsonObject { ["ok"] = false, ["reason"] = "Decision not found." };
        var subs = SubTasks(new JsonObject { ["id"] = decision["megaTaskId"]?.DeepClone() });
        if (Execution.Truthy(decision["answer"]) && subs.Any(s => Execution.Text(s["status"]) is "RUNNING" or "COMPLETE"))
            return new JsonObject { ["ok"] = false, ["reason"] = "The step that needs this decision has already started." };
        var val = (answer ?? "").Trim();
        decision["answer"] = (val == "accepted" && Execution.Truthy(decision["suggestion"])) ? decision["suggestion"]?.DeepClone() : JsonValue.Create(val.Length > 0 ? val : "yes");
        decision["answeredBy"] = who == "owner" ? "owner" : who;
        decision["answeredAt"] = Options.Now();
        Options.Persist();
        return new JsonObject { ["ok"] = true, ["decision"] = decision.DeepClone() };
    }

    public JsonObject DelegateDecision(string projectId, string decisionId, string leadLabel = "Lead")
    {
        var decision = Data.Decisions.OfType<JsonObject>().FirstOrDefault(d => Execution.Text(d["projectId"]) == projectId && Execution.Text(d["id"]) == decisionId);
        if (decision is null) return new JsonObject { ["ok"] = false, ["reason"] = "Decision not found." };
        decision["answer"] = Execution.Truthy(decision["suggestion"]) ? decision["suggestion"]?.DeepClone() : JsonValue.Create("yes");
        decision["answeredBy"] = $"Decided by {leadLabel}";
        decision["autoReason"] = Execution.Truthy(decision["suggestion"]) ? $"Followed recommended suggestion: {Execution.Text(decision["suggestion"])}" : "Safe default accepted.";
        decision["answeredAt"] = Options.Now();
        Options.Persist();
        return new JsonObject { ["ok"] = true, ["decision"] = decision.DeepClone() };
    }

    public JsonObject AppendAddition(JsonObject item, JsonObject job, string megaTaskId, JsonObject? spec = null)
    {
        spec ??= new JsonObject();
        var projectId = Execution.Text(item["project"]?["id"]);
        var mega = Target(projectId, megaTaskId);
        if (Execution.Text(mega["status"]) == "COMPLETE")
            throw new InvalidOperationException("Work is already complete. Start a new goal instead.");
        Reconcile(mega);
        var subs = SubTasks(mega);
        var verifySub = subs.FirstOrDefault(sub => StepRole(sub) == "Verify");

        List<string>? scope = null;
        if (spec["files"] is JsonArray filesArr && filesArr.Count > 0)
            scope = filesArr.Select(Execution.Text).Select(Execution.Slash).ToList();
        if (scope is null && Execution.Truthy(spec["addition"]))
        {
            var text = Execution.Text(spec["addition"]);
            var matches = Regex.Matches(text, @"`([^`\r\n]+\.[a-zA-Z0-9]+)`");
            if (matches.Count > 0)
                scope = matches.Select(m => Execution.Slash(m.Groups[1].Value.Trim())).ToList();
        }
        if (scope is null && spec["scope"] is JsonArray scopeArr && scopeArr.Count > 0)
            scope = scopeArr.Select(Execution.Text).Select(Execution.Slash).ToList();

        var dependencies = new List<string>();
        var incompleteBuilds = subs.Where(sub => StepRole(sub) == "Build" && Execution.Text(sub["status"]) != "COMPLETE").ToArray();
        if (scope is not null && scope.Count > 0)
        {
            foreach (var other in incompleteBuilds)
            {
                var otherScope = other["scope"] is JsonArray oArr && oArr.Count > 0 ? oArr.Select(Execution.Text).Select(Execution.Slash).ToList() : null;
                if (otherScope is null || otherScope.Any(x => scope.Any(y => x == y || y.StartsWith(x + "/", StringComparison.Ordinal) || x.StartsWith(y + "/", StringComparison.Ordinal))))
                    dependencies.Add(Execution.Text(other["id"]));
            }
        }
        else
        {
            foreach (var other in incompleteBuilds)
                dependencies.Add(Execution.Text(other["id"]));
        }

        JsonObject? worker = null;
        var specModelId = Execution.Text(spec["modelId"]);
        if (specModelId.Length > 0)
        {
            var candidate = ModelsIn(projectId).FirstOrDefault(m => Execution.Text(m["id"]) == specModelId);
            if (candidate is not null && (Options.WorkerEligible is null || Options.WorkerEligible(candidate, new JsonObject { ["type"] = "IMPLEMENTATION" })))
                worker = candidate;
        }
        if (worker is null && Options.Replacement is not null)
        {
            worker = Options.Replacement(new JsonObject { ["type"] = "IMPLEMENTATION", ["title"] = (spec["title"] ?? spec["addition"])?.DeepClone() }, []);
        }
        if (worker is null)
        {
            worker = ModelsIn(projectId).FirstOrDefault(m => Execution.Truthy(m["roles"]?["worker"]) && (Options.WorkerEligible is null || Options.WorkerEligible(m, new JsonObject { ["type"] = "IMPLEMENTATION" })));
        }

        var assignedModelId = Execution.Text(worker?["id"] ?? (JsonNode?)(specModelId.Length > 0 ? JsonValue.Create(specModelId) : JsonValue.Create("unassigned")));
        var proposedProvider = worker?["provider"]?.DeepClone();
        var proposedCli = worker?["cli"]?.DeepClone();

        var newIndex = subs.Count + 1;
        var id = $"{Execution.Text(mega["id"])}-ST-{newIndex:00}";
        var rawAddition = Execution.Text(spec["addition"]);
        var rawTitle = Execution.Text(spec["title"]);
        if (rawTitle.Length == 0 && rawAddition.Length > 0)
        {
            var firstLine = rawAddition.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            rawTitle = Regex.Replace(firstLine, @"^Addition to this work:\s*", "", RegexOptions.IgnoreCase).Trim();
        }
        var title = rawTitle.Length > 120 ? rawTitle[..120] : (rawTitle.Length > 0 ? rawTitle : "Addition to work");
        var detail = Execution.Truthy(spec["addition"]) ? spec["addition"]?.DeepClone() : (spec["detail"] ?? JsonValue.Create(title));

        var newSub = new JsonObject
        {
            ["id"] = id,
            ["megaTaskId"] = mega["id"]?.DeepClone(),
            ["title"] = title,
            ["detail"] = detail,
            ["status"] = "PENDING",
            ["assignedModelId"] = assignedModelId,
            ["attemptIds"] = new JsonArray(),
            ["resultId"] = null,
            ["createdAt"] = Options.Now(),
            ["completedAt"] = null,
            ["type"] = "IMPLEMENTATION",
            ["dependencies"] = StringArray(dependencies.Distinct()),
            ["proposedProvider"] = proposedProvider,
            ["proposedCli"] = proposedCli,
            ["provider"] = null,
            ["cli"] = null
        };
        if (scope is not null)
            newSub["scope"] = StringArray(scope);

        if (verifySub is not null)
        {
            var verifyIdx = Data.SubTasks.IndexOf(verifySub);
            if (verifyIdx >= 0) Data.SubTasks.Insert(verifyIdx, (JsonNode)newSub);
            else Data.SubTasks.Add((JsonNode)newSub);

            var vDeps = verifySub["dependencies"] as JsonArray ?? new JsonArray();
            if (!vDeps.Any(d => Execution.Text(d) == newSub["id"]!.GetValue<string>()))
                vDeps.Add((JsonNode)newSub["id"]!.DeepClone());
            verifySub["dependencies"] = vDeps;

            if (Execution.Text(verifySub["status"]) == "RUNNING")
            {
                var row = Options.RowFor(projectId, Execution.Text(mega["id"]));
                var part = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(p => JsonNode.DeepEquals(p["subTaskId"], verifySub["id"]) && Execution.Truthy(p["alive"]));
                if (part is not null)
                {
                    if (Options.KillWorker is not null)
                    {
                        try { Options.KillWorker((int)Number(part["pid"])); } catch { }
                    }
                    part["alive"] = false;
                    part["observedAlive"] = false;
                    Options.CloseAttempt(new JsonObject { ["attemptId"] = part["attemptId"]?.DeepClone(), ["reason"] = "interrupted by addition" });
                }
                verifySub["status"] = "PENDING";
                verifySub["resultId"] = null;
                verifySub["completedAt"] = null;
            }
            else if (new[] { "COMPLETE", "BLOCKED", "FAILED" }.Contains(Execution.Text(verifySub["status"])))
            {
                verifySub["status"] = "PENDING";
                verifySub["resultId"] = null;
                verifySub["completedAt"] = null;
            }
        }
        else
        {
            Data.SubTasks.Add((JsonNode)newSub);
        }

        // A failed step stops the work as FAILED at a checkpoint; an addition (the repair) resumes it like a pause
        // (owner, 17 December 2026: Resume alone only reran the same failed check).
        if (Execution.Text(mega["status"]) is "PAUSED" or "FAILED")
        {
            var latestCp = Data.Checkpoints.OfType<JsonObject>().Where(cp => JsonNode.DeepEquals(cp["megaTaskId"], mega["id"])).LastOrDefault();
            if (latestCp is not null) mega["currentCheckpointId"] = latestCp["id"]?.DeepClone();
            foreach (var sub in SubTasks(mega))
            {
                if (Execution.Text(sub["status"]) != "COMPLETE")
                {
                    sub["status"] = "PENDING";
                    sub["resultId"] = null;
                }
            }
            mega["status"] = "RUNNING";
            mega["pauseRequested"] = false;
            mega["interruptedAttemptIds"] = new JsonArray();
            // Like Resume: work from before a restart belongs to this session now, or it stops again at once.
            mega["authorizedSessionId"] = Options.SessionId;
            mega["nextAction"] = "Resume with the new addition step.";
            Event(projectId, "MEGATASK_RESUMED", $"Resumed {Execution.Text(mega["title"])} with addition.", new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone() });
        }

        Event(projectId, "SUBTASK_ADDED", $"Added to this work: {title} ({Execution.Text(worker?["label"] ?? worker?["id"] ?? (JsonNode?)JsonValue.Create(assignedModelId))}).",
            new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone(), ["subTaskId"] = newSub["id"]?.DeepClone() });

        var folder = Execution.Text(item["project"]?["folder"]);
        if (folder.Length > 0 && Options.Plan is not null)
        {
            try
            {
                var prev = PlanFile.Parse(PlanFile.Read(folder));
                var allSubs = SubTasks(mega);
                var steps = allSubs.Select(sub =>
                {
                    var modelObj = ModelsIn(projectId).FirstOrDefault(m => Execution.Text(m["id"]) == Execution.Text(sub["assignedModelId"]));
                    var modelLabel = Execution.Text(modelObj?["label"] ?? sub["assignedModelId"]);
                    if (modelLabel.Length == 0) modelLabel = "unassigned";
                    var isDone = Execution.Text(sub["status"]) == "COMPLETE";
                    var isReset = StepRole(sub) == "Verify" && !isDone;
                    var commit = isDone ? Execution.Text(Data.Results.OfType<JsonObject>().FirstOrDefault(r => JsonNode.DeepEquals(r["subTaskId"], sub["id"]))?["summary"] ?? (JsonNode?)JsonValue.Create("committed")) : "";
                    return new PlanStep(
                        Role: StepRole(sub),
                        Model: modelLabel,
                        Title: Execution.Text(sub["title"]),
                        Done: isDone,
                        Reset: isReset,
                        Commit: commit
                    );
                }).ToArray();
                Options.Plan.WritePlan(folder, new PlanSpec(
                    Goal: prev.Goal.Length > 0 ? prev.Goal : Execution.Text(mega["goal"]),
                    Base: prev.Base,
                    Branch: prev.Branch.Length > 0 ? prev.Branch : Options.Plan.CurrentBranch(folder),
                    Steps: steps
                ));
            }
            catch { }
        }

        Paint(mega);
        Options.Persist();

        if (Execution.Text(mega["status"]) == "RUNNING")
        {
            Advance(item, job, [], true);
        }

        return new JsonObject { ["ok"] = true, ["subTask"] = newSub.DeepClone(), ["megaTask"] = mega.DeepClone() };
    }
}

public static class Execution
{
    public const int MaxParallel = 10;
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static string Text(JsonNode? node) => node is null ? "" : node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node.ToJsonString(Json);
    internal static bool Truthy(JsonNode? node) => node is not null && node.GetValueKind() switch
    {
        JsonValueKind.Null or JsonValueKind.False => false,
        JsonValueKind.String => Text(node).Length > 0,
        JsonValueKind.Number => double.TryParse(node.ToJsonString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var n) && n != 0 && !double.IsNaN(n),
        _ => true
    };
    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static string Slash(string file) => Regex.Replace(file.Replace('\\', '/'), @"^\./|/+$", "", RegexOptions.ECMAScript);
    public static ExecutionBridge CreateExecutionBridge(ExecutionOptions options) => new(options);
    public static string NoVerdictPlan(double tries) => tries >= 2 ? "stop" : tries == 1 ? "switch" : "retry-same";

    // The last step checks the whole when it waits for every other step.
    public static string SplitSummary(IReadOnlyList<JsonObject> subs, Func<string, string> label, string why = "")
    {
        var last = subs.LastOrDefault();
        var checkedAll = subs.Count > 1 && subs.Take(subs.Count - 1).All(sub =>
            (last?["dependencies"] as JsonArray)?.Any(id => JsonNode.DeepEquals(id, sub["id"])) == true);
        var built = subs.Count - (checkedAll ? 1 : 0);
        var shape = built == 1 ? "Lead kept the work as one build step" : $"Lead split the work into {built} parts";
        return shape + (checkedAll ? " and a check of the whole" : "") + ": " +
            string.Join(" · ", subs.Select(sub => $"{Text(sub["title"])} ({label(Text(sub["assignedModelId"]))})")) + "." + (why.Length > 0 ? " Why: " + why : "");
    }

    // Exit 0 alone is not delivery: a new commit and in-scope files are required.
    public static JsonObject? DeliveredWithoutVerdict(JsonObject input)
    {
        if (input["exitCode"] is not JsonValue code || code.GetValueKind() != JsonValueKind.Number ||
            !double.TryParse(code.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var exit) || exit != 0) return null;
        var before = Text(input["before"]); var after = Text(input["after"]);
        if (!Truthy(input["folder"]) || before == after || !Regex.IsMatch(before, "^[a-f0-9]{40,64}$") || !Regex.IsMatch(after, "^[a-f0-9]{40,64}$")) return null;
        var files = (input["names"] as JsonArray ?? []).Select(n => Slash(Text(n))).Where(n => n.Length > 0).ToArray();
        if (files.Length == 0) return null;
        if (input["scope"] is JsonArray { Count: > 0 } scope && files.Any(file => !scope.Any(s => file == Slash(Text(s)) || file.StartsWith(Slash(Text(s)) + "/", StringComparison.Ordinal)))) return null;
        return new JsonObject { ["filesChanged"] = new JsonArray(files.Take(40).Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
            ["summary"] = $"Delivered on disk without a structured result: {files.Length} file(s) committed after the step started." };
    }

    public static JsonObject RepoState(string? folder, JsonObject? facts = null, IExecutionFiles? files = null)
    {
        facts ??= new JsonObject(); files ??= new ExecutionFiles();
        var dirty = (JsonArray?)facts["dirty"]?.DeepClone() ?? new JsonArray();
        var contents = new JsonArray();
        long bytes = 0; var comparable = !Truthy(facts["error"]);
        foreach (var entry in dirty)
        {
            var record = Text(entry);
            var prefix = Regex.IsMatch(record, @"^[MADRCU?!] \S", RegexOptions.ECMAScript) ? 2 : 3;
            var name = record[Math.Min(prefix, record.Length)..].Split(" -> ")[^1];
            name = Regex.Replace(name, "^\"|\"$", "");
            var rootPath = Path.GetFullPath(string.IsNullOrEmpty(folder) ? "." : folder);
            var file = Path.GetFullPath(name, rootPath);
            if (!file.StartsWith(rootPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) { comparable = false; continue; }
            try
            {
                var root = files.LinkedWorkspace(folder);
                if (root is null || !ProjectWorkspace.Within(root, files.RealDirectory(Path.GetDirectoryName(file)!))) { comparable = false; continue; }
                var stat = files.Stat(file); bytes += stat.Size;
                if (!stat.IsFile || stat.IsSymbolicLink || bytes > 8 * 1024 * 1024) { comparable = false; continue; }
                contents.Add((JsonNode)new JsonArray(name, Hash(files.Read(file))));
            }
            catch { contents.Add((JsonNode)new JsonArray(name, "unavailable")); comparable = false; }
        }
        var head = new[] { facts["commitId"], facts["lastCommit"], facts["head"] }.FirstOrDefault(Truthy)?.DeepClone();
        var payload = new JsonArray(head?.DeepClone(), dirty.DeepClone(), contents);
        return new JsonObject { ["repoHead"] = head, ["dirtyFiles"] = dirty, ["comparable"] = comparable,
            ["gitReadable"] = Truthy(facts["git"]), ["fingerprint"] = comparable ? Hash(Encoding.UTF8.GetBytes(payload.ToJsonString(Json))) : null,
            ["disposition"] = !Truthy(facts["git"]) ? "NOT APPLICABLE" : dirty.Count > 0 ? "UNCOMMITTED" : "COMMITTED" };
    }

    public static string StepTimesFile(string dir) => Path.Combine(dir, "step-times.jsonl");
    public static IReadOnlyList<JsonObject> ReadStepTimes(string? dir, IExecutionFiles? files = null)
    {
        if (string.IsNullOrEmpty(dir)) return [];
        try { return TimeLeft.ParseHistory(Encoding.UTF8.GetString((files ?? new ExecutionFiles()).Read(StepTimesFile(dir)))); }
        catch { return []; }
    }
    public static void AppendStepTime(string? dir, JsonObject? record, IExecutionFiles? files = null)
    {
        if (string.IsNullOrEmpty(dir) || record is null) return;
        files ??= new ExecutionFiles();
        files.CreateDirectory(dir);
        files.Write(StepTimesFile(dir), Encoding.UTF8.GetBytes(TimeLeft.HistoryText(ReadStepTimes(dir, files).Append(record).ToArray())));
    }
    public static string StepOutcomesFile(string dir) => StepOutcomes.OutcomesFile(dir);
    public static IReadOnlyList<JsonObject> ReadStepOutcomes(string? dir, IExecutionFiles? files = null)
    {
        if (string.IsNullOrEmpty(dir)) return [];
        try
        {
            var rows = new List<JsonObject>();
            foreach (var line in Encoding.UTF8.GetString((files ?? new ExecutionFiles()).Read(StepOutcomesFile(dir))).Split('\n'))
            {
                try { if (StepOutcomes.StepOutcomeRecord(JsonNode.Parse(line) as JsonObject) is { } clean) rows.Add(clean); }
                catch { /* skip corrupted lines */ }
            }
            return rows;
        }
        catch { return []; }
    }
    public static JsonObject? AppendStepOutcome(string? dir, JsonObject? record, IExecutionFiles? files = null)
    {
        if (string.IsNullOrEmpty(dir) || record is null) return null;
        var clean = StepOutcomes.StepOutcomeRecord(record);
        if (clean is null) return null;
        try
        {
            files ??= new ExecutionFiles(); files.CreateDirectory(dir);
            files.Append(StepOutcomesFile(dir), Encoding.UTF8.GetBytes(clean.ToJsonString(Json) + "\n"));
            return clean;
        }
        catch { return null; }
    }
}
