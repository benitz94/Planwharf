using Planwharf.Engine;
using System.Diagnostics;
using Xunit;

namespace Planwharf.Engine.Tests;

public class PlanFileTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Next_part_requires_merged_dependencies_and_preserves_chain_history(string newline)
    {
        var folder = ScenarioParityTests.RealRootForTests(Folder());
        try
        {
            const string parent = "Ship goal";
            var assessment = Suggested(parent);
            var first = assessment.Parts[0];
            var second = assessment.Parts[1];
            var firstFile = new PlanFile(PartGit(first.Branch));
            firstFile.WritePlan(folder, new(parent, "base", "feat/parent",
                [new(Label: "Past step", Done: true, Commit: "1234567")], "Past evidence"));
            Assert.True(firstFile.WriteParts(folder, parent, assessment));
            File.WriteAllText(PlanFile.PlanPath(folder), PlanFile.Read(folder).Replace("\n", newline, StringComparison.Ordinal));
            Assert.True(firstFile.PrepareFirstPart(folder, parent, first.Id).Ok);
            var git = PartGit(second.Branch);
            var file = new PlanFile(git);
            var before = PlanFile.Read(folder);
            Assert.False(file.PrepareNextPart(folder, parent, second.Id).Ok);
            Assert.Empty(git.Calls);
            Assert.Equal(before, PlanFile.Read(folder));
            Assert.True(firstFile.UpdatePartStatus(folder, parent, first.Id, "built", "abcdef0"));
            before = PlanFile.Read(folder);
            Assert.False(file.PrepareNextPart(folder, parent, second.Id).Ok);
            Assert.Equal(before, PlanFile.Read(folder));
            Assert.True(firstFile.UpdatePartStatus(folder, parent, first.Id, "merged"));
            Assert.True(firstFile.UpdatePartStatus(folder, parent, first.Id, "merged", "abcdef0"));
            Assert.True(firstFile.PrepareFirstPart(folder, parent, first.Id).Ok);
            Assert.False(firstFile.UpdatePartStatus(folder, parent, first.Id, "merged", "1234567"));

            Assert.True(file.PrepareNextPart(folder, parent, second.Id).Ok);
            Assert.Contains("switch --no-track -c " + second.Branch + " origin/main", git.Calls);
            var building = PlanFile.Read(folder);
            var parsed = PlanFile.Parse(building);
            Assert.Equal(GoalSplitting.PartGoal(second), parsed.Goal);
            Assert.Equal(second.Branch, parsed.Branch);
            Assert.Equal("origin/main abcdef0", parsed.Base);
            Assert.Equal("Past evidence", parsed.Done);
            Assert.Equal(PlanFile.Parse(before).Steps, parsed.Steps);
            Assert.Equal(1, building.Split("Original goal: ", StringSplitOptions.None).Length - 1);
            Assert.Contains("Original goal: \"Ship goal\"", building);
            var calls = git.Calls.Count;
            Assert.True(new PlanFile(git).PrepareNextPart(folder, parent, second.Id).Ok);
            Assert.Equal(calls, git.Calls.Count);
            Assert.Equal(building, PlanFile.Read(folder));
            Assert.True(file.UpdatePartStatus(folder, parent, second.Id, "building"));
            Assert.False(file.UpdatePartStatus(folder, parent, second.Id, "merged"));
            Assert.False(file.UpdatePartStatus(folder, parent, second.Id, "built", "invalid"));
            Assert.True(file.UpdatePartStatus(folder, parent, second.Id, "built", "123456789abcdef"));
            Assert.True(file.PrepareNextPart(folder, parent, second.Id).Ok);
            Assert.True(file.UpdatePartStatus(folder, parent, second.Id, "built", "123456789abcdef"));
            Assert.True(file.UpdatePartStatus(folder, parent, second.Id, "merged"));
            var merged = PlanFile.Read(folder);
            Assert.True(file.UpdatePartStatus(folder, parent, second.Id, "merged"));
            Assert.True(file.PrepareNextPart(folder, parent, second.Id).Ok);
            Assert.False(file.UpdatePartStatus(folder, parent, second.Id, "building"));
            Assert.Equal(merged, PlanFile.Read(folder));
            var saved = PlanFile.ParseParts(PlanFile.Parse(merged).PartsText)!;
            Assert.True(GoalSplitting.AllPartsMerged(saved));
            Assert.Equal("abcdef0", saved.Parts[0].Commit);
            Assert.Equal("123456789abcdef", saved.Parts[1].Commit);
            if (newline == "\r\n") Assert.DoesNotContain("\n", merged.Replace("\r\n", "", StringComparison.Ordinal));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Git_keeps_the_users_credential_helpers_and_nothing_else_of_their_global_config()
    {
        // Owner, 18 December 2026: a private repository "could not be read" because git ran without the sign-in.
        var settings = ProcessPlanGit.ParseCredentialSettings(
            "credential.helper \ncredential.https://github.com.helper !/usr/bin/gh auth git-credential\r\nuser.name Someone\ncredential.helper store\n");
        Assert.Equal(new[]
        {
            ("credential.helper", ""),
            ("credential.https://github.com.helper", "!/usr/bin/gh auth git-credential"),
            ("credential.helper", "store")
        }, settings);
    }

    [Fact]
    public void First_part_starts_after_uncommitted_changes_are_set_aside_in_real_git()
    {
        // Owner, 17 December 2026: "Part 1 could not start: The first part requires a branch from the refreshed
        // remote base." Setting changes aside left a chat line, and that line was read as "offline".
        var root = ScenarioParityTests.RealRootForTests(Folder());
        var folder = Path.Combine(root, "work");
        var remote = Path.Combine(root, "remote.git");
        try
        {
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(remote);
            Git(remote, "init", "--bare", "-q");
            Git(folder, "init", "-q", "-b", "main");
            File.WriteAllText(Path.Combine(folder, "notes.md"), "first\n");
            Git(folder, "add", "notes.md");
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-qm", "initial");
            Git(folder, "remote", "add", "origin", remote);
            Git(folder, "push", "-q", "-u", "origin", "main");
            Git(remote, "symbolic-ref", "HEAD", "refs/heads/main");
            File.WriteAllText(Path.Combine(folder, "notes.md"), "changed and not committed\n");

            const string parent = "Ship goal";
            var assessment = Suggested(parent);
            var file = new PlanFile();
            file.EnsureExclude(folder);
            file.WritePlan(folder, new(parent, "origin/main", "main"));
            Assert.True(file.WriteParts(folder, parent, assessment));
            var started = file.PrepareFirstPart(folder, parent, assessment.Parts[0].Id);

            Assert.True(started.Ok, started.Reason);
            Assert.False(started.Offline);
            Assert.Contains("Set aside uncommitted changes", started.Chat);
            Assert.Equal(assessment.Parts[0].Branch, Git(folder, "branch", "--show-current"));
            Assert.Contains("Planwharf set these aside", Git(folder, "stash", "list"));
        }
        finally { Remove(root); }
    }

    [Fact]
    public void Next_part_creates_branch_from_refreshed_origin_main_in_real_git()
    {
        var root = ScenarioParityTests.RealRootForTests(Folder());
        var folder = Path.Combine(root, "work");
        var remote = Path.Combine(root, "remote.git");
        var upstream = Path.Combine(root, "upstream");
        try
        {
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(remote);
            Directory.CreateDirectory(upstream);
            Git(remote, "init", "--bare", "-q");
            Git(folder, "init", "-q", "-b", "main");
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "initial");
            Git(folder, "remote", "add", "origin", remote);
            Git(folder, "push", "-q", "-u", "origin", "main");
            Git(remote, "symbolic-ref", "HEAD", "refs/heads/main");

            const string parent = "Ship goal";
            var assessment = Suggested(parent);
            var first = assessment.Parts[0];
            var second = assessment.Parts[1];
            var file = new PlanFile();
            file.EnsureExclude(folder);
            file.WritePlan(folder, new(parent, "origin/main", "feat/parent"));
            Assert.True(file.WriteParts(folder, parent, assessment));
            var p1 = file.PrepareFirstPart(folder, parent, first.Id);
            Assert.True(p1.Ok, p1.Reason);
            Assert.Equal(first.Branch, Git(folder, "branch", "--show-current"));
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "part 1 work");
            var commit1 = Git(folder, "rev-parse", "--short=7", "HEAD");
            Assert.True(file.UpdatePartStatus(folder, parent, first.Id, "built", commit1));
            Assert.True(file.UpdatePartStatus(folder, parent, first.Id, "merged"));

            // Simulate part 1 merging on origin/main via another clone.
            Git(upstream, "clone", "-q", remote, ".");
            Git(upstream, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "merged part 1");
            Git(upstream, "push", "-q", "origin", "main");
            var refreshedShort = Git(upstream, "rev-parse", "--short=7", "HEAD");
            var refreshedFull = Git(upstream, "rev-parse", "HEAD");

            var p2 = file.PrepareNextPart(folder, parent, second.Id);
            Assert.True(p2.Ok, p2.Reason);
            Assert.Equal(second.Branch, Git(folder, "branch", "--show-current"));
            Assert.Equal("origin/main " + refreshedShort, p2.Base);
            Assert.Equal(refreshedFull, Git(folder, "rev-parse", "HEAD"));
            var parsed = PlanFile.Parse(PlanFile.Read(folder));
            Assert.Equal("origin/main " + refreshedShort, parsed.Base);
            Assert.Equal(second.Branch, parsed.Branch);
            var saved = PlanFile.ParseParts(parsed.PartsText)!;
            Assert.Equal("merged", saved.Parts[0].Status);
            Assert.Equal(commit1, saved.Parts[0].Commit);
            Assert.Equal("building", saved.Parts[1].Status);
        }
        finally { Remove(root); }
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("write")]
    [InlineData("offline")]
    [InlineData("dependency")]
    public void Next_part_refuses_unsafe_transitions_without_changing_the_plan(string failure)
    {
        var folder = ScenarioParityTests.RealRootForTests(Folder());
        try
        {
            var assessment = Suggested("goal");
            assessment = assessment with { Parts = [assessment.Parts[0] with { Status = "merged", Commit = "abcdef0" }, assessment.Parts[1]] };
            if (failure == "dependency") assessment = assessment with { Parts = [assessment.Parts[0], assessment.Parts[1] with { DependsOn = [9] }] };
            var part = assessment.Parts[1];
            var file = new PlanFile(PartGit(part.Branch, offline: failure == "offline"),
                replacePartPlan: failure == "write" ? (_, _) => throw new IOException("fixture write failure") : null);
            file.WritePlan(folder, new("goal", "base", "feat/parent"));
            Assert.True(file.WriteParts(folder, "goal", assessment));
            var before = PlanFile.Read(folder);
            Assert.False(file.PrepareNextPart(folder, failure == "stale" ? "another goal" : "goal", part.Id).Ok);
            Assert.Equal(before, PlanFile.Read(folder));
        }
        finally { Remove(folder); }
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Whole_goal_restoration_preserves_history_line_endings_and_is_idempotent(string newline)
    {
        var folder = Folder();
        try
        {
            var assessment = Suggested("goal");
            var file = new PlanFile(new FakeGit(_ => new(false)));
            file.WritePlan(folder, new("goal", "base", "branch", [new(Label: "Past step", Done: true, Commit: "1234567")], "Past evidence"));
            Assert.True(file.WriteParts(folder, "goal", assessment));
            var original = PlanFile.Read(folder).Replace("  Detail: Build engine", "  Detail: Build engine\n  Owner field: keep me", StringComparison.Ordinal)
                .Replace("\n", newline, StringComparison.Ordinal);
            File.WriteAllText(PlanFile.PlanPath(folder), original);
            Assert.True(file.RestoreWholeGoal(folder, "goal"));
            var restored = PlanFile.Read(folder);
            Assert.Equal(original.Replace("Status: suggested", "Status: dropped", StringComparison.Ordinal), restored);
            Assert.Equal("Past evidence", PlanFile.Parse(restored).Done);
            Assert.True(new PlanFile(new FakeGit(_ => new(false))).RestoreWholeGoal(folder, "goal"));
            Assert.Equal(restored, PlanFile.Read(folder));
            Assert.False(file.RestoreWholeGoal(folder, "another goal"));
            Assert.Equal(restored, PlanFile.Read(folder));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("write")]
    [InlineData("built")]
    [InlineData("missing")]
    public void Whole_goal_restoration_fails_without_losing_evidence(string failure)
    {
        var folder = Folder();
        try
        {
            var assessment = Suggested("goal");
            var git = new FakeGit(_ => new(false));
            var file = new PlanFile(git);
            file.WritePlan(folder, new("goal", "base", "branch"));
            if (failure != "missing") Assert.True(file.WriteParts(folder, "goal", assessment));
            if (failure == "built")
                File.WriteAllText(PlanFile.PlanPath(folder), PlanFile.Read(folder).Replace("Status: suggested", "Status: built", StringComparison.Ordinal));
            var before = PlanFile.Read(folder);
            var failing = new PlanFile(git, replacePartPlan: (_, _) => throw new IOException("fixture write failure"));
            Assert.False(failing.RestoreWholeGoal(folder, "goal"));
            Assert.Equal(before, PlanFile.Read(folder));
        }
        finally { Directory.Delete(folder, true); }
    }

    static FakeGit PartGit(string branch, Action? beforeSwitch = null, bool failSwitch = false, bool offline = false)
    {
        var current = "feat/parent";
        return new(command =>
        {
            if (command == "switch --no-track -c " + branch + " origin/main" || command == "switch -c " + branch)
            {
                beforeSwitch?.Invoke();
                if (failSwitch) return new(false, Stderr: "fixture switch failure");
                current = branch;
                return new(true);
            }
            return command switch
            {
                "rev-parse --is-inside-work-tree" => new(true, "true"),
                "status --porcelain" => new(true),
                "fetch origin" => new(!offline),
                "symbolic-ref --short refs/remotes/origin/HEAD" => new(true, "origin/main"),
                "rev-parse origin/main" or "rev-parse HEAD" => new(true, "abcdef0123456789"),
                "merge-base --is-ancestor abcdef0123456789 HEAD" => new(true),
                "branch --show-current" => new(true, current),
                _ => new(false)
            };
        });
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void First_part_preparation_and_completion_preserve_parent_evidence_and_unrelated_text(string newline)
    {
        var folder = Folder();
        try
        {
            var parent = "Ship goal\nKeep the original assessment";
            var assessment = Suggested(parent);
            var part = assessment.Parts[0];
            var git = PartGit(part.Branch);
            var file = new PlanFile(git);
            file.WritePlan(folder, new(parent, "old base", "feat/parent",
                [new(Label: "Build (explicit:model)", Done: true, Commit: "1234567"), new(Label: "Verify (other:model)")], "Previous evidence"));
            Assert.True(file.WriteParts(folder, parent, assessment));
            var original = PlanFile.Read(folder).Replace("  Detail: Build engine", "  Detail: Build engine\n  Owner field: keep me", StringComparison.Ordinal)
                .Replace("1. Engine\n", "1. Engine\n  Future field: keep before ID\n", StringComparison.Ordinal)
                .Replace("## Rules", "## Owner section\n\nUntouched text\n\n## Rules", StringComparison.Ordinal)
                .Replace("\n", newline, StringComparison.Ordinal);
            File.WriteAllText(PlanFile.PlanPath(folder), original);
            var prepared = file.PrepareFirstPart(folder, parent, part.Id);
            Assert.True(prepared.Ok, prepared.Reason);
            Assert.Contains("switch --no-track -c " + part.Branch + " origin/main", git.Calls);
            var building = PlanFile.Read(folder);
            var parsed = PlanFile.Parse(building);
            Assert.Equal(GoalSplitting.PartGoal(part), parsed.Goal);
            Assert.Equal("origin/main abcdef0", parsed.Base);
            Assert.Equal(part.Branch, parsed.Branch);
            Assert.Equal(PlanFile.Parse(original).Steps, parsed.Steps);
            Assert.Equal("Previous evidence", parsed.Done);
            Assert.Contains("Original goal: ", building);
            Assert.Contains("  Owner field: keep me" + newline, building);
            Assert.Contains("  Future field: keep before ID" + newline, building);
            Assert.Contains("## Owner section" + newline + newline + "Untouched text", building);
            var saved = PlanFile.ParseParts(parsed.PartsText)!;
            Assert.Equal(assessment.GoalId, saved.GoalId);
            Assert.Equal(assessment.Why, saved.Why);
            Assert.Equal(assessment.AssessedAt, saved.AssessedAt);
            Assert.Equal(PlanFile.RenderParts(assessment with { Parts = [part with { Status = "building" }, assessment.Parts[1]] }), PlanFile.RenderParts(saved));
            Assert.Equal("building", saved.Parts[0].Status);
            Assert.Equal(assessment.Parts[1].Status, saved.Parts[1].Status);
            Assert.Equal(assessment.Parts[1].Scope, saved.Parts[1].Scope);
            var calls = git.Calls.Count;
            Assert.True(new PlanFile(git).PrepareFirstPart(folder, parent, part.Id).Ok);
            Assert.Equal(calls, git.Calls.Count);
            Assert.Equal(building, PlanFile.Read(folder));
            Assert.True(file.UpdatePartStatus(folder, parent, part.Id, "building"));
            Assert.False(file.UpdatePartStatus(folder, parent, part.Id, "built", "not committed"));
            Assert.True(file.UpdatePartStatus(folder, parent, part.Id, "built", "fedcba0123456789"));
            var built = PlanFile.Read(folder);
            Assert.Equal(building.Replace("  Status: building", "  Status: built", StringComparison.Ordinal)
                .Replace("  Detail: Build engine", "  Detail: Build engine" + newline + "  Commit: fedcba0123456789", StringComparison.Ordinal), built);
            var completed = PlanFile.ParseParts(PlanFile.Parse(built).PartsText)!.Parts[0];
            Assert.Equal("built", completed.Status);
            Assert.Equal("fedcba0123456789", completed.Commit);
            Assert.True(file.UpdatePartStatus(folder, parent, part.Id, "built", completed.Commit));
            Assert.True(new PlanFile(git).PrepareFirstPart(folder, parent, part.Id).Ok);
            Assert.False(file.UpdatePartStatus(folder, parent, part.Id, "building"));
            Assert.False(file.UpdatePartStatus(folder, parent, part.Id, "built", "1234567"));
            Assert.Equal(built, PlanFile.Read(folder));
            Assert.False(Directory.Exists(Path.Combine(folder, ".planwharf", "done")));
            if (newline == "\r\n") Assert.DoesNotContain("\n", built.Replace("\r\n", "", StringComparison.Ordinal));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void First_part_refuses_legacy_stale_parent_and_nonfirst_part_without_git_or_writes()
    {
        var folder = Folder();
        try
        {
            var assessment = Suggested("goal");
            var git = PartGit(assessment.Parts[0].Branch);
            var file = new PlanFile(git);
            Assert.False(file.PrepareFirstPart(folder, "goal", assessment.Parts[0].Id).Ok);
            file.WritePlan(folder, new("goal"));
            var legacy = PlanFile.Read(folder);
            Assert.False(file.PrepareFirstPart(folder, "goal", assessment.Parts[0].Id).Ok);
            Assert.Equal(legacy, PlanFile.Read(folder));
            Assert.True(file.WriteParts(folder, "goal", assessment));
            var before = PlanFile.Read(folder);
            Assert.False(file.PrepareFirstPart(folder, "different goal", assessment.Parts[0].Id).Ok);
            Assert.False(file.PrepareFirstPart(folder, "goal", assessment.Parts[1].Id).Ok);
            Assert.False(file.UpdatePartStatus(folder, "goal", assessment.Parts[0].Id, "built", "abcdef0"));
            Assert.Equal(before, PlanFile.Read(folder));
            Assert.Empty(git.Calls);
        }
        finally { Remove(folder); }
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("write")]
    [InlineData("stale")]
    [InlineData("offline")]
    public void First_part_preparation_failures_do_not_persist_building(string failure)
    {
        var folder = Folder();
        try
        {
            var assessment = Suggested("goal");
            var part = assessment.Parts[0];
            var git = PartGit(part.Branch, beforeSwitch: () =>
            {
                if (failure == "stale") File.AppendAllText(PlanFile.PlanPath(folder), "Owner edit\n");
            }, failSwitch: failure == "switch", offline: failure == "offline");
            var file = new PlanFile(git, replacePartPlan: failure == "write" ? (_, _) => throw new IOException("fixture write failure") : null);
            file.WritePlan(folder, new("goal"));
            Assert.True(file.WriteParts(folder, "goal", assessment));
            var before = PlanFile.Read(folder);
            var result = file.PrepareFirstPart(folder, "goal", part.Id);
            Assert.False(result.Ok);
            Assert.NotEmpty(result.Reason!);
            if (failure == "offline") Assert.Contains("refreshed remote base", result.Reason);
            Assert.Equal(failure == "stale" ? before + "Owner edit\n" : before, PlanFile.Read(folder));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(PlanFile.PlanPath(folder))!, "*.tmp"));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public async Task Concurrent_first_part_preparation_only_prepares_once()
    {
        var folder = Folder();
        try
        {
            var assessment = Suggested("goal");
            var part = assessment.Parts[0];
            var git = PartGit(part.Branch);
            var file = new PlanFile(git);
            file.WritePlan(folder, new("goal"));
            Assert.True(file.WriteParts(folder, "goal", assessment));
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
                new PlanFile(git).PrepareFirstPart(folder, "goal", part.Id))));
            Assert.All(results, result => Assert.True(result.Ok, result.Reason));
            Assert.Single(git.Calls, command => command.StartsWith("switch ", StringComparison.Ordinal));
            Assert.Single(git.Calls, command => command == "fetch origin");
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Status_updates_refuse_stale_goal_foreign_parts_and_write_failure()
    {
        var folder = Folder();
        var otherFolder = Folder();
        try
        {
            var assessment = Suggested("goal");
            var part = assessment.Parts[0];
            var git = PartGit(part.Branch);
            var file = new PlanFile(git);
            file.WritePlan(folder, new("goal"));
            file.WritePlan(otherFolder, new("another project"));
            var otherBefore = PlanFile.Read(otherFolder);
            Assert.True(file.WriteParts(folder, "goal", assessment));
            Assert.True(file.PrepareFirstPart(folder, "goal", part.Id).Ok);
            var before = PlanFile.Read(folder);
            Assert.False(file.UpdatePartStatus(otherFolder, "goal", part.Id, "built", "abcdef0"));
            Assert.Equal(otherBefore, PlanFile.Read(otherFolder));
            Assert.False(file.UpdatePartStatus(folder, "stale parent", part.Id, "built", "abcdef0"));
            Assert.False(file.UpdatePartStatus(folder, "goal", assessment.Parts[1].Id, "built", "abcdef0"));
            Assert.False(file.UpdatePartStatus(folder, "goal", part.Id, "merged", "abcdef0"));
            var failing = new PlanFile(git, replacePartPlan: (_, _) => throw new IOException("fixture write failure"));
            Assert.False(failing.UpdatePartStatus(folder, "goal", part.Id, "built", "abcdef0"));
            Assert.Equal(before, PlanFile.Read(folder));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(PlanFile.PlanPath(folder))!, "*.tmp"));
            File.WriteAllText(PlanFile.PlanPath(folder), before.Replace(GoalSplitting.PartGoal(part), "Changed goal", StringComparison.Ordinal));
            var stale = PlanFile.Read(folder);
            Assert.False(file.UpdatePartStatus(folder, "goal", part.Id, "built", "abcdef0"));
            Assert.False(file.PrepareFirstPart(folder, "goal", part.Id).Ok);
            Assert.Equal(stale, PlanFile.Read(folder));
        }
        finally { Remove(folder); Remove(otherFolder); }
    }

    static SizeAssessment Suggested(string goal) => new(GoalSplitting.GoalId(goal), GoalSplitting.TooBig, "Several areas",
        new SizeEvidence(3, 20, 2, 4, ["docs/work.md"]), "2026-12-11T12:00:00.000Z",
        [new(1, GoalSplitting.GoalId(goal) + "-p1", "Engine", "Build engine", ["native/Engine.cs"], [], "feat/goal-part-1"),
         new(2, GoalSplitting.GoalId(goal) + "-p2", "Card", "Build card", ["native/Card.cs"], [1], "feat/goal-part-2")]);

    [Fact]
    public void Parts_round_trip_and_legacy_render_stays_identical()
    {
        var old = new PlanSpec("goal", "origin/main", "feat/goal", [new(Label: "Build")]);
        Assert.Equal(PlanFile.Render(old), PlanFile.Render(old with { PartsText = "" }));
        Assert.Equal("", PlanFile.Parse(PlanFile.Render(old)).PartsText);
        var assessment = Suggested("goal");
        var parsed = PlanFile.ParseParts(PlanFile.RenderParts(assessment));
        Assert.NotNull(parsed);
        Assert.Equal(assessment.GoalId, parsed.GoalId);
        Assert.Equal(assessment.Evidence.Documents, parsed.Evidence.Documents);
        Assert.Equal(assessment.Parts[1].DependsOn, parsed.Parts[1].DependsOn);
        Assert.Equal(assessment.Parts[1].Branch, parsed.Parts[1].Branch);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Write_parts_preserves_existing_content_and_line_endings(string newline)
    {
        var folder = Folder();
        try
        {
            var file = new PlanFile();
            file.WritePlan(folder, new("goal", Steps: [new PlanStep(Label: "Build")], Done: "Historical evidence"));
            Assert.True(file.TickStep(folder, new(Title: "Build", Commit: "abc123")));
            var path = PlanFile.PlanPath(folder);
            var before = PlanFile.Read(folder).Replace("\n", newline, StringComparison.Ordinal);
            File.WriteAllText(path, before);
            var assessment = Suggested("goal");
            Assert.True(file.WriteParts(folder, "goal", assessment));
            var after = PlanFile.Read(folder);
            Assert.Contains("## Parts" + newline, after);
            if (newline == "\r\n") Assert.DoesNotContain("\n", after.Replace("\r\n", "", StringComparison.Ordinal));
            Assert.Contains("## Rules", after);
            Assert.Contains("Historical evidence", after);
            Assert.Equal(before, System.Text.RegularExpressions.Regex.Replace(after, @"(?m)^## Parts\r?\n[\s\S]*?(?=^## Rules)", ""));
            Assert.NotNull(PlanFile.ParseParts(PlanFile.Parse(after).PartsText));
            Assert.True(file.WriteParts(folder, "goal", assessment));
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(PlanFile.Read(folder), @"(?m)^## Parts\r?$"));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Write_parts_rejects_missing_or_different_plan_without_writing()
    {
        var folder = Folder();
        try
        {
            var file = new PlanFile();
            Assert.False(file.WriteParts(folder, "goal", Suggested("goal")));
            file.WritePlan(folder, new("other"));
            var before = PlanFile.Read(folder);
            Assert.False(file.WriteParts(folder, "goal", Suggested("goal")));
            Assert.Equal(before, PlanFile.Read(folder));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Ordinary_updates_keep_parts_and_new_goal_archives_them()
    {
        var folder = Folder();
        try
        {
            var file = new PlanFile();
            file.WritePlan(folder, new("goal", Steps: [new(Label: "Build")]));
            Assert.True(file.WriteParts(folder, "goal", Suggested("goal")));
            var section = PlanFile.Parse(PlanFile.Read(folder)).PartsText;
            file.WritePlan(folder, new("goal", Steps: [new(Label: "Verify")]));
            Assert.Equal(section, PlanFile.Parse(PlanFile.Read(folder)).PartsText);
            Assert.True(file.TickStep(folder, new(Commit: "def456")));
            Assert.Equal(section, PlanFile.Parse(PlanFile.Read(folder)).PartsText);
            Assert.True(file.Finish(folder, pushed: false));
            Assert.Equal(section, PlanFile.Parse(PlanFile.Read(folder)).PartsText);
            file.WritePlan(folder, new("next goal"));
            Assert.Equal("", PlanFile.Parse(PlanFile.Read(folder)).PartsText);
            Assert.Contains("## Parts", File.ReadAllText(Directory.GetFiles(Path.Combine(folder, ".planwharf", "done"))[0]));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Unknown_parts_body_survives_an_ordinary_write()
    {
        var folder = Folder();
        try
        {
            var file = new PlanFile();
            var original = PlanFile.Render(new PlanSpec("goal", Steps: [new(Label: "Build")])
                { PartsText = "Unrecognized record\n  owner note: keep this" });
            Directory.CreateDirectory(Path.GetDirectoryName(PlanFile.PlanPath(folder))!);
            File.WriteAllText(PlanFile.PlanPath(folder), original);
            Assert.Null(PlanFile.ParseParts(PlanFile.Parse(original).PartsText));
            file.WritePlan(folder, new("goal", Steps: [new(Label: "Verify")]));
            Assert.Contains("## Parts\n\nUnrecognized record\n  owner note: keep this", PlanFile.Read(folder));
        }
        finally { Remove(folder); }
    }
    sealed class FakeGit(Func<string, PlanGitResult> reply) : IPlanGit
    {
        public List<string> Calls { get; } = [];
        public PlanGitResult Run(string folder, IReadOnlyList<string> args, int timeoutMs = 20000)
        {
            var command = string.Join(" ", args);
            Calls.Add(command);
            return reply(command);
        }
    }
    static string Folder() => ProjectWorkspace.LinkedWorkspace(Directory.CreateTempSubdirectory("pw-plan-test-").FullName)!;
    static void Remove(string folder)
    {
        Assert.True(ProjectWorkspace.Within(ProjectWorkspace.LinkedWorkspace(Path.GetTempPath())!, folder));
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void Writing_ticking_and_finishing_keep_exactly_one_final_newline()
    {
        var folder = Folder();
        try
        {
            var plan = new PlanFile(new FakeGit(_ => new(false)));
            void CheckEnding()
            {
                var text = PlanFile.Read(folder);
                Assert.EndsWith("\n", text);
                Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal));
            }
            plan.WritePlan(folder, new PlanSpec("Fixture goal", Steps: [new PlanStep(Label: "Build (Fixture): port")]));
            CheckEnding();
            Assert.True(plan.TickStep(folder, new PlanStep(Title: "port", Commit: "abc1234")));
            CheckEnding();
            Assert.True(plan.Finish(folder, "Done.", pushed: false));
            CheckEnding();
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Render_and_parse_preserve_exact_sections_and_escape_headings()
    {
        var rendered = PlanFile.Render(new("Fix\r\n## Steps\r\nnext", "origin/main abcdef0", "fix/test", [new(Role: "Build", Model: "Grok")], "summary"));
        Assert.Contains("Fix\n\\## Steps\nnext", rendered);
        Assert.Equal("Fix\n\\## Steps\nnext", PlanFile.Parse(rendered).Goal);
        Assert.Equal("origin/main abcdef0", PlanFile.Parse(rendered.Replace("\n", "\r\n")).Base);
        Assert.Equal(PlanFile.Rules, PlanFile.Parse(rendered).Rules);
    }

    [Fact]
    public void Tick_step_uses_title_then_role_then_first_unchecked_and_preserves_duplicate_order()
    {
        var folder = Folder();
        try
        {
            var file = new PlanFile();
            file.WritePlan(folder, new("goal", Steps: [new(Role: "Build", Model: "Grok", Title: "Part One"), new(Role: "Build", Model: "Grok", Title: "Part Two")]));
            Assert.True(file.TickStep(folder, new(Title: "Part Two", Commit: "sha-two")));
            Assert.True(file.TickStep(folder, new(Role: "Unknown", Commit: "sha-one")));
            Assert.False(file.TickStep(folder, new(Commit: "third")));
            Assert.Contains("Part Two — sha-two", PlanFile.Read(folder));
            Assert.Contains("Part One — sha-one", PlanFile.Read(folder));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Rewriting_same_goal_keeps_completed_step_and_new_goal_archives_collision_free()
    {
        var folder = Folder();
        try
        {
            var file = new PlanFile(clock: () => new DateTimeOffset(2026, 11, 24, 0, 0, 0, TimeSpan.Zero));
            var steps = new[] { new PlanStep(Role: "Build", Model: "Grok") };
            file.WritePlan(folder, new("same goal", Steps: steps));
            file.TickStep(folder, new(Role: "Build", Model: "Grok", Commit: "abc"));
            file.WritePlan(folder, new("same goal", Steps: steps));
            Assert.Contains("— abc", PlanFile.Read(folder));
            file.WritePlan(folder, new("different goal", Steps: steps));
            Assert.Single(Directory.GetFiles(Path.Combine(folder, ".planwharf", "done")));
            file.WritePlan(folder, new("same goal", Steps: steps));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(folder, ".planwharf", "done")).Length);
        }
        finally { Remove(folder); }
    }

    [Theory]
    [InlineData("Build on `feat/gate` from refreshed `origin/main`", "feat/gate")]
    [InlineData("branch creation", null)]
    [InlineData("on branch develop", "develop")]
    public void Named_branch_follows_source_patterns(string goal, string? expected) => Assert.Equal(expected, PlanFile.NamedBranch(goal));

    [Fact]
    public void Pure_messages_and_pull_request_title_match_source()
    {
        Assert.Equal("planwharf/fix-login", PlanFile.BranchName("Fix login", null));
        Assert.Equal("Commit or stash the changes in the folder first: a, b, then press Let the crew do it again.", PlanFile.DirtyMessage([" M a", "?? b"]));
        Assert.True(PlanFile.IsNoise("?? cache/__pycache__/file.pyc"));
        Assert.Equal("Implement job 26 C# gate", PlanFile.PullRequestTitle("Implement job 26 on `feat/gate` from refreshed `origin/main`", ["Implement job 26 C# gate"]));
    }

    // Owner, 30 December 2026: the title of a pull request ended with "né force pus" and its reports stopped half way.
    [Fact]
    public void Pull_request_texts_never_end_inside_a_word()
    {
        Assert.Equal("Completare il passo 3, parte 7, punto 1 di docs/roadmap.md", PlanFile.PullRequestTitle(
            "Completare il passo 3, parte 7, punto 1 di `docs/roadmap.md` su un nuovo branch da `main` (`7bd2c2c`, senza merge né force push): con la GPU libera eseguire `exp/smoke_train.py`"));
        Assert.Equal("Fix the login page", PlanFile.ShortTitle("Fix the login page. " + new string('x', 200)));
        Assert.Equal("Fix the login page for everyone", PlanFile.ShortTitle("Fix the login page for everyone (phones too, " + new string('x', 200)));
        var words = PlanFile.ShortTitle(string.Join(" ", Enumerable.Repeat("fourteen", 40)));
        Assert.True(words.Length <= 100);
        Assert.EndsWith(" fourteen…", words);
        Assert.Equal(100, PlanFile.ShortTitle(new string('x', 300)).Length);
        var report = string.Join(" ", Enumerable.Repeat("The peak was 11.265114 s here.", 20));
        Assert.Equal(report, PlanFile.WholeSentences(report));
        Assert.Equal("One thing. Two things.", PlanFile.WholeSentences("One thing. Two\nthings. And then a third", 30));
        Assert.Contains("(Implement the whole job in the project folder, with automated tests)", PlanFile.CrewSection(new PlanFile.CrewRow(
            SubTasks: [new("s", "Implement the whole job in the project folder, with automated tests. Run the tests and correct them.", "luna")])));
    }

    [Fact]
    public void Finish_archives_done_plan_and_reports_push_truthfully()
    {
        var folder = Folder();
        try
        {
            var file = new PlanFile();
            file.WritePlan(folder, new("finish goal", Steps: [new(Role: "Build", Model: "Grok")]));
            file.TickStep(folder, new(Role: "Build", Model: "Grok", Commit: "abc"));
            Assert.True(file.Finish(folder, "done", pushed: false));
            Assert.Contains("Pushed: no", PlanFile.Read(folder));
            Assert.Contains("Summary: done", PlanFile.Read(folder));
            Assert.Single(Directory.GetFiles(Path.Combine(folder, ".planwharf", "done")));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Crew_section_preserves_takeover_order_and_distinct_labels()
    {
        var row = new PlanFile.CrewRow("Grok 4.7", SubTasks: [new("a", "Port quota", "gem"), new("v", "Verify the work independently against the job", "astra")], Results: [new("a", "opus"), new("a", "gem"), new("v", "astra")]);
        var models = new[] { new PlanFile.CrewModel("opus", "Opus 5.5"), new("gem", "Gemini 3.8"), new("astra", "GPT-6 Astra") };
        Assert.Equal("## Crew\n\n- Lead: Grok 4.7\n- Build: Opus 5.5 → Gemini 3.8 (Port quota)\n- Verify: GPT-6 Astra", PlanFile.CrewSection(row, models));
    }

    static string Git(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(" ", args)}: {error}");
        return output.Trim();
    }

    [Fact]
    public void Prepare_non_git_and_offline_repo_use_isolated_folders()
    {
        var folder = Folder();
        try
        {
            var file = new PlanFile();
            var plain = file.Prepare(folder, new("plain work"));
            Assert.True(plain.Ok);
            Assert.False(plain.Git);
            Assert.Contains("Not a git repository.", PlanFile.Read(folder));
            Directory.Delete(Path.Combine(folder, ".planwharf"), true);
            Git(folder, "init", "-q", "-b", "main");
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "initial");
            var prepared = file.Prepare(folder, new("offline work"));
            Assert.True(prepared.Ok);
            Assert.True(prepared.Git);
            Assert.True(prepared.Offline);
            Assert.StartsWith("Offline: the remote could not be read", prepared.Base);
            Assert.Equal("planwharf/offline-work", Git(folder, "branch", "--show-current"));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Prepare_refreshed_default_and_existing_branch_preserve_earlier_base()
    {
        var folder = Folder();
        var remote = Folder();
        try
        {
            Git(remote, "init", "--bare", "-q");
            Git(folder, "init", "-q", "-b", "main");
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "initial");
            Git(folder, "remote", "add", "origin", remote);
            Git(remote, "fetch", "-q", folder, "main:refs/heads/main");
            Git(remote, "symbolic-ref", "HEAD", "refs/heads/main");
            var file = new PlanFile();
            var first = file.Prepare(folder, new("build on `feat/test`"));
            Assert.True(first.Ok);
            Assert.False(first.Offline);
            Assert.Equal("feat/test", first.Branch);
            var baseBefore = first.Base;
            Git(folder, "switch", "-q", "main");
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "advanced");
            Git(remote, "fetch", "-q", folder, "main:refs/heads/main");
            var resumed = file.Prepare(folder, new("build on `feat/test`"));
            Assert.True(resumed.Ok);
            Assert.Equal(baseBefore, resumed.Base);
            Assert.Equal("feat/test", Git(folder, "branch", "--show-current"));
        }
        finally { Remove(folder); Remove(remote); }
    }

    [Fact]
    public void Managed_exclude_toggle_keeps_personal_rules_and_does_not_duplicate_markers()
    {
        var folder = Folder();
        try
        {
            Git(folder, "init", "-q", "-b", "main");
            var exclude = Path.Combine(folder, ".git", "info", "exclude");
            File.WriteAllText(exclude, "*.log\n");
            var file = new PlanFile();
            file.EnsureExclude(folder);
            var once = File.ReadAllText(exclude);
            Assert.Contains("# Planwharf managed work plan\n/.planwharf/\n", once);
            file.EnsureExclude(folder);
            Assert.Equal(once, File.ReadAllText(exclude));
            file.EnsureExclude(folder, keepWorkPlan: true);
            Assert.Equal("*.log\n", File.ReadAllText(exclude));
            File.WriteAllText(exclude, "*.log\n/.planwharf/\n");
            file.EnsureExclude(folder, keepWorkPlan: true);
            Assert.Equal("*.log\n/.planwharf/\n", File.ReadAllText(exclude));
        }
        finally { Remove(folder); }
    }

    // Owner, 27 December 2026: "Tell the lead to fix it" put the work to fix in the stash and started from main.
    [Fact]
    public void Work_after_unfinished_work_goes_on_with_its_unsaved_files_on_its_branch()
    {
        var root = ScenarioParityTests.RealRootForTests(Folder());
        var folder = Path.Combine(root, "work");
        var remote = Path.Combine(root, "remote.git");
        try
        {
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(remote);
            Git(remote, "init", "--bare", "-q", "-b", "main");
            Git(folder, "init", "-q", "-b", "main");
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "initial");
            Git(folder, "remote", "add", "origin", remote);
            Git(folder, "push", "-q", "-u", "origin", "main");
            var file = new PlanFile();
            var first = file.Prepare(folder, new("add the rules"));
            Assert.True(first.Ok, first.Reason);
            var draft = Path.Combine(folder, "rules.txt");
            File.WriteAllText(draft, "not saved yet");

            var fix = file.Prepare(folder, new("check the timeout", PreviousUnfinished: true));
            Assert.True(fix.Ok, fix.Reason);
            Assert.Equal(first.Branch, fix.Branch);
            Assert.Equal(first.Branch, Git(folder, "branch", "--show-current"));
            Assert.True(File.Exists(draft));
            Assert.Equal("", Git(folder, "stash", "list"));
            Assert.Contains(first.Branch!, fix.Chat);

            // Finished work before it, or a branch asked for by name: a branch of its own, and the note says where the files are.
            var other = file.Prepare(folder, new("something new"));
            Assert.True(other.Ok, other.Reason);
            Assert.NotEqual(first.Branch, other.Branch);
            Assert.False(File.Exists(draft));
            Assert.Contains("Planwharf set these aside to start " + other.Branch, other.Chat);

            // Files changed on main are the owner's: main is never the crew's branch.
            Git(folder, "switch", "-q", "main");
            File.WriteAllText(draft, "mine");
            file.WritePlan(folder, new("x", "origin/main", "main"));
            Assert.NotEqual("main", file.Prepare(folder, new("one more", PreviousUnfinished: true)).Branch);
        }
        finally { Remove(root); }
    }

    static (string Root, string Folder) WithRemote()
    {
        var root = ScenarioParityTests.RealRootForTests(Folder());
        var (folder, remote) = (Path.Combine(root, "work"), Path.Combine(root, "remote.git"));
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(remote);
        Git(remote, "init", "--bare", "-q", "-b", "main");
        Git(folder, "init", "-q", "-b", "main");
        Git(folder, "config", "user.name", "Test");
        Git(folder, "config", "user.email", "test@example.com");
        Git(folder, "commit", "--allow-empty", "-qm", "initial");
        Git(folder, "remote", "add", "origin", remote);
        Git(folder, "push", "-q", "-u", "origin", "main");
        return (root, folder);
    }

    // 29 December 2026: a test of Planwharf, run by the crew with its temporary files inside the repository, moved the
    // owner's folder from the branch of the work to its own.
    [Fact]
    public void A_foreign_folder_inside_a_project_never_touches_that_project()
    {
        var (root, folder) = WithRemote();
        try
        {
            var file = new PlanFile();
            var branch = file.Prepare(folder, new("add the rules")).Branch!;
            Directory.CreateDirectory(Path.Combine(folder, "app"));
            File.WriteAllText(Path.Combine(folder, "app", "a.txt"), "one");
            Git(folder, "add", "app");
            Git(folder, "commit", "-qm", "app");
            File.WriteAllText(Path.Combine(folder, "mine.txt"), "not saved");
            var foreign = Path.Combine(folder, "tmp", "job");
            Directory.CreateDirectory(foreign);

            Assert.False(file.Prepare(foreign, new("Build alpha")).Git);
            Assert.Equal(("", ""), file.SaveStep(foreign, "x", "x"));
            Assert.Equal(branch, Git(folder, "branch", "--show-current"));
            Assert.Equal("", Git(folder, "stash", "list"));
            Assert.True(File.Exists(Path.Combine(folder, "mine.txt")));
            // A folder that the project does hold is still part of it.
            Assert.True(file.IsGit(Path.Combine(folder, "app")));
            Assert.True(file.IsGit(folder));
        }
        finally { Remove(root); }
    }

    [Fact]
    public void Stopped_work_goes_back_to_its_branch_only_when_nothing_is_unsaved()
    {
        var (root, folder) = WithRemote();
        try
        {
            var file = new PlanFile();
            var branch = file.Prepare(folder, new("add the rules")).Branch!;
            Assert.Equal("", file.ReturnToWork(folder));
            Git(folder, "switch", "-q", "-c", "planwharf/build-alpha", "main");
            File.WriteAllText(Path.Combine(folder, "mine.txt"), "not saved");
            Assert.Equal("", file.ReturnToWork(folder));
            Assert.Equal("planwharf/build-alpha", Git(folder, "branch", "--show-current"));
            File.Delete(Path.Combine(folder, "mine.txt"));
            Assert.Equal("planwharf/build-alpha", file.ReturnToWork(folder));
            Assert.Equal(branch, Git(folder, "branch", "--show-current"));
        }
        finally { Remove(root); }
    }

    // Owner, 1 January 2027: the crew waited for a pull request, and after the merge it got the code from before it.
    [Theory]
    [InlineData("resume", true)]
    [InlineData("start", true)]
    [InlineData("own commit", false)]
    [InlineData("unsaved", false)]
    [InlineData("other branch", false)]
    public void Work_with_nothing_saved_goes_on_from_the_newest_main(string how, bool moves)
    {
        var (root, folder) = WithRemote();
        try
        {
            var file = new PlanFile();
            var branch = file.Prepare(folder, new("add the rules")).Branch!;
            var before = Git(folder, "rev-parse", "HEAD");
            Assert.Equal("", file.CatchUp(folder));
            Git(folder, "switch", "-q", "main");
            File.WriteAllText(Path.Combine(folder, "merged.txt"), "merged");
            Git(folder, "add", "merged.txt"); Git(folder, "commit", "-qm", "merged on GitHub"); Git(folder, "push", "-q", "origin", "main");
            var main = Git(folder, "rev-parse", "HEAD");
            Git(folder, "switch", "-q", branch);
            if (how == "own commit") { Git(folder, "commit", "--allow-empty", "-qm", "a step"); before = Git(folder, "rev-parse", "HEAD"); }
            if (how == "unsaved") File.WriteAllText(Path.Combine(folder, "mine.txt"), "not saved");
            if (how == "other branch") Git(folder, "switch", "-q", "-c", "my-own");

            if (how == "start") Assert.True(file.Prepare(folder, new("add the rules")).Ok);
            else Assert.Equal(moves ? main : "", file.CatchUp(folder));

            Assert.Equal(moves ? main : before, Git(folder, "rev-parse", "HEAD"));
            Assert.Equal(moves, File.Exists(Path.Combine(folder, "merged.txt")));
            Assert.Contains((moves ? main : Git(folder, "rev-parse", "main~1"))[..7], File.ReadAllText(PlanFile.PlanPath(folder)));
            if (how == "unsaved") Assert.Equal("not saved", File.ReadAllText(Path.Combine(folder, "mine.txt")));
        }
        finally { Remove(root); }
    }

    // Owner, 28 December 2026: seven finished files stayed unsaved for hours.
    [Fact]
    public void A_finished_step_is_saved_on_the_branch_of_the_work_and_nowhere_else()
    {
        var (root, folder) = WithRemote();
        try
        {
            var file = new PlanFile();
            var branch = file.Prepare(folder, new("add the rules")).Branch!;
            Assert.Equal(("", ""), file.SaveStep(folder, "Nothing", "x"));
            File.WriteAllText(Path.Combine(folder, "rules è.txt"), "one");
            var (commit, reason) = file.SaveStep(folder, "Add the rules", "Goal\nBuild: Model");
            Assert.Equal("", reason);
            Assert.Equal(Git(folder, "rev-parse", "HEAD"), commit);
            Assert.Equal("Add the rules\n\nGoal\nBuild: Model", Git(folder, "log", "-1", "--format=%B"));
            Assert.Equal("", Git(folder, "status", "--porcelain"));
            Assert.Equal("", Git(folder, "ls-remote", "origin", branch));

            // A branch that is not the work's, and main even when the plan names it, are the owner's.
            File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
            Git(folder, "switch", "-q", "-c", "my-own");
            Assert.Equal("", file.SaveStep(folder, "No", "x").Commit);
            Git(folder, "switch", "-q", "main");
            file.WritePlan(folder, new("x", "origin/main", "main"));
            Assert.Equal("", file.SaveStep(folder, "No", "x").Commit);
            Assert.Contains("mine.txt", Git(folder, "status", "--porcelain"));
        }
        finally { Remove(root); }
    }

    [Theory]
    [InlineData(".env", false)]
    [InlineData("config/.env.local", false)]
    [InlineData("server.pem", false)]
    [InlineData(".env.example", true)]
    [InlineData("model.bin", false)]
    public void A_step_with_a_secret_or_a_huge_file_is_not_saved_and_says_why(string name, bool saved)
    {
        var (root, folder) = WithRemote();
        try
        {
            var file = new PlanFile();
            Assert.True(file.Prepare(folder, new("add the rules")).Ok);
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = File.Create(path)) stream.SetLength(name == "model.bin" ? 51L * 1024 * 1024 : 10);
            var (commit, reason) = file.SaveStep(folder, "Add it", "x");
            Assert.Equal(saved, commit.Length > 0);
            if (!saved) { Assert.Contains(name, reason); Assert.Equal("", Git(folder, "diff", "--cached", "--name-only")); }
        }
        finally { Remove(root); }
    }

    sealed class SignedIn(string login) : IPlanGit
    {
        readonly ProcessPlanGit _git = new();
        public PlanGitResult Run(string folder, IReadOnlyList<string> args, int timeoutMs = 20000) => _git.Run(folder, args, timeoutMs);
        public PlanGitResult RunGh(string folder, IReadOnlyList<string> args, int timeoutMs = 20000) =>
            login.Length > 0 && args[1] == "user" ? new(true, $"12345+{login}@users.noreply.github.com\n") : new(false);
    }

    // Owner's PC, 28 December 2026: "git said: author identity unknown" after every step, so nothing was saved.
    [Theory]
    [InlineData("octo-cat", true)]
    [InlineData("", false)]
    public void A_step_is_saved_with_the_github_account_when_git_has_no_author(string login, bool saved)
    {
        var (root, folder) = WithRemote();
        try
        {
            var file = new PlanFile(new SignedIn(login));
            Assert.True(file.Prepare(folder, new("add the rules")).Ok);
            Git(folder, "config", "user.name", "");
            Git(folder, "config", "user.email", "");
            File.WriteAllText(Path.Combine(folder, "rules.txt"), "one");
            var (commit, reason) = file.SaveStep(folder, "Add the rules", "x");
            Assert.Equal(saved, commit.Length > 0);
            if (saved) Assert.Equal("octo-cat 12345+octo-cat@users.noreply.github.com", Git(folder, "log", "-1", "--format=%an %ae"));
            else { Assert.StartsWith("git said: ", reason); Assert.Equal("?? rules.txt", Git(folder, "status", "--porcelain")); }
            Assert.Equal("", Git(folder, "config", "user.name"));
        }
        finally { Remove(root); }
    }

    [Fact]
    public void A_commit_that_git_refuses_leaves_the_files_as_they_were()
    {
        if (OperatingSystem.IsWindows()) return;
        var (root, folder) = WithRemote();
        try
        {
            var file = new PlanFile();
            Assert.True(file.Prepare(folder, new("add the rules")).Ok);
            var hook = Path.Combine(folder, ".git", "hooks", "pre-commit");
            Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
            File.WriteAllText(hook, "#!/bin/sh\necho 'lint failed' >&2\nexit 1\n");
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllText(Path.Combine(folder, "rules.txt"), "one");
            Assert.Equal(("", "git said: lint failed"), file.SaveStep(folder, "Add the rules", "x"));
            Assert.Equal("?? rules.txt", Git(folder, "status", "--porcelain"));
        }
        finally { Remove(root); }
    }

    // The steps of unfinished work are commits now, so nothing in the folder is unsaved: its fix still goes on from them.
    [Fact]
    public void Work_after_unfinished_saved_work_goes_on_from_its_commits_until_they_are_on_main()
    {
        var (root, folder) = WithRemote();
        try
        {
            var file = new PlanFile();
            var first = file.Prepare(folder, new("add the rules")).Branch!;
            File.WriteAllText(Path.Combine(folder, "rules.txt"), "one");
            Assert.NotEqual("", file.SaveStep(folder, "Add the rules", "x").Commit);

            var fix = file.Prepare(folder, new("check the timeout", PreviousUnfinished: true));
            Assert.Equal(first, fix.Branch);
            Assert.Contains("is not finished, so the crew goes on from it", fix.Chat);

            var other = file.Prepare(folder, new("something new"));
            Assert.NotEqual(first, other.Branch);
            Assert.Contains($"The work on branch {first} is saved on this computer and is not on GitHub yet.", other.Chat);

            // Merged on GitHub: the next work starts from main.
            Git(folder, "switch", "-q", first);
            file.WritePlan(folder, new("add the rules", "origin/main", first));
            Git(folder, "push", "-q", "origin", first + ":main");
            Assert.NotEqual(first, file.Prepare(folder, new("one more", PreviousUnfinished: true)).Branch);
        }
        finally { Remove(root); }
    }

    [Fact]
    public void New_goal_sets_aside_dirty_work_but_same_goal_keeps_it()
    {
        var folder = Folder();
        try
        {
            Git(folder, "init", "-q", "-b", "main");
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "initial");
            var file = new PlanFile();
            Assert.True(file.Prepare(folder, new("same goal")).Ok);
            File.WriteAllText(Path.Combine(folder, "draft.txt"), "personal work");
            Assert.True(file.Prepare(folder, new("same goal")).Ok);
            Assert.True(File.Exists(Path.Combine(folder, "draft.txt")));
            var other = file.Prepare(folder, new("other goal"));
            Assert.True(other.Ok);
            Assert.Contains("Set aside uncommitted changes", other.Chat);
            Assert.False(File.Exists(Path.Combine(folder, "draft.txt")));
            Assert.Contains("Planwharf set these aside", Git(folder, "stash", "list"));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Commit_note_requires_clean_tree_and_commit_after_recorded_base()
    {
        var folder = Folder();
        try
        {
            Git(folder, "init", "-q", "-b", "main");
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "initial");
            var baseSha = Git(folder, "rev-parse", "HEAD");
            var file = new PlanFile();
            file.EnsureExclude(folder);
            file.WritePlan(folder, new("commit goal", "origin/main " + baseSha[..7], "main"));
            Assert.Equal("not committed", file.CommitNote(folder));
            Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-qm", "work");
            Assert.Equal(Git(folder, "rev-parse", "--short=7", "HEAD"), file.CommitNote(folder));
            File.WriteAllText(Path.Combine(folder, "draft.txt"), "draft");
            Assert.Equal("not committed", file.CommitNote(folder));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Prepare_refuses_missing_remote_default_without_switching()
    {
        var folder = Folder();
        try
        {
            var git = new FakeGit(command => command switch
            {
                "rev-parse --is-inside-work-tree" => new(true, "true\n"),
                "status --porcelain" => new(true),
                "fetch origin" => new(true),
                _ => new(false)
            });
            var result = new PlanFile(git).Prepare(folder, new("work"));
            Assert.False(result.Ok);
            Assert.Equal("The remote has no default branch. Set origin/HEAD, then press Let the crew do it again.", result.Reason);
            Assert.DoesNotContain(git.Calls, command => command.StartsWith("switch ", StringComparison.Ordinal));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Prepare_reports_stash_failure_and_preserves_files()
    {
        var folder = Folder();
        try
        {
            File.WriteAllText(Path.Combine(folder, "draft.txt"), "personal");
            var git = new FakeGit(command => command switch
            {
                "rev-parse --is-inside-work-tree" => new(true, "true\n"),
                "status --porcelain" => new(true, "?? draft.txt\n"),
                "branch --show-current" => new(true, "main\n"),
                _ => new(false)
            });
            var result = new PlanFile(git).Prepare(folder, new("other goal"));
            Assert.False(result.Ok);
            Assert.Contains("Commit or stash the changes", result.Reason);
            Assert.Contains(git.Calls, command => command.StartsWith("stash push -u", StringComparison.Ordinal));
            Assert.DoesNotContain(git.Calls, command => command.StartsWith("switch ", StringComparison.Ordinal));
            Assert.Equal("personal", File.ReadAllText(Path.Combine(folder, "draft.txt")));
        }
        finally { Remove(folder); }
    }

    [Fact]
    public void Parts_round_trip_all_fields_and_write_parts_keeps_single_eof_newline_without_rules()
    {
        var goal = "Ship goal";
        var assessment = new SizeAssessment(GoalSplitting.GoalId(goal), GoalSplitting.TooBig, "Spans areas",
            new SizeEvidence(3, 21, 10, 0, []), "2026-12-11T12:00:00.000Z",
            [new(1, GoalSplitting.GoalId(goal) + "-p1", "Engine", "Build engine", ["native/foo..bar.cs"], [], "feat/goal-part-1"),
             new(2, GoalSplitting.GoalId(goal) + "-p2", "Card", "Build card", ["native/Card.cs"], [1], "feat/goal-part-2", "building")]);
        var roundTripped = PlanFile.ParseParts(PlanFile.RenderParts(assessment));
        Assert.NotNull(roundTripped);
        Assert.Equal(assessment.GoalId, roundTripped.GoalId);
        Assert.Equal(assessment.Verdict, roundTripped.Verdict);
        Assert.Equal(assessment.Why, roundTripped.Why);
        Assert.Equal(assessment.AssessedAt, roundTripped.AssessedAt);
        Assert.Equal(assessment.Evidence.Areas, roundTripped.Evidence.Areas);
        Assert.Equal(assessment.Evidence.Files, roundTripped.Evidence.Files);
        Assert.Equal(assessment.Evidence.Steps, roundTripped.Evidence.Steps);
        Assert.Equal(assessment.Evidence.Cases, roundTripped.Evidence.Cases);
        Assert.Empty(roundTripped.Evidence.Documents);
        Assert.Equal(2, roundTripped.Parts.Count);
        Assert.Equal(assessment.Parts[0].Scope, roundTripped.Parts[0].Scope);
        Assert.Equal(assessment.Parts[1].Status, roundTripped.Parts[1].Status);

        var folder = Folder();
        try
        {
            var file = new PlanFile();
            var path = PlanFile.PlanPath(folder);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"# Work plan\n\n## Goal\n\n{goal}\n\n## Steps\n\n- [ ] Build (Grok): Part one\n- [ ] Verify (Astra)\n");
            Assert.True(file.WriteParts(folder, goal, assessment));
            Assert.True(file.WriteParts(folder, goal, assessment));
            var text = PlanFile.Read(folder);
            Assert.EndsWith("\n", text);
            Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal));
            Assert.True(file.TickStep(folder, new(Title: "Part one", Commit: "aaa1111")));
            Assert.True(file.TickStep(folder, new(Role: "Verify", Model: "Astra", Commit: "bbb2222")));
            Assert.Equal(PlanFile.RenderParts(assessment), PlanFile.Parse(PlanFile.Read(folder)).PartsText);

            var legacyFolder = Folder();
            try
            {
                var legacyInitial = file.WritePlan(legacyFolder, new("legacy goal", "origin/main abc1234", "fix/legacy", [new(Role: "Build", Model: "Grok")]));
                var legacyUpdated = file.WritePlan(legacyFolder, new("legacy goal"));
                Assert.Equal(legacyInitial, legacyUpdated);
            }
            finally { Remove(legacyFolder); }
        }
        finally { Remove(folder); }
    }
}
