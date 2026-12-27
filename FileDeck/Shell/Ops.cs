using System.IO;
using System.Runtime.InteropServices;

namespace FileDeck.Shell;

internal enum Did { Moved, Made, Recycled }

/// <summary>One thing that was done: where it was, and where it is now.</summary>
internal readonly record struct Step(Did Did, string From, string To);

/// <summary>What came of it: what is there now, whether all of it was done, and what can be undone.</summary>
internal sealed record Outcome(bool Done, IReadOnlyList<Step> Steps)
{
    /// <summary>For copies: what else there is to say about them.</summary>
    public Report Report { get; init; } = new();
    /// <summary>What to select afterwards.</summary>
    public IEnumerable<string> There => Steps.Where(s => s.Did != Did.Recycled).Select(s => s.To);
}

/// <summary>
/// Copying, moving, renaming and deleting, all through Windows' own IFileOperation: its progress window, its questions about
/// files with the same name, and its request for administrator rights. What was done is written down for Undo.
/// </summary>
internal static class Ops
{
    private const uint Undoable = 0x40, NoConfirm = 0x10, NoMkDirQuestion = 0x200, RenameOnCollision = 0x8, WarnBeforeNuke = 0x4000,
        Silent = 0x4, NoErrors = 0x400, AskForRights = 0x40000, RecycleOnDelete = 0x80000;

    /// <summary>For the tests: no window of any kind.</summary>
    internal static bool Quiet;

    private sealed record Deed(string What, IReadOnlyList<Step> Steps, Func<IntPtr, Task<Outcome>>? Again);
    private static readonly List<Deed> Past = [], Undone = [];
    // back and forth quickly: the one has to be through before the other begins
    private static readonly SemaphoreSlim Turn = new(1);

    public static string? NextUndo { get { lock (Past) return Past.Count > 0 ? Past[^1].What : null; } }
    public static string? NextRedo { get { lock (Past) return Undone.Count > 0 ? Undone[^1].What : null; } }

    [ThreadStatic] private static bool _redoing;

    private static void Remember(string what, IReadOnlyList<Step> steps, Func<IntPtr, Task<Outcome>>? again, bool redoing)
    {
        if (steps.Count == 0) return;
        lock (Past)
        {
            // something new was done: what was undone before belongs to another course of things
            if (!redoing) Undone.Clear();
            Past.Add(new(what, steps, again));
            if (Past.Count > 50) Past.RemoveAt(0);
        }
    }

    private static async Task<Outcome> Run(string? what, Func<List<Step>, bool> work, Func<IntPtr, Task<Outcome>>? again = null)
    {
        var redoing = _redoing;
        var steps = new List<Step>();
        bool done;
        try { done = await Com.Apart(() => work(steps)); }
        catch (Exception e) { Log.Write(e, what ?? "Undo"); done = false; }
        // colours go where their files go
        Files.Tags.Moved(steps.Where(s => s.Did != Did.Made).Select(s => (s.From, s.To)));
        if (what is not null) Remember(what, steps, again, redoing);
        return new(done, steps);
    }

    /// <summary>One batch, on a thread of the shell's kind. <paramref name="add"/> says what is to be done.</summary>
    private static bool Batch(IntPtr owner, uint flags, List<Step> steps, Action<IFileOperation> add)
    {
        var op = (IFileOperation)new FileOperation();
        try
        {
            op.SetOperationFlags(flags | AskForRights | (Quiet ? Silent | NoErrors | NoConfirm : 0));
            if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
            var cookie = op.Advise(new Sink(steps));
            add(op);
            var result = op.PerformOperations();
            op.Unadvise(cookie);
            return result >= 0 && !op.GetAnyOperationsAborted();
        }
        finally { Marshal.FinalReleaseComObject(op); }
    }

