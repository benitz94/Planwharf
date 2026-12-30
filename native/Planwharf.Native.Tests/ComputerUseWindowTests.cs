using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Native.Tests;

public class ComputerUseWindowTests
{
    const long Gb = 1L << 30;

    static string Words(MainWindow window) => string.Join("\n", window.GetLogicalDescendants().OfType<TextBlock>()
        .Select(text => text.Inlines is { Count: > 0 } lines ? string.Concat(lines.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)) : text.Text));

    [AvaloniaFact]
    public async Task Usage_shows_the_computer_and_says_when_it_is_full()
    {
        var use = new ComputerUse(12 * Gb, 30 * Gb, 23, [new("NVIDIA GeForce RTX 4080", 9 * Gb, 16 * Gb, 81, 61)], [new("qwen3.5:9b", 8 * Gb, 8 * Gb)]);
        var reads = 0;
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080, ReadComputer = _ => { reads++; return Task.FromResult(use); } };
        try
        {
            window.Show();
            window.Show(SampleState.Working());
            window.OpenSide("usage");
            await window.LoadComputerAsync();
            for (var i = 0; i < 100 && !Words(window).Contains("12 of 30 GB used"); i++) await Task.Delay(10);
            var words = Words(window);
            Assert.Contains("Memory: 12 of 30 GB used", words);
            Assert.Contains("Processor: 23% busy", words);
            Assert.Contains("NVIDIA GeForce RTX 4080: 9 of 16 GB used", words);
            Assert.Contains("81% busy, 61 °C", words);
            Assert.Contains("qwen3.5:9b: 8 GB in the graphics card", words);
            Assert.DoesNotContain("almost full", words);

            use = new(28 * Gb, 30 * Gb, null, [new("NVIDIA GeForce RTX 4080", 15 * Gb + Gb / 2, 16 * Gb, 99, 70)], [new("big", 20 * Gb, 15 * Gb)]);
            await window.LoadComputerAsync();
            words = Words(window);
            Assert.Contains("The memory is almost full.", words);
            Assert.Contains("The graphics card is almost full.", words);
            Assert.Contains("big: 20 GB, 5 GB of them outside the graphics card", words);
            window.UpdateLayout();
            if (Environment.GetEnvironmentVariable("PLANWHARF_COMPUTER_SHOT") is { Length: > 0 } shot) window.CaptureRenderedFrame()!.Save(shot);

            // Closed, it reads nothing more.
            window.OpenSide("team");
            var before = reads;
            await window.LoadComputerAsync();
            Assert.Equal(before, reads);
        }
        finally { window.Close(); }
    }
}
