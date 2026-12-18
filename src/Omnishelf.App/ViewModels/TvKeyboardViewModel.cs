using CommunityToolkit.Mvvm.ComponentModel;

using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>What a key on the TV keyboard does.</summary>
public enum TvKeyKind
{
    Character,
    Shift,
    Symbols,
    Space,
    Delete,
    Done,
}

/// <summary>One key: its place on the 10-column grid, what it shows, and whether the controller is on it.</summary>
public sealed partial class TvKeyViewModel(int row, int column, int span, TvKeyKind kind) : ObservableObject
{
    public int Row { get; } = row;

    public int Column { get; } = column;

    public int Span { get; } = span;

    public TvKeyKind Kind { get; } = kind;

    /// <summary>What the key types (character keys) or shows (the others).</summary>
    [ObservableProperty]
    public partial string Label { get; set; } = "";

    /// <summary>Read by screen readers: "Space" rather than an empty key, "Shift" rather than an arrow.</summary>
    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial bool IsFocused { get; set; }

    /// <summary>Shift held, or the symbols page showing.</summary>
    [ObservableProperty]
    public partial bool IsOn { get; set; }

    /// <summary>Does nothing right now (Shift on the symbols page): shown dimmed, and the D-pad skips it.</summary>
    [ObservableProperty]
    public partial bool IsUnavailable { get; set; }
}

/// <summary>
/// The on-screen keyboard for TV mode: a 10-column grid of square keys the controller walks with the D-pad,
/// like a console's. It edits one line of text (TV search, or a game's title) and always types at the end,
/// so the caret never needs moving. The window copies <see cref="Text"/> to the text box it was opened for,
/// which is how search results update as you type. Pure, so it is tested without a window.
/// </summary>
public sealed partial class TvKeyboardViewModel : ObservableObject
{
    public const int Columns = 10;

    /// <summary>The cap when the box sets none, so a stuck button can't grow the text without end.</summary>
    public const int DefaultMaxLength = 200;

    private static readonly string[] LetterRows = ["1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm-.:"];
    private static readonly string[] SymbolRows = ["1234567890", "!@#$%&*()_", "+=/\\;\"?,<>", "[]{}~`|^€£"];

    private readonly List<TvKeyViewModel>[] rows;

    /// <summary>The grid column the controller is in, kept across up and down so a wide key doesn't pull it sideways.</summary>
    private int column;

    public TvKeyboardViewModel()
    {
        rows = new List<TvKeyViewModel>[LetterRows.Length + 1];
        for (var r = 0; r < LetterRows.Length; r++)
        {
            rows[r] = [.. Enumerable.Range(0, Columns).Select(c => new TvKeyViewModel(r, c, 1, TvKeyKind.Character))];
        }

        var last = LetterRows.Length;
        rows[last] =
        [
            new(last, 0, 2, TvKeyKind.Shift),
            new(last, 2, 2, TvKeyKind.Symbols),
            new(last, 4, 3, TvKeyKind.Space),
            new(last, 7, 2, TvKeyKind.Delete),
            new(last, 9, 1, TvKeyKind.Done),
        ];
        Keys = [.. rows.SelectMany(r => r)];
        Relabel();
        FocusOn(2, 0);
    }

    /// <summary>Every key, row by row.</summary>
    public IReadOnlyList<TvKeyViewModel> Keys { get; }

    public int RowCount => rows.Length;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Text { get; private set; } = "";

    /// <summary>One-shot: the next letter is a capital, then it lets go (like a phone).</summary>
    [ObservableProperty]
    public partial bool IsShift { get; private set; }

    [ObservableProperty]
    public partial bool IsSymbols { get; private set; }

    [ObservableProperty]
    public partial TvKeyViewModel? Focused { get; private set; }

    /// <summary>The longest text the box takes (<see cref="DefaultMaxLength"/> when it sets none).</summary>
    public int MaxLength { get; private set; }

    /// <summary>Raised when a key changes <see cref="Text"/> (not when the window hands text in).</summary>
    public event EventHandler<string>? Typed;

    /// <summary>Raised by Done (the key, or Menu): the window moves focus on to the results.</summary>
    public event EventHandler? Finished;

