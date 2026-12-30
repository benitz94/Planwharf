using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 30 December 2026: the limits can be changed, because some work really uses a lot of memory.
public sealed class CrewLimitsSettingsTests : IDisposable
{
    readonly string _before = Prefs.File, _folder = Directory.CreateTempSubdirectory("planwharf-limits-").FullName;
    public CrewLimitsSettingsTests() => Prefs.File = Path.Combine(_folder, "native-window.json");
    public void Dispose() { Prefs.File = _before; CrewLimits.Current = CrewLimits.Usual; Directory.Delete(_folder, true); }

    [AvaloniaFact]
    public void A_limit_chosen_in_Settings_is_kept_and_given_to_the_next_step()
    {
        CrewLimits.Current = CrewLimits.Usual;
        var window = new MainWindow("test") { Width = 1280, Height = 1100 };
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            window.OpenSide("settings");
            window.ShowSettings(new JsonObject(), new JsonArray(), new JsonObject(), new JsonObject(), null);
            window.UpdateLayout();
            ToggleButton Chip(string name) => Assert.Single(window.GetVisualDescendants().OfType<ToggleButton>(), chip => Avalonia.Automation.AutomationProperties.GetName(chip) == name);
            void Click(string name) { Chip(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); window.UpdateLayout(); }
            Assert.True(Chip("Memory, of all the computer has: 50%").IsChecked);
            Click("Memory, of all the computer has: 75%");
            Click("Processes at the same time: No limit");
            Click("Time: 8 hours");
            Assert.True(Chip("Memory, of all the computer has: 75%").IsChecked);
            Assert.False(Chip("Memory, of all the computer has: 50%").IsChecked);
            Assert.Equal("75,0,480", Environment.GetEnvironmentVariable(CrewLimits.Variable));
            CrewLimits.Current = CrewLimits.Usual;
            Prefs.Load();
            Assert.Equal(new CrewLimits(75, 0, 480), CrewLimits.Current);
            File.WriteAllText(Prefs.File, """{"crewLimits":"all of it"}""");
            Prefs.Load();
            Assert.Equal(CrewLimits.Usual, CrewLimits.Current);
        }
        finally { window.Close(); }
    }
}