    // the same through Windows' engine alone: only for measuring
    internal static bool ShellCopy(IReadOnlyList<string> paths, string folder) => Batch(0, NoMkDirQuestion, [], op => { foreach (var p in paths) op.CopyItem(Com.Item<IShellItem>(p), Com.Item<IShellItem>(folder), null, null); });
    internal static bool ShellMove(IReadOnlyList<string> paths, string folder) => Batch(0, NoMkDirQuestion, [], op => { foreach (var p in paths) op.MoveItem(Com.Item<IShellItem>(p), Com.Item<IShellItem>(folder), null, null); });
    internal static bool ShellDelete(IReadOnlyList<string> paths) => Batch(0, NoConfirm, [], op => { foreach (var p in paths) op.DeleteItem(Com.Item<IShellItem>(p), null); });

    /// <summary>Between which drives, for how long it takes.</summary>
    private static string Way(string what, string from, string to) => $"{what} {char.ToUpperInvariant(from[0])}{char.ToUpperInvariant(to[0])}";

    private static string Name(IReadOnlyList<string> paths) => paths.Count == 1 ? $"\"{Path.GetFileName(paths[0].TrimEnd('\\'))}\"" : $"{paths.Count} items";

    /// <summary>For the rest that needs questions, rights or patience. Several folders can be the goal.</summary>
    private static bool Rest(IntPtr owner, uint flags, List<Step> steps, List<Fast.Left> left, bool move)
    {
        left = [.. left.Where(l => !(move && Same(Path.GetDirectoryName(l.From), l.Folder)))];
        // (what is gone can't be done, and that is no success)
        var gone = left.RemoveAll(l => !There(l.From)) > 0;
        return left.Count == 0 ? !gone : Batch(owner, Undoable | NoMkDirQuestion | flags, steps, op =>
        {
            foreach (var g in left.GroupBy(l => l.Folder))
            {
                var to = Com.Item<IShellItem>(g.Key);
                foreach (var l in g) if (move) op.MoveItem(Com.Item<IShellItem>(l.From), to, null, null); else op.CopyItem(Com.Item<IShellItem>(l.From), to, null, null);
            }
        }) && !gone;
    }

    /// <summary>Whether what goes there is read back afterwards.</summary>
    private static Report Reported(string folder) => new() { Check = Store.Current.CheckCopies == Checking.Always || Store.Current.CheckCopies == Checking.Sticks && !folder.StartsWith(':') && Files.Places.KindOf(folder) == DriveType.Removable };

    /// <summary>In its own folder a copy gets another name; elsewhere Windows asks when the name is taken. With <paramref name="resume"/>
    /// what is there already, the same, is left alone.</summary>
    public static async Task<Outcome> Copy(IntPtr owner, IReadOnlyList<string> paths, string folder, bool remember = true, bool resume = false)
    {
        var report = Reported(folder);
        return await Run(remember ? "Copy " + Name(paths) : null, steps =>
        {
            var inside = paths.Where(Files.Arc.Is).ToList();
            if (inside.Count > 0 && !TakeOut(owner, inside, folder, steps)) return false;
            var plain = paths.Except(inside).ToList();
            if (plain.Count == 0) return true;
            var job = new Job($"Copying {Name(plain)} to {Files.Places.NameOf(folder)}", Way("copy", plain[0], folder));
            var beside = plain.All(p => Same(Path.GetDirectoryName(p), folder));
            var left = beside ? [.. plain.Select(p => new Fast.Left(p, folder))] : Fast.Copy(job, plain, folder, steps, resume: resume, report: report);
            return !job.Stopped && Rest(owner, beside ? RenameOnCollision : 0, steps, left, false) && report.Bad.Count == 0;
        }, o => Copy(o, paths, folder)) with { Report = report };
    }

