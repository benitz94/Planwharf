using System.Text.Json;
using Planwharf.Native;
using Xunit;

namespace Planwharf.Native.Tests;

// The C# engine starts each model step as Planwharf.exe --job-file <file>. That process runs the step and opens no
// window; it used to open a second Planwharf that refused the data folder (owner, 5 December 2026).
public sealed class WorkerProcessTests
{
    [Fact]
    public void A_normal_start_is_not_a_step()
    {
        Assert.Null(Program.RunWorker([]));
        Assert.Null(Program.RunWorker(["--port", "1"]));
    }

    [Fact]
    public void A_job_file_runs_the_step_and_writes_its_result()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pw-worker-" + Guid.NewGuid().ToString("N"));
        var alpha = Path.Combine(dir, "alpha");
        var beta = Path.Combine(dir, "beta");
        Directory.CreateDirectory(alpha);
        Directory.CreateDirectory(beta);
        try
        {
            var result = Path.Combine(dir, "result.txt");
            var job = Path.Combine(dir, "job.json");
            // A folder outside the linked one: the runner refuses it and records a failed result.
            File.WriteAllText(job, JsonSerializer.Serialize(new { linkedFolder = alpha, folder = beta, result, model = new { provider = "codex", cli = "gpt-fixture" } }));
            var errors = new StringWriter();
            Assert.Equal(1, Program.RunWorker(["--job-file", job], new StringWriter(), errors));
            Assert.Contains("STATUS: FAILED", File.ReadAllText(result));

            Assert.Equal(1, Program.RunWorker(["--job-file"], new StringWriter(), errors));
            Assert.Contains("--job-file requires one input file", errors.ToString());
        }
        finally
        {
            Planwharf.Engine.ProviderAdapters.ResetBuiltIns();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
