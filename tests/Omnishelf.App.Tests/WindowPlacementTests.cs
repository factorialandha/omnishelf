using Avalonia;
using Omnishelf.App.Views;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class WindowPlacementTests
{
    private static readonly PixelRect Left = new(0, 0, 1920, 1040);
    private static readonly PixelRect Right = new(1920, 0, 2560, 1400);

    [Fact]
    public void Round_trips_and_refuses_junk()
    {
        var p = new WindowPlacement(-1900, 40, 1280, 800, Maximized: true);
        Assert.Equal("-1900,40,1280,800,1", p.Format());
        Assert.Equal(p, WindowPlacement.Parse(p.Format()));

        Assert.Null(WindowPlacement.Parse(null));
        Assert.Null(WindowPlacement.Parse(""));
        Assert.Null(WindowPlacement.Parse("1,2,3,4"));
        Assert.Null(WindowPlacement.Parse("0,0,1280,800,2"));
        Assert.Null(WindowPlacement.Parse("0,0,100,800,0")); // Below the window's minimum size.
        Assert.Null(WindowPlacement.Parse("0,0,1280,99999,0"));
        Assert.Null(WindowPlacement.Parse("x,0,1280,800,0"));
        Assert.Null(WindowPlacement.Parse("0,0,NaN,800,0"));
        Assert.Null(WindowPlacement.Parse("0,0,1280,Infinity,0"));
    }

    [Fact]
    public void Restores_on_any_monitor_but_never_off_screen()
    {
        // On the second monitor: kept while that monitor is there.
        var p = new WindowPlacement(2200, 100, 1280, 800, false);
        Assert.Equal(p, p.FitTo([Left, Right], 1.0));

        // That monitor was unplugged: dropped, so the window opens at the default place.
        Assert.Null(p.FitTo([Left], 1.0));

        // Only a sliver of the title bar on screen isn't enough to grab it.
        Assert.Null(new WindowPlacement(1900, 100, 1280, 800, false).FitTo([Left], 1.0));
        Assert.Null(new WindowPlacement(100, 1030, 1280, 800, false).FitTo([Left], 1.0));
        Assert.NotNull(new WindowPlacement(-200, 0, 1280, 800, false).FitTo([Left], 1.0));
    }
}
