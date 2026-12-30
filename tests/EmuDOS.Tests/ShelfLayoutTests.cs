using EmuDOS.Controls;

namespace EmuDOS.Tests;

public class ShelfLayoutTests
{
    [Fact]
    public void EveryWidth_IsFilledWithoutGapsAndBarelyStretched()
    {
        for (int width = 845; width <= 7680; width++)
        {
            var layout = ShelfLayout.For(width);
            double x = 0;
            foreach (var s in layout.Slices)
            {
                Assert.Equal(x, s.X);
                Assert.InRange(s.Width / s.SourceWidth, 0.78, 1.26);
                x += s.Width;
            }
            Assert.Equal(width, x);

            double last = 0;
            foreach (var (left, right) in layout.Sections)
            {
                Assert.True(left > last && right > left && right < width);
                last = right;
            }
        }
    }

    [Theory]
    [InlineData(845, 2)]
    [InlineData(1425, 3)]
    [InlineData(2560, 6)]
    [InlineData(3840, 9)]
    public void WiderWindows_AddBays(int width, int bays) =>
        Assert.Equal(bays, ShelfLayout.For(width).Sections.Count);

    [Fact]
    public void Shelves_FollowEachOtherAndEndInTheBase()
    {
        for (int shelves = 2; shelves < 60; shelves++)
        {
            double y = 0;
            for (int i = 0; i < shelves; i++)
            {
                var (source, height) = ShelfLayout.Source(i, isBase: i == shelves - 1);
                Assert.Equal(y, ShelfLayout.Top(i));
                Assert.InRange(source + height, 1, 677);
                Assert.InRange(ShelfLayout.BoxBottom(i), y + 132, y + height - 17);
                y += height;
            }
            Assert.Equal(ShelfLayout.HeightOf(shelves), y);
        }
    }
}
