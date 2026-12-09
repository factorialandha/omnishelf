using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;

using Omnishelf.App.Resources;
using Omnishelf.App.ViewModels;

namespace Omnishelf.App.Views;

/// <summary>
/// TV mode's on-screen keyboard, docked above the hint bar: the keys of a <see cref="TvKeyboardViewModel"/>
/// on a 10-column grid. The controller moves a highlight rather than keyboard focus, so focus (and a physical
/// keyboard) stays in the text box being edited; the keys can't take focus, but a mouse or touch can press them.
/// </summary>
public sealed class TvKeyboard : Border
{
    private readonly Grid grid = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private TvKeyboardViewModel? keyboard;

    public TvKeyboard()
    {
        Classes.Add("tv-keyboard");
        AutomationProperties.SetName(this, Strings.OnScreenKeyboard);
        Child = grid;
    }

    /// <summary>The buttons, in the order of <see cref="TvKeyboardViewModel.Keys"/> (for tests).</summary>
    internal IReadOnlyList<Button> KeyButtons => [.. grid.Children.OfType<Button>()];

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is TvKeyboardViewModel kb && !ReferenceEquals(kb, keyboard))
        {
            keyboard = kb;
            Build(kb);
        }
    }

    private void Build(TvKeyboardViewModel kb)
    {
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var c = 0; c < TvKeyboardViewModel.Columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        }

        for (var r = 0; r < kb.RowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        foreach (var key in kb.Keys)
        {
            grid.Children.Add(KeyButton(kb, key));
        }
    }

    private static Button KeyButton(TvKeyboardViewModel kb, TvKeyViewModel key)
    {
        var button = new Button
        {
            DataContext = key,
            Focusable = false,
            IsTabStop = false,
            Content = KeyContent(key),
        };
        button.Classes.Add("tv-key");
        if (key.Kind != TvKeyKind.Character)
        {
            button.Classes.Add("wide");
        }

        if (key.Kind == TvKeyKind.Done)
        {
            button.Classes.Add("done");
        }

        Grid.SetRow(button, key.Row);
        Grid.SetColumn(button, key.Column);
        Grid.SetColumnSpan(button, key.Span);
        button.Bind(AutomationProperties.NameProperty, new Binding(nameof(TvKeyViewModel.Name)));
        button.Click += (_, _) => kb.Press(key);

        void Update()
        {
            button.Classes.Set("focused", key.IsFocused);
            button.Classes.Set("on", key.IsOn);
            button.Classes.Set("unavailable", key.IsUnavailable);
        }

        key.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TvKeyViewModel.IsFocused) or nameof(TvKeyViewModel.IsOn) or nameof(TvKeyViewModel.IsUnavailable))
            {
                Update();
            }
        };
        Update();
        return button;
    }

    /// <summary>The label; Shift, Space and Delete also show the controller button that does the same.</summary>
    private static Control KeyContent(TvKeyViewModel key)
    {
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        label.Bind(TextBlock.TextProperty, new Binding(nameof(TvKeyViewModel.Label)));
        var shortcut = key.Kind switch
        {
            TvKeyKind.Shift => (Strings.LT, "pad-key"),
            TvKeyKind.Space => (Strings.Y, "pad-btn"),
            TvKeyKind.Delete => (Strings.X, "pad-btn"),
            _ => default((string Text, string Class)?),
        };
        if (shortcut is not { } s)
        {
            return label;
        }

        var hint = new Border { Child = new TextBlock { Text = s.Text }, VerticalAlignment = VerticalAlignment.Center };
        hint.Classes.Add(s.Class);
        hint.Classes.Add("key-hint");
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { hint, label },
        };
    }
}
