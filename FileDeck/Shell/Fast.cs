using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace FileDeck.Shell;

/// <summary>
/// The quick way for what needs no questions: several files at a time, and whole folders in one step where the disk can do that.
/// Whatever is in doubt (a name that is taken, a file in use, missing rights, links, cloud files) is given back and left to
/// Windows' own engine, which knows how to ask.
/// </summary>
internal static class Fast
{
    /// <summary>More than this doesn't help: the disk's own bookkeeping goes one at a time.</summary>
    internal static int Threads = Math.Clamp(Environment.ProcessorCount / 2, 4, 8);
    private const long Large = 4 << 20;
    /// <summary>What a large file is called until all of it is there: whatever happens, nothing half done has its real name.</summary>
    internal const string Part = ".filedeck-part";
    // (giving things another name is for one hand only: with several, each file takes ten times as long, measured 2026-12-27)

    // ---------- what it may touch ----------

    private static readonly string[] Protected = [.. new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }
        .Select(Environment.GetFolderPath).Where(p => p.Length > 0)];
    private static readonly string[] Own = [.. new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic,
        Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }.Select(Environment.GetFolderPath).Where(p => p.Length > 0)];

    private static bool Within(string path, string folder) => Ops.Same(path, folder) || path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Drives, Windows' folders and what holds them, and the user's own main folders: Windows has a say in those.</summary>
    public static bool Special(string path) =>
        path.Length <= 3 || path.StartsWith(@"\\") || Protected.Any(p => Within(path, p) || Within(p, path)) || Own.Any(p => Within(p, path));

    private static bool Local(string path)
    {
        if (path.StartsWith(@"\\")) return false;
        try { return new DriveInfo(path[..2]).DriveType is DriveType.Fixed or DriveType.Removable; } catch { return false; }
    }

    /// <summary>A link to somewhere else, or something a cloud service has its hand on.</summary>
    internal static bool Odd(FileAttributes a) => (a & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 || ((int)a & 0x440000) != 0;

    // ---------- going through folders with several hands ----------

    /// <summary>Calls <paramref name="visit"/> for every folder; it says which ones come next. What is near comes first.</summary>
    public static void Walk(IEnumerable<string> roots, int threads, CancellationToken stop, Action<string, Action<string>> visit)
    {
        var todo = new ConcurrentQueue<string>(roots);
        long open = todo.Count;
        if (open == 0) return;
        using var some = new SemaphoreSlim((int)open);
        Exception? wrong = null;
        void Next(string dir) { Interlocked.Increment(ref open); todo.Enqueue(dir); some.Release(); }
        void Work()
        {
            while (true)
            {
                try { some.Wait(stop); } catch (OperationCanceledException) { return; }
                if (!todo.TryDequeue(out var dir)) return;   // (the bell at the end)
                try { visit(dir, Next); }
                catch (Exception e) { Interlocked.CompareExchange(ref wrong, e, null); }
                if (Interlocked.Decrement(ref open) == 0) { some.Release(threads); return; }
            }
        }
        var hands = Enumerable.Range(1, threads - 1).Select(_ => { var t = new Thread(Work) { IsBackground = true, Name = "walk" }; t.Start(); return t; }).ToList();
        Work();
        foreach (var t in hands) t.Join();
        stop.ThrowIfCancellationRequested();
        if (wrong is not null) throw wrong;
    }

    internal static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, BufferSize = 32 * 1024 };

    private readonly record struct Item(string Path, long Size, FileAttributes Attributes, DateTimeOffset Modified);
    private sealed class Tree
    {
        public readonly ConcurrentBag<Item> Files = [], Folders = [];
        public long Bytes;
        public bool Odd;
    }

    /// <summary>Everything in a folder. Links are written down as what they are, and not gone into.</summary>
    private static Tree Scan(string root, Job job)
    {
        var tree = new Tree();
        Walk([root], Threads, job.Token, (dir, next) =>
        {
            var all = new FileSystemEnumerable<(Item, bool)>(dir, (ref FileSystemEntry e) => (new(e.ToFullPath(), e.IsDirectory ? 0 : e.Length, e.Attributes, e.LastWriteTimeUtc), e.IsDirectory), Everything);
            long bytes = 0;
            var n = 0;
            foreach (var (i, folder) in all)
            {
                n++;
                if (Odd(i.Attributes)) tree.Odd = true;
                bytes += i.Size;
                if (!folder) { tree.Files.Add(i); continue; }
                tree.Folders.Add(i);
                if ((i.Attributes & FileAttributes.ReparsePoint) == 0) next(i.Path);
            }
            Interlocked.Add(ref tree.Bytes, bytes);
            job.Count(n);
        });
        return tree;
    }

    internal static void Each<T>(IReadOnlyList<T> all, Action<T> work, int? hands = null)
    {
        if (all.Count <= 1 || hands == 1) { foreach (var x in all) work(x); return; }
        var at = -1;
        Exception? wrong = null;
        void Work()
        {
            while (Interlocked.Increment(ref at) is var i && i < all.Count)
                try { work(all[i]); }
                catch (Exception e) { Interlocked.CompareExchange(ref wrong, e, null); }
        }
        var others = Enumerable.Range(1, Math.Min(hands ?? Threads, all.Count) - 1).Select(_ => { var t = new Thread(Work) { IsBackground = true, Name = "files" }; t.Start(); return t; }).ToList();
        Work();
        foreach (var t in others) t.Join();
        if (wrong is not null) throw wrong;
    }

    // ---------- copying ----------

    /// <summary>What is left for Windows: a thing, and the folder it should go to.</summary>
    public readonly record struct Left(string From, string Folder);

    private static string Long(string path) => path.Length < 240 || path.StartsWith(@"\\") ? path : @"\\?\" + path;

    private static List<string> Plain(IReadOnlyList<string> paths, string folder, List<Left> left, bool resume = false)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plain = new List<string>();
        foreach (var p in paths)
        {
            var name = Path.GetFileName(p.TrimEnd('\\'));
            if (name.Length > 0 && names.Add(name) && !Special(p) && Local(p) && (!Ops.Exists(Path.Combine(folder, name)) || resume && Directory.Exists(Path.Combine(folder, name)) == Directory.Exists(p)) && !Within(folder, p)) plain.Add(p);
            else left.Add(new(p, folder));
        }
        return plain;
    }

    /// <summary>
    /// Copies what it can, and gives back the rest. With <paramref name="move"/> the originals go once their copy is there. With
    /// <paramref name="resume"/> it goes on with what was begun: files that are there already, with the same size and time, are done.
    /// </summary>
    public static List<Left> Copy(Job job, IReadOnlyList<string> paths, string folder, List<Step> steps, bool move = false, bool resume = false, Report? report = null) =>
        job.Run(() => { try { return CopyAll(job, paths, folder, steps, move, resume, report ?? new()); } catch (OperationCanceledException) { return []; } });

    private static bool Same(FileInfo there, Item f) => there.Length == f.Size && Math.Abs((there.LastWriteTimeUtc - f.Modified.UtcDateTime).TotalSeconds) <= 2;

    private static List<Left> CopyAll(Job job, IReadOnlyList<string> paths, string folder, List<Step> steps, bool move, bool resume, Report report)
    {
        var left = new List<Left>();
        if (!Local(folder) || Protected.Any(p => Within(folder, p))) return [.. paths.Select(p => new Left(p, folder))];
        var plain = Plain(paths, folder, left, resume);
        var trees = new List<(string From, string To, Tree Tree, bool Folder)>();
        var there = new HashSet<string>();   // files that needn't be copied any more, and those another file stands in the way of
        var taken = new HashSet<int>();
        foreach (var p in plain)
        {
            var to = Path.Combine(folder, Path.GetFileName(p));
            try
            {
                var i = new FileInfo(p);
                var isFolder = (i.Attributes & FileAttributes.Directory) != 0;
                Tree tree;
                if (Odd(i.Attributes)) { left.Add(new(p, folder)); continue; }
                if (isFolder) tree = Scan(p, job);
                else { tree = new() { Bytes = i.Length }; tree.Files.Add(new(p, i.Length, i.Attributes, i.LastWriteTimeUtc)); }
                if (tree.Odd) { left.Add(new(p, folder)); continue; }
                if (resume && Ops.Exists(to))
                    foreach (var f in tree.Files)
                    {
                        if (new FileInfo(to + f.Path[p.Length..]) is not { Exists: true } now) continue;
                        there.Add(f.Path);
                        tree.Bytes -= f.Size;
                        if (Same(now, f)) report.Skipped++;
                        else { taken.Add(trees.Count); left.Add(new(f.Path, Path.GetDirectoryName(now.FullName)!)); }
                    }
                trees.Add((p, to, tree, isFolder));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add(new(p, folder)); }
        }
        if (trees.Count == 0) return left;
        var need = trees.Sum(t => t.Tree.Bytes);
        if (new DriveInfo(folder[..2]).AvailableFreeSpace < need + (64L << 20)) { left.AddRange(trees.Select(t => new Left(t.From, folder))); return left; }
        var count = trees.Sum(t => (long)t.Tree.Files.Count) - there.Count;
        // (what takes a moment needs no note)
        var note = resume || need > 32L << 20 || count > 500 || !Fixed(folder[..2]) ? Unfinished.Begin(plain, folder, move, count + report.Skipped) : null;
        try
        {
            if (job.Begin(need, count, large: need > 256L << 20)) CopyThem(job, trees, there, taken, folder, steps, move, left, report);
            return left;
        }
        finally { if (note is not null) Unfinished.End(note, !job.Stopped || !move && report.Copied >= count, report.Skipped + report.Copied); }
    }

    private static void CopyThem(Job job, List<(string From, string To, Tree Tree, bool Folder)> trees, HashSet<string> there, HashSet<int> taken, string folder, List<Step> steps, bool move, List<Left> left, Report report)
    {
        var files = new List<(Item File, string To, int Tree)>();
        var bad = new ConcurrentDictionary<int, bool>(taken.Select(n => KeyValuePair.Create(n, true)));
        for (var n = 0; n < trees.Count; n++)
        {
            var (from, to, tree, isFolder) = trees[n];
            var old = there.Count > 0 && Ops.Exists(to);
            try
            {
                if (isFolder)
                {
                    Directory.CreateDirectory(to);
                    foreach (var d in tree.Folders.OrderBy(d => d.Path.Length)) Directory.CreateDirectory(to + d.Path[from.Length..]);
                }
                files.AddRange(tree.Files.Where(f => !there.Contains(f.Path)).Select(f => (f, to + f.Path[from.Length..], n)));
                // (what was there before this began can't be undone with it)
                if (!old) steps.Add(new(move ? Did.Moved : Did.Made, from, to));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                bad[n] = true;
                if (isFolder && !old && Directory.Exists(to)) try { Directory.Delete(to, true); } catch { }   // (only empty folders of ours so far)
                lock (left) left.Add(new(from, folder));
            }
        }
        // files of one folder follow each other on the disk, too
        files.Sort((a, b) => string.CompareOrdinal(a.To, b.To));
        var sent = files.Where(f => f.File.Size < Large).ToList();
        var large = files.Where(f => f.File.Size >= Large).OrderByDescending(f => f.File.Size).ToList();
        var hands = Fixed(folder[..2]) && trees.TrueForAll(t => Fixed(t.From[..2])) ? 3 : 1;
        void One((Item File, string To, int Tree) f)
        {
            if (!job.Next()) { bad[f.Tree] = true; return; }
            job.At = Path.GetFileName(f.To);
            int? code;
            job.Busy(1);
            try { code = CopyOne(job, f.File, f.To); } finally { job.Busy(-1); }
            if (code is null) { report.Did(); return; }
            bad[f.Tree] = true;
            // a stick that was pulled out: the rest would only fail one by one
            if (!Directory.Exists(folder) || !Directory.Exists(Path.GetPathRoot(f.File.Path))) { report.Lost = Directory.Exists(folder) ? f.File.Path[..2] : folder[..2]; job.Stop(); }
            if (!job.Stopped) lock (left) left.Add(new(f.File.Path, Path.GetDirectoryName(f.To)!));
        }
        // a stick isn't faster with several at once, and so one can see what is done; disks inside the PC take twice as long one by one
        Each(large, One, hands);
        Each(sent, One);
        if (report.Check && !job.Stopped) ReadBack(job, [.. files.Where(f => !left.Exists(l => l.From == f.File.Path))], bad, report, hands);
        // folders carry their own date and marks, which every file made in them has changed
        for (var n = 0; n < trees.Count; n++)
        {
            var (from, to, tree, isFolder) = trees[n];
            if (!isFolder || bad.ContainsKey(n) && !Directory.Exists(to)) continue;
            var top = new DirectoryInfo(from);
            Each([.. tree.Folders.Append(new(from, 0, top.Attributes, top.LastWriteTimeUtc))], d => Dress(to + d.Path[from.Length..], d));
        }
        // a file that didn't make it isn't there: whoever does it instead writes it down
        steps.RemoveAll(s => !Ops.Exists(s.To));
        if (!move) return;
        for (var n = 0; n < trees.Count; n++)
        {
            if (bad.ContainsKey(n)) { if (steps.RemoveAll(s => s.To == trees[n].To) > 0) steps.Add(new(Did.Made, trees[n].From, trees[n].To)); continue; }
            Clear(trees[n].From, trees[n].Tree, trees[n].To, trees[n].Folder);
        }
        // what is only half there is not a move: its originals all stay, and Windows is asked to copy the rest
    }

    /// <summary>Reads every copy from the disk again and compares it. One that isn't the same is made once more, and then taken away.</summary>
    private static void ReadBack(Job job, List<(Item File, string To, int Tree)> files, ConcurrentDictionary<int, bool> bad, Report report, int hands)
    {
        if (files.Count == 0) return;
        job.Again("Checking the copies on " + files[0].To[..2], "check " + char.ToUpperInvariant(files[0].To[0]), files.Sum(f => f.File.Size), files.Count);
        void One((Item File, string To, int Tree) f)
        {
            if (!job.Next()) { if (!job.Skipped) bad[f.Tree] = true; return; }
            job.At = Path.GetFileName(f.To);
            var same = Shell.Check.Same(f.File.Path, f.To, job);
            if (same == false && Changed(f.File)) same = true;   // (somebody works on the original: that is no fault of the copy)
            if (same == false)
            {
                Gone(f.To, f.File.Attributes);
                var quiet = new Job("");
                if (CopyOne(quiet, f.File, f.To) is null) same = Shell.Check.Same(f.File.Path, f.To, job);
                if (same == false) { Gone(f.To, f.File.Attributes); lock (report.Bad) report.Bad.Add(f.File.Path); job.Add(f.File.Size, 1); }
            }
            if (same == true) Interlocked.Increment(ref report.Checked); else if (same == false || !job.Skipped) bad[f.Tree] = true;
        }
        Each([.. files.Where(f => f.File.Size >= Large)], One, hands);
        Each([.. files.Where(f => f.File.Size < Large)], One);
        job.Checked();
    }

    private static bool Changed(Item f) => new FileInfo(f.Path) is not { Exists: true } i || i.Length != f.Size || i.LastWriteTimeUtc != f.Modified.UtcDateTime;

    private static void Dress(string path, Item like)
    {
        try
        {
            using var h = CreateFile(Long(path), 0x100, 7, 0, 3, 0x02000000, 0);
            if (h.IsInvalid) return;
            var time = like.Modified.ToFileTime();
            SetFileTime(h, 0, 0, in time);
            h.Close();
            var marks = like.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
            if (marks != 0) File.SetAttributes(path, marks | FileAttributes.Directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>With everything that belongs to it: dates, marks, and the note about where it was downloaded from.</summary>
    private static int? CopyOne(Job job, Item f, string to)
    {
        var cancel = 0;
        if (f.Size < Large)
        {
            if (!CopyFileEx(Long(f.Path), Long(to), null, 0, ref cancel, 1)) return Marshal.GetLastPInvokeError();
            job.Add(f.Size, 1);
            return null;
        }
        long told = 0;
        uint Step(long total, long done, long a, long b, uint c, uint d, nint e, nint g, nint h)
        {
            job.Add(done - told);
            told = done;
            return job.Next() ? 0u : 1u;
        }
        Progress call = Step;
        // (past the cache: a film would only push everything else out of it)
        var ok = CopyFileEx(Long(f.Path), Long(to + Part), call, 0, ref cancel, f.Size > 512L << 20 ? 0x1000u : 0);
        var error = Marshal.GetLastPInvokeError();
        GC.KeepAlive(call);
        if (ok && !(ok = MoveFileEx(Long(to + Part), Long(to), 0))) { error = Marshal.GetLastPInvokeError(); DeleteFile(Long(to + Part)); }
        if (ok) { job.Add(f.Size - told, 1); return null; }
        job.Add(-told);
        return error;
    }

    /// <summary>After a move to another disk. Only what was copied goes, and only when its copy is whole and nobody changed it since.</summary>
    private static void Clear(string from, Tree tree, string to, bool folder)
    {
        Each([.. tree.Files], f =>
        {
            var (now, copy) = (new FileInfo(f.Path), new FileInfo(to + f.Path[from.Length..]));
            if (now.Exists && copy.Exists && copy.Length == f.Size && now.Length == f.Size && now.LastWriteTimeUtc == f.Modified.UtcDateTime) Gone(f.Path, f.Attributes);
        });
        if (folder) Empty(from, tree);
    }

    // ---------- moving on the same disk ----------

    public static bool SameDisk(string a, string b) => a.Length > 1 && b.Length > 1 && a[1] == ':' && char.ToUpperInvariant(a[0]) == char.ToUpperInvariant(b[0]);

    public static List<Left> Move(Job job, IReadOnlyList<string> paths, string folder, List<Step> steps, Report? report = null)
    {
        var left = new List<Left>();
        if (!Local(folder) || Protected.Any(p => Within(folder, p))) return [.. paths.Select(p => new Left(p, folder))];
        var here = paths.Where(p => SameDisk(p, folder)).ToList();
        var plain = Plain(here, folder, left);
        if (plain.Count > 0)
            job.Run(() =>
            {
                job.Begin(0, plain.Count);
                var done = new Step?[plain.Count];
                Each([.. Enumerable.Range(0, plain.Count)], i =>
                {
                    if (!job.Next()) return;
                    var to = Path.Combine(folder, Path.GetFileName(plain[i]));
                    if (MoveFileEx(Long(plain[i]), Long(to), 0)) done[i] = new(Did.Moved, plain[i], to);
                    else lock (left) left.Add(new(plain[i], folder));
                    job.Add(0, 1);
                }, 1);
                steps.AddRange(done.OfType<Step>());
                return true;
            });
        var away = paths.Where(p => !SameDisk(p, folder)).ToList();
        if (away.Count > 0 && !job.Stopped) left.AddRange(Copy(job, away, folder, steps, move: true, report: report));
        return left;
    }

    /// <summary>
    /// Files to exact places, for making two folders alike. What stands there already goes to the Recycle Bin where there is one,
    /// and only once its successor is whole. Gives back those that couldn't be done.
    /// </summary>
    public static List<string> Replace(Job job, IReadOnlyList<(string From, string To, long Size, DateTime Modified)> all, Report report) => job.Run(() =>
    {
        var failed = new List<string>();
        var need = all.Sum(f => f.Size);
        if (!job.Begin(need, all.Count, large: need > 256L << 20)) return failed;
        foreach (var d in all.Select(f => Path.GetDirectoryName(f.To)!).Distinct(StringComparer.OrdinalIgnoreCase)) try { Directory.CreateDirectory(d); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var bins = new ConcurrentDictionary<string, string?>();
        void One((string From, string To, long Size, DateTime Modified) f)
        {
            if (!job.Next()) return;
            job.At = Path.GetFileName(f.To);
            var ok = false;
            var step = f.To + Part;
            try
            {
                // (what is left of one that was cut short would be in its way, every time)
                Gone(step, FileAttributes.Normal);
                Gone(step + Part, FileAttributes.Normal);
                var i = new FileInfo(f.From);
                if (CopyOne(job, new(f.From, i.Length, i.Attributes, i.LastWriteTimeUtc), step) is null)
                {
                    var same = report.Check ? Shell.Check.Same(f.From, step, job, count: false) : true;
                    ok = same == true;
                    if (same == false) lock (report.Bad) report.Bad.Add(f.From);
                    else if (ok && report.Check) Interlocked.Increment(ref report.Checked);
                    if (ok && new FileInfo(f.To) is { Exists: true } old)
                    {
                        var bin = bins.GetOrAdd(f.To[..2], d => Fixed(d) && $@"{d}\$Recycle.Bin\{Sid}" is var b && Directory.Exists(b) ? b : null);
                        if (bin is null || !Recycle.Fits(f.To[..2] + "\\", old.Length) || Into(bin, f.To, old.Length) is null)
                        {
                            // (a drive with a bin loses nothing without a word)
                            if (bin is not null) ok = false; else if (old.IsReadOnly) old.IsReadOnly = false;
                        }
                    }
                    ok = ok && MoveFileEx(Long(step), Long(f.To), 1);
                    if (ok) report.Did(); else Gone(step, FileAttributes.Normal);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (ok || job.Stopped) return;
            if (Path.GetPathRoot(f.To) is { } r && !Directory.Exists(r) || !Directory.Exists(Path.GetPathRoot(f.From))) { report.Lost = Directory.Exists(Path.GetPathRoot(f.From)) ? f.To[..2] : f.From[..2]; job.Stop(); }
            lock (failed) failed.Add(f.From);
        }
        Each([.. all.Where(f => f.Size >= Large)], One, 1);
        Each([.. all.Where(f => f.Size < Large)], One, all.Any(f => !Fixed(f.To[..2])) ? 4 : null);
        SHUpdateRecycleBinIcon();
        return failed;
    });

    /// <summary>Straight to another name on the same disk, for undo. False when that didn't work.</summary>
    public static bool Put(string from, string to) => SameDisk(from, to) && MoveFileEx(Long(from), Long(to), 0);

    // ---------- deleting for good ----------

    private static bool Gone(string path, FileAttributes a)
    {
        if (DeleteFile(Long(path))) return true;
        if (Marshal.GetLastPInvokeError() is 2 or 3) return true;
        if ((a & FileAttributes.ReadOnly) == 0) return false;
        try { File.SetAttributes(path, FileAttributes.Normal); } catch { return false; }
        return DeleteFile(Long(path));
    }

    /// <summary>The folders from the inside out; one that still holds something stays.</summary>
    private static bool Empty(string root, Tree tree)
    {
        var all = true;
        foreach (var level in tree.Folders.GroupBy(d => d.Path.AsSpan().Count('\\')).OrderByDescending(g => g.Key))
            Each([.. level], d => { if (!RemoveFolder(d.Path)) all = false; });
        return RemoveFolder(root) && all;
    }

    private static bool RemoveFolder(string path)
    {
        // somebody who is just looking into it (an indexer, a virus scanner) lets go in a moment
        for (var i = 0; ; i++)
        {
            if (RemoveDirectory(Long(path))) return true;
            var code = Marshal.GetLastPInvokeError();
            if (code is 2 or 3) return true;
            if (code == 5 && i == 0) { try { File.SetAttributes(path, FileAttributes.Directory); } catch { return false; } continue; }
            if (code is not (145 or 32) || i > 8) return false;
            Thread.Sleep(5 << Math.Min(i, 4));
            if (code == 145 && Directory.EnumerateFileSystemEntries(path).Any() && i > 4) return false;
        }
    }

    /// <summary>Gives back what is still there.</summary>
    public static List<string> Delete(Job job, IReadOnlyList<string> paths)
    {
        var left = new List<string>();
        var mine = new List<string>();
        foreach (var p in paths) if (Special(p) || !Local(p)) left.Add(p); else mine.Add(p);
        if (mine.Count == 0) return left;
        return job.Run(() =>
        {
            var (files, folders) = (new List<Item>(), new List<(string, Tree)>());
            foreach (var p in mine)
                try
                {
                    var i = new FileInfo(p);
                    if ((int)i.Attributes == -1) continue;
                    if ((i.Attributes & FileAttributes.Directory) == 0) { files.Add(new(p, i.Length, i.Attributes, default)); continue; }
                    // (of a link only the link goes)
                    var tree = (i.Attributes & FileAttributes.ReparsePoint) != 0 ? new Tree() : Scan(p, job);
                    folders.Add((p, tree));
                    files.AddRange(tree.Files);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add(p); }
                catch (OperationCanceledException) { return left; }
            if (!job.Begin(0, files.Count)) return left;
            Each(files, f => { if (job.Next()) { Gone(f.Path, f.Attributes); job.Add(0, 1); } });
            if (job.Stopped) return left;
            foreach (var (p, tree) in folders) Empty(p, tree);
            left.AddRange(mine.Where(p => Ops.Exists(p) && !left.Contains(p)));
            return left;
        });
    }

    // ---------- the Recycle Bin ----------

    private static readonly string Sid = WindowsIdentity.GetCurrent().User?.Value ?? "";

    /// <summary>
    /// In one step, whatever a folder holds: it only gets another name, inside the bin, and a note beside it says where it was.
    /// That is how Windows keeps it too, so it can be put back from anywhere. Gives back what Windows should do instead.
    /// </summary>
    public static List<string> Bin(Job job, IReadOnlyList<string> paths, List<Step> steps)
    {
        var left = new List<string>();
        foreach (var disk in paths.GroupBy(p => p.Length > 2 ? p[..2].ToUpperInvariant() : ""))
        {
            var bin = $@"{disk.Key}\$Recycle.Bin\{Sid}";
            var mine = disk.Where(p => !Special(p)).ToList();
            left.AddRange(disk.Except(mine));
            if (mine.Count == 0) continue;
            if (Sid.Length == 0 || !Directory.Exists(bin) || !Fixed(disk.Key)) { left.AddRange(mine); continue; }
            job.Run(() =>
            {
                var sizes = new long[mine.Count];
                var ok = new bool[mine.Count];
                Each([.. Enumerable.Range(0, mine.Count)], i =>
                {
                    try
                    {
                        var f = new FileInfo(mine[i]);
                        if ((int)f.Attributes == -1 || Odd(f.Attributes)) return;
                        if ((f.Attributes & FileAttributes.Directory) == 0) sizes[i] = f.Length;
                        else
                        {
                            var t = Scan(mine[i], job);
                            if (t.Odd) return;
                            sizes[i] = t.Bytes;
                        }
                        ok[i] = true;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
                });
                if (!job.Begin(0, mine.Count)) return false;
                // a bin that would run over throws old things out, and that is Windows' business
                if (!Recycle.Fits(disk.Key + "\\", sizes.Sum())) { left.AddRange(mine); return false; }
                var done = new Step?[mine.Count];
                Each([.. Enumerable.Range(0, mine.Count)], i =>
                {
                    if (!job.Next()) return;
                    if (ok[i] && Into(bin, mine[i], sizes[i]) is { } there) done[i] = new(Did.Recycled, mine[i], there);
                    else lock (left) left.Add(mine[i]);
                    job.Add(0, 1);
                }, 1);
                steps.AddRange(done.OfType<Step>());
                SHUpdateRecycleBinIcon();
                return true;
            });
        }
        return left;
    }

    public static void BinChanged() => SHUpdateRecycleBinIcon();

    internal static bool Fixed(string disk) { try { return new DriveInfo(disk).DriveType == DriveType.Fixed; } catch { return false; } }

    private static string? Into(string bin, string path, long size)
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        for (var tries = 0; tries < 5; tries++)
        {
            var name = Random.Shared.GetString(letters, 6) + Path.GetExtension(path);
            var (note, there) = (Path.Combine(bin, "$I" + name), Path.Combine(bin, "$R" + name));
            try
            {
                using (var f = new FileStream(note, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1)) f.Write(Note(path, size, DateTime.UtcNow));
            }
            catch (IOException) when (File.Exists(note)) { continue; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            if (MoveFileEx(Long(path), there, 0)) return there;
            var code = Marshal.GetLastPInvokeError();
            DeleteFile(note);
            if (code is not (80 or 183)) return null;
        }
        return null;
    }

    /// <summary>What Windows writes beside a thing in its bin (since Windows 10): a 2, its size, when, and where it was.</summary>
    internal static byte[] Note(string path, long size, DateTime when)
    {
        var b = new byte[28 + (path.Length + 1) * 2];
        BitConverter.TryWriteBytes(b, 2L);
        BitConverter.TryWriteBytes(b.AsSpan(8), size);
        BitConverter.TryWriteBytes(b.AsSpan(16), when.ToFileTimeUtc());
        BitConverter.TryWriteBytes(b.AsSpan(24), path.Length + 1);
        Encoding.Unicode.GetBytes(path, b.AsSpan(28));
        return b;
    }

    private delegate uint Progress(long total, long done, long streamSize, long streamDone, uint stream, uint reason, nint from, nint to, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CopyFileExW")]
    private static extern bool CopyFileEx(string from, string to, Progress? progress, nint data, ref int cancel, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
    private static extern bool MoveFileEx(string from, string to, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "DeleteFileW")]
    private static extern bool DeleteFile(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RemoveDirectoryW")]
    private static extern bool RemoveDirectory(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint how, uint flags, nint like);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileTime(Microsoft.Win32.SafeHandles.SafeFileHandle file, nint created, nint read, in long written);
    [DllImport("shell32.dll")]
    private static extern void SHUpdateRecycleBinIcon();
}
