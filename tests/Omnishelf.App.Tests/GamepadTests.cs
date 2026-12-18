using Omnishelf.App.Input;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class GamepadTests
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);

    [Fact]
    public void Decodes_buttons_and_the_left_stick()
    {
        Assert.Equal([PadButton.A], PadRepeater.Decode(0x1000, 0, 0));
        Assert.Equal(new HashSet<PadButton> { PadButton.LB, PadButton.RB, PadButton.Menu }, PadRepeater.Decode(0x0310, 0, 0));
        Assert.Equal([PadButton.Down], PadRepeater.Decode(0, 0, -30000));
        Assert.Equal([PadButton.Right], PadRepeater.Decode(0, 30000, 0));
        Assert.Empty(PadRepeater.Decode(0, 8000, -8000)); // Resting drift is ignored.
        Assert.Equal([PadButton.LT], PadRepeater.Decode(0, 0, 0, leftTrigger: 200));
        Assert.Empty(PadRepeater.Decode(0, 0, 0, leftTrigger: 20)); // A resting trigger is ignored.
    }

    [Fact]
    public void A_press_fires_once_and_directions_repeat_while_held()
    {
        var r = new PadRepeater();
        var t = TimeSpan.Zero;
        Assert.Equal([PadButton.A], r.Update(new HashSet<PadButton> { PadButton.A }, t));
        Assert.Empty(r.Update(new HashSet<PadButton> { PadButton.A }, t += TimeSpan.FromSeconds(2)));

        Assert.Equal([PadButton.Down], r.Update(new HashSet<PadButton> { PadButton.Down }, t += Frame));
        Assert.Empty(r.Update(new HashSet<PadButton> { PadButton.Down }, t += TimeSpan.FromMilliseconds(300)));
        Assert.Equal([PadButton.Down], r.Update(new HashSet<PadButton> { PadButton.Down }, t += TimeSpan.FromMilliseconds(120)));
        Assert.Empty(r.Update(new HashSet<PadButton> { PadButton.Down }, t += TimeSpan.FromMilliseconds(50)));
        Assert.Equal([PadButton.Down], r.Update(new HashSet<PadButton> { PadButton.Down }, t += TimeSpan.FromMilliseconds(70)));

        // Let go and press again: a fresh press.
        Assert.Empty(r.Update(new HashSet<PadButton>(), t += Frame));
        Assert.Equal([PadButton.Down], r.Update(new HashSet<PadButton> { PadButton.Down }, t + Frame));
    }
}
