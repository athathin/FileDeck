using System.Windows;
using System.Windows.Controls;
using FileDeck.Files;

namespace FileDeck;

// The shelf: things from several folders, gathered to be put somewhere together. And workspaces: tabs kept under a name.
internal sealed partial class MainWindow
{
    private readonly List<string> _shelf = [];

    public void ToShelf(IEnumerable<string> paths)
    {
        var before = _shelf.Count;
        foreach (var p in paths) if (!_shelf.Contains(p, StringComparer.OrdinalIgnoreCase)) _shelf.Add(p);
        if (_shelf.Count == before) return;
        FillSide();
        Say($"{Fmt.Items(_shelf.Count)} on the shelf. Go to a folder, then \"Copy here\" or \"Move here\" on the left.");
    }

    private void FillShelf()
    {
        if (_shelf.Count == 0) return;
        Head($"Shelf  ({_shelf.Count})");
        foreach (var p in _shelf.Take(8))
        {
            var b = SideButton(System.IO.Directory.Exists(p) ? G.Folder : G.File, Places.NameOf(p));
            b.ToolTip = p;
            b.Click += (_, _) => { if (Places.Parent(p) is { } folder) _tab.Active.Go(folder, p); };
            b.ContextMenu = new ContextMenu();
            b.ContextMenu.Items.Add(Ui.Item("Take it off the shelf", () => { _shelf.Remove(p); FillSide(); }, G.Close));
            _side.Children.Add(b);
        }
        if (_shelf.Count > 8) _side.Children.Add(Ui.Muted($"and {_shelf.Count - 8} more", 12, new Thickness(34, 2, 0, 4)));
        var row = new WrapPanel { Margin = new Thickness(6, 4, 0, 0) };
        void Add(string label, string tip, Action act)
        {
            var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 4, 4), Focusable = false, ToolTip = tip };
            b.Click += (_, _) => act();
            row.Children.Add(b);
        }
        Add("Copy here", "Copies all of it into the folder that is open", () => FromShelf(false));
        Add("Move here", "Moves all of it into the folder that is open", () => FromShelf(true));
        Add("Clear", "The files stay where they are", () => { _shelf.Clear(); FillSide(); });
        _side.Children.Add(row);
    }

    private void FromShelf(bool move)
    {
        if (!_tab.Active.HasFolder) { Say("Go to the folder they should be in first."); return; }
        _tab.Active.Transfer([.. _shelf], _tab.Active.Path, move, () => { _shelf.Clear(); FillSide(); });
    }

    // ---------- workspaces ----------

    private void SaveWorkspace()
    {
        var (w, panel, box) = (new Window(), new StackPanel { Width = 360 }, new TextBox { MaxLength = 40 });
        panel.Children.Add(Ui.Heading("Keep these tabs as a workspace"));
        panel.Children.Add(Ui.Label("Name"));
        panel.Children.Add(box);
        Ui.AutomationName(box, "Name");
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var keep = new Button { Content = "Keep", IsDefault = true, MinWidth = 84, Style = Ui.S("AccentButton"), Margin = new Thickness(8, 0, 0, 0) };
        keep.Click += (_, _) => { if (box.Text.Trim().Length > 0) w.DialogResult = true; };
        row.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 84 });
        row.Children.Add(keep);
        panel.Children.Add(row);
        Dialog.Card(w, this, "Workspace", panel);
        w.Loaded += (_, _) => box.Focus();
        if (w.ShowDialog() != true) return;
        var name = box.Text.Trim();
        Store.Update(s => s.Workspaces[name] = [.. _tabs.Select(t => new SavedTab(t.Left.Path, t.Right?.Path))]);
        Say($"Kept. Ctrl+Shift+P, \"{name}\" opens it again.");
    }

    /// <summary>Its tabs take the place of those that are open.</summary>
    internal void OpenWorkspace(string name)
    {
        if (!Store.Current.Workspaces.TryGetValue(name, out var tabs) || tabs.Count == 0) return;
        var old = _tabs.ToList();
        _tabs.Clear();
        foreach (var t in tabs) _tabs.Add(Make(t));
        Show(_tabs[0]);
        foreach (var t in old) t.Close();
    }

    private void ForgetWorkspace(string name)
    {
        Store.Update(s => s.Workspaces.Remove(name));
        Say($"\"{name}\" is forgotten. Its folders are untouched.");
    }
}
