using System.Text.RegularExpressions;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class RunnerEncodingTests
{
    [Fact]
    public void Prompts_go_to_the_AI_programs_as_UTF8_and_their_output_is_read_as_UTF8()
    {
        // Owner, 4 December 2026: "codex CLI failed: Failed to read prompt from stdin: input is not valid UTF-8".
        // On Windows .NET writes a redirected stdin in the console code page unless told otherwise; Linux and macOS
        // use UTF-8 already, so this reads the source of both process set-ups in Runner.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "native", "Planwharf.Engine"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "native", "Planwharf.Engine", "Runner.cs"));
        var setups = Regex.Matches(source, @"new ProcessStartInfo\(spec\.Command\)\s*\{(?<body>[^}]*)\}");
        Assert.Equal(2, setups.Count);
        foreach (Match setup in setups)
        {
            var body = setup.Groups["body"].Value;
            Assert.Contains("StandardInputEncoding = string.IsNullOrEmpty(spec.Stdin) ? null : new UTF8Encoding(false)", body);
            Assert.Contains("StandardOutputEncoding = new UTF8Encoding(false)", body);
            Assert.Contains("StandardErrorEncoding = new UTF8Encoding(false)", body);
        }
    }
}
