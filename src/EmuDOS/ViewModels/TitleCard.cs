using System;
using System.Linq;
using Avalonia.Media;
using EmuDOS.Metadata;

namespace EmuDOS.ViewModels;

/// <summary>What the shelf draws for a game that has no cover: its title on a plain colored box.</summary>
public static class TitleCard
{
    private static readonly IBrush[] Colors =
    [
        Brush("#23406B"), Brush("#6E2230"), Brush("#24563D"), Brush("#4C2F63"),
        Brush("#1D5A66"), Brush("#7A4A16"), Brush("#444A54"),
    ];

    /// <summary>The box color. It depends only on the series, so sequels stand on the shelf as a set.</summary>
    public static IBrush ColorOf(string title)
    {
        var series = TitleMatcher.SearchTerms(title).FirstOrDefault() ?? title;
        uint hash = 2166136261; // FNV-1a: the same on every start, unlike string.GetHashCode
        foreach (var ch in series.ToLowerInvariant())
            hash = (hash ^ ch) * 16777619;
        return Colors[hash % (uint)Colors.Length];
    }

    /// <summary>The title without what an import may have left at its end, such as a lone bracket.</summary>
    public static string TextOf(string title)
    {
        var text = title.Trim();
        if (text.EndsWith(']') && !text.Contains('['))
            text = text[..^1].TrimEnd(' ', ',');
        return text.Replace(" ,", ",").Replace(" :", ":");
    }

    /// <summary>The line width that keeps the longest word whole; the card shrinks the text to fit.</summary>
    public static double TextWidthOf(string text)
    {
        const double narrowest = 64, perLetter = 9.5;
        return Math.Max(narrowest, perLetter * text.Split(' ').Max(word => word.Length));
    }

    private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color)).ToImmutable();
}
