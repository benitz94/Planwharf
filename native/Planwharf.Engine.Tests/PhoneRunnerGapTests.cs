using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class PhoneRunnerGapTests
{
    static Process StartFake(string scenarioPath)
    {
        var name = OperatingSystem.IsWindows() ? "Planwharf.FakeCli.exe" : "Planwharf.FakeCli";
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, name))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["PLANWHARF_FAKE_SCENARIO"] = scenarioPath;
        return Process.Start(start)!;
    }

    static string? ArgumentAfter(ProcessStartInfo start, string name)
    {
        var args = start.ArgumentList;
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    [Fact]
    public async Task Phone_ask_runs_outside_the_project_and_deletes_its_temporary_files()
    {
        var project = Directory.CreateTempSubdirectory("pw-phone-project-").FullName;
        var scratch = Directory.CreateTempSubdirectory("pw-phone-runner-").FullName;
        try
        {
            var scenario = Path.Combine(scratch, "ok.json");
            File.WriteAllText(scenario, """[{"stdout":"ready\n"}]""");
            string? cwd = null;
            string? promptFile = null;
            var info = new JsonObject
            {
                ["purpose"] = "phone",
                ["question"] = "How is the crew?",
                ["folder"] = project,
                ["askKey"] = "phone:gap-" + Guid.NewGuid().ToString("N"),
                ["state"] = new JsonObject { ["project"] = new JsonObject { ["name"] = "Alpha" } },
                ["model"] = new JsonObject { ["provider"] = "grok", ["adapter"] = "grok", ["cli"] = "grok-4.7" }
            };
            await Runner.AskOrchestratorAsync(info, processRunner: start =>
            {
                cwd = start.WorkingDirectory;
                promptFile = ArgumentAfter(start, "--prompt-file");
                Assert.False(string.IsNullOrEmpty(promptFile));
                var prompt = File.ReadAllText(promptFile!);
                Assert.Contains("How is the crew?", prompt);
                Assert.DoesNotContain(project, prompt);
                Assert.DoesNotContain(project, start.ArgumentList);
                Assert.Equal("", ArgumentAfter(start, "--tools"));
                var fake = StartFake(scenario);
                // Grok phone replies use a prompt file, so the runner does not close stdin.
                try { fake.StandardInput.Close(); } catch (IOException) { }
                return fake;
            });

            Assert.NotNull(cwd);
            var fullCwd = Path.GetFullPath(cwd);
            Assert.NotEqual(Path.GetFullPath(project), fullCwd);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), fullCwd, StringComparison.Ordinal);
            Assert.False(Directory.Exists(fullCwd));
            Assert.False(File.Exists(promptFile));
            Assert.False(Directory.Exists(Path.GetDirectoryName(promptFile!)!));
            Assert.Empty(Directory.GetFileSystemEntries(project));
        }
        finally
        {
            if (Directory.Exists(project)) Directory.Delete(project, true);
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }

    [Fact]
    public async Task Phone_launch_failure_removes_the_scratch_directory_and_prompt()
    {
        var project = Directory.CreateTempSubdirectory("pw-phone-launch-").FullName;
        try
        {
            string? cwd = null;
            string? promptFile = null;
            var result = await Runner.AskOrchestratorAsync(new JsonObject
            {
                ["purpose"] = "phone",
                ["question"] = "Ready?",
                ["folder"] = project,
                ["askKey"] = "phone:launch-" + Guid.NewGuid().ToString("N"),
                ["model"] = new JsonObject { ["provider"] = "grok", ["adapter"] = "grok", ["cli"] = "grok-4.7" }
            }, processRunner: start =>
            {
                cwd = start.WorkingDirectory;
                promptFile = ArgumentAfter(start, "--prompt-file");
                throw new InvalidOperationException("synthetic-provider-secret");
            });
            Assert.Equal("launch", result.Failure);
            Assert.False(string.IsNullOrEmpty(cwd));
            Assert.False(Directory.Exists(cwd));
            Assert.False(File.Exists(promptFile));
            Assert.Empty(Directory.GetFileSystemEntries(project));
        }
        finally { if (Directory.Exists(project)) Directory.Delete(project, true); }
    }

    [Fact]
    public async Task Phone_question_does_not_cancel_chat_and_a_second_question_cancels_the_first()
    {
        var scratch = Directory.CreateTempSubdirectory("pw-phone-abort-").FullName;
        var phoneKey = "phone:abort-" + Guid.NewGuid().ToString("N");
        var chatKey = "chat:abort-" + Guid.NewGuid().ToString("N");
        var slow = Path.Combine(scratch, "slow.json");
        var fast = Path.Combine(scratch, "fast.json");
        File.WriteAllText(slow, """[{"pauseSeconds":20,"stdout":"slow\n"}]""");
        File.WriteAllText(fast, """[{"stdout":"fast\n"}]""");
        Process? first = null;
        string? firstCwd = null;
        string? firstPrompt = null;
        string? chatDir = null;
        Task? firstAsk = null;
        try
        {
            firstAsk = Runner.AskOrchestratorAsync(PhoneInfo(phoneKey), processRunner: start =>
            {
                firstCwd = start.WorkingDirectory;
                firstPrompt = ArgumentAfter(start, "--prompt-file");
                first = StartFake(slow);
                try { first.StandardInput.Close(); } catch (IOException) { }
                return first;
            });
            var started = DateTime.UtcNow;
            while (first is null && DateTime.UtcNow - started < TimeSpan.FromSeconds(5))
                await Task.Delay(20);
            Assert.NotNull(first);
            Assert.False(first!.HasExited);

            await Runner.AskOrchestratorAsync(new JsonObject
            {
                ["askKey"] = chatKey,
                ["question"] = "Chat question?",
                ["model"] = new JsonObject { ["provider"] = "codex", ["cli"] = "gpt-6.1-sol" }
            }, processRunner: start =>
            {
                chatDir = start.WorkingDirectory;
                return StartFake(fast);
            });
            Assert.False(first.HasExited);

            await Runner.AskOrchestratorAsync(PhoneInfo(phoneKey), processRunner: start =>
            {
                var next = StartFake(fast);
                try { next.StandardInput.Close(); } catch (IOException) { }
                return next;
            });
            var killed = DateTime.UtcNow;
            while (!first.HasExited && DateTime.UtcNow - killed < TimeSpan.FromSeconds(5))
                await Task.Delay(20);
            Assert.True(first.HasExited);
            await firstAsk.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(Directory.Exists(firstCwd));
            Assert.False(File.Exists(firstPrompt));
            Assert.False(Directory.Exists(Path.GetDirectoryName(firstPrompt!)!));
            Assert.True(Directory.Exists(chatDir));
        }
        finally
        {
            Runner.AbortAsk(phoneKey);
            Runner.AbortAsk(chatKey);
            if (chatDir is not null && Directory.Exists(chatDir)) Directory.Delete(chatDir, true);
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }

    static JsonObject PhoneInfo(string askKey) => new()
    {
        ["purpose"] = "phone",
        ["question"] = "How is the crew?",
        ["askKey"] = askKey,
        ["model"] = new JsonObject { ["provider"] = "grok", ["adapter"] = "grok", ["cli"] = "grok-4.7" }
    };

    [Fact]
    public async Task Failed_phone_processes_delete_scratch_and_a_chat_keeps_its_folder()
    {
        var project = Directory.CreateTempSubdirectory("pw-phone-fail-").FullName;
        var scratch = Directory.CreateTempSubdirectory("pw-phone-fail-scenario-").FullName;
        try
        {
            var failed = Path.Combine(scratch, "fail.json");
            File.WriteAllText(failed, """[{"exitCode":1,"stderr":"synthetic-provider-secret","stdout":""}]""");
            string? cwd = null;
            string? promptFile = null;
            var result = await Runner.AskOrchestratorAsync(new JsonObject
            {
                ["purpose"] = "phone",
                ["question"] = "Ready?",
                ["folder"] = project,
                ["askKey"] = "phone:fail-" + Guid.NewGuid().ToString("N"),
                ["model"] = new JsonObject { ["provider"] = "grok", ["adapter"] = "grok", ["cli"] = "grok-4.7" }
            }, processRunner: start =>
            {
                cwd = start.WorkingDirectory;
                promptFile = ArgumentAfter(start, "--prompt-file");
                var fake = StartFake(failed);
                try { fake.StandardInput.Close(); } catch (IOException) { }
                return fake;
            });
            Assert.False(string.IsNullOrEmpty(result.Failure));
            Assert.False(Directory.Exists(cwd));
            Assert.False(File.Exists(promptFile));
            Assert.False(Directory.Exists(Path.GetDirectoryName(promptFile!)!));
            Assert.Empty(Directory.GetFileSystemEntries(project));

            var codex = Path.Combine(scratch, "codex.json");
            File.WriteAllText(codex, """[{"stdout":"codex ready\n"}]""");
            string? codexCwd = null;
            var codexResult = await Runner.AskOrchestratorAsync(new JsonObject
            {
                ["purpose"] = "phone",
                ["question"] = "Ready?",
                ["folder"] = project,
                ["askKey"] = "phone:codex-" + Guid.NewGuid().ToString("N"),
                ["model"] = new JsonObject { ["provider"] = "codex", ["cli"] = "gpt-6.1-sol" }
            }, processRunner: start =>
            {
                codexCwd = start.WorkingDirectory;
                Assert.Null(ArgumentAfter(start, "--prompt-file"));
                Assert.Contains("read-only", start.ArgumentList);
                return StartFake(codex);
            });
            Assert.False(string.IsNullOrEmpty(codexResult.Answer) && string.IsNullOrEmpty(codexResult.Failure));
            Assert.False(Directory.Exists(codexCwd));
            Assert.Empty(Directory.GetFileSystemEntries(project));

            var chatScenario = Path.Combine(scratch, "chat.json");
            File.WriteAllText(chatScenario, """[{"stdout":"chat ready\n"}]""");
            string? chatDir = null;
            await Runner.AskOrchestratorAsync(new JsonObject
            {
                ["askKey"] = "chat:keep-" + Guid.NewGuid().ToString("N"),
                ["question"] = "Chat question?",
                ["model"] = new JsonObject { ["provider"] = "codex", ["cli"] = "gpt-6.1-sol" }
            }, processRunner: start =>
            {
                chatDir = start.WorkingDirectory;
                return StartFake(chatScenario);
            });
            Assert.True(Directory.Exists(chatDir));
            Directory.Delete(chatDir!, true);
        }
        finally
        {
            if (Directory.Exists(project)) Directory.Delete(project, true);
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }
}
