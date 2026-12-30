using Planwharf.Engine;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Planwharf.Native;

// Another name for a project. The folder on the computer and the GitHub repository keep theirs.
public sealed class RenameDialog : Window
{
    public RenameDialog(string current)
    {
        Title = Strings.T("Rename project"); Width = 460; SizeToContent = SizeToContent.Height; CanResize = false; Background = Palette.Card;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var name = Look.Field(new TextBox { Text = current, MaxLength = 100 });
        var error = new TextBlock { Foreground = Palette.Danger, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var save = Look.Button(Strings.T("Save"), null, Look.Kind.Primary); save.IsDefault = true; save.Margin = new Thickness(8, 0, 0, 0);
        var cancel = Look.Button(Strings.T("Cancel")); cancel.IsCancel = true;
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) { error.Text = Strings.T("Enter a name."); error.IsVisible = true; return; }
            Close(name.Text.Trim());
        };
        name.TextChanged += (_, _) => error.IsVisible = false;
        cancel.Click += (_, _) => Close(null);
        Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        Content = new StackPanel { Margin = new Thickness(20), Spacing = 10, Children = {
            new TextBlock { Text = Strings.T("Name"), Foreground = Palette.Text }, name, error,
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } } } };
    }
}
