using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Planwharf.Native.Tests;

[CollectionDefinition("Localization", DisableParallelization = true)]
public sealed class LocalizationCollection;

[Collection("Localization")]
public sealed class LocalizationTests : IDisposable
{
    readonly string previousLanguage = Strings.CurrentLanguage;
    readonly string previousFile = Prefs.File;
    readonly AlertOptions previousAlerts = Prefs.Alerts;
    readonly string previousTheme = Prefs.Theme, previousInk = Prefs.Ink, previousAccent = Prefs.Accent;
    readonly string directory = Path.Combine(AppContext.BaseDirectory, "localization-" + Guid.NewGuid().ToString("N"));

    public LocalizationTests()
    {
        Directory.CreateDirectory(directory);
        Prefs.File = Path.Combine(directory, "native-window.json");
    }

    public void Dispose()
    {
        Prefs.Save(theme: previousTheme, ink: previousInk, accent: previousAccent, alerts: previousAlerts);
        Prefs.File = previousFile;
        Directory.Delete(directory, true);
    }

    [Fact]
    public void Split_card_labels_have_explicit_Italian_text_without_translating_part_titles()
    {
        Assert.Equal("Troppo grande per una sola pull request: diviso in {0} parti",
            Strings.T("Too big for one pull request: split into {0} parts", "it"));
        Assert.Equal("Fai tutto in una volta", Strings.T("Do it all at once", "it"));
        Assert.Equal("Parte {0}: {1} · {2} · branch {3}", Strings.T("Part {0}: {1} · {2} · branch {3}", "it"));
        Assert.Equal("Owner's original goal", Strings.T("Owner's original goal", "it"));
        Assert.Equal("Do it all at once", Strings.T("Do it all at once", "en"));
    }











}
