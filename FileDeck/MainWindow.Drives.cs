using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

// Taking out sticks, copies that can go on, and the colours on the left.
internal sealed partial class MainWindow
{
    /// <summary>A round arrow beside a stick's name.</summary>
    private Grid WithEject(Button place, Places.Disk d)
    {
        var g = new Grid();
        g.Children.Add(place);
        var b = Ui.IconButton(G.Eject, "Eject " + d.Name, () => Eject(d), 13, "Eject: makes sure everything is written, then it can be taken out");
        (b.Width, b.Height, b.HorizontalAlignment, b.Margin) = (28, 26, HorizontalAlignment.Right, new Thickness(0, 0, 4, 0));
        g.Children.Add(b);
        return g;
    }

    public async void Eject(Places.Disk d)
    {
        if (Working(d)) return;
        Leave(d);
        Say($"Ejecting {d.Name}…");
        // Windows' own way, with its own words when something still uses it
        await Com.Apart(() =>
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            shell.Namespace(17).ParseName(d.Path).InvokeVerb("Eject");
            for (var i = 0; i < 24 && (i < 8 || Directory.Exists(d.Path)); i++) Thread.Sleep(250);   // (it works on after the call, on this thread)
            return 0;
        });
        Say(await Task.Run(() => Directory.Exists(d.Path)) ? $"{d.Name} is still in use by some program. Close what is open from it and try again." : $"{d.Name} can be taken out now.");
        DrivesChanged();
    }

    /// <summary>What can be done with a drive itself.</summary>
    public IEnumerable<MenuItem> DriveItems(Places.Disk d)
    {
        if (d.Kind == DriveType.Removable) yield return Ui.Item("Eject", () => Eject(d), G.Eject);
        if (d.Kind == DriveType.Network) yield return Ui.Item("Take the letter away", () => DisconnectDrive(d), G.Close);
        if (Disks.CanFormat(d.Path, d.Kind)) yield return Ui.Item("Format…", () => Format(d), G.Delete);
    }

    private IntPtr Handle => new System.Windows.Interop.WindowInteropHelper(this).Handle;

    /// <summary>Nobody may be looking into it, in any window.</summary>
    private static void Leave(Places.Disk d)
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>())
            foreach (var p in w.All()) if (p.Path.StartsWith(d.Path, StringComparison.OrdinalIgnoreCase)) p.Go(Pane.Home);
    }

    private bool Working(Places.Disk d)
    {
        if (!Job.Now.Exists(j => j.Uses(d.Path[0]))) return false;
        Dialog.Tell(this, "Not yet", $"Files on {d.Name} are still being copied, checked or deleted. The panel at the bottom right shows how long it takes.");
        return true;
    }

    public async void ConnectDrive(string? folder = null)
    {
        if (!await Disks.Connect(Handle, folder)) return;
        DrivesChanged();
        Say("The network folder is among the drives now");
    }

    private async void DisconnectDrive(Places.Disk d)
    {
        if (Working(d)) return;
        Leave(d);
        var r = await Disks.Disconnect(d.Path, false);
        if (Disks.InUse(r) && Dialog.Confirm(this, $"Files on {d.Name} are open", "What isn't saved there would be lost.", "Take it away")) r = await Disks.Disconnect(d.Path, true);
        if (r == 0) Say($"{d.Name} is gone. The files on the network are untouched."); else if (!Disks.InUse(r)) Dialog.Tell(this, "It couldn't be taken away", new System.ComponentModel.Win32Exception(r).Message);
        DrivesChanged();
    }

    /// <summary>Windows' own window does it, and asks once more before anything is deleted.</summary>
    private async void Format(Places.Disk d)
    {
        if (Working(d)) return;
        Leave(d);
        await Disks.Format(Handle, d.Path);
        DrivesChanged();
    }

    // ---------- going on with copies ----------

    public async void GoOn(Unfinished.Note n)
    {
        var there = n.Paths.Where(Ops.Exists).ToList();
        var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var r = await (n.Move ? Ops.Move(h, there, n.Folder, resume: true) : Ops.Copy(h, there, n.Folder, resume: true));
        foreach (var p in All()) if (Ops.Same(p.Path, n.Folder) || p.Path.StartsWith(n.Folder, StringComparison.OrdinalIgnoreCase)) p.Refresh();
        Tell(r, n.Move, n.Folder);
    }

    /// <summary>What came of a copy, in words.</summary>
    public void Tell(Outcome r, bool move, string to)
    {
        var (o, name) = (r.Report, Places.NameOf(to));
        if (o.Bad.Count > 0)
        {
            Dialog.Tell(this, o.Bad.Count == 1 ? "One file didn't arrive intact" : $"{o.Bad.Count:N0} files didn't arrive intact",
                $"They were read back from {to[..Math.Min(2, to.Length)]} and weren't the same as the originals, also at the second try. The bad copies are deleted and the originals are untouched. The drive may be failing.\n\n{string.Join('\n', o.Bad.Take(8))}{(o.Bad.Count > 8 ? "\n…" : "")}");
            return;
        }
        if (o.Lost is { } drive) { Say($"{drive} is gone. When it's back, the panel at the bottom right goes on where it stopped."); return; }
        var words = new List<string>();
        if (r.Steps.Count > 0) words.Add($"{(move ? "Moved" : "Copied")} {Fmt.Items(r.Steps.Count)} to {name}");
        else if (o.Copied > 0) words.Add($"{(move ? "Moved" : "Copied")} the missing {Files(o.Copied)} to {name}");
        if (o.Skipped > 0) words.Add(o.Copied == 0 && r.Steps.Count == 0 ? $"All {Files(o.Skipped)} were there already" : $"{Files(o.Skipped)} were there already");
        if (o.Checked > 0) words.Add($"{Files(o.Checked)} checked, all the same");
        if (words.Count == 0) return;
        if (!r.Done) words.Insert(0, $"Not all of it was {(move ? "moved" : "copied")}");
        Say(string.Join(".  ", words), undo: r.Steps.Count > 0);
        static string Files(long n) => n == 1 ? "1 file" : $"{n:N0} files";
    }

    // ---------- colours ----------

    private void FillTags(string at)
    {
        var used = Tags.Used;
        if (used == 0) return;
        Head("Colours");
        foreach (var (i, (name, _)) in Tags.All.Index())
        {
            if ((used & 1 << i) == 0) continue;
            var (bit, page) = (1 << i, Tags.Page + name);
            var b = Place(G.Tag, name, page, at);
            // its own colour in place of the sign
            var row = (DockPanel)b.Content;
            row.Children.RemoveAt(0);
            row.Children.Insert(0, new Image { Source = Tags.Dots(bit), Width = 11, Margin = new Thickness(2, 0, 11, 0) });
            b.AllowDrop = true;
            b.DragOver += (_, e) => { e.Handled = true; e.Effects = Clips.PathsOf(e.Data) is { Length: > 0 } all && !all.Any(Far.Is) ? DragDropEffects.Link : DragDropEffects.None; };
            b.Drop += (_, e) => { e.Handled = true; e.Effects = DragDropEffects.None; if (Clips.PathsOf(e.Data) is { } all && !all.Any(Far.Is)) Tags.Set(all, bit, true); };
            _side.Children.Add(b);
        }
    }

    private void OnTags() => Dispatcher.BeginInvoke(() => { FillSide(); foreach (var p in All()) p.TagsChanged(); });
}
