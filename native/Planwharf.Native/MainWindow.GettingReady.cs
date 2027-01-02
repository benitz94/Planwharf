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
        var panel = new StackPanel { Margin = new Thickness(18, 0, 18, 28), Children = { title, free, steps } };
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
            ClipToBounds = true, Child = new StackPanel { Children = { Scene(dawn: !ready.Checking), panel } }, Classes = { "getting-ready" }
        };
    }

    // The lighthouse stands at dawn while the crew is prepared and in the night once the work is done, so that the two
    // moments are told apart at a glance (owner, 2 January 2027). Its own colours never change.
    static Border Scene(bool dawn)
    {
        static LinearGradientBrush Down(params (string Colour, double At)[] stops)
        {
            var brush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative) };
            foreach (var (colour, at) in stops) brush.GradientStops.Add(new GradientStop(Color.Parse(colour), at));
            return brush;
        }
        var view = new Grid { RowDefinitions = new RowDefinitions("*,46") };
        var sea = new Border { Background = dawn ? Down(("#c9785f", 0), ("#6f4a66", 1)) : Down(("#16294a", 0), ("#0d1830", 1)) };
        Grid.SetRow(sea, 1);
        view.Children.Add(sea);
        if (!dawn)
        {
            // Placed by share of the width, so that they spread over a narrow window too.
            var sky = new Grid();
            foreach (var (left, top, size) in new[] { (4, 30, 2), (11, 78, 3), (17, 22, 2), (24, 56, 2), (31, 96, 2), (35, 26, 3), (64, 34, 2), (69, 88, 2), (75, 20, 3), (82, 62, 2), (89, 32, 2), (95, 84, 3) })
            {
                var star = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2d), Background = Brush.Parse("#fff3db"), Opacity = size == 3 ? 0.9 : 0.55,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, top, 0, 0) };
                var place = new Grid { ColumnDefinitions = new ColumnDefinitions($"{left}*,{100 - left}*"), Children = { star } };
                Grid.SetColumn(star, 1);
                sky.Children.Add(place);
            }
            view.Children.Add(sky);
        }
        var mark = Look.Working(112);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRowSpan(mark, 2);
        view.Children.Add(mark);
        return new Border
        {
            Height = 176, CornerRadius = new CornerRadius(Look.SectionRadius, Look.SectionRadius, 0, 0), ClipToBounds = true, Child = view,
            Background = dawn ? Down(("#5b4a7a", 0), ("#c9717a", 0.5), ("#ffc08a", 0.76)) : Down(("#0a1226", 0), ("#22386a", 0.76)), Classes = { dawn ? "dawn" : "night" }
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
