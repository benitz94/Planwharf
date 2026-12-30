using Avalonia;
using Avalonia.Media;
using Xunit;

namespace Planwharf.Native.Tests;

// How a section looks in a side panel since 30 December 2026: a line above its heading, no box around it.
// The first one in the panel has no line, for there is nothing above it to keep apart.
static class PanelSection
{
    public static void AssertLook(SectionCard section)
    {
        Assert.True(section.IsCard);
        Assert.Same(Brushes.Transparent, section.Background);
        Assert.Same(Palette.Line, section.BorderBrush);
        Assert.Equal(default, section.CornerRadius);
        var top = section.BorderThickness.Top;
        Assert.True(top is 0 or 1, $"line above: {top}");
        Assert.Equal(new Thickness(0, top, 0, 0), section.BorderThickness);
        Assert.Equal(new Thickness(0, top * Look.SectionPadding, 0, 0), section.Padding);
        Assert.Equal(new Thickness(0, 0, 0, Look.SectionGap), section.Margin);
    }
}
