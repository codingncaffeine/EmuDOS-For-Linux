using System;
using System.Collections.Generic;

namespace EmuDOS.Controls;

/// <summary>
/// Fits the bookcase artwork to any window size. The artwork is a bookcase of three equal bays and
/// four shelves. Across, the middle bay repeats as often as brings the bookcase closest to the wanted
/// width, and the back panels stretch slightly to take up the rest; posts keep their size. Down, the
/// two middle shelves repeat between the top shelf with its crown and the bottom shelf with its base.
/// </summary>
public sealed class ShelfLayout
{
    /// <summary>The narrowest bookcase: two bays.</summary>
    public const double MinWidth = 845;

    /// <summary>A vertical strip of the artwork and where it is drawn.</summary>
    public readonly record struct Slice(double SourceX, double SourceWidth, double X, double Width);

    // Across, in artwork pixels: each bay is a post followed by its back panel; one post closes the end.
    private const double PostWidth = 26;
    private const double LastPost = 1318;
    private static readonly (double Post, double Panel, double End) LeftBay = (0, 26, 440);
    private static readonly (double Post, double Panel, double End) MiddleBay = (440, 466, 878);
    private static readonly (double Post, double Panel, double End) RightBay = (878, 904, 1318);
    private const double BoxInset = 14; // keeps boxes clear of the posts

    // Down: the top shelf (crown, opening, board), the shelves below it (opening, board), and the
    // bottom one, whose board is the base.
    private const double TopHeight = 186;
    private const double ShelfHeight = 162;
    private const double BottomHeight = 167;
    private const double BoardHeight = 17;
    private const double BoxLift = 3; // boxes stand slightly behind the board's front edge

    private ShelfLayout(double width, IReadOnlyList<Slice> slices, IReadOnlyList<(double, double)> sections)
    {
        Width = width;
        Slices = slices;
        Sections = sections;
    }

    public double Width { get; }

    public IReadOnlyList<Slice> Slices { get; }

    /// <summary>The areas boxes may stand in, left to right: one per bay.</summary>
    public IReadOnlyList<(double Left, double Right)> Sections { get; }

    public static ShelfLayout For(double width)
    {
        width = double.IsFinite(width) ? Math.Max(MinWidth, Math.Floor(width)) : MinWidth;

        int bays = 2;
        while (Misfit(bays + 1) < Misfit(bays))
            bays++;
        double pitch = (width - PostWidth) / bays;

        var slices = new List<Slice>();
        var sections = new List<(double, double)>();
        for (int i = 0; i < bays; i++)
        {
            var bay = i == 0 ? LeftBay : i == bays - 1 ? RightBay : MiddleBay;
            double post = Math.Round(i * pitch), panel = post + PostWidth, end = Math.Round((i + 1) * pitch);
            slices.Add(new Slice(bay.Post, PostWidth, post, PostWidth));
            slices.Add(new Slice(bay.Panel, bay.End - bay.Panel, panel, end - panel));
            sections.Add((panel + BoxInset, end - BoxInset));
        }
        slices.Add(new Slice(LastPost, PostWidth, width - PostWidth, PostWidth));
        return new ShelfLayout(width, slices, sections);

        double Misfit(int count) => Math.Abs(Math.Log(width / (PostWidth + (count * MiddleBay.Post))));
    }

    /// <summary>Height of a complete bookcase, crown to base.</summary>
    public static double HeightOf(int shelves) => Top(Math.Max(2, shelves) - 1) + BottomHeight;

    /// <summary>Where a shelf's strip of the artwork starts; shelf 0 is the top one.</summary>
    public static double Top(int shelf) => shelf == 0 ? 0 : TopHeight + ((shelf - 1) * ShelfHeight);

    /// <summary>The line the boxes on a shelf stand on.</summary>
    public static double BoxBottom(int shelf) => Top(shelf + 1) - BoardHeight - BoxLift;

    /// <summary>The strip of the artwork a shelf is drawn from.</summary>
    public static (double Y, double Height) Source(int shelf, bool isBase) =>
        shelf == 0 ? (0, TopHeight)
        : isBase ? (TopHeight + (2 * ShelfHeight), BottomHeight)
        : (TopHeight + ((shelf - 1) % 2 * ShelfHeight), ShelfHeight);
}
