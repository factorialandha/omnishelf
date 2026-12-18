using Omnishelf.App.ViewModels;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class TvKeyboardTests
{
    private static TvKeyboardViewModel Opened(string text = "", int max = 0)
    {
        var kb = new TvKeyboardViewModel();
        kb.Open(text, max);
        return kb;
    }

    [Fact]
    public void Opens_on_the_home_row_with_the_text_already_in_the_box()
    {
        var kb = Opened("zel");
        Assert.True(kb.IsOpen);
        Assert.Equal("zel", kb.Text);
        Assert.Equal("a", kb.Focused!.Label);
        Assert.Single(kb.Keys, k => k.IsFocused);
    }

    [Fact]
    public void Left_and_right_wrap_round_the_row()
    {
        var kb = Opened();
        kb.Move(-1, 0);
        Assert.Equal("'", kb.Focused!.Label);
        kb.Move(1, 0);
        Assert.Equal("a", kb.Focused!.Label);
    }

    [Fact]
    public void Up_and_down_keep_the_column_across_wide_keys_and_stop_at_the_edges()
    {
        var kb = Opened();
        kb.FocusOn(3, 8);
        kb.Move(0, 1);
        Assert.Equal(TvKeyKind.Delete, kb.Focused!.Kind);
        kb.Move(0, 1);
        Assert.Equal(TvKeyKind.Delete, kb.Focused!.Kind);
        kb.Move(0, -1);
        Assert.Equal(".", kb.Focused!.Label);
        kb.FocusOn(0, 0);
        kb.Move(0, -1);
        Assert.Equal("1", kb.Focused!.Label);

        // Along the bottom row, left and right go key by key, and up goes to the key above the new one.
        kb.FocusOn(4, 0);
        kb.Move(1, 0);
        kb.Move(1, 0);
        Assert.Equal(TvKeyKind.Space, kb.Focused!.Kind);
        kb.Move(0, -1);
        Assert.Equal("b", kb.Focused!.Label);
    }

    [Fact]
    public void Typing_raises_Typed_and_shift_lets_go_after_one_letter()
    {
        var kb = Opened();
        var typed = new List<string>();
        kb.Typed += (_, t) => typed.Add(t);
        kb.ToggleShift();
        Assert.Equal("A", kb.Focused!.Label);
        Assert.True(kb.Keys.Single(k => k.Kind == TvKeyKind.Shift).IsOn);
        kb.Press();
        kb.Press();
        Assert.Equal("Aa", kb.Text);
        Assert.Equal(["A", "Aa"], typed);
        Assert.False(kb.IsShift);
    }

    [Fact]
    public void Space_never_doubles_or_leads_and_backspace_keeps_surrogate_pairs_whole()
    {
        var kb = Opened();
        kb.Space();
        Assert.Equal("", kb.Text);
        kb.Sync("a");
        kb.Space();
        kb.Space();
        Assert.Equal("a ", kb.Text);
        kb.Sync("x\U0001F3AE");
        kb.Backspace();
        Assert.Equal("x", kb.Text);
        kb.Backspace();
        kb.Backspace();
        Assert.Equal("", kb.Text);
    }

    [Fact]
    public void Max_length_stops_typing()
    {
        var kb = Opened("ab", max: 2);
        kb.Press();
        Assert.Equal("ab", kb.Text);

        // No limit on the box: 200 at most.
        kb.Open(new string('a', TvKeyboardViewModel.DefaultMaxLength));
        kb.Press();
        Assert.Equal(TvKeyboardViewModel.DefaultMaxLength, kb.Text.Length);
    }

    [Fact]
    public void Symbols_page_swaps_the_labels_and_turns_shift_off()
    {
        var kb = Opened();
        kb.ToggleShift();
        kb.Press(kb.Keys.Single(k => k.Kind == TvKeyKind.Symbols));
        Assert.True(kb.IsSymbols);
        Assert.False(kb.IsShift);
        Assert.Equal("!", kb.KeyAt(1, 0).Label);
        Assert.Equal("ABC", kb.Keys.Single(k => k.Kind == TvKeyKind.Symbols).Label);
        kb.ToggleShift();
        Assert.False(kb.IsShift);

        // Shift is dimmed there and the D-pad skips it, across and from above.
        Assert.True(kb.Keys.Single(k => k.Kind == TvKeyKind.Shift).IsUnavailable);
        kb.FocusOn(4, 2);
        kb.Move(-1, 0);
        Assert.Equal(TvKeyKind.Done, kb.Focused!.Kind);
        kb.FocusOn(3, 0);
        kb.Move(0, 1);
        Assert.Equal(TvKeyKind.Symbols, kb.Focused!.Kind);
    }

    [Fact]
    public void Done_closes_and_raises_Finished()
    {
        var kb = Opened();
        var finished = 0;
        kb.Finished += (_, _) => finished++;
        kb.Press(kb.Keys.Single(k => k.Kind == TvKeyKind.Done));
        Assert.False(kb.IsOpen);
        Assert.Equal(1, finished);
    }
}