    public static async Task<Outcome> Move(IntPtr owner, IReadOnlyList<string> paths, string folder, bool resume = false)
    {
        var report = Reported(folder);
        return await Run("Move " + Name(paths), steps =>
        {
            var job = new Job($"Moving {Name(paths)} to {Files.Places.NameOf(folder)}", Way(Fast.SameDisk(paths[0], folder) ? "move" : "copy", paths[0], folder));
            List<string> mine = [.. paths.Where(p => !Same(Path.GetDirectoryName(p), folder))];
            var left = resume ? Fast.Copy(job, mine, folder, steps, move: true, resume: true, report: report) : Fast.Move(job, mine, folder, steps, report);
            if (job.Stopped) return false;
            // of a folder that is already there in part, the rest is copied: its originals stay until all of it is safe
            var inside = left.Where(l => !Same(l.Folder, folder)).ToList();
            return Rest(owner, 0, steps, inside, false) & Rest(owner, 0, steps, [.. left.Except(inside)], true) & inside.Count == 0 & report.Bad.Count == 0;
        }, o => Move(o, paths, folder)) with { Report = report };
    }

    /// <summary>Out of archives into a folder. When a name is taken Windows asks, as it does for copies.</summary>
    private static bool TakeOut(IntPtr owner, List<string> paths, string folder, List<Step> steps)
    {
        var job = new Job($"Taking {(paths.Count == 1 ? $"\"{Files.Arc.NameOf(paths[0])}\"" : $"{paths.Count} items")} out of \"{Path.GetFileName(Files.Arc.FileOf(paths[0]))}\"", Way("extract", paths[0], folder));
        // (a phone or another PC gets them from here)
        var near = Files.Far.Is(folder) || folder.StartsWith(@"\\") ? Directory.CreateDirectory(Files.Arc.Temp).FullName : folder;
        var (room, all) = Files.Arc.Extract(job, paths, near);
        try
        {
            if (job.Stopped) return false;
            var asked = new List<Fast.Left>();
            foreach (var (from, there) in all)
            {
                var to = Path.Combine(folder, Path.GetFileName(there));
                if (near == folder && !Exists(to) && Fast.Put(there, to)) steps.Add(new(Did.Made, from, to)); else asked.Add(new(there, folder));
            }
            var late = new List<Step>();
            var ok = Rest(owner, 0, late, asked, near == folder);
            steps.AddRange(late.Select(s => new Step(Did.Made, "", s.To)));
            return ok;
        }
        finally { Files.Arc.Remove(room); }
    }

    /// <summary>To the Recycle Bin; Windows asks before deleting anything for good that doesn't fit into it.</summary>
    public static Task<Outcome> Delete(IntPtr owner, IReadOnlyList<string> paths, bool forGood) => Run(forGood ? null : "Delete " + Name(paths), steps =>
    {
        var job = new Job("Deleting " + Name(paths), Way(forGood ? "delete" : "bin", paths[0], paths[0]));
        var gone = !paths.All(There);
        var left = forGood ? Fast.Delete(job, paths) : Fast.Bin(job, paths, steps);
        if (job.Stopped) return false;
        left = [.. left.Where(There)];
        return left.Count == 0 ? !gone : Batch(owner, NoConfirm | (forGood ? 0 : Undoable | RecycleOnDelete | WarnBeforeNuke), steps, op =>
        {
            foreach (var p in left) op.DeleteItem(Com.Item<IShellItem>(p), null);
        }) && !gone;
    }, forGood ? null : o => Delete(o, paths, false));

    public sealed record Synced(Report Report, List<string> Failed, int Changed, int Deleted);

    /// <summary>
    /// Makes two folders alike, as far as was asked for. What isn't any more what it was when they were compared is left alone.
    /// There is no undo for it: what was replaced or deleted on a disk of this PC lies in the Recycle Bin.
    /// </summary>
    public static async Task<Synced> Sync(string left, string right, List<Files.Compare.Difference> toRight, List<Files.Compare.Difference> toLeft, List<Files.Compare.Difference> gone, List<string> makeLeft, List<string> makeRight, List<string> away)
    {
        var report = new Report { Check = Reported(left).Check || Reported(right).Check };
        var (failed, changed, deleted) = (new List<string>(), 0, 0);
        await Run(null, steps =>
        {
            static bool As(string root, string below, Files.Compare.Side? was) => new FileInfo(Path.Combine(root, below)) is var i && (was is { } w ? i.Exists && i.Length == w.Size && i.LastWriteTimeUtc == w.Modified : !i.Exists);
            bool Still(Files.Compare.Difference d) { if (As(left, d.Below, d.Left) && As(right, d.Below, d.Right)) return true; changed++; return false; }
            bool Copy(string from, string to, List<Files.Compare.Difference> all, Func<Files.Compare.Difference, Files.Compare.Side> side)
            {
                var still = all.Where(Still).ToList();
                if (still.Count == 0) return true;
                var job = new Job($"Copying {(still.Count == 1 ? "1 file" : $"{still.Count:N0} files")} to {Files.Places.NameOf(to)}", Way("copy", from, to));
                failed.AddRange(Fast.Replace(job, still.ConvertAll(d => (Path.Combine(from, d.Below), Path.Combine(to, d.Below), side(d).Size, side(d).Modified)), report));
                return !job.Stopped;
            }
            void Make(string root, List<string> all) { foreach (var f in all) try { Directory.CreateDirectory(Path.Combine(root, f)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add(Path.Combine(root, f)); } }
            Make(right, makeRight);
            Make(left, makeLeft);
            if (!Copy(left, right, toRight, d => d.Left!.Value) || !Copy(right, left, toLeft, d => d.Right!.Value)) return false;
            var old = gone.Where(Still).Select(d => Path.Combine(right, d.Below)).ToList();
            if (old.Count > 0)
            {
                var forGood = !Fast.Fixed(right[..2]);
                var job = new Job("Deleting " + Name(old), Way(forGood ? "delete" : "bin", right, right));
                _ = forGood ? Fast.Delete(job, old) : Fast.Bin(job, old, steps);
                var still = old.Where(Exists).ToList();
                deleted = old.Count - still.Count;
                if (job.Stopped) return false;
                failed.AddRange(still);
            }
            // the deepest first; one with something in it stays
            foreach (var f in away.OrderByDescending(f => f.Length)) try { Directory.Delete(Path.Combine(right, f)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return true;
        });
        return new(report, failed, changed, deleted);
    }

    public static Task<Outcome> Rename(IntPtr owner, IReadOnlyList<(string Path, string Name)> all) => Run("Rename " + Name([.. all.Select(a => a.Path)]), steps =>
    {
        var now = all.Where(a => Path.GetFileName(a.Path) != a.Name).ToList();
        if (now.Count == 0) return true;
        // a new name that one of the others still has: all of them step aside first
        var taken = new HashSet<string>(now.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
        if (now.Count > 1 && now.Any(a => taken.Contains(Beside(a.Path, a.Name))))
        {
            var aside = now.Select((a, i) => (a.Path, Name: $"~filedeck-{Environment.ProcessId}-{i}")).ToList();
            if (!Batch(owner, Undoable, steps, op => { foreach (var a in aside) op.RenameItem(Com.Item<IShellItem>(a.Path), a.Name, null); })
                || steps.Count != aside.Count)
            {
                Back(owner, steps);
                steps.Clear();
                return false;
            }
            now = [.. now.Zip(aside, (a, s) => (Beside(a.Path, s.Name), a.Name))];
        }
        return Batch(owner, Undoable, steps, op => { foreach (var a in now) op.RenameItem(Com.Item<IShellItem>(a.Path), a.Name, null); });
    }, o => Rename(o, all));

    private static string Beside(string path, string name) => Path.Combine(Path.GetDirectoryName(path)!, name);

    /// <summary>An empty folder or file; when the name is taken it gets a number.</summary>
    public static Task<Outcome> New(IntPtr owner, string folder, string name, bool isFolder) => Run($"New \"{name}\"", steps =>
        Batch(owner, Undoable | RenameOnCollision, steps, op => op.NewItem(Com.Item<IShellItem>(folder), isFolder ? 0x10u : 0x80u, name, null, null)), o => New(o, folder, name, isFolder));

    /// <summary>For what FileDeck makes itself (a shortcut, a file out of the clipboard): it can be undone like the rest.</summary>
    public static Task<Outcome> Make(string what, Func<IEnumerable<string>> make) => Run(what, steps => { foreach (var p in make()) steps.Add(new(Did.Made, "", p)); return true; });

    /// <summary>Out of the bin, back to where each thing was. Where its name is taken by now it gets another one.</summary>
    public static Task<Outcome> Restore(IReadOnlyList<(string Thing, string Was)> all) => Run(null, steps =>
    {
        foreach (var (thing, was) in all)
            try
            {
                var folder = Path.GetDirectoryName(was)!;
                Directory.CreateDirectory(folder);
                var to = Fresh.Free(folder, Path.GetFileName(was));
                if (!Fast.Put(thing, to)) continue;
                steps.Add(new(Did.Moved, thing, to));
                File.Delete(Files.Far.NoteOf(thing));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Fast.BinChanged();
        return steps.Count == all.Count;
    });

    /// <summary>A new folder beside them, with all of them in it: one step to undo.</summary>
    public static Task<Outcome> Gather(IntPtr owner, IReadOnlyList<string> paths, string folder) => Run($"Move {Name(paths)} to a new folder", steps =>
    {
        Directory.CreateDirectory(folder);
        steps.Add(new(Did.Made, "", folder));
        return Rest(owner, 0, steps, Fast.Move(new("Moving " + Name(paths)), paths, folder, steps), true);
    }, o => Gather(o, paths, folder));

    /// <summary>Takes the last thing back. Null when there was nothing to undo.</summary>
    public static async Task<Outcome?> Undo(IntPtr owner)
    {
        await Turn.WaitAsync();
        try { return await UndoLast(owner); }
        finally { Turn.Release(); }
    }

    private static async Task<Outcome?> UndoLast(IntPtr owner)
    {
        Deed last;
        lock (Past)
        {
            if (Past.Count == 0) return null;
            last = Past[^1];
            Past.RemoveAt(Past.Count - 1);
            if (last.Again is not null) Undone.Add(last);
        }
        var bad = false;
        var r = await Run(null, _ => !(bad = !Back(owner, last.Steps)));
        Files.Tags.Moved(last.Steps.Where(s => s.Did != Did.Made && !Exists(s.To)).Reverse().Select(s => (s.To, s.From)));
        // where things were before
        return new(!bad && r.Done, [.. last.Steps.Where(s => s.Did != Did.Made).Select(s => new Step(Did.Moved, s.To, s.From))]);
    }

    /// <summary>Does again what was undone last. Null when there is nothing like that.</summary>
    public static async Task<Outcome?> Redo(IntPtr owner)
    {
        await Turn.WaitAsync();
        try { return RedoLast(owner) is { } work ? await work : null; }
        finally { Turn.Release(); }
    }

    private static Task<Outcome>? RedoLast(IntPtr owner)
    {
        Deed last;
        lock (Past)
        {
            if (Undone.Count == 0) return null;
            last = Undone[^1];
            Undone.RemoveAt(Undone.Count - 1);
        }
        _redoing = true;
        try { return last.Again!(owner); }
        finally { _redoing = false; }
    }

    /// <summary>The last step first: names that were exchanged go back the way they came.</summary>
    private static bool Back(IntPtr owner, IReadOnlyList<Step> steps)
    {
        var ok = true;
        // in rounds: within one batch every source has to be there from the start
        var rest = steps.Where(s => s.Did != Did.Made).Reverse().ToList();
        while (rest.Count > 0)
        {
            var round = new List<Step>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in rest)
            {
                if (used.Contains(s.To) || used.Contains(s.From)) break;
                used.Add(s.From);
                used.Add(s.To);
                round.Add(s);
            }
            rest.RemoveRange(0, round.Count);
            var there = round.Where(s => Exists(s.To)).ToList();
            ok &= there.Count == round.Count;
            if (there.Count == 0) continue;
            foreach (var d in there.Select(s => Path.GetDirectoryName(s.From)!).Distinct(StringComparer.OrdinalIgnoreCase)) Directory.CreateDirectory(d);
            var done = there;
            there = [.. there.Where(s => Exists(s.From) || !Fast.Put(s.To, s.From))];
            if (there.Count > 0) ok &= Batch(owner, Undoable | NoMkDirQuestion, [], op =>
            {
                foreach (var s in there) op.MoveItem(Com.Item<IShellItem>(s.To), Com.Item<IShellItem>(Path.GetDirectoryName(s.From)!), Path.GetFileName(s.From), null);
            });
            // the bin's note about where it came from is of no use any more
            foreach (var s in done.Where(s => s.Did == Did.Recycled && !Exists(s.To)))
                try { File.Delete(Beside(s.To, "$I" + Path.GetFileName(s.To)[2..])); } catch { }
        }
        // what was made goes last: things may have been put into it
        var made = steps.Where(s => s.Did == Did.Made && Exists(s.To)).Select(s => s.To).ToList();
        if (made.Count > 0 && Fast.Bin(new("Undoing"), made, []) is { Count: > 0 } left)
            ok &= Batch(owner, NoConfirm | Undoable | RecycleOnDelete | WarnBeforeNuke, [], op => { foreach (var p in left) op.DeleteItem(Com.Item<IShellItem>(p), null); });
        return ok;
    }

    /// <summary>Also what is on a phone: that only shows when it's fetched.</summary>
    private static bool There(string path) => Files.Far.Shell(path) || Files.Arc.Is(path) || Exists(path);
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    public static bool Same(string? a, string? b) => string.Equals(a?.TrimEnd('\\'), b?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes down what the shell reports. What took the place of something that was there before can't be undone, so
    /// it isn't written down; nor is what lies inside a folder that is itself on the list.</summary>
    private sealed class Sink(List<Step> steps) : IFileOperationProgressSink
    {
        // what had a thing of its name in its place already, by where it comes from
        private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);

        private void Before(IShellItem item, IShellItem? folder, string? name)
        {
            if (Com.PathOf(item) is not { } from) return;
            if ((folder is null ? Path.GetDirectoryName(from) : Com.PathOf(folder)) is not { } dir) return;
            var to = Path.Combine(dir, string.IsNullOrEmpty(name) ? Path.GetFileName(from) : name);
            // (a name that only changes its capitals is there already, and is its own)
            if (!Same(to, from) && Exists(to)) _taken.Add(from + "|" + to);
        }

        private void After(Did did, int result, string? from, IShellItem? created)
        {
            if (result < 0 || from is null || Com.PathOf(created) is not { } to || _taken.Contains(from + "|" + to)) return;
            bool Under(string path, string folder) => path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
            if (steps.Any(s => s.Did == did && Under(from, s.From) && Under(to, s.To))) return;
            if (from.Length > 0) steps.RemoveAll(s => s.Did == did && Under(s.From, from) && Under(s.To, to));
            steps.Add(new(did, from, to));
        }

        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, IShellItem item, string? name) => Before(item, null, name);
        public void PostRenameItem(uint flags, IShellItem item, string? name, int result, IShellItem? created) => After(Did.Moved, result, Com.PathOf(item), created);
        public void PreMoveItem(uint flags, IShellItem item, IShellItem folder, string? name) => Before(item, folder, name);
        public void PostMoveItem(uint flags, IShellItem item, IShellItem folder, string? name, int result, IShellItem? created) => After(Did.Moved, result, Com.PathOf(item), created);
        public void PreCopyItem(uint flags, IShellItem item, IShellItem folder, string? name) => Before(item, folder, name);
        public void PostCopyItem(uint flags, IShellItem item, IShellItem folder, string? name, int result, IShellItem? created) => After(Did.Made, result, Com.PathOf(item), created);
        public void PreDeleteItem(uint flags, IShellItem item) { }
        public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created) => After(Did.Recycled, result, Com.PathOf(item), created);
        public void PreNewItem(uint flags, IShellItem folder, string? name) { }
        public void PostNewItem(uint flags, IShellItem folder, string? name, string? template, uint attributes, int result, IShellItem? created) => After(Did.Made, result, "", created);
        public void UpdateProgress(uint total, uint done) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }
}
