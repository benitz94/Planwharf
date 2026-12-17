using Planwharf.Engine;
using Avalonia.Controls;
using Avalonia.Layout;
using Planwharf.Native.Core;

namespace Planwharf.Native;

// The callback saves a complete override, or null to follow the current project default.
public static class ModelToolsEditor
{
    public static Expander Create(ModelToolsView view, Func<IDictionary<string, bool>?, Task> save)
    {
        var form = new StackPanel { Spacing = 6 };
        var same = new CheckBox { Content = Strings.T("Same as the project"), IsChecked = view.SameAsProject };
        form.Children.Add(same);
        // Owner, 17 December 2026: the greyed boxes looked fake. They follow the project until this is unticked.
        var hint = new TextBlock { Text = Strings.T("Every model follows the project's tools: turn them on once in Settings \u203A Advanced settings \u203A Tools. Untick \u201CSame as the project\u201D only to choose different tools for this model."), Foreground = Palette.Muted,
            FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = view.SameAsProject };
        form.Children.Add(hint);
        var boxes = new Dictionary<string, CheckBox>();
        var labels = new[] { Strings.T("MCP servers"), Strings.T("Browser"), Strings.T("Hooks"), Strings.T("Memory") };
        foreach (var (name, label) in ModelToolsView.Names.Zip(labels))
        {
            var box = new CheckBox { Content = label, IsChecked = view.Tools[name], IsEnabled = !view.SameAsProject };
            boxes[name] = box;
            box.Click += async (_, _) => await Save();
            form.Children.Add(box);
        }
        Task Save() => save(same.IsChecked == true ? null : boxes.ToDictionary(pair => pair.Key, pair => pair.Value.IsChecked == true));
        same.Click += async (_, _) =>
        {
            foreach (var box in boxes.Values) box.IsEnabled = same.IsChecked != true;
            hint.IsVisible = same.IsChecked == true;
            await Save();
        };
        var expander = new Expander { Header = Strings.T("Tools"), Content = form, IsExpanded = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        // The app's own colours, in every state: Fluent's header turned white beside the dark cards (owner, 17 December 2026).
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            expander.Resources["ExpanderHeaderBackground" + state] = Palette.Surface2;
            expander.Resources["ExpanderHeaderForeground" + state] = Palette.Text;
            expander.Resources["ExpanderHeaderBorderBrush" + state] = Palette.Line;
            expander.Resources["ExpanderChevronForeground" + state] = Palette.Muted;
            expander.Resources["ExpanderChevronBackground" + state] = Avalonia.Media.Brushes.Transparent;
            expander.Resources["ExpanderChevronBorderBrush" + state] = Avalonia.Media.Brushes.Transparent;
        }
        expander.Resources["ExpanderContentBackground"] = Palette.Card;
        expander.Resources["ExpanderContentBorderBrush"] = Palette.Line;
        return expander;
    }
}
