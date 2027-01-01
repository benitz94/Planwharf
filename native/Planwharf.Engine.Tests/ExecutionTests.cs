// Port of engine/execution.cjs owning helper cases.
using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class ExecutionTests
{
    static string Text(JsonNode? node) => node?.ToString() ?? "";
    static JsonObject Obj(string json) => JsonNode.Parse(json)!.AsObject();
    static (ExecutionBridge Bridge, JsonObject Row, List<string> Calls) ProposedBridge(bool launcher = true, Func<string>? newId = null)
    {
        var row = new JsonObject(); var calls = new List<string>();
        var models = new List<JsonObject> { Obj("""{"id":"codex:model-a","provider":"codex","cli":"model-a","label":"A","enabled":true,"available":true}"""),
            Obj("""{"id":"codex:model-b","provider":"codex","cli":"model-b","label":"B","enabled":true,"available":true}""") };
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            IsProcessAlive = _ => true,
            Store = new JsonObject(), Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic",
            RowFor = (_, _) => { calls.Add("row"); return row; },
            Inspect = _ => { calls.Add("inspect"); return Obj("""{"git":false,"dirty":[]}"""); },
            Models = () => models, Now = () => "2026-01-01T00:00:00.000Z", LeadId = () => "codex:lead",
            SessionId = "session-1", Persist = () => calls.Add("persist"),
            SpawnWorker = launcher ? _ => { calls.Add("spawn"); return new JsonObject { ["pid"] = 123 }; } : null,
            Files = new MemoryFiles(), NewId = newId ?? (() => "stable")
        });
        return (bridge, row, calls);
    }

    static JsonObject ProposalItem() => Obj("""{"project":{"id":"p","folder":"synthetic"},"revisions":[{"id":1,"direction":"Build it"}]}""");
    static JsonObject ProposalJob() => Obj("""{"id":"job","title":"Do work","detail":"Implement it","revision_id":1,"kind":"implementation"}""");
    static JsonObject ProposalPart() => Obj("""{"slice":"Build","modelId":"codex:model-a","scope":["engine"]}""");

    [Fact]
    public void Observe_uses_direction_when_a_revision_title_is_empty()
    {
        var (bridge, _, _) = ProposedBridge();

        bridge.Observe(Obj("""{"project":{"id":"p"},"revisions":[{"id":2,"title":"","direction":"Build the harbor"}]}"""));

        Assert.Equal("Living Plan R2: Build the harbor", bridge.Data.Timeline[0]!["summary"]!.GetValue<string>());
    }

    [Fact]
    public void ProposalApprovalPersistsSessionBeforeWorkerLaunch()
    {
        var (bridge, row, calls) = ProposedBridge();
        var mega = bridge.Propose(ProposalItem(), ProposalJob(), [ProposalPart()]);
        Assert.Equal("READY_FOR_APPROVAL", mega["status"]!.GetValue<string>());
        Assert.Equal("MT-stable", row["megaTaskId"]!.GetValue<string>());
        Assert.Equal("codex", bridge.Data.SubTasks[0]!["proposedProvider"]!.GetValue<string>());
        Assert.Equal(["inspect", "row", "persist"], calls.Where(c => c is "inspect" or "row" or "persist"));
        bridge.Approve("p", "MT-stable");
        Assert.Equal("session-1", mega["authorizedSessionId"]!.GetValue<string>());
        Assert.Equal("MT-stable", mega["approvedMegaTaskId"]!.GetValue<string>());
        Assert.Equal(2, calls.Count(c => c == "persist"));
        Assert.DoesNotContain("spawn", calls);
        Assert.Equal("Only a proposed MegaTask can be approved.", Assert.Throws<InvalidOperationException>(() => bridge.Approve("p", "MT-stable")).Message);
    }

    [Fact]
    public void ProposalRejectsForeignOrForwardDependenciesWithoutMutation()
    {
        var (bridge, _, calls) = ProposedBridge();
        var bad = Obj("""{"slice":"Build","modelId":"codex:model-a","dependencies":["foreign"]}""");
        Assert.Equal("Dependencies must reference an earlier SubTask in the same MegaTask.",
            Assert.Throws<InvalidOperationException>(() => bridge.Propose(ProposalItem(), ProposalJob(), [bad])).Message);
        Assert.Empty(bridge.Data.MegaTasks);
        Assert.DoesNotContain("persist", calls);
    }

    [Fact]
    public void ReplanAndReassignRequireUntouchedProposal()
    {
        var (bridge, _, _) = ProposedBridge();
        var mega = bridge.Propose(ProposalItem(), ProposalJob(), [ProposalPart()]);
        bridge.Reassign("p", "MT-stable", ["codex:model-b"], "Quota");
        Assert.Equal("model-b", bridge.Data.SubTasks[0]!["proposedCli"]!.GetValue<string>());
        bridge.Replan("p", "MT-stable", [Obj("""{"slice":"First","modelId":"codex:model-a"}"""),
            Obj("""{"slice":"Check","modelId":"codex:model-b","dependsOn":[0]}""")]);
        Assert.Equal("MT-stable-ST-01", bridge.Data.SubTasks[1]!["dependencies"]![0]!.GetValue<string>());
        bridge.Data.SubTasks[0]!["attemptIds"]!.AsArray().Add("attempt-1");
        Assert.Equal("A step of this proposal already ran.", Assert.Throws<InvalidOperationException>(() =>
            bridge.Replan("p", "MT-stable", [ProposalPart()])).Message);
        bridge.Approve("p", "MT-stable");
        Assert.Equal("Only a proposed MegaTask can be reassigned.", Assert.Throws<InvalidOperationException>(() =>
            bridge.Reassign("p", "MT-stable", ["codex:model-a", "codex:model-b"])).Message);
        Assert.Equal("RUNNING", mega["status"]!.GetValue<string>());
    }

    static JsonObject SplitJob(string id) => Obj("{\"id\":\"" + id + "\",\"title\":\"Part 1\",\"detail\":\"Only part one\",\"revision_id\":1,\"kind\":\"implementation\"}");
    static int Cancelled(ExecutionBridge b) => b.Data.Timeline.OfType<JsonObject>().Count(e => Text(e["type"]) == "MEGATASK_CANCELLED");

    [Fact]
    public void WholeGoalCancelIsIdentityBoundIdempotentAndPreservesExecutionEvidence()
    {
        var (bridge, _, calls) = ProposedBridge();
        var mega = bridge.Propose(ProposalItem(), ProposalJob(), [ProposalPart()]);
        var subs = bridge.Data.SubTasks.ToJsonString();
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForWholeGoal("other", "MT-stable", "job"));
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForWholeGoal("p", "MT-stable", "old-job"));
        var cancelled = bridge.CancelForWholeGoal("p", "MT-stable", "job");
        Assert.Same(mega, cancelled);
        Assert.Equal("GOAL_WHOLE", Text(cancelled["cancelledReason"]));
        Assert.Equal(subs, bridge.Data.SubTasks.ToJsonString());
        Assert.Same(cancelled, bridge.CancelForWholeGoal("p", "MT-stable", "job"));
        Assert.Equal(1, Cancelled(bridge));
        Assert.DoesNotContain("spawn", calls);
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForGoalSplit("p", "MT-stable", "job"));
        var (active, _, _) = ProposedBridge();
        active.Propose(ProposalItem(), ProposalJob(), [ProposalPart()]);
        active.Data.SubTasks[0]!["attemptIds"]!.AsArray().Add("attempt-existing");
        Assert.Throws<InvalidOperationException>(() => active.CancelForWholeGoal("p", "MT-stable", "job"));
        Assert.Equal(0, Cancelled(active));
        Assert.Equal("READY_FOR_APPROVAL", Text(active.Target("p", "MT-stable")["status"]));
    }

    [Fact]
    public void GoalSplitCancelKeepsHistoryAllowsDistinctReplacementAndIsIdempotent()
    {
        var n = 0;
        var (bridge, row, calls) = ProposedBridge(newId: () => n++ == 0 ? "stable" : "next" + n);
        var gold = Obj("""{"id":"codex:model-b","provider":"codex","cli":"model-b"}""");
        var job = ProposalJob(); job["goldModel"] = gold;
        var mega = bridge.Propose(ProposalItem(), job, [ProposalPart()]);
        var firstId = Text(mega["id"]);
        var cancelled = bridge.CancelForGoalSplit("p", firstId, "job", "Part 1 of 3 follows.");
        Assert.Equal("CANCELLED", Text(cancelled["status"]));
        Assert.Equal("GOAL_SPLIT", Text(cancelled["cancelledReason"]));
        Assert.Equal(1, Cancelled(bridge));
        var cancellation = bridge.Data.Timeline.OfType<JsonObject>().Single(e => Text(e["type"]) == "MEGATASK_CANCELLED");
        Assert.Contains("split", Text(cancellation["summary"]));
        Assert.Equal(firstId, Text(cancellation["reference"]!["megaTaskId"]));
        Assert.DoesNotContain("spawn", calls);
        Assert.Contains("persist", calls);
        Assert.Same(cancelled, bridge.CancelForGoalSplit("p", firstId, "job"));
        Assert.Equal(1, Cancelled(bridge));
        Assert.Single(bridge.Data.MegaTasks);
        var sub = Assert.Single(bridge.Data.SubTasks.OfType<JsonObject>());
        Assert.Equal("codex:model-a", Text(sub["assignedModelId"]));
        Assert.Equal("model-a", Text(sub["proposedCli"]));
        Assert.Equal("codex:model-b", Text(sub["goldModel"]!["id"]));
        Assert.Null(row["megaTaskId"]);

        var replacement = bridge.Propose(ProposalItem(), SplitJob("job-part-1"), [ProposalPart()]);
        Assert.NotEqual(firstId, Text(replacement["id"]));
        Assert.Equal("job-part-1", Text(replacement["taskId"]));
        Assert.Equal("READY_FOR_APPROVAL", Text(replacement["status"]));
        Assert.Equal(2, bridge.Data.MegaTasks.Count);
        Assert.Equal("CANCELLED", Text(bridge.Target("p", firstId)["status"]));
        Assert.Equal(Text(replacement["id"]), Text(row["megaTaskId"]));
        Assert.Equal(1, Cancelled(bridge));
    }

    [Fact]
    public void GoalSplitCancelRejectsStaleForeignApprovedAttemptedAndOtherCancelled()
    {
        var (bridge, _, calls) = ProposedBridge();
        bridge.Propose(ProposalItem(), ProposalJob(), [ProposalPart()]);
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForGoalSplit("p", "MT-missing"));
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForGoalSplit("other", "MT-stable"));
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForGoalSplit("p", "MT-stable", "another-job"));
        Assert.Equal("READY_FOR_APPROVAL", Text(bridge.Target("p", "MT-stable")["status"]));
        Assert.Equal(0, Cancelled(bridge));

        bridge.Data.SubTasks[0]!["attemptIds"]!.AsArray().Add("attempt-1");
        Assert.Equal("A step of this proposal already ran.", Assert.Throws<InvalidOperationException>(() =>
            bridge.CancelForGoalSplit("p", "MT-stable", "job")).Message);
        bridge.Data.SubTasks[0]!["attemptIds"]!.AsArray().Clear();
        bridge.Data.SubTasks[0]!["status"] = "RUNNING";
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForGoalSplit("p", "MT-stable"));
        bridge.Data.SubTasks[0]!["status"] = "PENDING";

        bridge.Approve("p", "MT-stable");
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForGoalSplit("p", "MT-stable", "job"));
        Assert.Equal("RUNNING", Text(bridge.Target("p", "MT-stable")["status"]));
        Assert.Equal(0, Cancelled(bridge));
        Assert.DoesNotContain("spawn", calls);

        var (second, _, _) = ProposedBridge();
        second.Propose(ProposalItem(), ProposalJob(), [ProposalPart()]);
        second.Target("p", "MT-stable")["status"] = "CANCELLED";
        Assert.Throws<InvalidOperationException>(() => second.CancelForGoalSplit("p", "MT-stable"));
        Assert.Equal(0, Cancelled(second));
    }

    [Fact]
    public void GoalSplitCancelNeverTouchesAnotherProjectsOrProposalsMegaTask()
    {
        var n = 0;
        var (bridge, _, _) = ProposedBridge(newId: () => n++ == 0 ? "stable" : "next" + n);
        bridge.Propose(ProposalItem(), ProposalJob(), [ProposalPart()]);
        var foreign = Obj("""{"project":{"id":"q","folder":"synthetic"},"revisions":[{"id":1,"direction":"x"}]}""");
        var otherMega = bridge.Propose(foreign, ProposalJob(), [ProposalPart()]);
        bridge.CancelForGoalSplit("p", "MT-stable", "job");
        Assert.Equal("READY_FOR_APPROVAL", Text(otherMega["status"]));
        Assert.Throws<InvalidOperationException>(() => bridge.CancelForGoalSplit("p", Text(otherMega["id"])));
        Assert.Equal(1, Cancelled(bridge));
    }

    [Fact]
    public void AdvanceDispatchesOnlyAfterApprovalAndPersistsOwnedAttemptBeforeSpawn()
    {
        var row = new JsonObject(); var store = new JsonObject(); var calls = new List<string>();
        var files = new MemoryFiles(); var attempt = AttemptEngine.Create(new AttemptIo());
        JsonObject? seen = null;
        ExecutionBridge? bridge = null;
        bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            IsProcessAlive = _ => true,
            Store = store, Attempts = attempt, Directory = "synthetic", Files = files,
            RowFor = (_, _) => row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""),
            Models = () => [Obj("""{"id":"codex:model-a","provider":"codex","cli":"model-a","label":"A","enabled":true,"available":true,"cost":2}""")],
            Now = () => "2026-01-01T00:00:00.000Z", LeadId = () => "codex:lead", SessionId = "session-1",
            NewId = () => "stable", Persist = () => calls.Add("persist"),
            SpawnWorker = request =>
            {
                calls.Add("spawn"); seen = request;
                Assert.True(calls.Count(c => c == "persist") >= 3);
                Assert.Equal("session-1", bridgeForAssertion()!["authorizedSessionId"]!.GetValue<string>());
                Assert.Equal("RUNNING", bridgeForAssertion()!["status"]!.GetValue<string>());
                Assert.Equal("attempt-1", row["attemptId"]!.GetValue<string>());
                Assert.Equal("STATUS: WATCHING\n", Encoding.UTF8.GetString(files.Content[Path.Combine("synthetic", "results", "attempt-1.txt")]));
                return new JsonObject { ["pid"] = 441 };
            }
        });
        JsonObject? bridgeForAssertion() => bridge?.Data.MegaTasks[0] as JsonObject;
        var item = ProposalItem(); var job = ProposalJob();
        var mega = bridge.Advance(item, job, [ProposalPart()]);
        Assert.Equal("needs_approval", mega["status"]!.GetValue<string>());
        Assert.DoesNotContain("spawn", calls);
        bridge.Approve("p", "MT-stable");
        bridge.Advance(item, job, [ProposalPart()]);
        Assert.NotNull(seen);
        Assert.Equal("codex", seen!["provider"]!.GetValue<string>());
        Assert.Equal("model-a", seen["cli"]!.GetValue<string>());
        Assert.Equal("R-attempt-1", seen["resultId"]!.GetValue<string>());
        Assert.Equal("synthetic", seen["linkedFolder"]!.GetValue<string>());
        Assert.Equal("watching", row["status"]!.GetValue<string>());
        Assert.Equal(441, row["workerPid"]!.GetValue<int>());
        Assert.Equal(2, store["usage"]!["codex:model-a"]!["used"]!.GetValue<double>());
    }

    [Fact]
    public void AdvanceCapsParallelWorkersAndRespectsEarlierDependencies()
    {
        var row = new JsonObject(); var launches = new List<string>(); var files = new MemoryFiles();
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            IsProcessAlive = _ => true,
            Store = new JsonObject(), Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic", Files = files,
            RowFor = (_, _) => row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""),
            Models = () => [Obj("""{"id":"codex:model-a","provider":"codex","cli":"model-a","enabled":true,"available":true}""")],
            Now = () => "2026-01-01T00:00:00.000Z", LeadId = () => "codex:lead", SessionId = "session-1",
            NewId = () => "stable", Persist = () => { },
            SpawnWorker = request => { launches.Add(request["subTaskId"]!.GetValue<string>()); return new JsonObject { ["pid"] = launches.Count + 100 }; }
        });
        var parts = Enumerable.Range(0, 12).Select(i => Obj($$"""{"slice":"Part {{i}}","modelId":"codex:model-a","dependencies":[]}""")).ToArray();
        parts[11]["dependsOn"] = new JsonArray(0);
        var item = ProposalItem(); var job = ProposalJob();
        bridge.Propose(item, job, parts);
        bridge.Approve("p", "MT-stable");
        bridge.Advance(item, job, parts);
        Assert.Equal(10, launches.Count);
        Assert.DoesNotContain("MT-stable-ST-12", launches);
        Assert.Equal(10, bridge.Data.SubTasks.OfType<JsonObject>().Count(s => s["status"]!.GetValue<string>() == "RUNNING"));
    }

    [Fact]
    public void DeadlineCrossingAndChangedSessionDoNotDispatch()
    {
        var (bridge, _, calls) = ProposedBridge();
        var item = ProposalItem(); var job = ProposalJob();
        job["timing"] = "deadline"; job["deadlineAt"] = "2025-12-31T23:00:00.000Z";
        var mega = bridge.Propose(item, job, [ProposalPart()]);
        bridge.Approve("p", "MT-stable");
        bridge.Advance(item, job, [ProposalPart()]);
        Assert.DoesNotContain("spawn", calls);
        Assert.True(mega["pauseRequested"]!.GetValue<bool>());
        Assert.Equal("2026-01-01T00:00:00.000Z", mega["deadlineReachedAt"]!.GetValue<string>());
        Assert.Single(bridge.Data.Timeline.OfType<JsonObject>(), e => e["type"]!.GetValue<string>() == "DEADLINE_REACHED");
        var (second, _, secondCalls) = ProposedBridge();
        var other = second.Propose(item, ProposalJob(), [ProposalPart()]);
        second.Approve("p", "MT-stable");
        other["authorizedSessionId"] = "old-session";
        second.Advance(item, ProposalJob(), [ProposalPart()]);
        Assert.DoesNotContain("spawn", secondCalls);
        Assert.Equal("Resume the remaining work explicitly after backend restart.", other["nextAction"]!.GetValue<string>());
    }

    [Fact]
    public void QuotaWaitingKeepsPendingWithoutInventingAttemptOrUsage()
    {
        var store = new JsonObject(); var row = new JsonObject(); var launched = false;
        var model = Obj("""{"id":"codex:model-a","provider":"codex","cli":"model-a","enabled":true,"available":true}""");
        var quota = false;
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            IsProcessAlive = _ => true,
            Store = store, Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic", Files = new MemoryFiles(),
            RowFor = (_, _) => row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""), Models = () => [model],
            Now = () => "2026-01-01T00:00:00.000Z", LeadId = () => "codex:lead", SessionId = "session-1",
            NewId = () => "stable", Persist = () => { }, SpawnWorker = _ => { launched = true; return new JsonObject { ["pid"] = 1 }; },
            ResolveWorker = (worker, _) => quota ? null : worker,
            ExplainNoWorker = (_, _) => Obj("""{"waiting":true,"message":"Waiting for crew quota."}""")
        });
        var item = ProposalItem(); var job = ProposalJob();
        bridge.Propose(item, job, [ProposalPart()]); bridge.Approve("p", "MT-stable");
        quota = true; bridge.Advance(item, job, [ProposalPart()]);
        Assert.False(launched);
        Assert.Equal("PENDING", bridge.Data.SubTasks[0]!["status"]!.GetValue<string>());
        Assert.Equal("Waiting for crew quota.", bridge.Data.SubTasks[0]!["waitingFor"]!.GetValue<string>());
        Assert.Empty(bridge.Data.SubTasks[0]!["attemptIds"]!.AsArray());
        Assert.Null(store["usage"]);
    }

    [Fact]
    public void A_work_that_continues_a_stopped_one_gets_new_part_branches()
    {
        // Port of partIndex (job 45, 2026-11-25): parts were numbered from 1 in every work, so a work that continued a
        // stopped one failed with "'port/45-phase5--part-1' is already used by worktree".
        var row = new JsonObject(); var requests = new List<JsonObject>(); var indexes = new List<int>(); var ids = 0;
        var store = new JsonObject(); var stopped = false;
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            IsProcessAlive = _ => !stopped,
            Store = store, Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic", Files = new MemoryFiles(),
            RowFor = (_, _) => row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""),
            Models = () => [Obj("""{"id":"codex:model-a","provider":"codex","cli":"model-a","enabled":true,"available":true}""")],
            Now = () => "2026-01-01T00:00:00.000Z", LeadId = () => "codex:lead", SessionId = "session-1",
            NewId = () => "id" + ++ids, Persist = () => { },
            CreateWorktree = (_, _, _, _, subId, index) => { indexes.Add(index); return new Worktrees.Part("isolated-" + subId, "work--part-" + index, subId); },
            SpawnWorker = request => { requests.Add((JsonObject)request.DeepClone()); return new JsonObject { ["pid"] = requests.Count + 200 }; }
        });
        JsonObject[] Parts()
        {
            var first = ProposalPart(); first["dependencies"] = new JsonArray();
            return [first, Obj("""{"slice":"Second","modelId":"codex:model-a","dependencies":[],"scope":["native"]}""")];
        }
        var item = ProposalItem(); var job = ProposalJob(); var parts = Parts();
        var mega = bridge.Propose(item, job, parts); bridge.Approve("p", (mega["id"]?.ToString() ?? ""));
        bridge.Advance(item, job, parts);
        Assert.Equal([1, 2], indexes);
        stopped = true;
        bridge.Stop(item, job, mega["id"]?.ToString() ?? "");
        bridge.Target("p", mega["id"]?.ToString() ?? "")["status"] = "CANCELLED";

        var job2 = ProposalJob(); job2["id"] = "job-2"; job2["detail"] = "Continue the work"; var parts2 = Parts();
        var mega2 = bridge.Propose(item, job2, parts2); bridge.Approve("p", (mega2["id"]?.ToString() ?? ""));
        bridge.Advance(item, job2, parts2);

        Assert.Equal([1, 2, 3, 4], indexes);
        Assert.Equal(4, requests.Count);
        Assert.Equal(["work--part-3", "work--part-4"], (bridge.Target("p", (mega2["id"]?.ToString() ?? ""))["worktreeParts"] as JsonArray ?? [])
            .OfType<JsonObject>().Select(part => (part["branch"]?.ToString() ?? "")));
    }

    [Fact]
    public void WorktreeLaunchUsesItsFolderAndPreservesLinkedProjectIdentity()
    {
        var row = new JsonObject(); var requests = new List<JsonObject>(); var created = new List<string>();
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            IsProcessAlive = _ => true,
            Store = new JsonObject(), Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic", Files = new MemoryFiles(),
            RowFor = (_, _) => row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""),
            Models = () => [Obj("""{"id":"codex:model-a","provider":"codex","cli":"model-a","enabled":true,"available":true}""")],
            Now = () => "2026-01-01T00:00:00.000Z", LeadId = () => "codex:lead", SessionId = "session-1",
            NewId = () => "stable", Persist = () => { },
            CreateWorktree = (folder, _, _, _, subId, _) => { created.Add(subId); return new Worktrees.Part("isolated-" + subId, "branch-" + subId, subId); },
            SpawnWorker = request => { requests.Add((JsonObject)request.DeepClone()); return new JsonObject { ["pid"] = requests.Count + 200 }; }
        });
        var first = ProposalPart(); first["dependencies"] = new JsonArray();
        var second = Obj("""{"slice":"Second","modelId":"codex:model-a","dependencies":[],"scope":["native"]}""");
        var item = ProposalItem(); var job = ProposalJob();
        bridge.Propose(item, job, [first, second]); bridge.Approve("p", "MT-stable");
        bridge.Advance(item, job, [first, second]);
        Assert.Equal(2, requests.Count); Assert.Equal(2, created.Count);
        Assert.All(requests, request =>
        {
            Assert.Equal("synthetic", request["linkedFolder"]!.GetValue<string>());
            Assert.StartsWith("isolated-MT-stable-ST-", request["folder"]!.GetValue<string>());
            Assert.Contains("relative to this worker folder", request["job"]!["detail"]!.GetValue<string>());
        });
    }

    [Fact]
    public void ObserveDeduplicatesEventsAndViewIsAnIsolatedProjectSnapshot()
    {
        var (bridge, _, _) = ProposedBridge();
        var item = Obj("""{"project":{"id":"p","folder":"synthetic"},"revisions":[{"id":1,"title":"First"}],"home":{"notes":[{"id":"n","text":"Remember"}]}}""");
        bridge.Observe(item); bridge.Observe(item);
        Assert.Equal(2, bridge.Data.Timeline.Count);
        bridge.Propose(item, ProposalJob(), [ProposalPart()]);
        var view = bridge.View("p");
        Assert.Single(view["megaTasks"]!.AsArray());
        view["megaTasks"]![0]!["status"] = "CHANGED";
        Assert.Equal("READY_FOR_APPROVAL", bridge.Data.MegaTasks[0]!["status"]!.GetValue<string>());
        Assert.Equal("MegaTask does not belong to the target project.", Assert.Throws<InvalidOperationException>(() => bridge.Target("other", "MT-stable")).Message);
    }

    [Fact]
    public void ProposalRequiresLinkedFolderAndAnEligibleExactModel()
    {
        var (bridge, _, _) = ProposedBridge(launcher: false);
        var missing = ProposalItem(); missing["project"]!["folder"] = null;
        Assert.Equal("Set a local source folder before proposing implementation work.",
            Assert.Throws<InvalidOperationException>(() => bridge.Propose(missing, ProposalJob(), [ProposalPart()])).Message);
        var mega = bridge.Propose(ProposalItem(), ProposalJob(), [ProposalPart()]);
        Assert.Equal("The worker launcher is unavailable. Start Planwharf through its desktop launcher.",
            Assert.Throws<InvalidOperationException>(() => bridge.Approve("p", "MT-stable")).Message);
        Assert.Equal("READY_FOR_APPROVAL", mega["status"]!.GetValue<string>());
    }

    [Fact]
    public void ProposalIdentityAndConfiguredProviderCannotChangeBeforeApproval()
    {
        var model = Obj("""{"id":"codex:model-a","provider":"codex","cli":"model-a","enabled":true,"available":true}""");
        var persisted = 0;
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            IsProcessAlive = _ => true,
            Store = new JsonObject(), Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic", Files = new MemoryFiles(),
            RowFor = (_, _) => new JsonObject(), Inspect = _ => Obj("""{"git":false,"dirty":[]}"""), Models = () => [model],
            Now = () => "2026-01-01T00:00:00.000Z", LeadId = () => "codex:lead", SessionId = "s",
            NewId = () => "stable", Persist = () => persisted++, SpawnWorker = _ => new JsonObject { ["pid"] = 5 }
        });
        var job = ProposalJob(); var item = ProposalItem();
        var mega = bridge.Propose(item, job, [ProposalPart()]);
        job["detail"] = "Changed objective";
        Assert.Equal("MegaTask job identity changed. Prepare a new objective.", Assert.Throws<InvalidOperationException>(() =>
            bridge.Propose(item, job, [ProposalPart()])).Message);
        model["cli"] = "other-cli";
        Assert.Equal("Provider/model configuration changed for codex:model-a; review a new proposal.", Assert.Throws<InvalidOperationException>(() =>
            bridge.Approve("p", "MT-stable")).Message);
        Assert.Equal("READY_FOR_APPROVAL", mega["status"]!.GetValue<string>());
        Assert.Equal(2, persisted);
    }
    [Fact]
    public void OneBuildStepAndACheckNeverReadsAsZeroParts()
    {
        var subs = new[] { Obj("""{"id":"s1","title":"Implement job 26","assignedModelId":"grok","dependencies":[]}"""),
            Obj("""{"id":"s2","title":"Check","assignedModelId":"fable","dependencies":["s1"]}""") };
        Assert.Equal("Lead kept the work as one build step and a check of the whole: Implement job 26 (GROK) · Check (FABLE).", Execution.SplitSummary(subs, s => s.ToUpperInvariant()));
    }
    [Fact]
    public void SeveralPartsAndACheck()
    {
        var subs = new[] { Obj("""{"id":"a","title":"A","assignedModelId":"x"}"""), Obj("""{"id":"b","title":"B","assignedModelId":"y"}"""),
            Obj("""{"id":"c","title":"C","assignedModelId":"z","dependencies":["a","b"]}""") };
        Assert.Equal("Lead split the work into 2 parts and a check of the whole: A (X) · B (Y) · C (Z). Why: Two at once.", Execution.SplitSummary(subs, s => s.ToUpperInvariant(), "Two at once."));
        Assert.Equal("Lead split the work into 0 parts: .", Execution.SplitSummary([], s => s));
    }
    [Theory]
    [InlineData(0, "retry-same")]
    [InlineData(1, "switch")]
    [InlineData(2, "stop")]
    [InlineData(3, "stop")]
    public void NoVerdictRetryPlan(double tries, string expected) => Assert.Equal(expected, Execution.NoVerdictPlan(tries));

    [Fact]
    public void DeliveredWithoutVerdictRequiresNewCommitExitZeroAndScope()
    {
        var input = new JsonObject { ["folder"] = "synthetic", ["before"] = new string('a', 40), ["after"] = new string('b', 40), ["exitCode"] = 0,
            ["scope"] = new JsonArray("validation"), ["names"] = new JsonArray("./validation/log.txt") };
        Assert.Equal("validation/log.txt", Execution.DeliveredWithoutVerdict(input)!["filesChanged"]![0]!.GetValue<string>());
        input["scope"] = new JsonArray("engine"); Assert.Null(Execution.DeliveredWithoutVerdict(input));
        input.Remove("scope"); input["after"] = new string('a', 40); Assert.Null(Execution.DeliveredWithoutVerdict(input));
        input["after"] = new string('b', 40); input["exitCode"] = 1; Assert.Null(Execution.DeliveredWithoutVerdict(input));
        input["exitCode"] = "0"; Assert.Null(Execution.DeliveredWithoutVerdict(input));
    }

    [Fact]
    public void DeliveryKeepsOrderAndDuplicatesLimitsEvidenceAndCountsAllFiles()
    {
        var names = new JsonArray(Enumerable.Range(0, 42).Select(i => (JsonNode?)JsonValue.Create($"./src/{i}.cs")).ToArray());
        names[1] = "./src/0.cs";
        var input = new JsonObject { ["folder"] = "synthetic", ["before"] = new string('a', 64),
            ["after"] = new string('b', 64), ["exitCode"] = 0, ["scope"] = new JsonArray("./src/"), ["names"] = names };
        var original = input.ToJsonString();
        var result = Execution.DeliveredWithoutVerdict(input)!;
        Assert.Equal(40, result["filesChanged"]!.AsArray().Count);
        Assert.Equal("src/0.cs", result["filesChanged"]![1]!.GetValue<string>());
        Assert.Equal("src/39.cs", result["filesChanged"]![39]!.GetValue<string>());
        Assert.Equal("Delivered on disk without a structured result: 42 file(s) committed after the step started.", result["summary"]!.GetValue<string>());
        Assert.Equal(original, input.ToJsonString());
        input["names"] = new JsonArray("src-other/file.cs");
        Assert.Null(Execution.DeliveredWithoutVerdict(input));
        input["scope"] = new JsonArray();
        Assert.NotNull(Execution.DeliveredWithoutVerdict(input));
        input["before"] = new string('A', 40);
        Assert.Null(Execution.DeliveredWithoutVerdict(input));
    }

    [Fact]
    public void RepoStateUsesRenameDestinationAndCumulativeByteLimit()
    {
        var root = Path.GetFullPath("synthetic-project");
        var fs = new MemoryFiles { Info = new(4 * 1024 * 1024, true, false) };
        foreach (var name in new[] { "new.txt", "second.txt", "third.txt" })
            fs.Content[Path.Combine(root, name)] = Encoding.UTF8.GetBytes("controlled content");
        var facts = Obj("""{"git":true,"commitId":"preferred","lastCommit":"old","head":"older","dirty":["R old.txt -> new.txt"," M second.txt"]}""");
        var comparable = Execution.RepoState(root, facts, fs);
        Assert.True(comparable["comparable"]!.GetValue<bool>());
        Assert.Equal("preferred", comparable["repoHead"]!.GetValue<string>());
        Assert.Contains("read:" + Path.Combine(root, "new.txt"), fs.Calls);
        facts["dirty"]!.AsArray().Add(" M third.txt");
        var overLimit = Execution.RepoState(root, facts, fs);
        Assert.False(overLimit["comparable"]!.GetValue<bool>());
        Assert.Null(overLimit["fingerprint"]);
        Assert.DoesNotContain("read:" + Path.Combine(root, "third.txt"), fs.Calls);
        Assert.Equal(facts["dirty"]!.ToJsonString(), overLimit["dirtyFiles"]!.ToJsonString());
    }

    [Fact]
    public void DurableSchemaPreservesUnknownLegacyFieldsNullAndOrdering()
    {
        var store = Obj("""{"execution":{"megaTasks":[{"id":"old","custom":null}],"subTasks":[],"results":[],"checkpoints":[],"timeline":[],"decisions":[],"observations":{},"unknown":{"keep":1}}}""");
        var original = store.ToJsonString();
        var data = new ExecutionData(store);
        Assert.Same(store["execution"], data.Node);
        Assert.Equal(original, store.ToJsonString());
        Assert.True(data.MegaTasks[0]!.AsObject().ContainsKey("custom"));
        Assert.False(data.MegaTasks[0]!.AsObject().ContainsKey("status"));
        var other = new ExecutionData(new JsonObject()); other.MegaTasks.Add(new JsonObject());
        Assert.Single(data.MegaTasks);
    }

    [Fact]
    public void DurableInitializationRepairsCollectionsAndKeepsTruthyLegacyObservations()
    {
        var store = Obj("""{"outside":null,"execution":{"megaTasks":null,"subTasks":{},"observations":["legacy"],"future":null}}""");
        var data = new ExecutionData(store);
        Assert.Empty(data.MegaTasks);
        Assert.Empty(data.SubTasks);
        Assert.Empty(data.Results);
        Assert.Empty(data.Checkpoints);
        Assert.Empty(data.Timeline);
        Assert.Empty(data.Decisions);
        Assert.Same(store["execution"]!["observations"], data.Observations);
        Assert.Equal("[\"legacy\"]", data.Observations!.ToJsonString());
        Assert.True(data.Node.ContainsKey("future"));
        Assert.True(store.ContainsKey("outside"));
        Assert.Null(store["outside"]);
        data.Node["observations"] = false;
        Assert.IsType<JsonObject>(new ExecutionData(store).Observations);
    }

    sealed class CollectionFixture
    {
        public readonly MemoryFiles Files = new();
        public readonly AttemptIo Io = new();
        public readonly JsonObject Store = new(), Row = new();
        public readonly List<string> Calls = [];
        public readonly List<JsonObject> Models = [Obj("""{"id":"a","provider":"codex","cli":"a","enabled":true,"available":true}"""),
            Obj("""{"id":"b","provider":"codex","cli":"b","enabled":true,"available":true}"""),
            Obj("""{"id":"c","provider":"codex","cli":"c","enabled":true,"available":true}""")];
        public readonly AttemptEngine Attempts;
        public ExecutionBridge Bridge;
        public JsonObject Mega;
        public bool Alive = true;
        public Func<int, bool>? CheckAlive { get; set; }
        public Func<int, bool>? Kill { get; set; }
        public bool FailPersist { get; set; }
        public int Launches;
        public JsonObject? LastRequest;
        public string Clock = "2026-01-01T00:00:00.000Z";
        public Worktrees.GitRunner? Git { get; set; }
        public JsonObject? Next;
        public PlanFile? Plan { get; set; }
        public string Session = "session";
        public CollectionFixture()
        {
            Attempts = AttemptEngine.Create(Io);
            Bridge = Create();
            Mega = Bridge.Propose(ProposalItem(), ProposalJob(), [Obj("""{"slice":"Build","modelId":"a","scope":["src"]}""")]);
            Bridge.Approve("p", Text(Mega["id"]));
            Bridge.Advance(ProposalItem(), ProposalJob(), []);
            Clock = "2026-01-01T00:01:00.000Z";
        }
        public ExecutionBridge Create() => Execution.CreateExecutionBridge(new ExecutionOptions
        {
            Store = Store, Attempts = Attempts, Directory = "synthetic", Files = Files, Models = () => Models,
            RowFor = (_, _) => Row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""), Now = () => Clock,
            LeadId = () => "lead", SessionId = Session, NewId = () => "stable", Plan = Plan,
            IsProcessAlive = pid => { Calls.Add("alive:" + pid); return CheckAlive?.Invoke(pid) ?? Alive; },
            KillWorker = pid => Kill?.Invoke(pid) ?? true,
            SpawnWorker = request => { Launches++; LastRequest = request; return new JsonObject { ["pid"] = 100 + Launches }; },
            OwnerAnswers = project => project == "p" ? "ANSWERS OF THE OWNER" : "",
            Persist = () => { Calls.Add("persist"); if (FailPersist) throw new IOException("persist failed"); },
            OnRefusal = (model, reason) => Calls.Add("refusal:" + model + ":" + reason),
            Replacement = (_, excluded) => { Calls.Add("replacement:" + string.Join(",", excluded)); return Next; },
            SafeGitWorkspace = _ => true,
            Git = call => Git?.Invoke(call) ?? new Worktrees.GitReply(1)
        });
        public JsonObject Sub => Bridge.Data.SubTasks[0]!.AsObject();
        public JsonObject Part => Row["dispatch"]!.AsArray().OfType<JsonObject>().First(p => JsonNode.DeepEquals(p["subTaskId"], Sub["id"]));
        public void Write(string path, JsonObject value) => Files.Content[path] = Encoding.UTF8.GetBytes(value.ToJsonString());
        public JsonObject Result(string status = "COMPLETE") => new()
        {
            ["resultId"] = "R-" + Text(Part["attemptId"]), ["attemptId"] = Part["attemptId"]?.DeepClone(),
            ["subTaskId"] = Sub["id"]?.DeepClone(), ["megaTaskId"] = Mega["id"]?.DeepClone(), ["status"] = status,
            ["summary"] = "Delivered", ["filesChanged"] = new JsonArray("src/a.cs"), ["tests"] = new JsonArray(),
            ["blockers"] = new JsonArray(), ["nextAction"] = "Review", ["future"] = new JsonObject { ["keep"] = null }
        };
        public void Evidence(JsonObject? result = null)
        {
            Write(Text(Part["structuredResultPath"]), result ?? Result());
            Write(Text(Part["exitPath"]), new JsonObject { ["attemptId"] = Part["attemptId"]?.DeepClone(),
                ["provider"] = Sub["provider"]?.DeepClone(), ["model"] = Sub["cli"]?.DeepClone(), ["exitCode"] = 0,
                ["createdAt"] = Clock });
        }
        public void Collect() { Alive = false; Bridge.Reconcile(Mega); }
        public void LaunchAgain() { Alive = true; Bridge.Advance(ProposalItem(), ProposalJob(), []); Alive = false; }
    }

    [Fact]
    public void DeadWorkerCollectsOnceAcrossRestartWithUnknownFieldsAndAccounting()
    {
        var f = new CollectionFixture(); f.Evidence(); f.Collect();
        Assert.Equal("COMPLETE", Text(f.Sub["status"]));
        Assert.Single(f.Bridge.Data.Results);
        Assert.Equal("{\"keep\":null}", f.Bridge.Data.Results[0]!["future"]!.ToJsonString());
        Assert.Equal("closed", Text(f.Attempts.GetAttempts()[0]["status"]));
        Assert.Single(Execution.ReadStepTimes("synthetic", f.Files));
        Assert.Single(Execution.ReadStepOutcomes("synthetic", f.Files));
        var snapshot = f.Store.ToJsonString();
        f.Session = "restarted"; f.Bridge = f.Create(); f.Bridge.Reconcile(f.Mega); f.Bridge.Reconcile(f.Mega);
        Assert.Equal(snapshot, f.Store.ToJsonString());
        Assert.Single(f.Bridge.Data.Timeline.OfType<JsonObject>(), e => Text(e["type"]) == "SUBTASK_COMPLETED");
        Assert.Single(Execution.ReadStepTimes("synthetic", f.Files));
    }

    [Theory]
    [InlineData("attemptId")]
    [InlineData("subTaskId")]
    [InlineData("megaTaskId")]
    [InlineData("resultId")]
    [InlineData("exit-provider")]
    [InlineData("exit-model")]
    [InlineData("exit-attempt")]
    [InlineData("exit-code")]
    [InlineData("corrupt")]
    [InlineData("partial")]
    public void InvalidIdentityOrCorruptEvidenceNeverCompletes(string mutation)
    {
        var f = new CollectionFixture(); var result = f.Result(); f.Evidence(result);
        if (mutation.StartsWith("exit-", StringComparison.Ordinal))
        {
            var path = Text(f.Part["exitPath"]);
            var exit = JsonNode.Parse(f.Files.Content[path])!.AsObject();
            exit[mutation == "exit-attempt" ? "attemptId" : mutation == "exit-code" ? "exitCode" : mutation[5..]] = "wrong";
            f.Write(path, exit);
        }
        else if (mutation == "corrupt") f.Files.Content[Text(f.Part["structuredResultPath"])] = Encoding.UTF8.GetBytes("{broken");
        else if (mutation == "partial") { result.Remove("tests"); f.Evidence(result); }
        else { result[mutation] = "wrong"; f.Evidence(result); }
        f.Collect();
        Assert.Equal("PENDING", Text(f.Sub["status"])); Assert.Empty(f.Bridge.Data.Results);
        Assert.Equal(1, f.Sub["noVerdictTries"]!.GetValue<int>());
        Assert.Equal("closed", Text(f.Attempts.GetAttempts()[0]["status"]));
        Assert.Empty(Execution.ReadStepTimes("synthetic", f.Files));
    }

    [Fact]
    public void A_step_may_write_the_evidence_folder_its_instructions_name()
    {
        string[] Scope(string detail, params string[] files) =>
            ExecutionBridge.WithEvidence(new JsonArray(files.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()), detail).Select(n => Text(n)).ToArray();
        Assert.Equal(new[] { "src/a.cs", "src/b.cs", "src/c.cs", "docs/images/job80a" },
            Scope("Capture the screenshots at 1920x1080 and save them in docs/images/job80a.", "src/a.cs", "src/b.cs", "src/c.cs"));
        Assert.Equal(new[] { "src/a.cs", "docs/design/new-look/sections/chat-after.png" },
            Scope("Save `docs/design/new-look/sections/chat-after.png` (before and after).", "src/a.cs"));
        // Already covered, outside the project, or a plain mention of code: nothing is added.
        Assert.Equal(new[] { "docs/images" }, Scope("Save shots in docs/images/job80a/", "docs/images"));
        Assert.Equal(new[] { "src/a.cs" }, Scope("Read ../other/shot.png and /tmp/x.png; change src/b.cs.", "src/a.cs"));
    }

    [Fact]
    public void A_failed_step_says_why_in_the_timeline()
    {
        var f = new CollectionFixture();
        var result = f.Result("FAILED");
        result["summary"] = "Kept the earlier changes and added tests.";
        result["blockers"] = new JsonArray("The heading overflows at 1920x1080.", "Kept the earlier changes and added tests.");
        f.Evidence(result); f.Collect();
        var failed = Assert.Single(f.Bridge.Data.Timeline.OfType<JsonObject>(), e => Text(e["type"]) == "SUBTASK_FAILED");
        Assert.EndsWith("Kept the earlier changes and added tests. Why: The heading overflows at 1920x1080.", Text(failed["summary"]));
    }

    [Fact]
    public void NoVerdictRetriesSameThenSwitchesThenStops()
    {
        var f = new CollectionFixture(); f.Next = f.Models[1];
        f.Collect(); Assert.Equal("a", Text(f.Sub["assignedModelId"]));
        f.LaunchAgain(); f.Collect(); Assert.Equal("b", Text(f.Sub["assignedModelId"]));
        Assert.Equal(2, f.Sub["noVerdictTries"]!.GetValue<int>());
        f.LaunchAgain(); f.Collect(); f.Bridge.Reconcile(f.Mega);
        Assert.Equal("FAILED", Text(f.Sub["status"])); Assert.Single(f.Bridge.Data.Results);
        Assert.Equal(3, f.Attempts.GetAttempts().Count); Assert.All(f.Attempts.GetAttempts(), a => Assert.Equal("closed", Text(a["status"])));
        Assert.Equal(2, Execution.ReadStepOutcomes("synthetic", f.Files).Count);
        Assert.Single(Execution.ReadStepTimes("synthetic", f.Files));
        Assert.Contains("replacement:a", f.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveOrReusedPidDefersCollectionEvenWithValidEvidence(bool receipt)
    {
        var f = new CollectionFixture(); f.Evidence();
        if (receipt)
        {
            f.Part["pid"] = null;
            f.Write(Text(f.Part["exitPath"]) + ".process.json", new JsonObject { ["attemptId"] = f.Part["attemptId"]?.DeepClone(), ["pid"] = 987 });
        }
        f.Bridge = f.Create(); f.Bridge.Reconcile(f.Mega);
        Assert.Equal("RUNNING", Text(f.Sub["status"])); Assert.Empty(f.Bridge.Data.Results);
        Assert.True(f.Row["workerAlive"]!.GetValue<bool>());
        Assert.Contains("alive:" + (receipt ? "987" : "101"), f.Calls);
        f.Collect(); Assert.Single(f.Bridge.Data.Results);
    }

    [Fact]
    public void LogWriteFailureIsBestEffortAndDoesNotLoseResult()
    {
        var f = new CollectionFixture(); f.Evidence(); f.Files.FailWrite = true; f.Collect();
        Assert.Single(f.Bridge.Data.Results); Assert.Equal("COMPLETE", Text(f.Sub["status"]));
        Assert.Equal("closed", Text(f.Attempts.GetAttempts()[0]["status"]));
        Assert.Empty(Execution.ReadStepTimes("synthetic", f.Files));
        Assert.Empty(Execution.ReadStepOutcomes("synthetic", f.Files));
        f.Files.FailWrite = false; f.Bridge.Reconcile(f.Mega);
        Assert.Empty(Execution.ReadStepTimes("synthetic", f.Files));
    }

    [Fact]
    public void RefusalReroutesAreBoundedAndCooldownPrecedesReplacement()
    {
        var f = new CollectionFixture();
        for (var i = 0; i < 3; i++)
        {
            f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes("insufficient credits");
            f.Next = f.Models[Math.Min(i + 1, 2)]; f.Collect();
            if (i < 2)
            {
                Assert.Equal("PENDING", Text(f.Sub["status"]));
                Assert.Equal(i + 1, f.Sub["refusalReroutes"]!.GetValue<double>());
                var refusal = f.Calls.FindLastIndex(c => c.StartsWith("refusal:", StringComparison.Ordinal));
                var replacement = f.Calls.FindLastIndex(c => c.StartsWith("replacement:", StringComparison.Ordinal));
                Assert.True(refusal < replacement);
                f.LaunchAgain();
            }
        }
        Assert.Equal(2, f.Calls.Count(c => c.StartsWith("refusal:", StringComparison.Ordinal)));
        Assert.Equal(1, f.Sub["noVerdictTries"]!.GetValue<int>());
        Assert.Empty(f.Bridge.Data.Results);
        Assert.Equal(2, Execution.ReadStepOutcomes("synthetic", f.Files).Count);
    }

    [Theory]
    [InlineData(false, "BLOCKED")]
    [InlineData(true, "COMPLETE")]
    public void ConcurrentSharedFolderChangesAreNotAttributedToOneWorker(bool concurrent, string expected)
    {
        var f = new CollectionFixture();
        var other = (JsonObject)f.Sub.DeepClone(); other["id"] = "other"; other["scope"] = new JsonArray("other");
        other["status"] = concurrent ? "RUNNING" : "PENDING";
        f.Bridge.Data.SubTasks.Add((JsonNode)other);
        f.Git = call => call.Args.Contains("status") ? new Worktrees.GitReply(0, " M outside.cs\0") : new Worktrees.GitReply(1);
        f.Evidence(); f.Collect();
        Assert.Equal(expected, Text(f.Sub["status"]));
        Assert.Single(f.Bridge.Data.Results);
        if (!concurrent) Assert.Equal("[\"outside.cs\"]", f.Sub["scopeViolation"]!.ToJsonString());
    }

    // Owner's computer, 24 December 2026 (attempt-332): the worker listed as changed two files of other steps that it had
    // only read, and its finished step was blocked.
    [Theory]
    [InlineData("""{"name":"Read","input":{"file_path":"/w/outside.cs"}}""", """{"name":"Bash","input":{"command":"git status --short"}}""", "COMPLETE")]
    [InlineData("""{"name":"Read","input":{"file_path":"/w/outside.cs"}}""", """{"name":"Edit","input":{"file_path":"/w/src/a.cs"}}""", "COMPLETE")]
    [InlineData("""{"name":"Read","input":{"file_path":"/w/outside.cs"}}""", """{"name":"Edit","input":{"file_path":"/w/outside.cs"}}""", "BLOCKED")]
    [InlineData("""{"name":"Read","input":{"file_path":"/w/outside.cs"}}""", """{"name":"Bash","input":{"command":"git status; sed -i s/a/b/ *.cs"}}""", "BLOCKED")]
    [InlineData("""{"name":"Read","input":{"file_path":"/w/outside.cs"}}""", """{"name":"Task","input":{"prompt":"go on"}}""", "BLOCKED")]
    [InlineData("""{"name":"Read","input":{"file_path":"/w/other.cs"}}""", """{"name":"Bash","input":{"command":"git status"}}""", "BLOCKED")]
    public void AClaimedFileThatTheLogShowsWasOnlyReadIsNotAScopeViolation(string first, string second, string expected)
    {
        var f = new CollectionFixture();
        var lines = new[] { first, second }.Select(tool => { var part = Obj(tool); part["type"] = "tool_use";
            return new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(part) } }.ToJsonString(); });
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes("[note] start\n" + string.Join("\n", lines) + "\n");
        var result = f.Result(); result["filesChanged"] = new JsonArray("src/a.cs", "outside.cs"); f.Evidence(result); f.Collect();
        Assert.Equal(expected, Text(f.Sub["status"]));
        // The files kept with the result are the ones it may have changed.
        Assert.Equal(expected == "COMPLETE" ? "[\"src/a.cs\"]" : "[\"src/a.cs\",\"outside.cs\"]", f.Bridge.Data.Results[0]!["filesChanged"]!.ToJsonString());
    }

    [Fact]
    public void ReportedScopeViolationStillBlocksWhileOthersRunAndIsolatedCommitInspectionFailsClosed()
    {
        var f = new CollectionFixture();
        var other = (JsonObject)f.Sub.DeepClone(); other["id"] = "other";
        f.Bridge.Data.SubTasks.Add((JsonNode)other);
        var result = f.Result(); result["filesChanged"] = new JsonArray("outside.cs"); f.Evidence(result); f.Collect();
        Assert.Equal("BLOCKED", Text(f.Sub["status"]));
        Assert.Equal("Stopped: changed files outside its scope (outside.cs). Delivered", Text(f.Bridge.Data.Results[0]!["summary"]));
        var isolated = new CollectionFixture(); isolated.Part["branch"] = "part"; isolated.Part["baseHead"] = new string('a', 40);
        isolated.Evidence(); isolated.Collect();
        Assert.Equal("BLOCKED", Text(isolated.Sub["status"]));
        Assert.Equal("[\"(commit inspection unavailable)\"]", isolated.Sub["scopeViolation"]!.ToJsonString());
    }

    [Fact]
    public void DependencyScopeAllowsFinishedFilesAndUnownedFilesButProtectsBusyScope()
    {
        var f = new CollectionFixture();
        var parent = (JsonObject)f.Sub.DeepClone(); parent["id"] = "parent"; parent["status"] = "COMPLETE"; parent["scope"] = new JsonArray("parent");
        var busy = (JsonObject)f.Sub.DeepClone(); busy["id"] = "busy"; busy["status"] = "PENDING"; busy["scope"] = new JsonArray("busy");
        f.Bridge.Data.SubTasks.Add((JsonNode)parent); f.Bridge.Data.SubTasks.Add((JsonNode)busy);
        f.Sub["dependencies"] = new JsonArray("parent");
        var result = f.Result(); result["filesChanged"] = new JsonArray("src/a.cs", "parent/a.cs", "unowned.cs", "busy/a.cs");
        f.Evidence(result); f.Collect();
        Assert.Equal("[\"busy/a.cs\"]", f.Sub["scopeViolation"]!.ToJsonString());
    }

    [Fact]
    public void PreexistingDirtyAndFinishedWorkerOwnedFilesAreNotBlamed()
    {
        var f = new CollectionFixture(); f.Mega["repoBefore"]!["dirtyFiles"] = new JsonArray(" M before.cs");
        var other = (JsonObject)f.Sub.DeepClone(); other["id"] = "other"; other["status"] = "COMPLETE";
        other["scope"] = new JsonArray("other"); other["finishedAt"] = "2025-12-31T00:00:00.000Z";
        f.Bridge.Data.SubTasks.Add((JsonNode)other);
        f.Git = call => call.Args.Contains("status") ? new Worktrees.GitReply(0, " M before.cs\0 M other/a.cs\0") : new Worktrees.GitReply(1);
        f.Evidence(); f.Collect(); Assert.Equal("COMPLETE", Text(f.Sub["status"])); Assert.Null(f.Sub["scopeViolation"]);
    }

    [Theory]
    [InlineData(0, "src/a.cs", "COMPLETE", "Delivered on disk without a structured result:")]
    [InlineData(1, "src/a.cs", "COMPLETE", "Delivered on disk:")]
    [InlineData(0, "outside.cs", "BLOCKED", "Stopped:")]
    public void CommitFallbackPreservesJavaScriptExitAndScopeBehavior(int exitCode, string name, string status, string summary)
    {
        var f = new CollectionFixture(); f.Mega["repoBefore"]!["repoHead"] = new string('a', 40);
        f.Write(Text(f.Part["exitPath"]), new JsonObject { ["attemptId"] = f.Part["attemptId"]?.DeepClone(), ["exitCode"] = exitCode });
        f.Git = call => new Worktrees.GitReply(0, call.Args.Contains("rev-parse") ? new string('b', 40) : call.Args.Contains("diff") ? name + "\n" : "");
        f.Collect();
        Assert.Equal(status, Text(f.Sub["status"])); Assert.StartsWith(summary, Text(f.Bridge.Data.Results[0]!["summary"]));
        Assert.Equal("TECHNICAL", Text(f.Bridge.Data.Results[0]!["evidenceKind"]));
    }

    // The commit that saved the step before is on the branch already: a step that then ends with nothing did not deliver it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACommitThatSavedAnEarlierStepIsNoDeliveryOfALaterOne(bool saved)
    {
        var f = new CollectionFixture(); f.Collect();
        if (saved) f.Mega["savedHead"] = new string('b', 40);
        f.LaunchAgain();
        Assert.Equal(2, f.Launches);
        f.Mega["repoBefore"]!["repoHead"] = new string('a', 40);
        f.Git = call => new Worktrees.GitReply(0, call.Args.Contains("rev-parse") ? new string('b', 40) : call.Args.Contains("diff") ? "src/a.cs\n" : "");
        f.Collect();
        Assert.Equal(!saved, Text(f.Sub["status"]) == "COMPLETE");
    }

    [Fact]
    public void CancelledMegaTaskIsNotDispatchedAndMissingOwnedPartFailsWithoutInventedResult()
    {
        var f = new CollectionFixture(); f.Mega["status"] = "CANCELLED"; f.Evidence(); f.Alive = false;
        f.Bridge.Advance(ProposalItem(), ProposalJob(), []);
        Assert.Equal("CANCELLED", Text(f.Mega["status"])); Assert.Single(f.Bridge.Data.Results); Assert.Equal(1, f.Launches);
        var missing = new CollectionFixture(); missing.Row["dispatch"] = new JsonArray(); missing.Bridge.Reconcile(missing.Mega);
        Assert.Equal("FAILED", Text(missing.Sub["status"])); Assert.Empty(missing.Bridge.Data.Results);
        Assert.Equal("active", Text(missing.Attempts.GetAttempts()[0]["status"]));
    }

    [Fact]
    public void PersistenceFailureAfterCollectionKeepsInMemoryEvidenceWithoutDuplicatingAccounting()
    {
        var f = new CollectionFixture(); f.Evidence(); f.Alive = false; f.FailPersist = true;
        Assert.Equal("persist failed", Assert.Throws<IOException>(() => f.Bridge.Advance(ProposalItem(), ProposalJob(), [])).Message);
        Assert.Equal("COMPLETE", Text(f.Mega["status"])); Assert.Single(f.Bridge.Data.Results);
        Assert.Equal("closed", Text(f.Attempts.GetAttempts()[0]["status"]));
        f.FailPersist = false; f.Bridge.Advance(ProposalItem(), ProposalJob(), []);
        Assert.Single(Execution.ReadStepTimes("synthetic", f.Files)); Assert.Single(Execution.ReadStepOutcomes("synthetic", f.Files));
        Assert.Single(f.Bridge.Data.Timeline.OfType<JsonObject>(), e => Text(e["type"]) == "MEGATASK_COMPLETED");
    }

    [Fact]
    public void AttemptWriteFailurePreservesJavaScriptPartialCollectionOrder()
    {
        var f = new CollectionFixture(); f.Evidence(); f.Io.FailWrite = true;
        Assert.Throws<IOException>(() => f.Collect());
        Assert.Single(f.Bridge.Data.Results); Assert.Equal("COMPLETE", Text(f.Sub["status"]));
        Assert.Empty(Execution.ReadStepTimes("synthetic", f.Files));
        Assert.DoesNotContain(f.Bridge.Data.Timeline.OfType<JsonObject>(), e => Text(e["type"]) == "SUBTASK_COMPLETED");
        f.Io.FailWrite = false; f.Bridge.Reconcile(f.Mega);
        Assert.Single(f.Bridge.Data.Results); Assert.Empty(Execution.ReadStepTimes("synthetic", f.Files));
        Assert.Equal("active", Text(f.Attempts.GetAttempts()[0]["status"]));
    }

    [Fact]
    public void RestartRequiresExplicitCheckpointBeforeRemainingWorkDispatch()
    {
        var f = new CollectionFixture(); f.Collect(); f.Session = "new-session"; f.Bridge = f.Create();
        f.Bridge.Advance(ProposalItem(), ProposalJob(), []);
        Assert.Equal("PAUSED", Text(f.Mega["status"])); Assert.Equal(1, f.Launches);
        var checkpoint = Assert.Single(f.Bridge.Data.Checkpoints);
        Assert.Equal("backend restarted", Text(checkpoint!["reason"]));
        Assert.Equal("[\"MT-stable-ST-01\"]", checkpoint["pendingSubTaskIds"]!.ToJsonString());
        f.Bridge.Advance(ProposalItem(), ProposalJob(), []); Assert.Single(f.Bridge.Data.Checkpoints);
    }

    [Fact]
    public void Every_worker_gets_the_owners_answers_and_is_told_to_ask_for_everything_at_once()
    {
        var detail = Text(new CollectionFixture().LastRequest!["job"]!["detail"]);
        Assert.Contains("ANSWERS OF THE OWNER", detail);
        Assert.Contains("first find out everything that is missing", detail);
        Assert.Contains("starts with \"" + OwnerNeeds.Prefix + "\"", detail);
    }

    [Fact]
    public void A_question_in_the_summary_reaches_the_owner_and_the_step_is_closed()
    {
        var f = new CollectionFixture(); var result = f.Result();
        result["summary"] = "Needs your decision: Choose | suggestion: yes | breaks: no\nNeeds your decision: Delete the old data? | suggestion: keep it | breaks: yes";
        f.Evidence(result); f.Collect();
        Assert.Single(f.Bridge.Data.Results); Assert.Equal("COMPLETE", Text(f.Sub["status"]));
        Assert.NotEqual("active", Text(f.Attempts.GetAttempts()[0]["status"]));
        Assert.Equal("COMPLETE", Text(f.Part["validatedResultStatus"])); Assert.Single(Execution.ReadStepTimes("synthetic", f.Files));
        Assert.Equal(2, f.Bridge.Data.Decisions.Count);
        Assert.Equal("Choose", Text(f.Bridge.Data.Decisions[0]!["text"])); Assert.Equal("yes", Text(f.Bridge.Data.Decisions[0]!["answer"]));
        // The one that could lose something waits for the owner.
        Assert.Equal("Delete the old data?", Text(f.Bridge.Data.Decisions[1]!["text"])); Assert.Equal("keep it", Text(f.Bridge.Data.Decisions[1]!["suggestion"]));
        Assert.Equal("", Text(f.Bridge.Data.Decisions[1]!["answer"])); Assert.True(f.Bridge.Data.Decisions[1]!["breaks"]!.GetValue<bool>());
        f.Bridge.Reconcile(f.Mega); Assert.Equal(2, f.Bridge.Data.Decisions.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void VerifyRecordsBuildAcceptanceOrFixesOnceWithQuota(int fixedFiles)
    {
        var f = new CollectionFixture();
        var verify = (JsonObject)f.Sub.DeepClone(); verify["id"] = "verify"; verify["title"] = "Verify the work independently";
        verify["status"] = "PENDING"; verify["dependencies"] = new JsonArray(f.Sub["id"]!.DeepClone()); verify["attemptIds"] = new JsonArray(); verify.Remove("scope");
        f.Bridge.Data.SubTasks.Add((JsonNode)verify);
        f.Write(Text(f.Part["structuredResultPath"]) + ".usage.json", Obj("""{"inputTokens":22,"outputTokens":7}"""));
        f.Evidence(); f.Collect(); Assert.Empty(Execution.ReadStepOutcomes("synthetic", f.Files));
        f.Alive = true; f.Bridge.Advance(ProposalItem(), ProposalJob(), []); f.Alive = false;
        var part = f.Row["dispatch"]!.AsArray().OfType<JsonObject>().Single(p => Text(p["subTaskId"]) == "verify");
        var result = f.Result(); result["resultId"] = "R-" + Text(part["attemptId"]); result["attemptId"] = part["attemptId"]?.DeepClone(); result["subTaskId"] = "verify";
        result["filesChanged"] = new JsonArray(Enumerable.Range(0, fixedFiles).Select(i => (JsonNode?)JsonValue.Create("src/fix" + i)).ToArray());
        f.Write(Text(part["structuredResultPath"]), result);
        f.Write(Text(part["exitPath"]), new JsonObject { ["attemptId"] = part["attemptId"]?.DeepClone(), ["provider"] = "codex", ["model"] = "a", ["exitCode"] = 0 });
        f.Bridge.Advance(ProposalItem(), ProposalJob(), [], schedule: false);
        var outcomes = Execution.ReadStepOutcomes("synthetic", f.Files);
        Assert.Equal(2, outcomes.Count); Assert.Equal("Verify", Text(outcomes[0]["role"])); Assert.Equal("Build", Text(outcomes[1]["role"]));
        Assert.All(outcomes, r => { Assert.Equal(fixedFiles == 0, r["accepted"]!.GetValue<bool>()); Assert.Equal(fixedFiles, r["fixed"]!.GetValue<int>()); });
        // The check changed other files, so none of them counts against this build.
        Assert.Equal(0, outcomes[1]["ownFixed"]!.GetValue<int>());
        Assert.Equal(22, outcomes[1]["quota"]!["inputTokens"]!.GetValue<double>());
        Assert.Equal("COMPLETE", Text(f.Mega["status"]));
        f.Bridge.Advance(ProposalItem(), ProposalJob(), [], schedule: false);
        Assert.Equal(2, Execution.ReadStepOutcomes("synthetic", f.Files).Count);
        Assert.Equal(2, Execution.ReadStepTimes("synthetic", f.Files).Count);
    }

    sealed class NoPlanGit : IPlanGit
    {
        public PlanGitResult Run(string folder, IReadOnlyList<string> args, int timeoutMs = 20000) => new(false);
    }

    [Fact]
    public void CompleteTicksPlanOnceAndRetainsExistingPlanRules()
    {
        var folder = Directory.CreateTempSubdirectory("pw-collection-plan-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, ".planwharf"));
            var path = PlanFile.PlanPath(folder);
            File.WriteAllText(path, "# Work\n\nRules: preserve evidence\n\n- [ ] Build\n");
            var f = new CollectionFixture(); f.Plan = new PlanFile(new NoPlanGit()); f.Bridge = f.Create(); f.Part["projectFolder"] = folder;
            f.Evidence(); f.Collect(); var ticked = File.ReadAllText(path);
            Assert.Contains("- [x] Build — not committed", ticked); Assert.Contains("Rules: preserve evidence", ticked);
            f.Bridge.Reconcile(f.Mega); Assert.Equal(ticked, File.ReadAllText(path));
            f.Bridge.Advance(ProposalItem(), ProposalJob(), [], schedule: false);
            Assert.Equal("COMPLETE", Text(f.Mega["status"]));
            Assert.Equal("Review", Text(f.Mega["nextAction"])); Assert.False(f.Mega["repoAfter"]!["gitReadable"]!.GetValue<bool>());
            Assert.Empty(f.Mega["repoAfter"]!["commitIds"]!.AsArray());
        }
        finally { Directory.Delete(folder, true); }
    }

    sealed class SavingGit : IPlanGit
    {
        public readonly List<string> Commits = [];
        public PlanGitResult Run(string folder, IReadOnlyList<string> args, int timeoutMs = 20000)
        {
            if (args[0] == "commit") { Commits.Add(args[2]); return new(true); }
            return args[0] switch
            {
                "rev-parse" when args[1] == "--is-inside-work-tree" => new(true, "true\n"),
                "rev-parse" when args[1] == "HEAD" => new(true, new string('b', 40) + "\n"),
                "branch" => new(true, "work\n"),
                "status" => new(true, "?? src/a.cs\0"),
                "add" or "reset" => new(true),
                _ => new(false)
            };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFinishedStepIsSavedUnlessAnotherOneWorksInTheSameFolder(bool another)
    {
        var folder = Directory.CreateTempSubdirectory("pw-save-step-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, ".planwharf"));
            var git = new SavingGit();
            var f = new CollectionFixture { Plan = new PlanFile(git) };
            f.Plan.WritePlan(folder, new("Goal", "origin/main", "work", [new(Title: "Build", Role: "Build")]));
            f.Bridge = f.Create(); f.Part["projectFolder"] = folder;
            if (another) f.Bridge.Data.SubTasks.Add((JsonNode)new JsonObject { ["id"] = "other", ["megaTaskId"] = f.Mega["id"]!.DeepClone(), ["status"] = "RUNNING", ["title"] = "Other" });
            f.Evidence();
            f.Collect();
            Assert.Equal("COMPLETE", Text(f.Sub["status"]));
            Assert.Equal(another ? [] : ["Build"], git.Commits);
            Assert.Equal(another ? "" : new string('b', 40), Text(f.Mega["savedHead"]));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void BrokenPlanDoesNotBlockSavedResultAndCompletionWaitsForIntegration()
    {
        var f = new CollectionFixture(); f.Plan = new PlanFile(new NoPlanGit()); f.Bridge = f.Create();
        f.Part["projectFolder"] = "\0invalid"; f.Evidence(); f.Collect();
        Assert.Equal("COMPLETE", Text(f.Sub["status"])); Assert.Single(f.Bridge.Data.Results);
        f.Mega["activeGroup"] = new JsonArray(f.Sub["id"]!.DeepClone());
        f.Mega["worktreeParts"] = new JsonArray(new JsonObject { ["subId"] = f.Sub["id"]!.DeepClone(), ["folder"] = "isolated", ["branch"] = "part" });
        f.Bridge.Advance(ProposalItem(), ProposalJob(), [], schedule: false);
        Assert.Equal("RUNNING", Text(f.Mega["status"])); Assert.Null(f.Mega["completedAt"]);
    }

    [Fact]
    public void LaunchAndResultFileFailuresRetainTheirDifferentJavaScriptFinalStates()
    {
        var f = new CollectionFixture(); f.Collect(); f.Files.FailWrite = true;
        Assert.Throws<IOException>(() => f.Bridge.Advance(ProposalItem(), ProposalJob(), []));
        Assert.Equal("PENDING", Text(f.Sub["status"])); Assert.Single(f.Sub["attemptIds"]!.AsArray());
        Assert.Equal("active", Text(f.Attempts.GetAttempts()[1]["status"])); Assert.Empty(f.Bridge.Data.Results);
    }

    [Fact]
    public void ResearchSubTaskRequiresValidReportMdBeforeCompletion()
    {
        var f = new CollectionFixture();
        f.Next = f.Models[1];
        f.Sub["type"] = "RESEARCH";

        var report1 = Path.Combine(Path.GetFullPath(Text(f.Part["folder"])), "report.md");
        var res1 = f.Result(); res1["reportPath"] = report1;
        f.Evidence(res1);
        f.Files.Info = new ExecutionFileStat(0, false, false);
        f.Collect();
        Assert.Equal("PENDING", Text(f.Sub["status"]));
        Assert.Equal(1, f.Sub["noVerdictTries"]!.GetValue<int>());
        Assert.Empty(f.Bridge.Data.Results);

        f.Files.Info = new ExecutionFileStat(0, true, false);
        f.LaunchAgain();
        var report2 = Path.Combine(Path.GetFullPath(Text(f.Part["folder"])), "report.md");
        var res2 = f.Result(); res2["reportPath"] = report2;
        f.Files.Content[report2] = [];
        f.Evidence(res2);
        f.Collect();
        Assert.Equal("PENDING", Text(f.Sub["status"]));
        Assert.Equal(2, f.Sub["noVerdictTries"]!.GetValue<int>());

        f.Files.Info = new ExecutionFileStat(100, true, false);
        f.LaunchAgain();
        var report3 = Path.Combine(Path.GetFullPath(Text(f.Part["folder"])), "report.md");
        var res3 = f.Result(); res3["reportPath"] = report3;
        f.Files.Content[report3] = Encoding.UTF8.GetBytes("# Research Findings");
        f.Evidence(res3);
        f.Collect();
        Assert.Equal("COMPLETE", Text(f.Sub["status"]));
        Assert.Single(f.Bridge.Data.Results);
    }

    [Fact]
    public void TakeoverNoteFormulatesExactHandoffTextInSubsequentLaunch()
    {
        var f = new CollectionFixture();
        var requests = new List<JsonObject>();
        f.Bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            Store = f.Store, Attempts = f.Attempts, Directory = "synthetic", Files = f.Files, Models = () => f.Models,
            RowFor = (_, _) => f.Row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""), Now = () => f.Clock,
            LeadId = () => "lead", SessionId = f.Session, NewId = () => "stable",
            IsProcessAlive = _ => true,
            SpawnWorker = req => { requests.Add(req); return new JsonObject { ["pid"] = 999 }; },
            Persist = () => { },
            SafeGitWorkspace = _ => true
        });
        f.Attempts.CloseAttempt(new JsonObject { ["attemptId"] = f.Part["attemptId"]?.DeepClone(), ["reason"] = "no verdict" });
        f.Sub["takeover"] = new JsonObject
        {
            ["fromModelId"] = "gpt-6.1-sol",
            ["filesChanged"] = new JsonArray("src/fix.cs"),
            ["tests"] = new JsonArray(new JsonObject { ["command"] = "dotnet test", ["status"] = "PASSED" }),
            ["summary"] = "Almost finished",
            ["logTail"] = "line 1\nline 2"
        };
        f.Sub["status"] = "PENDING";
        f.Bridge.Advance(ProposalItem(), ProposalJob(), []);
        Assert.Single(requests);
        var detail = Text(requests[0]["job"]!["detail"]);
        Assert.StartsWith("HANDOFF: you take over this step from gpt-6.1-sol, which was stopped before finishing.\n" +
            "Continue from the current state of the project folder. Do not start over: first look at what is already there (git status and the files below), keep what works, then finish the step.\n" +
            "Files it changed: src/fix.cs\n" +
            "Tests it reported: dotnet test PASSED\n" +
            "Its last report: Almost finished\n" +
            "Its last activity (log tail):\nline 1\nline 2\n\n", detail);
    }

    [Fact]
    public void ScopeCheckAllowsFilesFinishedInContinuedCancelledMegaTask()
    {
        var f = new CollectionFixture();
        var cancelledMega = new JsonObject { ["id"] = "MT-cancelled", ["projectId"] = "p", ["status"] = "CANCELLED" };
        f.Bridge.Data.MegaTasks.Add((JsonNode)cancelledMega);
        var cancelledResult = new JsonObject
        {
            ["resultId"] = "R-cancelled", ["megaTaskId"] = "MT-cancelled", ["status"] = "COMPLETE",
            ["filesChanged"] = new JsonArray("completed_before.cs")
        };
        f.Bridge.Data.Results.Add((JsonNode)cancelledResult);

        var result = f.Result();
        result["filesChanged"] = new JsonArray("src/a.cs", "completed_before.cs");
        f.Evidence(result);
        f.Collect();

        Assert.Equal("COMPLETE", Text(f.Sub["status"]));
        Assert.Null(f.Sub["scopeViolation"]);
    }

    [Fact]
    public void WorktreeCreationFailureCollectsTechnicalResultAndFailsSubTask()
    {
        var store = new JsonObject();
        var row = new JsonObject();
        var attempts = AttemptEngine.Create(new AttemptIo());
        var files = new MemoryFiles();
        var models = new List<JsonObject> {
            Obj("""{"id":"a","provider":"codex","cli":"a","enabled":true,"available":true}"""),
            Obj("""{"id":"b","provider":"codex","cli":"b","enabled":true,"available":true}""")
        };
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            Store = store, Attempts = attempts, Directory = "synthetic", Files = files, Models = () => models,
            RowFor = (_, _) => row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""), Now = () => "2026-01-01T00:00:00.000Z",
            LeadId = () => "lead", SessionId = "s", NewId = () => "stable",
            IsProcessAlive = _ => false,
            SpawnWorker = _ => new JsonObject { ["pid"] = 999 },
            CreateWorktree = (_, _, _, _, _, _) => throw new InvalidOperationException("disk full"),
            Persist = () => { },
            SafeGitWorkspace = _ => true
        });
        var parallel1 = Obj("""{"slice":"Build1","modelId":"a","scope":["src"],"dependsOn":[]}""");
        var parallel2 = Obj("""{"slice":"Build2","modelId":"b","scope":["src"],"dependsOn":[]}""");
        var mega = bridge.Propose(ProposalItem(), ProposalJob(), [parallel1, parallel2]);
        bridge.Approve("p", Text(mega["id"]));
        bridge.Advance(ProposalItem(), ProposalJob(), [parallel1, parallel2]);
        var sub1 = bridge.Data.SubTasks.OfType<JsonObject>().First(s => Text(s["title"]) == "Build1");
        Assert.Equal("FAILED", Text(sub1["status"]));
        var res = bridge.Data.Results.OfType<JsonObject>().First(r => JsonNode.DeepEquals(r["subTaskId"], sub1["id"]));
        Assert.Equal("FAILED", Text(res["status"]));
        Assert.Contains("Worktree creation failed: disk full", Text(res["summary"]));
    }

    // One graphics card (owner's computer): two parallel parts on local models run one after the other.
    [Theory]
    [InlineData("local", 1)]
    [InlineData("codex", 2)]
    public void OnlyOneLocalWorkerRunsAtATime(string provider, int started)
    {
        var spawned = new List<string>();
        var row = new JsonObject();
        var models = new List<JsonObject> {
            Obj($$"""{"id":"a","provider":"{{provider}}","adapter":"claude","cli":"a","enabled":true,"available":true}"""),
            Obj($$"""{"id":"b","provider":"{{provider}}","adapter":"claude","cli":"b","enabled":true,"available":true}""")
        };
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            Store = new JsonObject(), Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic", Files = new MemoryFiles(), Models = () => models,
            RowFor = (_, _) => row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""), Now = () => "2026-01-01T00:00:00.000Z",
            LeadId = () => "lead", SessionId = "s", NewId = () => "stable", IsProcessAlive = _ => true, Persist = () => { },
            SpawnWorker = info => { spawned.Add(Text(info["modelId"])); return new JsonObject { ["pid"] = 100 + spawned.Count }; }
        });
        var first = Obj("""{"slice":"Build1","modelId":"a","scope":["src"],"dependsOn":[]}""");
        var second = Obj("""{"slice":"Build2","modelId":"b","scope":["docs"],"dependsOn":[]}""");
        var mega = bridge.Propose(ProposalItem(), ProposalJob(), [first, second]);
        bridge.Approve("p", Text(mega["id"]));
        bridge.Advance(ProposalItem(), ProposalJob(), [first, second]);
        Assert.Equal(started, spawned.Count);
        var waiting = bridge.Data.SubTasks.OfType<JsonObject>().Where(sub => Text(sub["status"]) == "PENDING").ToList();
        Assert.Equal(2 - started, waiting.Count);
        if (waiting.Count == 0) return;
        Assert.Contains("local model is busy", Text(waiting[0]["waitingFor"]));

        bridge.Data.SubTasks.OfType<JsonObject>().First(sub => Text(sub["status"]) == "RUNNING")["status"] = "COMPLETE";
        bridge.Advance(ProposalItem(), ProposalJob(), [first, second]);
        Assert.Equal(2, spawned.Count);
    }

    // Owner, 22 December 2026: with the local model at work in one project, the other project uses somebody else.
    [Theory]
    [InlineData(false, true, "b")]
    [InlineData(false, false, "")]
    [InlineData(true, true, "")]
    public void AStepDoesNotWaitForALocalModelBusyInAnotherProject(bool sameProject, bool somebodyFree, string expected)
    {
        var spawned = new List<string>();
        var row = new JsonObject();
        var models = new List<JsonObject> {
            Obj("""{"id":"a","provider":"local","adapter":"claude","cli":"a","enabled":true,"available":true}"""),
            Obj("""{"id":"b","provider":"codex","adapter":"codex","cli":"b","enabled":true,"available":true}""")
        };
        IReadOnlyList<string> excluded = [];
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            Store = new JsonObject(), Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic", Files = new MemoryFiles(), Models = () => models,
            RowFor = (_, _) => row, Inspect = _ => Obj("""{"git":false,"dirty":[]}"""), Now = () => "2026-01-01T00:00:00.000Z",
            LeadId = () => "lead", SessionId = "s", NewId = () => "stable", IsProcessAlive = _ => true, Persist = () => { },
            Replacement = (_, exclude) => { excluded = exclude; return somebodyFree ? (JsonObject)models[1].DeepClone() : null; },
            SpawnWorker = info => { spawned.Add(Text(info["modelId"])); return new JsonObject { ["pid"] = 100 + spawned.Count }; }
        });
        bridge.Data.MegaTasks.Add((JsonNode)new JsonObject { ["id"] = "busy", ["projectId"] = sameProject ? "p" : "other", ["status"] = "WAITING" });
        bridge.Data.SubTasks.Add((JsonNode)new JsonObject { ["id"] = "busy-1", ["megaTaskId"] = "busy", ["status"] = "RUNNING", ["provider"] = "local" });
        var build = Obj("""{"slice":"Build","modelId":"a","scope":["src"],"dependsOn":[]}""");
        var mega = bridge.Propose(ProposalItem(), ProposalJob(), [build]);
        bridge.Approve("p", Text(mega["id"]));
        bridge.Advance(ProposalItem(), ProposalJob(), [build]);

        var sub = bridge.Data.SubTasks.OfType<JsonObject>().First(s => JsonNode.DeepEquals(s["megaTaskId"], mega["id"]));
        Assert.Equal(expected, string.Join(",", spawned));
        if (expected.Length == 0)
        {
            Assert.Equal("PENDING", Text(sub["status"]));
            Assert.Equal("a", Text(sub["assignedModelId"]));
            Assert.Contains("local model is busy", Text(sub["waitingFor"]));
            Assert.Equal("local", Text(sub["waitingOn"]));
            return;
        }
        Assert.Equal(["a"], excluded);
        Assert.Equal("a", Text(sub["fallbackFrom"]));
        Assert.Contains(bridge.Data.Timeline.OfType<JsonObject>(), e => e.ToJsonString().Contains("working on another project"));
    }

    [Fact]
    public void AuditSubTaskRoleRecordedAsReview()
    {
        var f = new CollectionFixture();
        var audit = (JsonObject)f.Sub.DeepClone();
        audit["id"] = "audit-sub";
        audit["type"] = "AUDIT";
        audit["title"] = "Audit the codebase";
        audit["status"] = "PENDING";
        audit["attemptIds"] = new JsonArray();
        audit["dependencies"] = new JsonArray();
        f.Bridge.Data.SubTasks.Add((JsonNode)audit);

        f.Alive = true;
        f.Bridge.Advance(ProposalItem(), ProposalJob(), []);
        f.Alive = false;

        var part = f.Row["dispatch"]!.AsArray().OfType<JsonObject>().First(p => Text(p["subTaskId"]) == "audit-sub");
        var result = f.Result();
        result["resultId"] = "R-" + Text(part["attemptId"]);
        result["attemptId"] = part["attemptId"]?.DeepClone();
        result["subTaskId"] = "audit-sub";
        f.Write(Text(part["structuredResultPath"]), result);
        f.Write(Text(part["exitPath"]), new JsonObject { ["attemptId"] = part["attemptId"]?.DeepClone(), ["provider"] = "codex", ["model"] = "a", ["exitCode"] = 0 });

        f.Bridge.Reconcile(f.Mega);
        Assert.Equal("COMPLETE", Text(audit["status"]));

        var outcomes = Execution.ReadStepOutcomes("synthetic", f.Files);
        var auditOutcome = outcomes.FirstOrDefault(o => Text(o["role"]) == "Review");
        Assert.NotNull(auditOutcome);
    }

    sealed class MemoryFiles : IExecutionFiles
    {
        public readonly Dictionary<string, byte[]> Content = new();
        public readonly List<string> Calls = [];
        public ExecutionFileStat Info = new(3, true, false);
        public bool FailWrite;
        public string? Parent;
        public byte[] Read(string path) { Calls.Add("read:" + path); return Content[path]; }
        public void Write(string path, byte[] bytes) { Calls.Add("write:" + path); if (FailWrite) throw new IOException("write failed"); Content[path] = bytes; }
        public void Append(string path, byte[] bytes) => Write(path, Content.GetValueOrDefault(path, []).Concat(bytes).ToArray());
        public void CreateDirectory(string path) => Calls.Add("mkdir:" + path);
        public string? LinkedWorkspace(string? path) => path;
        public string RealDirectory(string path) => Parent ?? path;
        public ExecutionFileStat Stat(string path) { Calls.Add("stat:" + path); return Info; }
    }

    [Fact]
    public void RepoStateHashesContentAndPreservesDirtyOrdering()
    {
        var root = Path.GetFullPath("synthetic-project");
        var fs = new MemoryFiles(); fs.Content[Path.Combine(root, "é.txt")] = Encoding.UTF8.GetBytes("one");
        var facts = Obj("""{"git":true,"head":"head","dirty":[" M é.txt"]}""");
        var state = Execution.RepoState(root, facts, fs);
        Assert.True(state["comparable"]!.GetValue<bool>());
        Assert.Equal("UNCOMMITTED", state["disposition"]!.GetValue<string>());
        Assert.Equal(" M é.txt", state["dirtyFiles"]![0]!.GetValue<string>());
        fs.Content[Path.Combine(root, "é.txt")] = Encoding.UTF8.GetBytes("two");
        Assert.NotEqual(state["fingerprint"]!.ToString(), Execution.RepoState(root, facts, fs)["fingerprint"]!.ToString());
        Assert.Equal(new[] { "stat:" + Path.Combine(root, "é.txt"), "read:" + Path.Combine(root, "é.txt"), "stat:" + Path.Combine(root, "é.txt"), "read:" + Path.Combine(root, "é.txt") }, fs.Calls);
        Assert.True(Execution.RepoState(null)["comparable"]!.GetValue<bool>());
        Assert.Equal("NOT APPLICABLE", Execution.RepoState(null)["disposition"]!.GetValue<string>());
        Assert.Equal("797e3dc8a48bf4fe78ba892d5e966be12cef8bef05dc91043d6421768de0b5c0", Execution.RepoState(null)["fingerprint"]!.GetValue<string>());
        Assert.Equal("d016344575570bb2ffc224a4eb3a377dd414f2ad071477674ed426d065f18b26", Execution.RepoState(null, Obj("""{"git":true,"head":"abc","dirty":[]}"""))["fingerprint"]!.GetValue<string>());
        Assert.False(Execution.RepoState(null, Obj("""{"error":"false"}"""))["comparable"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("../outside", 3, false, false)]
    [InlineData("a", 8388609, false, false)]
    [InlineData("a", 3, true, false)]
    [InlineData("a", 3, false, true)]
    public void RepoStateFailsClosedForEscapeOversizeSymlinkOrRedirectedParent(string name, long size, bool symlink, bool redirected)
    {
        var root = Path.GetFullPath("synthetic-project");
        var fs = new MemoryFiles { Info = new(size, true, symlink), Parent = redirected ? Path.GetDirectoryName(root) : null };
        var state = Execution.RepoState(root, new JsonObject { ["git"] = true, ["dirty"] = new JsonArray(" M " + name) }, fs);
        Assert.False(state["comparable"]!.GetValue<bool>());
        Assert.Null(state["fingerprint"]);
        Assert.DoesNotContain(fs.Calls, c => c.StartsWith("read:", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingDirtyFileAndInspectionErrorAreNotComparable()
    {
        var state = Execution.RepoState(Path.GetFullPath("synthetic"), Obj("""{"dirty":[" D gone"]}"""), new MemoryFiles());
        Assert.False(state["comparable"]!.GetValue<bool>());
        Assert.Null(state["fingerprint"]);
        Assert.False(Execution.RepoState(null, Obj("""{"error":"unreadable"}"""))["comparable"]!.GetValue<bool>());
    }

    [Fact]
    public void TimeFilesSkipCorruptionKeepLastFiveHundredAndPropagateWrites()
    {
        var fs = new MemoryFiles();
        var path = Execution.StepTimesFile("store");
        fs.Content[path] = Encoding.UTF8.GetBytes("broken\nnull\n{\"role\":\"Build\",\"model\":\"old\",\"minutes\":1,\"outcome\":\"done\"}\n");
        Assert.Single(Execution.ReadStepTimes("store", fs));
        for (var i = 0; i < 502; i++) Execution.AppendStepTime("store", new JsonObject { ["role"] = "Build", ["model"] = "m" + i, ["minutes"] = 2, ["outcome"] = "done", ["secret"] = "never saved" }, fs);
        var rows = Execution.ReadStepTimes("store", fs);
        Assert.Equal(500, rows.Count); Assert.Equal("m2", rows[0]["model"]!.GetValue<string>());
        Assert.DoesNotContain("secret", Encoding.UTF8.GetString(fs.Content[path]));
        fs.FailWrite = true;
        Assert.Throws<IOException>(() => Execution.AppendStepTime("store", rows[0], fs));
        Assert.Equal(500, Execution.ReadStepTimes("store", fs).Count);
        Assert.Empty(Execution.ReadStepTimes("other", fs));
    }

    [Fact]
    public void OutcomeFilesCleanRecordsSkipCorruptionAndReturnNullOnWriteFailure()
    {
        var fs = new MemoryFiles();
        var input = Obj("""{"model":"codex:gpt-6.1-sol","role":"Build","accepted":true,"durationMs":45000,"secret":"not persisted"}""");
        Assert.NotNull(Execution.AppendStepOutcome("one", input, fs));
        var path = Execution.StepOutcomesFile("one");
        fs.Content[path] = Encoding.UTF8.GetBytes("broken\nnull\n" + Encoding.UTF8.GetString(fs.Content[path]));
        Assert.Single(Execution.ReadStepOutcomes("one", fs));
        Assert.Empty(Execution.ReadStepOutcomes("two", fs));
        Assert.DoesNotContain("secret", Encoding.UTF8.GetString(fs.Content[path]));
        fs.FailWrite = true;
        Assert.Null(Execution.AppendStepOutcome("one", input, fs));
        Assert.Single(Execution.ReadStepOutcomes("one", fs));
    }

    [Fact]
    public void RealFileHelpersUseIndependentTemporaryStores()
    {
        var root = Directory.CreateTempSubdirectory("pw execution é ").FullName;
        try
        {
            var first = Path.Combine(root, "one"); var second = Path.Combine(root, "two");
            Execution.AppendStepTime(first, Obj("""{"role":"Build","model":"exact-provider:model","minutes":2,"outcome":"done"}"""));
            Assert.Single(Execution.ReadStepTimes(first)); Assert.Empty(Execution.ReadStepTimes(second));
            Assert.NotNull(Execution.AppendStepOutcome(second, Obj("""{"role":"Build","model":"exact-provider:model","accepted":true}""")));
            Assert.Single(Execution.ReadStepOutcomes(second)); Assert.Empty(Execution.ReadStepOutcomes(first));
        }
        finally { Directory.Delete(root, true); }
    }

    sealed class AttemptIo : IAttemptIo
    {
        JsonObject data = new();
        public bool FailWrite { get; set; }
        public T WithLock<T>(Func<T> work) => work();
        public JsonObject Read() => data;
        public void Write(JsonObject store) { if (FailWrite) throw new IOException("attempt write failed"); data = store; }
    }

    [Fact]
    public void BridgeConstructionSharesStoreAndDoesNotInspectPersistOrLaunch()
    {
        var store = Obj("""{"execution":{"megaTasks":[{"id":"legacy","future":null}],"unknown":[1,2]}}""");
        var calls = new List<string>();
        var options = new ExecutionOptions
        {
            Store = store, Attempts = AttemptEngine.Create(new AttemptIo()), Directory = "synthetic",
            RowFor = (_, _) => throw new InvalidOperationException("unexpected row read"),
            Inspect = _ => throw new InvalidOperationException("unexpected inspection"),
            Models = () => [], Now = () => "2026-01-01T00:00:00.000Z", LeadId = () => "codex:gpt-6.1-sol",
            Persist = () => calls.Add("persist"), SpawnWorker = _ => throw new InvalidOperationException("unexpected launch"),
            Files = new MemoryFiles(), Git = _ => throw new InvalidOperationException("unexpected Git")
        };
        var bridge = Execution.CreateExecutionBridge(options);
        Assert.Same(options, bridge.Options);
        Assert.Same(store["execution"], bridge.Data.Node);
        Assert.Equal("legacy", bridge.Data.MegaTasks[0]!["id"]!.GetValue<string>());
        Assert.True(bridge.Data.MegaTasks[0]!.AsObject().ContainsKey("future"));
        Assert.Equal("[1,2]", bridge.Data.Node["unknown"]!.ToJsonString());
        Assert.Empty(calls);
    }

    [Fact]
    public void StopGracefulAndForcedPreservesPartialEvidenceAndCheckpoints()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();
        var otherJob = ProposalJob(); otherJob["id"] = "other-job";

        Assert.Equal("MegaTask does not belong to the current job.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.Stop(item, otherJob, Text(f.Mega["id"]))).Message);

        var killed = false;
        f.Kill = pid => { killed = true; return true; };
        f.CheckAlive = pid => !killed;

        var graceful = f.Bridge.Stop(item, job, Text(f.Mega["id"]), graceful: true);
        Assert.True(graceful["pauseRequested"]!.GetValue<bool>());
        Assert.Equal("Finish active slices, then save a checkpoint.", Text(graceful["nextAction"]));
        Assert.Empty(f.Bridge.Data.Checkpoints);

        var stopped = f.Bridge.Stop(item, job, Text(f.Mega["id"]), graceful: false);
        Assert.Equal("PAUSED", Text(stopped["status"]));
        Assert.Equal("Review remaining slices and resume this checkpoint.", Text(stopped["nextAction"]));
        var cp = Assert.Single(f.Bridge.Data.Checkpoints);
        Assert.Equal("stop", Text(cp!["reason"]));
        Assert.Contains(Text(f.Part["attemptId"]), cp["activeAttemptIds"]!.ToJsonString());
        Assert.Single(f.Bridge.Data.Results);
        Assert.Equal("BLOCKED", Text(f.Bridge.Data.Results[0]!["status"]));
        Assert.StartsWith("Interrupted by Stop; partial evidence retained.", Text(f.Bridge.Data.Results[0]!["summary"]));

        Assert.Equal("MegaTask is not running.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.Stop(item, job, Text(f.Mega["id"]))).Message);
    }

    [Fact]
    public void StopProcessTreeTerminationFailurePausesSchedulingAndExposesActiveProcesses()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();

        f.Kill = pid => false;
        f.Alive = true;

        var ex = Assert.Throws<InvalidOperationException>(() => f.Bridge.Stop(item, job, Text(f.Mega["id"])));
        Assert.Contains("Could not terminate worker process tree(s):", ex.Message);
        Assert.Contains("Scheduling is paused; these processes are still active.", ex.Message);
        Assert.True(f.Mega["pauseRequested"]!.GetValue<bool>());
        Assert.True(f.Row["workerAlive"]!.GetValue<bool>());
        Assert.Equal(1, f.Row["monitoring"]!["alive"]!.GetValue<int>());
    }

    [Fact]
    public void StopWorkerTerminatesSpecificProcessAndCollectsBlocked()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();
        var killed = false;
        f.Kill = pid => { if (pid == 101) killed = true; return pid == 101; };
        f.CheckAlive = pid => !killed;

        Assert.Equal("Worker is no longer active on this project.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.StopWorker(item, job, Text(f.Mega["id"]), 999)).Message);

        f.Kill = pid => false;
        Assert.Equal("Could not terminate the worker process tree. Scheduling is paused.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.StopWorker(item, job, Text(f.Mega["id"]), 101)).Message);

        f.Kill = pid => { killed = true; return true; };
        var stopped = f.Bridge.StopWorker(item, job, Text(f.Mega["id"]), 101);
        Assert.True(stopped["pauseRequested"]!.GetValue<bool>());
        Assert.Equal("Finish other active slices, then resume remaining work from the checkpoint.", Text(stopped["nextAction"]));
        Assert.Single(f.Bridge.Data.Results);
        Assert.Equal("BLOCKED", Text(f.Bridge.Data.Results[0]!["status"]));
        Assert.Contains("Worker stopped by you; remaining workers may finish.", Text(f.Bridge.Data.Results[0]!["summary"]));
    }

    [Fact]
    public void CheckpointForUpdateAndDropWorkEnforceRunningAndWorktreeState()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();
        var killed = false;
        f.Kill = pid => { killed = true; return true; };
        f.CheckAlive = pid => !killed;

        var wrongJob = ProposalJob(); wrongJob["id"] = "mismatch";
        Assert.Equal("Update checkpoint belongs to another task.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.CheckpointForUpdate(item, wrongJob, Text(f.Mega["id"]))).Message);

        Assert.Equal("Stop every worker before dropping its worktrees.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.DropWork(item, Text(f.Mega["id"]))).Message);

        var cpMega = f.Bridge.CheckpointForUpdate(item, job, Text(f.Mega["id"]));
        Assert.Equal("PAUSED", Text(cpMega["status"]));
        var cp = Assert.Single(f.Bridge.Data.Checkpoints);
        Assert.Equal("application update", Text(cp!["reason"]));

        var wtFolder = Worktrees.WorktreePath(Path.GetFullPath("synthetic"), "p", Text(f.Mega["id"]), "s1");
        var cleanedParts = new List<string>();
        f.Mega["worktreeParts"] = new JsonArray(new JsonObject { ["subId"] = "s1", ["folder"] = wtFolder, ["branch"] = "b1" });
        f.Git = call => { cleanedParts.Add(string.Join(" ", call.Args)); return new Worktrees.GitReply(0); };
        var dropped = f.Bridge.DropWork(item, Text(f.Mega["id"]));
        Assert.NotNull(dropped);
        Assert.Contains(cleanedParts, cmd => cmd.Contains("branch -D b1"));
    }

    [Fact]
    public void ResumeWithTwoResumeTargetsRequiresExplicitIdentity()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();
        f.Kill = pid => true; f.CheckAlive = pid => false;
        f.Bridge.Stop(item, job, Text(f.Mega["id"]), graceful: false);

        var cp2 = new JsonObject
        {
            ["id"] = "CP-second", ["projectId"] = "p", ["megaTaskId"] = "MT-other",
            ["jobId"] = "job", ["jobFingerprint"] = f.Bridge.Data.Checkpoints[0]!["jobFingerprint"]?.DeepClone(),
            ["repoState"] = f.Bridge.Data.Checkpoints[0]!["repoState"]?.DeepClone()
        };
        var mega2 = new JsonObject { ["id"] = "MT-other", ["projectId"] = "p", ["taskId"] = "job", ["status"] = "PAUSED", ["title"] = "Second" };
        f.Bridge.Data.Checkpoints.Add((JsonNode)cp2);
        f.Bridge.Data.MegaTasks.Add((JsonNode)mega2);

        Assert.Equal("Choose an explicit MegaTask and checkpoint for this project.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.Resume(item, job, new JsonObject())).Message);

        Assert.Equal("Checkpoint does not belong to this project and MegaTask.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.Resume(item, job, new JsonObject { ["checkpointId"] = "nonexistent", ["megaTaskId"] = Text(f.Mega["id"]) })).Message);

        var otherJob = ProposalJob(); otherJob["detail"] = "Changed fingerprint";
        Assert.Equal("Checkpoint belongs to a different job.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.Resume(item, otherJob, new JsonObject { ["checkpointId"] = Text(f.Bridge.Data.Checkpoints[0]!["id"]), ["megaTaskId"] = Text(f.Mega["id"]) })).Message);
    }

    [Fact]
    public void ResumeWithChangedRepositoryOrPlanRevisionRequiresExplicitConfirmation()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();
        f.Kill = pid => true; f.CheckAlive = pid => false;
        f.Bridge.Stop(item, job, Text(f.Mega["id"]), graceful: false);
        var cpId = Text(f.Bridge.Data.Checkpoints[0]!["id"]);

        var changedItem = ProposalItem();
        changedItem["revisions"] = new JsonArray(new JsonObject { ["id"] = 99, ["direction"] = "New direction" });

        var preview = f.Bridge.Resume(changedItem, job, new JsonObject { ["checkpointId"] = cpId, ["megaTaskId"] = Text(f.Mega["id"]) });
        Assert.False(preview["ok"]!.GetValue<bool>());
        Assert.True(preview["requiresConfirmation"]!.GetValue<bool>());
        Assert.Equal("Repository or Living Plan changed since the checkpoint. Review changes and explicitly confirm before continuing.", Text(preview["reason"]));
        Assert.Equal("PAUSED", Text(f.Mega["status"]));

        var confirmed = f.Bridge.Resume(changedItem, job, new JsonObject { ["checkpointId"] = cpId, ["megaTaskId"] = Text(f.Mega["id"]), ["confirmChanges"] = true });
        Assert.True(confirmed["ok"]!.GetValue<bool>());
        Assert.Equal("RUNNING", Text(f.Mega["status"]));
        Assert.Single(f.Bridge.Data.Timeline.OfType<JsonObject>(), e => Text(e["type"]) == "MEGATASK_RESUMED");
    }

    [Fact]
    public void ResumeWithAssignmentsUpdatesSubTasksAndResetsPending()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();
        f.Kill = pid => true; f.CheckAlive = pid => false;
        f.Bridge.Stop(item, job, Text(f.Mega["id"]), graceful: false);
        var cpId = Text(f.Bridge.Data.Checkpoints[0]!["id"]);

        var badAssignments = new JsonObject { ["assignments"] = new JsonArray("invalid") };
        Assert.Equal("Worker assignments must map SubTask IDs to exact model IDs.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.Resume(item, job, badAssignments)).Message);

        var unknownModel = new JsonObject { ["checkpointId"] = cpId, ["megaTaskId"] = Text(f.Mega["id"]),
            ["assignments"] = new JsonObject { [Text(f.Sub["id"])] = "nonexistent" } };
        Assert.Equal("Invalid remaining SubTask or exact worker model.",
            Assert.Throws<InvalidOperationException>(() => f.Bridge.Resume(item, job, unknownModel)).Message);

        var validReq = new JsonObject
        {
            ["checkpointId"] = cpId, ["megaTaskId"] = Text(f.Mega["id"]),
            ["assignments"] = new JsonObject { [Text(f.Sub["id"])] = "b" }
        };
        var res = f.Bridge.Resume(item, job, validReq);
        Assert.True(res["ok"]!.GetValue<bool>());
        Assert.Equal("PENDING", Text(f.Sub["status"]));
        Assert.Equal("b", Text(f.Sub["assignedModelId"]));
        Assert.Equal("codex", Text(f.Sub["proposedProvider"]));
        Assert.Equal("b", Text(f.Sub["proposedCli"]));
    }

    [Fact]
    public void ResumeAfterDeadlineHonorsContinuationBeyondDeadline()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();
        f.Kill = pid => true; f.CheckAlive = pid => false;
        f.Bridge.Stop(item, job, Text(f.Mega["id"]), graceful: false, reason: "deadline");
        var cpId = Text(f.Bridge.Data.Checkpoints[0]!["id"]);

        Assert.Null(f.Mega["deadlineHonoredAt"]);
        var res = f.Bridge.Resume(item, job, new JsonObject { ["checkpointId"] = cpId, ["megaTaskId"] = Text(f.Mega["id"]) });
        Assert.True(res["ok"]!.GetValue<bool>());
        Assert.NotNull(f.Mega["deadlineHonoredAt"]);
    }

    [Fact]
    public void ProposalWithUnavailableGoldModelRejectsWithExactText()
    {
        var (bridge, _, _) = ProposedBridge();
        var job = ProposalJob();
        job["goldModel"] = new JsonObject { ["id"] = "gold:1", ["provider"] = "gold", ["cli"] = "1" };

        var ex = Assert.Throws<InvalidOperationException>(() => bridge.Propose(ProposalItem(), job, []));
        Assert.Equal("Gold model gold/1 (gold:1) is unavailable, disabled or blocked by quota. No substitute will be used.", ex.Message);
    }

    [Fact]
    public void AdditionKillFailureStillResetsVerifyWithoutConfirmingProcessDeath()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();

        var claim = f.Attempts.Claim(new JsonObject
        {
            ["taskId"] = "MT-stable-ST-02", ["projectId"] = "p", ["modelId"] = "a",
            ["megaTaskId"] = Text(f.Mega["id"]), ["subTaskId"] = "MT-stable-ST-02",
            ["candidates"] = new JsonArray(f.Models.Select(m => (JsonNode)m.DeepClone()).ToArray())
        });
        var verifyAttemptId = Text(claim["attempt"]?["id"]);

        var verify = (JsonObject)f.Sub.DeepClone();
        verify["id"] = "MT-stable-ST-02";
        verify["title"] = "Verify the work independently";
        verify["status"] = "RUNNING";
        verify["dependencies"] = new JsonArray(f.Sub["id"]!.DeepClone());
        verify["attemptIds"] = new JsonArray(verifyAttemptId);
        f.Bridge.Data.SubTasks.Add((JsonNode)verify);

        var verifyPart = new JsonObject
        {
            ["subTaskId"] = "MT-stable-ST-02",
            ["attemptId"] = verifyAttemptId,
            ["pid"] = 888,
            ["alive"] = true,
            ["observedAlive"] = true,
            ["structuredResultPath"] = $"synthetic/results/{verifyAttemptId}.json",
            ["exitPath"] = $"synthetic/results/{verifyAttemptId}.exit.json"
        };
        (f.Row["dispatch"] as JsonArray)!.Add((JsonNode)verifyPart);

        f.Kill = pid => throw new IOException("kill process failed");
        f.Alive = true;

        var additionRes = f.Bridge.AppendAddition(item, job, Text(f.Mega["id"]), new JsonObject
        {
            ["title"] = "Fix edge case",
            ["files"] = new JsonArray("src/fix.cs"),
            ["modelId"] = "b"
        });

        Assert.True(additionRes["ok"]!.GetValue<bool>());
        Assert.Equal("PENDING", Text(verify["status"]));
        Assert.False(verifyPart["alive"]!.GetValue<bool>());
        Assert.False(verifyPart["observedAlive"]!.GetValue<bool>());
        Assert.Equal("closed", Text(f.Attempts.GetAttempts().First(a => Text(a["id"]) == verifyAttemptId)["status"]));
        Assert.Equal(3, f.Bridge.Data.SubTasks.Count);
        var added = f.Bridge.Data.SubTasks.OfType<JsonObject>().First(s => Text(s["title"]) == "Fix edge case");
        Assert.Contains(Text(added["id"]), verify["dependencies"]!.ToJsonString());
    }

    [Fact]
    public void AdditionToPausedWorkImmediatelyResumesAndAdvancesWithoutConfirmation()
    {
        var f = new CollectionFixture();
        var item = ProposalItem(); var job = ProposalJob();
        f.Kill = pid => true; f.CheckAlive = pid => false;
        f.Bridge.Stop(item, job, Text(f.Mega["id"]), graceful: false);
        Assert.Equal("PAUSED", Text(f.Mega["status"]));

        var cp = f.Bridge.Data.Checkpoints[0] as JsonObject;
        Assert.NotNull(cp);
        f.Alive = true;

        var res = f.Bridge.AppendAddition(item, job, Text(f.Mega["id"]), new JsonObject
        {
            ["title"] = "New feature while paused",
            ["files"] = new JsonArray("src/feat.cs"),
            ["modelId"] = "b"
        });

        Assert.True(res["ok"]!.GetValue<bool>());
        Assert.Equal("RUNNING", Text(f.Mega["status"]));
        Assert.False(f.Mega["pauseRequested"]!.GetValue<bool>());
        Assert.Empty(f.Mega["interruptedAttemptIds"]!.AsArray());
        Assert.Single(f.Bridge.Data.Timeline.OfType<JsonObject>(), e => Text(e["type"]) == "MEGATASK_RESUMED");
        Assert.Single(f.Bridge.Data.Timeline.OfType<JsonObject>(), e => Text(e["type"]) == "SUBTASK_ADDED");
    }

    [Fact]
    public void AnswerDecisionAcceptedResolvesTheCompleteStoredSuggestionInIsolatedState()
    {
        var (bridge, _, calls) = ProposedBridge();
        const string suggestion = "Keep Celsius/Fahrenheit, or ask later, preserving all units";
        var decision = new JsonObject
        {
            ["id"] = "DEC-accepted", ["projectId"] = "p", ["megaTaskId"] = "MT-isolated",
            ["text"] = "Choose units", ["suggestion"] = suggestion, ["answer"] = null
        };
        var other = new JsonObject
        {
            ["id"] = "DEC-accepted", ["projectId"] = "other", ["suggestion"] = "Other project's suggestion", ["answer"] = null
        };
        bridge.Data.Decisions.Add(decision);
        bridge.Data.Decisions.Add(other);

        var result = bridge.AnswerDecision("p", "DEC-accepted", "accepted");

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal(suggestion, Text(decision["answer"]));
        Assert.Equal(suggestion, Text(result["decision"]!["answer"]));
        Assert.Equal(suggestion, Text(decision["suggestion"]));
        Assert.Equal("owner", Text(decision["answeredBy"]));
        Assert.Equal("2026-01-01T00:00:00.000Z", Text(decision["answeredAt"]));
        Assert.Null(other["answer"]);
        Assert.Equal(new[] { "persist" }, calls);
        Assert.Empty(bridge.Data.MegaTasks);
        Assert.Empty(bridge.Data.SubTasks);
    }

    [Fact]
    public void AnswerDecisionAllowsFirstAnswerAfterWorkStartedButRejectsSubsequentAnswer()
    {
        var f = new CollectionFixture();
        var decisionId = "DEC-test-1";
        var decision = new JsonObject
        {
            ["id"] = decisionId,
            ["projectId"] = "p",
            ["megaTaskId"] = Text(f.Mega["id"]),
            ["text"] = "Choose approach",
            ["suggestion"] = "Option A",
            ["answer"] = null,
            ["answeredBy"] = null,
            ["createdAt"] = f.Clock
        };
        f.Bridge.Data.Decisions.Add((JsonNode)decision);
        Assert.Equal("RUNNING", Text(f.Sub["status"]));

        var first = f.Bridge.AnswerDecision("p", decisionId, "Option B");
        Assert.True(first["ok"]!.GetValue<bool>());
        Assert.Equal("Option B", Text(decision["answer"]));
        Assert.Equal("owner", Text(decision["answeredBy"]));

        var second = f.Bridge.AnswerDecision("p", decisionId, "Option C");
        Assert.False(second["ok"]!.GetValue<bool>());
        Assert.Equal("The step that needs this decision has already started.", Text(second["reason"]));
        Assert.Equal("Option B", Text(decision["answer"]));
    }

    [Fact]
    public void DelegateDecisionReplacesAnswerRegardlessOfStartedWork()
    {
        var f = new CollectionFixture();
        var decisionId = "DEC-delegate-1";
        var decision = new JsonObject
        {
            ["id"] = decisionId,
            ["projectId"] = "p",
            ["megaTaskId"] = Text(f.Mega["id"]),
            ["text"] = "Choose default",
            ["suggestion"] = "Safe Default",
            ["answer"] = "Original Owner Answer",
            ["answeredBy"] = "owner",
            ["createdAt"] = f.Clock
        };
        f.Bridge.Data.Decisions.Add((JsonNode)decision);
        Assert.Equal("RUNNING", Text(f.Sub["status"]));

        var res = f.Bridge.DelegateDecision("p", decisionId, "Lead Auto");
        Assert.True(res["ok"]!.GetValue<bool>());
        Assert.Equal("Safe Default", Text(decision["answer"]));
        Assert.Equal("Decided by Lead Auto", Text(decision["answeredBy"]));
        Assert.Equal("Followed recommended suggestion: Safe Default", Text(decision["autoReason"]));
    }

    [Fact]
    public void ReassignRemainingInRunningWorkStopsWorkerCapturesTakeoverAndRestarts()
    {
        var f = new CollectionFixture();
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes("header\nworker line 1\nworker line 2");

        var killed = false;
        f.Kill = pid => { killed = true; return true; };
        f.CheckAlive = pid => !killed;

        var failKill = new CollectionFixture();
        failKill.Kill = pid => false;
        failKill.Alive = true;
        var ex = Assert.Throws<InvalidOperationException>(() =>
            failKill.Bridge.ReassignRemaining("p", Text(failKill.Mega["id"]), new JsonObject { [Text(failKill.Sub["id"])] = "b" }));
        Assert.Contains("Could not stop the worker", ex.Message);
        Assert.Contains("its model was not changed", ex.Message);

        var reassigned = f.Bridge.ReassignRemaining("p", Text(f.Mega["id"]), new JsonObject { [Text(f.Sub["id"])] = "b" }, "Quota switch");
        Assert.NotNull(reassigned);
        Assert.Equal("b", Text(f.Sub["assignedModelId"]));
        Assert.Equal("PENDING", Text(f.Sub["status"]));
        Assert.NotNull(f.Sub["takeover"]);
        Assert.Contains("worker line 1", Text(f.Sub["takeover"]!["logTail"]));
        Assert.Single(f.Bridge.Data.Results);
        Assert.Equal("BLOCKED", Text(f.Bridge.Data.Results[0]!["status"]));
        Assert.True(f.Bridge.Data.Results[0]!["modelChange"]!.GetValue<bool>());
    }

    static JsonObject PassedTestClaim(string command = "dotnet test", string status = "PASSED", string evidence = "all green") => new()
    {
        ["command"] = command, ["status"] = status, ["evidence"] = evidence
    };

    static string CodexCommandEvent(string command, int exitCode, string output = "ok") =>
        new JsonObject
        {
            ["type"] = "item.completed",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = command,
                ["exit_code"] = exitCode,
                ["aggregated_output"] = output
            }
        }.ToJsonString();

    [Fact]
    public void CollectDerivesObservedCheckOutcomesPreservesRawTestsAndImmutableLinks()
    {
        var f = new CollectionFixture();
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 0, "10 passed") + "\n");
        var result = f.Result();
        result["tests"] = new JsonArray(PassedTestClaim());
        var rawTestsJson = result["tests"]!.ToJsonString();
        f.Evidence(result);

        f.Collect();
        var painted = f.Bridge.Paint(f.Mega);

        var storedResult = Assert.Single(f.Bridge.Data.Results.OfType<JsonObject>());
        Assert.Equal(rawTestsJson, storedResult["tests"]!.ToJsonString());
        Assert.Equal(Text(f.Part["attemptId"]), Text(storedResult["attemptId"]));
        Assert.Equal("R-" + Text(f.Part["attemptId"]), Text(storedResult["resultId"]));
        Assert.Equal(Text(f.Part["structuredResultPath"]), Text(storedResult["evidencePath"]));
        Assert.Equal(Text(f.Part["logPath"]), Text(storedResult["logPath"]));
        Assert.Equal(Text(f.Part["exitPath"]), Text(storedResult["exitPath"]));

        var resChecks = storedResult["checkOutcomes"]!.AsObject();
        Assert.Equal(CheckOutcomes.Passed, Text(resChecks["outcome"]));
        Assert.Equal(1, resChecks["testsObserved"]!.GetValue<int>());
        Assert.Equal(1, resChecks["observed"]![CheckOutcomes.Passed]!.GetValue<int>());
        Assert.Equal(1, resChecks["testsReported"]!.GetValue<int>());

        var rawRef = resChecks["entries"]![0]!["rawEvidence"]!.AsObject();
        Assert.Equal(Text(f.Part["attemptId"]), Text(rawRef["attemptId"]));
        Assert.Equal("R-" + Text(f.Part["attemptId"]), Text(rawRef["resultId"]));
        Assert.Equal(Text(f.Part["structuredResultPath"]), Text(rawRef["evidencePath"]));
        Assert.Equal(Text(f.Part["logPath"]), Text(rawRef["logPath"]));
        Assert.Equal(Text(f.Part["exitPath"]), Text(rawRef["exitPath"]));

        Assert.Equal(CheckOutcomes.Passed, Text(f.Mega["checkOutcomes"]!["outcome"]));
        Assert.Equal(CheckOutcomes.Passed, Text(painted["checkOutcomes"]!["outcome"]));
        Assert.Equal(CheckOutcomes.Passed, Text(painted["megaTask"]!["checkOutcomes"]!["outcome"]));

        var step = Assert.Single(Execution.ReadStepOutcomes("synthetic", f.Files));
        Assert.Equal(1, step["testsReported"]!.GetValue<int>());
        Assert.Equal(1, step["testsPassed"]!.GetValue<int>());
        Assert.Equal(1, step["testsObserved"]!.GetValue<int>());
        Assert.Equal(1, step["observedPassed"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Passed, Text(step["effectiveOutcome"]));
    }

    [Theory]
    [InlineData("Verify the work independently against the job", true)]
    [InlineData("Build the second part", false)]
    public void TheIndependentCheckSettlesWhatTheBuilderOnlyReported(string title, bool settled)
    {
        var f = new CollectionFixture();
        var result = f.Result();
        // Its place in the work decides, not a word in the worker's own report.
        var claim = PassedTestClaim();
        claim[CheckOutcomes.Verification] = true;
        result["tests"] = new JsonArray(claim);
        f.Evidence(result);
        f.Collect();
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject));

        var second = (JsonObject)f.Sub.DeepClone();
        second["id"] = "second"; second["title"] = title; second["attemptIds"] = new JsonArray("attempt-second");
        f.Bridge.Data.SubTasks.Add((JsonNode)second);
        var next = (JsonObject)f.Bridge.Data.Results[0]!.DeepClone();
        next["resultId"] = "R-second"; next["subTaskId"] = "second"; next["attemptId"] = "attempt-second"; next["tests"] = new JsonArray();
        next["checkOutcomes"] = CheckOutcomes.Aggregate([new JsonObject
        {
            ["command"] = "npm run check", ["exitCode"] = 0, ["provenance"] = CheckOutcomes.Observed, ["attemptId"] = "attempt-second"
        }]);
        f.Bridge.Data.Results.Add((JsonNode)next);
        Assert.Equal(!settled, CheckOutcomes.HasUnmetRequiredChecks(f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject));
    }

    [Fact]
    public void CollectConfirmsAClaudeWorkersCheckFromItsWholeLog()
    {
        var f = new CollectionFixture();
        f.Models[0]["adapter"] = "claude";
        f.Models[0]["provider"] = "claude";
        f.Sub["provider"] = "claude";
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            """
            {"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"cd native && dotnet test"}}]}}
            {"type":"user","message":{"role":"user","content":[{"type":"tool_result","content":"10 passed","is_error":false,"tool_use_id":"t1"}]}}

            """ + string.Concat(Enumerable.Repeat("{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"}}\n", 3000)));
        var result = f.Result();
        result["tests"] = new JsonArray(PassedTestClaim("dotnet test (cwd native)", "PASSED", "10 passed"));
        f.Evidence(result);

        f.Collect();

        Assert.Equal(CheckOutcomes.Passed, Text(f.Bridge.Paint(f.Mega)["checkOutcomes"]!["outcome"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_antigravity_check_counts_from_the_whole_log_even_when_it_was_saved_as_missed(bool savedAsMissed)
    {
        // The owner's attempt-288, 23 December 2026: a 101 KB log, all checks run with exit 0, work stopped as unmet.
        var f = new CollectionFixture();
        f.Models[0]["adapter"] = "antigravity";
        f.Models[0]["provider"] = "antigravity";
        f.Sub["provider"] = "antigravity";
        var log = """{"step_update":{"step_type":"tool","state":"DONE","tool_name":"run_command","tool_info":{"parameters":{"CommandLine":"dotnet test"},"output":"Command exited with code 0."}}}""" + "\n"
            + string.Concat(Enumerable.Repeat("{\"step_update\":{\"step_type\":\"text\",\"text\":\"word\"}}\n", 3000));
        var path = Text(f.Part["logPath"]);
        f.Files.Content[path] = Encoding.UTF8.GetBytes(savedAsMissed ? "{}\n" : log);
        var result = f.Result();
        result["tests"] = new JsonArray(PassedTestClaim());
        f.Evidence(result);
        f.Collect();
        if (savedAsMissed)
        {
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject));
            // The version before marked it as read, with a reader that knew one way of writing the exit.
            f.Bridge.Data.Results[0]!.AsObject()["checksReadAgain"] = true;
            f.Files.Content[path] = Encoding.UTF8.GetBytes(log);
        }

        var checks = f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject;
        Assert.Equal(CheckOutcomes.Passed, Text(checks!["outcome"]));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(checks));
    }

    // Owner, 30 December 2026: the chat says once which limit stopped a command, also when the step then ended well.
    [Theory]
    [InlineData("COMPLETE")]
    [InlineData("FAILED")]
    public void A_command_stopped_by_a_limit_is_told_once(string status)
    {
        var f = new CollectionFixture();
        f.Write(Text(f.Part["structuredResultPath"]) + Runner.StoppedCommands, Obj("""{"stops":[{"event":"command-stopped","limit":"memory","said":"it used 15 GB of memory with 66 processes; the limit is 14.5 GB","command":"bash -c python3 test.py"}]}"""));
        var result = f.Result();
        result["status"] = status;
        f.Evidence(result);
        f.Collect(); f.Collect();
        var told = Assert.Single(f.Bridge.Data.Timeline.OfType<JsonObject>(), row => Text(row["type"]) == "COMMAND_STOPPED");
        Assert.Equal("Planwharf stopped one command, and the rest went on: it used 15 GB of memory with 66 processes; the limit is 14.5 GB. Command: bash -c python3 test.py", Text(told["summary"]));
    }

    [Theory]
    [InlineData("COMPLETE", false)]
    [InlineData("RUNNING", true)]
    public void AnEarlierProcessThatEndedBadlyIsNotShownOnceTheStepIsFinished(string status, bool shown)
    {
        // The owner's attempt-331, 24 December 2026: the card of finished work named "(worker process)".
        var f = new CollectionFixture();
        f.Collect();
        f.Sub["status"] = status;
        f.Sub["attemptIds"] = new JsonArray("attempt-0", Text(f.Part["attemptId"]));
        f.Sub["historicalCheckEntries"] = new JsonArray(new JsonObject { ["command"] = "(worker process)", ["subTaskId"] = Text(f.Sub["id"]),
            ["attemptId"] = "attempt-0", ["provenance"] = "observed", ["exitCode"] = 1, ["status"] = "FAILED" });
        var checks = f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject;
        Assert.Equal(shown, (checks?["commands"] as JsonArray ?? []).Any(command => Text(command!["command"]) == "(worker process)"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_codex_check_counts_from_the_whole_log_even_when_it_was_saved_as_missed(bool savedAsMissed)
    {
        // The owner's attempt-296, 23 December 2026: the suites ran first, then diffs and documents filled the tail.
        var f = new CollectionFixture();
        f.Models[0]["adapter"] = "codex";
        f.Models[0]["provider"] = "codex";
        f.Sub["provider"] = "codex";
        var log = "exec\n/bin/bash -lc 'dotnet test' in /home/me/project\n succeeded in 44ms:\nPassed!\n\ncodex\nNow the documents.\n"
            + string.Concat(Enumerable.Repeat("+a line of a document that the worker wrote after its checks\n", 3000));
        var path = Text(f.Part["logPath"]);
        f.Files.Content[path] = Encoding.UTF8.GetBytes(savedAsMissed ? "codex\n" : log);
        var result = f.Result();
        result["tests"] = new JsonArray(PassedTestClaim());
        f.Evidence(result);
        f.Collect();
        if (savedAsMissed)
        {
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject));
            f.Bridge.Data.Results[0]!.AsObject().Remove("checksReadAgain");
            f.Files.Content[path] = Encoding.UTF8.GetBytes(log);
        }

        var checks = f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject;
        Assert.Equal(CheckOutcomes.Passed, Text(checks!["outcome"]));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(checks));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_grok_check_counts_from_the_whole_log_even_when_it_was_saved_as_missed(bool savedAsMissed)
    {
        // The owner's attempt-699, 31 December 2026: Grok writes every output as a list of numbers, so a few commands
        // after the test filled the tail. The step before had seen the same test fail, and finished work stopped.
        var f = new CollectionFixture();
        f.Models[0]["adapter"] = "grok";
        f.Models[0]["provider"] = "grok";
        f.Sub["provider"] = "grok";
        static string Ran(string command, int exit) => new JsonObject
        {
            ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result",
                ["content"] = new JsonObject { ["output_for_prompt"] = "exit: " + exit, ["exit_code"] = exit, ["command"] = command, ["timed_out"] = false }.ToJsonString() }) }
        }.ToJsonString() + "\n";
        var log = Ran("dotnet test", 1) + Ran("dotnet test", 0) + string.Concat(Enumerable.Repeat(Ran("git status --short", 0), 500));
        var path = Text(f.Part["logPath"]);
        f.Files.Content[path] = Encoding.UTF8.GetBytes(savedAsMissed ? "{}\n" : log);
        var result = f.Result();
        result["tests"] = new JsonArray(PassedTestClaim());
        f.Evidence(result);
        f.Collect();
        f.Sub["attemptIds"] = new JsonArray("attempt-0", Text(f.Part["attemptId"]));
        f.Sub["historicalCheckEntries"] = new JsonArray(new JsonObject { ["command"] = "dotnet test", ["subTaskId"] = Text(f.Sub["id"]),
            ["attemptId"] = "attempt-0", ["provenance"] = "observed", ["exitCode"] = 1 });
        if (savedAsMissed)
        {
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject));
            f.Files.Content[path] = Encoding.UTF8.GetBytes(log);
            f.Bridge.Data.Results[0]!.AsObject()["checksReadAgain"] = 6;
        }

        var checks = f.Bridge.Paint(f.Mega)["checkOutcomes"] as JsonObject;
        Assert.Equal(CheckOutcomes.Passed, Text(checks!["outcome"]));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(checks));
    }

    [Theory]
    [InlineData("claude", """{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Bash","input":{"command":"dotnet test"}}]}}""", CheckOutcomes.Unknown)]
    [InlineData("antigravity", """{"step_update":{"step_type":"tool","state":"DONE","tool_name":"run_command","tool_info":{"parameters":{"CommandLine":"dotnet test"}}}}""", CheckOutcomes.Unknown)]
    [InlineData("codex", """{"type":"item.completed","item":{"type":"command_execution","command":"dotnet test"}}""", CheckOutcomes.Unknown)]
    [InlineData("codex", """{"type":"item.completed","item":{"type":"command_execution","command":"dotnet test","exit_code":127,"aggregated_output":"sh: dotnet: not found"}}""", CheckOutcomes.DidNotRun)]
    public void CollectDoesNotPromoteStreamWithoutExitCodeAndHonorsExit127OverWorkerProse(string adapter, string logLine, string expectedOutcome)
    {
        var f = new CollectionFixture();
        f.Models[0]["adapter"] = adapter;
        f.Models[0]["provider"] = adapter;
        f.Sub["provider"] = adapter;
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(logLine + "\n");

        var result = f.Result();
        result["tests"] = new JsonArray(PassedTestClaim("dotnet test", "PASSED", "COMPLETE. All tests green."));
        var rawTestsJson = result["tests"]!.ToJsonString();
        f.Evidence(result);

        f.Collect();
        var painted = f.Bridge.Paint(f.Mega);
        var storedResult = Assert.Single(f.Bridge.Data.Results.OfType<JsonObject>());

        Assert.Equal(rawTestsJson, storedResult["tests"]!.ToJsonString());
        Assert.Equal(expectedOutcome, Text(storedResult["checkOutcomes"]!["outcome"]));
        Assert.Equal(expectedOutcome, Text(painted["checkOutcomes"]!["outcome"]));
        Assert.NotEqual(CheckOutcomes.Passed, Text(painted["checkOutcomes"]!["outcome"]));
        Assert.Equal(0, storedResult["checkOutcomes"]!["observed"]![CheckOutcomes.Passed]!.GetValue<int>());

        var step = Assert.Single(Execution.ReadStepOutcomes("synthetic", f.Files));
        Assert.Equal(1, step["testsReported"]!.GetValue<int>());
        Assert.Equal(1, step["testsPassed"]!.GetValue<int>());
        Assert.Equal(0, step["observedPassed"]!.GetValue<int>());
        Assert.Equal(expectedOutcome, Text(step["effectiveOutcome"]));
    }

    [Fact]
    public void CollectNegativeControlInWorkerReportAndExitTimeoutOutrankCompleteProse()
    {
        var f = new CollectionFixture();
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(CodexCommandEvent("dotnet test", 0, "ok") + "\n");
        var result = f.Result();
        result["tests"] = new JsonArray(PassedTestClaim("dotnet test", "PASSED", "command not found during check"));
        f.Evidence(result);
        f.Write(Text(f.Part["exitPath"]), new JsonObject
        {
            ["attemptId"] = f.Part["attemptId"]?.DeepClone(),
            ["provider"] = f.Sub["provider"]?.DeepClone(),
            ["model"] = f.Sub["cli"]?.DeepClone(),
            ["exitCode"] = 0,
            ["timedOut"] = false
        });

        f.Collect();
        var checks = f.Bridge.Data.Results[0]!["checkOutcomes"]!.AsObject();
        Assert.Equal(CheckOutcomes.DidNotRun, Text(checks["outcome"]));
        Assert.Equal(0, checks["observed"]![CheckOutcomes.Passed]!.GetValue<int>());

        var timeoutFixture = new CollectionFixture();
        timeoutFixture.Files.Content[Text(timeoutFixture.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 0, "ok") + "\n");
        var timeoutResult = timeoutFixture.Result("FAILED");
        timeoutResult["tests"] = new JsonArray(PassedTestClaim());
        timeoutFixture.Write(Text(timeoutFixture.Part["structuredResultPath"]), timeoutResult);
        timeoutFixture.Write(Text(timeoutFixture.Part["exitPath"]), new JsonObject
        {
            ["attemptId"] = timeoutFixture.Part["attemptId"]?.DeepClone(),
            ["provider"] = timeoutFixture.Sub["provider"]?.DeepClone(),
            ["model"] = timeoutFixture.Sub["cli"]?.DeepClone(),
            ["exitCode"] = 0,
            ["timedOut"] = true,
            ["error"] = "worker timed out"
        });

        timeoutFixture.Collect();
        var timeoutChecks = timeoutFixture.Bridge.Data.Results[0]!["checkOutcomes"]!.AsObject();
        Assert.Equal(CheckOutcomes.TimedOut, Text(timeoutChecks["outcome"]));
        Assert.Equal(1, timeoutChecks["observed"]![CheckOutcomes.TimedOut]!.GetValue<int>());

        var launchFixture = new CollectionFixture();
        launchFixture.Files.Content[Text(launchFixture.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 0, "ok") + "\n");
        var launchResult = launchFixture.Result("FAILED");
        launchResult["tests"] = new JsonArray(PassedTestClaim());
        launchFixture.Write(Text(launchFixture.Part["structuredResultPath"]), launchResult);
        launchFixture.Write(Text(launchFixture.Part["exitPath"]), new JsonObject
        {
            ["attemptId"] = launchFixture.Part["attemptId"]?.DeepClone(),
            ["provider"] = launchFixture.Sub["provider"]?.DeepClone(),
            ["model"] = launchFixture.Sub["cli"]?.DeepClone(),
            ["exitCode"] = 0,
            ["timedOut"] = "not-a-bool",
            ["launchFailed"] = true,
            ["error"] = "spawn ENOENT"
        });

        launchFixture.Collect();
        var launchChecks = launchFixture.Bridge.Data.Results[0]!["checkOutcomes"]!.AsObject();
        Assert.Equal(CheckOutcomes.DidNotRun, Text(launchChecks["outcome"]));
        Assert.Equal(1, launchChecks["observed"]![CheckOutcomes.DidNotRun]!.GetValue<int>());
    }

    [Fact]
    public void PersistReloadRecomputesCheckOutcomesAcrossRestorePaintReconcileAndIsIdempotent()
    {
        var tempRoot = Directory.CreateTempSubdirectory("pw-exec-checks-").FullName;
        try
        {
            var storePath = Path.Combine(tempRoot, "store.json");
            var f = new CollectionFixture();
            f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
                CodexCommandEvent("dotnet test", 1, "1 failed") + "\n");
            var result = f.Result("FAILED");
            result["tests"] = new JsonArray(PassedTestClaim("dotnet test", "PASSED", "claims green"));
            f.Write(Text(f.Part["structuredResultPath"]), result);
            f.Write(Text(f.Part["exitPath"]), new JsonObject
            {
                ["attemptId"] = f.Part["attemptId"]?.DeepClone(),
                ["provider"] = f.Sub["provider"]?.DeepClone(),
                ["model"] = f.Sub["cli"]?.DeepClone(),
                ["exitCode"] = 1
            });

            f.Collect();
            var painted = f.Bridge.Paint(f.Mega);
            Assert.Equal(CheckOutcomes.Failed, Text(painted["checkOutcomes"]!["outcome"]));

            // Tamper cached outcomes/counts on persisted store before saving to disk.
            var persistedStore = JsonNode.Parse(f.Store.ToJsonString())!.AsObject();
            var exec = persistedStore["execution"]!.AsObject();
            var tamperedRes = exec["results"]![0]!.AsObject();
            tamperedRes["checkOutcomes"]!["outcome"] = CheckOutcomes.Passed;
            tamperedRes["checkOutcomes"]!["observed"]![CheckOutcomes.Passed] = 99;
            tamperedRes["checkOutcomes"]!["entries"]![0]!["outcome"] = CheckOutcomes.Passed;
            exec["megaTasks"]![0]!["checkOutcomes"]!["outcome"] = CheckOutcomes.Passed;
            File.WriteAllText(storePath, persistedStore.ToJsonString());

            var reloadedExec = JsonNode.Parse(File.ReadAllText(storePath))!["execution"]!.AsObject();
            var freshStore = new JsonObject();
            var freshRow = new JsonObject();
            var freshBridge = Execution.CreateExecutionBridge(new ExecutionOptions
            {
                Store = freshStore,
                Attempts = AttemptEngine.Create(new AttemptIo()),
                Directory = Path.Combine(tempRoot, "attempts"),
                Files = f.Files,
                Models = () => f.Models,
                RowFor = (_, _) => freshRow,
                Inspect = _ => Obj("""{"git":false,"dirty":[]}"""),
                Now = () => f.Clock,
                LeadId = () => "lead",
                SessionId = "reloaded",
                Persist = () => { },
                IsProcessAlive = _ => false
            });

            freshBridge.Restore("p", reloadedExec);
            freshBridge.Restore("p", reloadedExec);
            var restoredMega = freshBridge.Target("p", Text(f.Mega["id"]));
            freshBridge.Reconcile(restoredMega);
            var repainted = freshBridge.Paint(restoredMega);

            Assert.Single(freshBridge.Data.Results);
            Assert.Equal(CheckOutcomes.Failed, Text(freshBridge.Data.Results[0]!["checkOutcomes"]!["outcome"]));
            Assert.Equal(0, freshBridge.Data.Results[0]!["checkOutcomes"]!["observed"]![CheckOutcomes.Passed]!.GetValue<int>());
            Assert.Equal(CheckOutcomes.Failed, Text(restoredMega["checkOutcomes"]!["outcome"]));
            Assert.Equal(CheckOutcomes.Failed, Text(repainted["checkOutcomes"]!["outcome"]));

            var snapshot = freshStore.ToJsonString();
            var rowSnapshot = freshRow.ToJsonString();
            freshBridge.Reconcile(restoredMega);
            freshBridge.Paint(restoredMega);
            freshBridge.Restore("p", reloadedExec);
            Assert.Equal(snapshot, freshStore.ToJsonString());
            Assert.Equal(rowSnapshot, freshRow.ToJsonString());
        }
        finally { Directory.Delete(tempRoot, true); }
    }

    [Fact]
    public void LegacyStoredRecordsWithoutCheckOutcomesNeverFabricatePassed()
    {
        var store = new JsonObject();
        var row = new JsonObject();
        var bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            Store = store,
            Attempts = AttemptEngine.Create(new AttemptIo()),
            Directory = Path.Combine(Path.GetTempPath(), "pw-legacy"),
            Files = new MemoryFiles(),
            Models = () => [],
            RowFor = (_, _) => row,
            Inspect = _ => Obj("""{"git":false,"dirty":[]}"""),
            Now = () => "2026-01-01T00:00:00.000Z",
            LeadId = () => "lead",
            SessionId = "s",
            Persist = () => { }
        });

        var legacyPayload = new JsonObject
        {
            ["megaTasks"] = new JsonArray(
                new JsonObject { ["id"] = "MT-legacy-passed", ["projectId"] = "p", ["title"] = "Legacy Pass", ["status"] = "COMPLETE" },
                new JsonObject { ["id"] = "MT-legacy-empty", ["projectId"] = "p", ["title"] = "Legacy Empty", ["status"] = "COMPLETE" },
                new JsonObject { ["id"] = "MT-legacy-notrun", ["projectId"] = "p", ["title"] = "Legacy NotRun", ["status"] = "COMPLETE" }),
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "ST-1", ["megaTaskId"] = "MT-legacy-passed", ["status"] = "COMPLETE" },
                new JsonObject { ["id"] = "ST-2", ["megaTaskId"] = "MT-legacy-notrun", ["status"] = "COMPLETE" }),
            ["results"] = new JsonArray(
                new JsonObject
                {
                    ["resultId"] = "R-1", ["attemptId"] = "A-1", ["subTaskId"] = "ST-1", ["megaTaskId"] = "MT-legacy-passed",
                    ["status"] = "COMPLETE", ["summary"] = "All tests passed", ["exitCode"] = 0,
                    ["tests"] = new JsonArray(PassedTestClaim("dotnet test", "PASSED", "10 passed"))
                },
                new JsonObject
                {
                    ["resultId"] = "R-2", ["attemptId"] = "A-2", ["subTaskId"] = "ST-2", ["megaTaskId"] = "MT-legacy-notrun",
                    ["status"] = "COMPLETE", ["summary"] = "Done", ["exitCode"] = 0,
                    ["tests"] = new JsonArray(PassedTestClaim("dotnet test", "NOT_RUN", "exit code 127"))
                })
        };

        bridge.Restore("p", legacyPayload);

        var legacyPassedMega = bridge.Target("p", "MT-legacy-passed");
        var legacyEmptyMega = bridge.Target("p", "MT-legacy-empty");
        var legacyNotRunMega = bridge.Target("p", "MT-legacy-notrun");

        Assert.Equal(CheckOutcomes.Unknown, Text(legacyPassedMega["checkOutcomes"]!["outcome"]));
        Assert.Equal(0, legacyPassedMega["checkOutcomes"]!["testsObserved"]!.GetValue<int>());
        Assert.Equal(1, legacyPassedMega["checkOutcomes"]!["testsReported"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Unknown, Text(legacyEmptyMega["checkOutcomes"]!["outcome"]));
        Assert.Equal(CheckOutcomes.DidNotRun, Text(legacyNotRunMega["checkOutcomes"]!["outcome"]));

        var paintedNotRun = bridge.Paint(legacyNotRunMega);
        Assert.Equal(CheckOutcomes.DidNotRun, Text(paintedNotRun["checkOutcomes"]!["outcome"]));
        bridge.Reconcile(legacyPassedMega);
        Assert.Equal(CheckOutcomes.Unknown, Text(legacyPassedMega["checkOutcomes"]!["outcome"]));
    }

    [Fact]
    public void RetryRecoveryAcrossReassignRemainingSupersedesFailureAndRetainsHistory()
    {
        var f = new CollectionFixture();
        var firstAttemptId = Text(f.Part["attemptId"]);
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 1, "failed test") + "\n");
        f.Write(Text(f.Part["exitPath"]), new JsonObject
        {
            ["attemptId"] = firstAttemptId,
            ["provider"] = f.Sub["provider"]?.DeepClone(),
            ["model"] = f.Sub["cli"]?.DeepClone(),
            ["exitCode"] = 1
        });
        var killed = false;
        f.Kill = _ => { killed = true; return true; };
        f.CheckAlive = _ => !killed;

        f.Bridge.ReassignRemaining("p", Text(f.Mega["id"]), new JsonObject { [Text(f.Sub["id"])] = "b" }, "Retry on b");
        Assert.Equal(CheckOutcomes.Failed, Text(f.Mega["checkOutcomes"]!["outcome"]));
        Assert.Single(f.Bridge.Data.Results);

        f.CheckAlive = null;
        f.LaunchAgain();
        var secondAttemptId = Text(f.Part["attemptId"]);
        Assert.NotEqual(firstAttemptId, secondAttemptId);
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 0, "all green") + "\n");
        var secondResult = f.Result("COMPLETE");
        secondResult["tests"] = new JsonArray(PassedTestClaim("dotnet test", "PASSED", "all green"));
        f.Evidence(secondResult);
        f.Collect();
        var painted = f.Bridge.Paint(f.Mega);

        Assert.Equal(2, f.Bridge.Data.Results.Count);
        Assert.Equal(CheckOutcomes.Passed, Text(f.Mega["checkOutcomes"]!["outcome"]));
        Assert.Equal(CheckOutcomes.Passed, Text(painted["checkOutcomes"]!["outcome"]));
        var entries = f.Mega["checkOutcomes"]!["entries"]!.AsArray();
        Assert.Contains(entries, e => Text(e!["attemptId"]) == firstAttemptId && Text(e["outcome"]) == CheckOutcomes.Failed);
        Assert.Contains(entries, e => Text(e!["attemptId"]) == secondAttemptId && Text(e["outcome"]) == CheckOutcomes.Passed);
    }

    [Fact]
    public void RetryRecoveryAcrossResumeSupersedesEarlierFailedAttempt()
    {
        var f = new CollectionFixture();
        var item = ProposalItem();
        var job = ProposalJob();
        var firstAttemptId = Text(f.Part["attemptId"]);
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 1, "initial failure") + "\n");
        var firstResult = f.Result("FAILED");
        firstResult["tests"] = new JsonArray(PassedTestClaim("dotnet test", "FAILED", "1 failed"));
        f.Write(Text(f.Part["structuredResultPath"]), firstResult);
        f.Write(Text(f.Part["exitPath"]), new JsonObject
        {
            ["attemptId"] = firstAttemptId,
            ["provider"] = f.Sub["provider"]?.DeepClone(),
            ["model"] = f.Sub["cli"]?.DeepClone(),
            ["exitCode"] = 1
        });
        f.Alive = false;
        f.Bridge.Advance(item, job, [], schedule: false);
        Assert.Equal("FAILED", Text(f.Mega["status"]));
        Assert.Equal(CheckOutcomes.Failed, Text(f.Mega["checkOutcomes"]!["outcome"]));

        var cpId = Text(f.Bridge.Data.Checkpoints[0]!["id"]);
        var resumed = f.Bridge.Resume(item, job, new JsonObject { ["checkpointId"] = cpId, ["megaTaskId"] = Text(f.Mega["id"]) });
        Assert.True(resumed["ok"]!.GetValue<bool>());

        f.LaunchAgain();
        var secondAttemptId = Text(f.Part["attemptId"]);
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 0, "10 passed") + "\n");
        var secondResult = f.Result("COMPLETE");
        secondResult["tests"] = new JsonArray(PassedTestClaim("dotnet test", "PASSED", "10 passed"));
        f.Evidence(secondResult);
        f.Collect();
        var painted = f.Bridge.Paint(f.Mega);

        Assert.Equal(2, f.Bridge.Data.Results.Count);
        Assert.Equal(CheckOutcomes.Passed, Text(f.Mega["checkOutcomes"]!["outcome"]));
        Assert.Equal(CheckOutcomes.Passed, Text(painted["checkOutcomes"]!["outcome"]));
        Assert.Contains(f.Mega["checkOutcomes"]!["entries"]!.AsArray(), e => Text(e!["attemptId"]) == firstAttemptId && Text(e["outcome"]) == CheckOutcomes.Failed);
        Assert.Contains(f.Mega["checkOutcomes"]!["entries"]!.AsArray(), e => Text(e!["attemptId"]) == secondAttemptId && Text(e["outcome"]) == CheckOutcomes.Passed);
    }

    [Fact]
    public void RetryRecoveryAcrossRerouteNoVerdictRetainsFailedAttemptHistoryAndRecovers()
    {
        var f = new CollectionFixture();
        var firstAttemptId = Text(f.Part["attemptId"]);
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 127, "dotnet: command not found") + "\n");
        f.Collect();
        Assert.Equal("PENDING", Text(f.Sub["status"]));
        Assert.Equal(1, f.Sub["noVerdictTries"]!.GetValue<int>());
        var midPaint = f.Bridge.Paint(f.Mega);
        Assert.Equal(CheckOutcomes.DidNotRun, Text(midPaint["checkOutcomes"]!["outcome"]));

        f.LaunchAgain();
        var secondAttemptId = Text(f.Part["attemptId"]);
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 0, "ok") + "\n");
        var secondResult = f.Result("COMPLETE");
        secondResult["tests"] = new JsonArray(PassedTestClaim("dotnet test", "PASSED", "ok"));
        f.Evidence(secondResult);
        f.Collect();
        var painted = f.Bridge.Paint(f.Mega);

        Assert.Equal(CheckOutcomes.Passed, Text(painted["checkOutcomes"]!["outcome"]));
        var entries = painted["checkOutcomes"]!["entries"]!.AsArray();
        Assert.Contains(entries, e => Text(e!["attemptId"]) == firstAttemptId && Text(e["outcome"]) == CheckOutcomes.DidNotRun);
        Assert.Contains(entries, e => Text(e!["attemptId"]) == secondAttemptId && Text(e["outcome"]) == CheckOutcomes.Passed);
    }

    [Fact]
    public void An_addition_resumes_work_stopped_by_a_failed_step()
    {
        // Owner, 17 December 2026: Verify failed on old tests the step could not touch; Resume reran the same
        // check and failed again. The lead's repair, added to the stopped work, must run and then Verify again.
        var f = new CollectionFixture();
        f.Mega["status"] = "FAILED";
        var added = f.Bridge.AppendAddition(ProposalItem(), ProposalJob(), Text(f.Mega["id"]), new JsonObject
        {
            ["addition"] = "Update the stale assertions in `tests/WindowTests.cs`.",
            ["modelId"] = "b"
        });

        Assert.True(added["ok"]!.GetValue<bool>());
        Assert.Equal("RUNNING", Text(f.Mega["status"]));
        var repair = f.Bridge.Data.SubTasks.OfType<JsonObject>().Single(s => Text(s["title"]).Contains("stale assertions", StringComparison.Ordinal));
        Assert.Equal(new[] { "tests/WindowTests.cs" }, repair["scope"]!.AsArray().Select(Text));
    }

    [Fact]
    public void RetryRecoveryAcrossNewSubTaskAttemptSupersedesEarlierCommandFailure()
    {
        var f = new CollectionFixture();
        var item = ProposalItem();
        var job = ProposalJob();
        var firstAttemptId = Text(f.Part["attemptId"]);
        f.Files.Content[Text(f.Part["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet build", 0, "ok") + "\n" +
            CodexCommandEvent("dotnet test", 1, "1 failed") + "\n");
        var firstResult = f.Result("COMPLETE");
        firstResult["tests"] = new JsonArray(
            PassedTestClaim("dotnet build", "PASSED", "ok"),
            PassedTestClaim("dotnet test", "FAILED", "1 failed"));
        f.Evidence(firstResult);
        f.Collect();
        Assert.Equal(CheckOutcomes.Failed, Text(f.Mega["checkOutcomes"]!["outcome"]));

        f.Alive = true;
        var added = f.Bridge.AppendAddition(item, job, Text(f.Mega["id"]), new JsonObject
        {
            ["title"] = "Fix failing test",
            ["files"] = new JsonArray("src/fix.cs"),
            ["modelId"] = "b"
        });
        Assert.True(added["ok"]!.GetValue<bool>());

        var newSub = f.Bridge.Data.SubTasks.OfType<JsonObject>().Single(s => Text(s["title"]) == "Fix failing test");
        var newPart = f.Row["dispatch"]!.AsArray().OfType<JsonObject>().Single(p => JsonNode.DeepEquals(p["subTaskId"], newSub["id"]));
        var secondAttemptId = Text(newPart["attemptId"]);
        f.Files.Content[Text(newPart["logPath"])] = Encoding.UTF8.GetBytes(
            CodexCommandEvent("dotnet test", 0, "all green") + "\n");
        var secondResult = new JsonObject
        {
            ["resultId"] = "R-" + secondAttemptId,
            ["attemptId"] = secondAttemptId,
            ["subTaskId"] = newSub["id"]?.DeepClone(),
            ["megaTaskId"] = f.Mega["id"]?.DeepClone(),
            ["status"] = "COMPLETE",
            ["summary"] = "Fixed test",
            ["filesChanged"] = new JsonArray("src/fix.cs"),
            ["tests"] = new JsonArray(PassedTestClaim("dotnet test", "PASSED", "all green")),
            ["blockers"] = new JsonArray(),
            ["nextAction"] = "Done"
        };
        f.Write(Text(newPart["structuredResultPath"]), secondResult);
        f.Write(Text(newPart["exitPath"]), new JsonObject
        {
            ["attemptId"] = secondAttemptId,
            ["provider"] = newSub["provider"]?.DeepClone(),
            ["model"] = newSub["cli"]?.DeepClone(),
            ["exitCode"] = 0
        });
        f.Alive = false;
        f.Bridge.Reconcile(f.Mega);
        var painted = f.Bridge.Paint(f.Mega);

        Assert.Equal(CheckOutcomes.Passed, Text(painted["checkOutcomes"]!["outcome"]));
        var entries = painted["checkOutcomes"]!["entries"]!.AsArray();
        Assert.Contains(entries, e => Text(e!["attemptId"]) == firstAttemptId && Text(e["normalizedCommand"]) == "dotnet test" && Text(e["outcome"]) == CheckOutcomes.Failed);
        Assert.Contains(entries, e => Text(e!["attemptId"]) == secondAttemptId && Text(e["normalizedCommand"]) == "dotnet test" && Text(e["outcome"]) == CheckOutcomes.Passed);
    }
}
