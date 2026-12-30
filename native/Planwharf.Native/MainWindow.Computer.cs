using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Planwharf.Engine;

namespace Planwharf.Native;

// How hard the computer works, in Usage: with models of its own, the owner could not see when the graphics card or the
// memory was full (owner, 30 December 2026). It is read only while the panel is open.
public partial class MainWindow
{
    // For the window tests: a computer of their own.
    internal Func<CancellationToken, Task<ComputerUse>> ReadComputer = ComputerUse.ReadAsync;
    ComputerUse? computerUse;
    StackPanel? computerRows;
    DispatcherTimer? computerTimer;
    bool computerReading;

    void WatchComputer()
    {
        computerTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, async (_, _) => await LoadComputerAsync());
        computerTimer.Start();
        _ = LoadComputerAsync();
    }

    internal async Task LoadComputerAsync()
    {
        if (closed || sideMode != "usage") { computerTimer?.Stop(); return; }
        if (computerReading) return;
        computerReading = true;
        try
        {
            var read = await Task.Run(() => ReadComputer(CancellationToken.None));
            if (closed) return;
            computerUse = read;
            // Only these rows change, so the rest of the panel stays where the owner scrolled it.
            FillComputer();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Diary.Log("this computer could not be read: " + error.Message); }
        finally { computerReading = false; }
    }

    Control ComputerSection()
    {
        var section = Look.Section("settings", Palette.Build, Palette.BuildSoft, Strings.T("This computer"));
        section.Children.Add(computerRows = new StackPanel { Spacing = 10 });
        FillComputer();
        return section;
    }

    void FillComputer()
    {
        if (computerRows is not { } rows) return;
        rows.Children.Clear();
        if (computerUse is not { } use) { rows.Children.Add(Explain(Strings.T("Reading how hard the computer works…"))); return; }
        static string Size(long bytes) => (bytes / (double)(1L << 30)).ToString("0.#", Strings.Culture);
        static int Share(long part, long whole) => whole > 0 ? (int)Math.Clamp(100 * part / whole, 0, 100) : 0;
        void Row(string name, string value, int? percent, bool full = false)
        {
            var row = new StackPanel { Children = { new TextBlock { FontSize = 14, Foreground = Palette.Muted, TextWrapping = TextWrapping.Wrap, Inlines = new Avalonia.Controls.Documents.InlineCollection {
                new Avalonia.Controls.Documents.Run(name + ": ") { FontWeight = FontWeight.Bold, Foreground = Palette.Text }, new Avalonia.Controls.Documents.Run(value) } } } };
            if (percent is { } share) row.Children.Add(Look.Bar(share, full));
            rows.Children.Add(row);
        }
        var memory = Share(use.MemoryUsed, use.MemoryTotal);
        if (use.MemoryTotal > 0) Row(Strings.T("Memory"), Strings.Format("{0} of {1} GB used", Size(use.MemoryUsed), Size(use.MemoryTotal)), memory, memory >= 90);
        else Row(Strings.T("Memory"), Strings.T("not reported"), null);
        if (memory >= 90) rows.Children.Add(Line(Strings.T("The memory is almost full. Close a program, or let less work run at the same time."), Palette.Warn, 13));
        Row(Strings.T("Processor"), use.Processor is { } busy ? Strings.Format("{0}% busy", busy) : Strings.T("measuring…"), use.Processor, use.Processor >= 95);
        foreach (var card in use.Cards)
        {
            var share = Share(card.Used, card.Total);
            Row(card.Name, Strings.Format("{0} of {1} GB used", Size(card.Used), Size(card.Total)), share, share >= 92);
            if (card.Busy >= 0) rows.Children.Add(Explain(card.Degrees >= 0 ? Strings.Format("{0}% busy, {1} °C", card.Busy, card.Degrees) : Strings.Format("{0}% busy", card.Busy)));
            if (share >= 92) rows.Children.Add(Line(Strings.T("The graphics card is almost full. Another local model does not fit now."), Palette.Warn, 13));
        }
        if (use.Cards.Count == 0) rows.Children.Add(Explain(Strings.T("Planwharf finds no NVIDIA graphics card here, so it cannot show one.")));
        if (use.Models.Count > 0) rows.Children.Add(Line(Strings.T("Local models in memory"), Palette.Text, 14, FontWeight.SemiBold));
        foreach (var model in use.Models)
            Row(model.Name, model.InCard < model.Size ? Strings.Format("{0} GB, {1} GB of them outside the graphics card: it answers slowly.", Size(model.Size), Size(model.Size - model.InCard))
                : Strings.Format("{0} GB in the graphics card", Size(model.Size)), null);
        rows.Children.Add(Explain(Strings.T("Everything here is read on this computer and stays on it.")));
    }
}
