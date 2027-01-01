using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Planwharf.Engine;
using Planwharf.Native.Core;

namespace Planwharf.Native;

public sealed partial class MainWindow
{
    // In the place of the first proposal while the crew is prepared: its models are not the ones that will work.
    // After the last step the same card says what is checked, with the results below it.
    Control GettingReadyCard(string projectId, GettingReadyView ready, GoalSplitView? split, WorkView? work = null, TeamView? team = null)
    {
        var steps = new StackPanel { Spacing = 12, MaxWidth = 540, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var step in ready.Steps)
        {
            Control mark = step.State switch
            {
                ReadyState.Now when step.Inner => new TextBlock { Text = "\u25CF", FontSize = 12, Foreground = Palette.Accent },
                ReadyState.Now => Look.Working(22),
                ReadyState.Failed => Look.Icon("alert", 16, Palette.Warn),
                ReadyState.Done => Look.Icon("check", 16, Palette.Good),
                _ => new TextBlock { Text = "\u25CB", FontSize = 14, Foreground = Palette.Muted }
            };
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.VerticalAlignment = VerticalAlignment.Center;
            var text = Line(step.Text, step.State == ReadyState.Next || step.Inner ? Palette.Muted : Palette.Text, step.Inner ? 14 : 15, step.State == ReadyState.Now && !step.Inner ? FontWeight.SemiBold : null);
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(text, 1);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("34,*,Auto"), MinHeight = step.Inner ? 18 : 24, Margin = new Thickness(step.Inner ? 34 : 0, 0, 0, 0), Children = { mark, text } };
            if (step.State != ReadyState.Next)
            {
                var took = Took(step);
                Grid.SetColumn(took, 2);
                row.Children.Add(took);
            }
            steps.Children.Add(row);
        }
        var title = Line(Strings.T(ready.Checking ? "Checking the work" : "Getting the crew ready"), Palette.Text, 20, FontWeight.Bold);
        title.TextAlignment = TextAlignment.Center;
        title.Margin = new Thickness(0, 16, 0, 2);
        var free = Line(Strings.T("You can keep chatting or look at another project."), Palette.Muted, 14);
        free.TextAlignment = TextAlignment.Center;
        var panel = new StackPanel { Children = { Look.Working(112).With(mark => mark.HorizontalAlignment = HorizontalAlignment.Center), title, free, steps } };
        // "Do it all at once" is possible only until the first part starts, so the parts stay at hand.
        if (SplitPanel(projectId, split) is { } parts)
            panel.Children.Add(Kept("ready-parts:" + projectId, Fold(Strings.T("The parts"), parts)).With(fold => fold.Margin = new Thickness(0, 20, 0, 0)));
        if (work != null && team != null)
        {
            var details = new StackPanel { Spacing = 8 };
            foreach (var step in work.Steps) details.Children.Add(StepRow(step, team, editable: false));
            if (work.Results.Count > 0) details.Children.Add(List(Strings.T("What each worker reported"), work.Results));
            panel.Children.Add(Kept("results:" + work.Id, Fold(Strings.T("Steps and results"), details)).With(fold => fold.Margin = new Thickness(0, 20, 0, 0)));
        }
        return new Border
        {
            Background = Palette.Card, BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Look.SectionRadius),
            Padding = new Thickness(18, 28), Child = panel, Classes = { "getting-ready" }
        };
    }

    // The seconds run by themselves: the conversation is not drawn again for them.
    static TextBlock Took(ReadyStepView step)
    {
        var text = new TextBlock { FontSize = 14, Foreground = Palette.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        void Write() => text.Text = WorkDetails.Duration(1000d * (step.Seconds ?? Math.Max(0, (int)(DateTimeOffset.UtcNow - (step.Since ?? DateTimeOffset.UtcNow)).TotalSeconds)));
        Write();
        if (step.State != ReadyState.Now) return text;
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => Write();
        text.AttachedToVisualTree += (_, _) => { Write(); clock.Start(); };
        text.DetachedFromVisualTree += (_, _) => clock.Stop();
        return text;
    }
}
