using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileDeck.Files;

namespace FileDeck;

/// <summary>New names for several things at once, shown before anything happens.</summary>
internal sealed class RenameWindow : Window
{
    private readonly List<(string Name, bool Folder)> _old;
    private readonly List<string> _paths;
    private List<string> _now = [];

    /// <summary>Null when it was called off.</summary>
    public static IReadOnlyList<(string Path, string Name)>? Ask(Window owner, List<Entry> all)
    {
        var w = new RenameWindow(owner, all);
        return w.ShowDialog() == true ? [.. w._paths.Zip(w._now)] : null;
    }

    private RenameWindow(Window owner, List<Entry> all)
    {
        _old = [.. all.Select(e => (e.Name, e.Folder))];
        _paths = [.. all.Select(e => e.Path)];
        var panel = new StackPanel { Width = 520 };
        panel.Children.Add(Ui.Heading($"Rename {all.Count:N0} items"));

        var number = new StackPanel();
        var pattern = new TextBox { Text = Path.GetFileNameWithoutExtension(all[0].Name) };
        var from = new TextBox { Text = "1", Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        Ui.AutomationName(pattern, "New name");
        Ui.AutomationName(from, "First number");
        number.Children.Add(Ui.Label("New name (# stands for the number, ## for two digits)", 6));
        number.Children.Add(pattern);
        number.Children.Add(Ui.Label("First number"));
        number.Children.Add(from);

        var replace = new StackPanel { Visibility = Visibility.Collapsed };
        TextBox find = new(), with = new();
        Ui.AutomationName(find, "Find");
        Ui.AutomationName(with, "Put instead");
        replace.Children.Add(Ui.Label("Find in the names", 6));
        replace.Children.Add(find);
        replace.Children.Add(Ui.Label("Put this instead (empty: take it out)"));
        replace.Children.Add(with);

        var list = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
        list.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var problem = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        problem.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        var go = new Button { Content = "Rename", MinWidth = 96, IsDefault = true, Style = Ui.S("AccentButton"), Margin = new Thickness(8, 0, 0, 0) };

        void Again()
        {
            _now = number.Visibility == Visibility.Visible
                ? Renames.Numbered(_old, pattern.Text, int.TryParse(from.Text, out var n) ? n : 1)
                : Renames.Replaced(_old, find.Text, with.Text);
            var lines = _old.Zip(_now).Take(7).Select(p => $"{p.First.Name}   →   {p.Second}");
            list.Text = string.Join('\n', lines) + (_old.Count > 7 ? $"\n… and {_old.Count - 7:N0} more" : "");
            // things from several folders (found by a search) are looked at folder by folder
            problem.Text = _paths.Select((p, i) => (Dir: Path.GetDirectoryName(p)!, i)).GroupBy(x => x.Dir, StringComparer.OrdinalIgnoreCase)
                .Select(g => Renames.Problem([.. g.Select(x => _old[x.i].Name)], [.. g.Select(x => _now[x.i])], name => Shell.Ops.Exists(Path.Combine(g.Key, name))))
                .FirstOrDefault(p => p is not null) ?? "";
            go.IsEnabled = problem.Text.Length == 0 && _old.Zip(_now).Any(p => p.First.Name != p.Second);
        }
        foreach (var b in new[] { pattern, from, find, with }) b.TextChanged += (_, _) => Again();
        var kind = Ui.Choices("rename", ["Number them", "Replace text"], 0, i =>
        {
            number.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
            replace.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
            Again();
            (i == 0 ? pattern : find).Focus();
        });
        kind.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(kind);
        panel.Children.Add(number);
        panel.Children.Add(replace);
        panel.Children.Add(Ui.Label("What becomes of them", 16));
        panel.Children.Add(list);
        panel.Children.Add(problem);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        row.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 84 });
        go.Click += (_, _) => DialogResult = true;
        row.Children.Add(go);
        panel.Children.Add(row);
        Dialog.Card(this, owner, "Rename", panel);
        Again();
        Loaded += (_, _) => { pattern.Focus(); pattern.SelectAll(); };
    }
}
