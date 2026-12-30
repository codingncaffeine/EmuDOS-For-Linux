using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using EmuDOS.ViewModels;

namespace EmuDOS.Controls;

/// <summary>
/// Lays game boxes onto the repeating bookshelf using a section-aware flow derived from the user's
/// calibration: boxes fill an area (one of the <see cref="ShelfLayout"/> sections between the posts)
/// and are spread evenly within it; when an area is full the flow moves to the next area, and
/// when all areas on a row are full it drops to the next shelf, far-left. Every box bottom rests
/// on a shelf board. A manually-placed box (edit mode) stays exactly where it was dropped.
/// </summary>
public sealed class ShelfPanel : Panel
{
    private const double MinGap = 24;
    private const double MaxGap = 55;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (Control child in Children)
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        var layout = ShelfLayout.For(availableSize.Width);
        var flow = FlowAuto(layout);
        int shelves = flow.Count > 0 ? flow.Max(f => f.Shelf) + 1 : 0;
        double height = ShelfLayout.HeightOf(shelves);

        foreach (Control child in Children)
            if (Tile(child) is { IsManuallyPlaced: true } t)
                height = Math.Max(height, t.ManualBottom!.Value + 20);

        return new Size(layout.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (Control child in Children)
        {
            if (Tile(child) is { IsManuallyPlaced: true } t)
            {
                double h = child.DesiredSize.Height;
                child.Arrange(new Rect(t.ManualLeft!.Value, t.ManualBottom!.Value - h,
                    child.DesiredSize.Width, h));
            }
        }

        foreach (var item in FlowAuto(ShelfLayout.For(finalSize.Width)))
        {
            double w = item.Child.DesiredSize.Width;
            double h = item.Child.DesiredSize.Height;
            double bottom = ShelfLayout.BoxBottom(item.Shelf);
            item.Child.Arrange(new Rect(item.X, bottom - h, w, h));
        }

        return finalSize;
    }

    private List<(Control Child, double X, int Shelf)> FlowAuto(ShelfLayout layout)
    {
        var auto = new List<Control>();
        foreach (Control child in Children)
            if (Tile(child) is not { IsManuallyPlaced: true })
                auto.Add(child);

        var result = new List<(Control, double, int)>();
        int idx = 0;
        int shelf = 0;

        while (idx < auto.Count)
        {
            for (int sec = 0; sec < layout.Sections.Count && idx < auto.Count; sec++)
            {
                var (left, right) = layout.Sections[sec];
                double available = right - left;

                // Greedily take boxes that fit in this area (with at least MinGap between them).
                var group = new List<Control>();
                double used = 0;
                while (idx < auto.Count)
                {
                    double w = auto[idx].DesiredSize.Width;
                    double need = group.Count == 0 ? w : used + MinGap + w;
                    if (group.Count == 0 || need <= available)
                    {
                        group.Add(auto[idx]);
                        used = need;
                        idx++;
                    }
                    else
                    {
                        break;
                    }
                }

                // Spread the group evenly across the area.
                int n = group.Count;
                double sumWidth = 0;
                foreach (var g in group)
                    sumWidth += g.DesiredSize.Width;

                double gap = n > 1 ? Math.Min(MaxGap, (available - sumWidth) / (n - 1)) : 0;
                double x = left;
                foreach (var g in group)
                {
                    result.Add((g, x, shelf));
                    x += g.DesiredSize.Width + gap;
                }
            }

            shelf++;
        }

        return result;
    }

    private static GameTile? Tile(Control element) => element.DataContext as GameTile;
}
