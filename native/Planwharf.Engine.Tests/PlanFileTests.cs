using Planwharf.Engine;
using System.Diagnostics;
using Xunit;

namespace Planwharf.Engine.Tests;

public class PlanFileTests
{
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
    static string Folder() => Directory.CreateTempSubdirectory("pw-plan-test-").FullName;
    static void Remove(string folder)
    {
        Assert.StartsWith(Path.GetTempPath(), folder, StringComparison.OrdinalIgnoreCase);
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
