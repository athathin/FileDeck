using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileDeck.Files;

namespace FileDeck;

/// <summary>Every command by its name, and the folders one goes to: type a few letters, Enter does it.</summary>
internal sealed class Palette : Window
{
    internal sealed record Item(string Name, string? Keys, string Glyph, Action Do);

    private readonly List<Item> _all;
    private readonly TextBox _box = new() { FontSize = 15, Padding = new Thickness(10, 8, 10, 8) };
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 8, 0, 0) };
    private List<Item> _now = [];
    private int _at;
    private Item? _chosen;

    public static void Ask(Window owner, List<Item> all)
    {
        var p = new Palette(owner, all);
        p.ShowDialog();
        p._chosen?.Do();
    }

    private Palette(Window owner, List<Item> all)
    {
        _all = all;
        var panel = new StackPanel { Width = 520 };
        panel.Children.Add(Ui.HintBox(_box, "What do you want to do?"));
        panel.Children.Add(_list);
        Dialog.Card(this, owner, "Commands", panel);
        _box.TextChanged += (_, _) => { _at = 0; Again(); };
        PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter) { if (_at < _now.Count) Pick(_now[_at]); }
            else if (e.Key is Key.Down or Key.Up && _now.Count > 0) { _at = (_at + (e.Key == Key.Down ? 1 : _now.Count - 1)) % _now.Count; Draw(); }
            else e.Handled = false;
        };
        Loaded += (_, _) => _box.Focus();
        Again();
    }

    private void Pick(Item i) { _chosen = i; Close(); }

    /// <summary>All words in the name; what begins with them comes first.</summary>
    internal static List<Item> Fitting(List<Item> all, string text, int most)
    {
        var words = Query.Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return [.. all.Select(i => (Item: i, Name: Query.Fold(i.Name))).Where(x => words.All(w => x.Name.Contains(w, StringComparison.Ordinal)))
            .OrderBy(x => words.Length == 0 ? 0 : x.Name.StartsWith(words[0], StringComparison.Ordinal) ? 0 : x.Name.Contains(" " + words[0], StringComparison.Ordinal) ? 1 : 2).Select(x => x.Item).Take(most)];
    }

    private void Again() { _now = Fitting(_all, _box.Text, 11); Draw(); }

    private void Draw()
    {
        _list.Children.Clear();
        if (_now.Count == 0) _list.Children.Add(Ui.Muted("There is no command like that.", 13, new Thickness(10, 6, 0, 6)));
        for (var i = 0; i < _now.Count; i++)
        {
            var x = _now[i];
            var row = new DockPanel();
            if (x.Keys is not null) { var k = Ui.Muted(x.Keys, 12); DockPanel.SetDock(k, Dock.Right); row.Children.Add(k); }
            var icon = Ui.Glyph(x.Glyph, 14);
            (icon.Width, icon.Margin) = (18, new Thickness(0, 0, 10, 0));
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = x.Name, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
            var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 1), Focusable = false };
            if (i != _at) b.Background = System.Windows.Media.Brushes.Transparent;
            Ui.AutomationName(b, x.Name);
            b.Click += (_, _) => Pick(x);
            _list.Children.Add(b);
        }
    }
}