    /// <summary>Opens on the text already in the box, with the controller on the home row.</summary>
    public void Open(string text, int maxLength = 0)
    {
        MaxLength = maxLength > 0 ? maxLength : DefaultMaxLength;
        Text = text;
        IsShift = false;
        IsSymbols = false;
        Relabel();
        FocusOn(2, 0);
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    /// <summary>The box changed some other way (a physical keyboard); type on from there.</summary>
    public void Sync(string text) => Text = text;

    public TvKeyViewModel KeyAt(int row, int gridColumn) =>
        rows[row].First(k => gridColumn >= k.Column && gridColumn < k.Column + k.Span);

    /// <summary>D-pad: left and right wrap round the row; up and down keep the column and stop at the edges.</summary>
    public void Move(int dx, int dy)
    {
        if (Focused is not { } at)
        {
            FocusOn(0, 0);
            return;
        }

        if (dx != 0)
        {
            var row = rows[at.Row];
            var i = row.IndexOf(at);
            do
            {
                i = (i + dx + row.Count) % row.Count;
            }
            while (row[i].IsUnavailable && row[i] != at);

            column = row[i].Column;
            SetFocus(row[i]);
            return;
        }

        var r = Math.Clamp(at.Row + dy, 0, rows.Length - 1);
        if (r != at.Row)
        {
            var key = KeyAt(r, column);
            SetFocus(key.IsUnavailable ? rows[r].First(k => !k.IsUnavailable && k.Column > key.Column) : key);
        }
    }

    public void FocusOn(int row, int gridColumn)
    {
        column = gridColumn;
        SetFocus(KeyAt(row, gridColumn));
    }

    /// <summary>A on the focused key.</summary>
    public void Press() => Press(Focused);

    /// <summary>A key pressed with the controller, the mouse or touch.</summary>
    public void Press(TvKeyViewModel? key)
    {
        switch (key?.Kind)
        {
            case TvKeyKind.Character:
                Type(key.Label);
                if (IsShift)
                {
                    IsShift = false;
                    Relabel();
                }

                break;
            case TvKeyKind.Shift:
                ToggleShift();
                break;
            case TvKeyKind.Symbols:
                IsSymbols = !IsSymbols;
                IsShift = false;
                Relabel();
                break;
            case TvKeyKind.Space:
                Space();
                break;
            case TvKeyKind.Delete:
                Backspace();
                break;
            case TvKeyKind.Done:
                Finish();
                break;
        }
    }

    public void Backspace()
    {
        if (Text.Length > 0)
        {
            // Never leave half of a surrogate pair behind.
            var cut = Text.Length >= 2 && char.IsLowSurrogate(Text[^1]) && char.IsHighSurrogate(Text[^2]) ? 2 : 1;
            SetText(Text[..^cut]);
        }
    }

    /// <summary>A space, but not two in a row and not at the start, which a search would ignore anyway.</summary>
    public void Space()
    {
        if (Text.Length > 0 && Text[^1] != ' ')
        {
            Type(" ");
        }
    }

    public void ToggleShift()
    {
        if (!IsSymbols)
        {
            IsShift = !IsShift;
            Relabel();
        }
    }

    public void Finish()
    {
        IsOpen = false;
        Finished?.Invoke(this, EventArgs.Empty);
    }

    private void Type(string s)
    {
        if (Text.Length + s.Length <= MaxLength)
        {
            SetText(Text + s);
        }
    }

    private void SetText(string text)
    {
        Text = text;
        Typed?.Invoke(this, text);
    }

    private void SetFocus(TvKeyViewModel key)
    {
        if (Focused is { } old)
        {
            old.IsFocused = false;
        }

        key.IsFocused = true;
        Focused = key;
    }

    private void Relabel()
    {
        var source = IsSymbols ? SymbolRows : LetterRows;
        for (var r = 0; r < source.Length; r++)
        {
            for (var c = 0; c < Columns; c++)
            {
                var ch = source[r][c].ToString();
                var label = IsShift ? ch.ToUpperInvariant() : ch;
                rows[r][c].Label = label;
                rows[r][c].Name = label;
            }
        }

        foreach (var key in rows[^1])
        {
            (key.Label, key.Name, key.IsOn) = key.Kind switch
            {
                TvKeyKind.Shift => (Strings.ShiftCaps, Strings.Shift, IsShift && !IsSymbols),
                TvKeyKind.Symbols => (IsSymbols ? Strings.LettersKey : Strings.SymbolsKey, IsSymbols ? Strings.Letters : Strings.Symbols, false),
                TvKeyKind.Space => (Strings.SpaceCaps, Strings.Space, false),
                TvKeyKind.Delete => (Strings.DeleteCaps, Strings.Delete, false),
                _ => (Strings.DoneCaps, Strings.Done, false),
            };
            key.IsUnavailable = key.Kind == TvKeyKind.Shift && IsSymbols;
        }
    }
}
