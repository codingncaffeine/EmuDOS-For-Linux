using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace EmuDOS.Controls;

/// <summary>A wood finish for the bookcase. Every finish has its own artwork, all drawn to the
/// positions in <see cref="ShelfLayout"/>.</summary>
public sealed record ShelfFinish(string Name, string FileName)
{
    public static IReadOnlyList<ShelfFinish> All { get; } =
    [
        new("Walnut", "shelf-walnut.jpg"),
        new("Light oak", "shelf-light-oak.jpg"),
        new("Mahogany", "shelf-mahogany.jpg"),
        new("Espresso", "shelf-espresso.jpg"),
    ];

    /// <summary>The finish with this name, or the default when there is none.</summary>
    public static ShelfFinish Named(string? name) =>
        All.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public override string ToString() => Name;

    public Bitmap Load()
    {
        using var stream = AssetLoader.Open(new Uri($"avares://EmuDOS/Assets/{FileName}"));
        return new Bitmap(stream);
    }
}
