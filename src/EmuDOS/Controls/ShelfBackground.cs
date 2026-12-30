using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace EmuDOS.Controls;

/// <summary>Draws the bookcase behind the boxes: the bays <see cref="ShelfLayout"/> picked for the
/// current width and as many shelves as fit the height, on the same grid <see cref="ShelfPanel"/> places boxes on.</summary>
public sealed class ShelfBackground : Control
{
    private Bitmap? _art;
    private ShelfFinish _finish = ShelfFinish.All[0];

    static ShelfBackground() => AffectsRender<ShelfBackground>(BoundsProperty);

    public ShelfFinish Finish
    {
        get => _finish;
        set
        {
            if (_finish == value)
                return;
            _finish = value;
            _art = null; // the renderer may still be drawing the old one, so it isn't disposed here
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        // Edges sit on whole device pixels, so neighboring strips meet without a hairline between them.
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double Snap(double v) => Math.Round(v * scale) / scale;

        var layout = ShelfLayout.For(Bounds.Width);
        var art = _art ??= _finish.Load();
        for (int shelf = 0; ShelfLayout.Top(shelf) < Bounds.Height; shelf++)
        {
            // The base closes a bookcase that ends exactly here. One with room to spare (few games, tall
            // window) simply runs past the bottom edge.
            bool isBase = shelf > 0 && Math.Abs(ShelfLayout.HeightOf(shelf + 1) - Bounds.Height) < 1;
            var (sourceY, height) = ShelfLayout.Source(shelf, isBase);
            double y = Snap(ShelfLayout.Top(shelf)), bottom = Snap(ShelfLayout.Top(shelf) + height);
            foreach (var s in layout.Slices)
            {
                double x = Snap(s.X), right = Snap(s.X + s.Width);
                context.DrawImage(art,
                    new Rect(s.SourceX, sourceY, s.SourceWidth, height),
                    new Rect(x, y, right - x, bottom - y));
            }
            if (isBase)
                break;
        }
    }
}
