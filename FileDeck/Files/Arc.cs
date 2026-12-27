using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SevenZip;
using FileDeck.Shell;

namespace FileDeck.Files;

/// <summary>The archive's password isn't known.</summary>
internal sealed class LockedException() : IOException("This archive is locked with a password.");

/// <summary>
/// Archives as folders, only for reading. A place in one is written "C:\some\film.zip|inside\file.txt": the bar can't be in a
/// real name, so no disk has to be asked what it is. 7-Zip's engine does the reading, as in PackDeck.
/// </summary>
internal static class Arc
{
    public static readonly HashSet<string> Ends = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz2", ".xz", ".txz", ".iso", ".cab" };

    /// <summary>One thing in it, with its way inside and its number for 7-Zip (-1: a folder only its files' names tell of).</summary>
    private sealed record Item(int Index, string Path, bool Folder, long Size, DateTime Modified, bool Locked);
    private sealed class Content
    {
        public required string Source;      // the archive, or the .tar that was in it
        public required string Stamp;
        public required Dictionary<string, List<Item>> Folders;   // what is in each folder
        public string? Password;
    }

    private static readonly ConcurrentDictionary<string, Content> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> Passwords = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Asks the user: the archive's name, and whether the last one was wrong. Null = no password.</summary>
    public static Func<string, bool, string?>? AskPassword;

    static Arc() => SevenZipBase.SetLibraryPath(Library(AppContext.BaseDirectory, AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string));

    /// <summary>Where 7z.dll is: beside the exe, or in the folder a one-file release unpacks its libraries into.</summary>
    internal static string Library(string beside, string? unpacked)
    {
        var usual = Path.Combine(beside, "7z.dll");
        return File.Exists(usual) ? usual
            : (unpacked ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d, "7z.dll")).FirstOrDefault(File.Exists) ?? usual;
    }

    // ---------- names ----------

    public static bool Is(string path) => path.Contains('|');
    public static bool Can(Entry e) => !e.Folder && Ends.Contains(e.Extension);
    public static string FileOf(string path) => path[..path.IndexOf('|')];
    public static string InsideOf(string path) => path[(path.IndexOf('|') + 1)..];
    public static string NameOf(string path) => Path.GetFileName(InsideOf(path) is { Length: > 0 } i ? i : FileOf(path));

    public static string? Parent(string path)
    {
        var inside = InsideOf(path);
        if (inside.Length == 0) return Path.GetDirectoryName(FileOf(path));
        return FileOf(path) + "|" + (inside.LastIndexOf('\\') is > 0 and var i ? inside[..i] : "");
    }

    /// <summary>As one would type it.</summary>
    public static string Plain(string path) => path.TrimEnd('|').Replace('|', '\\');

    /// <summary>"C:\some\film.zip\inside" to a place in the archive; null when there is no archive on that way.</summary>
    public static string? Find(string typed)
    {
        for (var i = typed.IndexOf('\\', Math.Min(3, typed.Length)); i > 0; i = typed.IndexOf('\\', i + 1))
            if (Ends.Contains(Path.GetExtension(typed[..i])) && File.Exists(typed[..i])) return typed[..i] + "|" + typed[(i + 1)..].Trim('\\');
        return null;
    }

    // ---------- reading what is in it ----------

    private static string StampOf(string file) => new FileInfo(file) is { Exists: true } i ? $"{i.Length} {i.LastWriteTimeUtc.Ticks}" : throw new FileNotFoundException("The archive isn't there any more.", file);

    private static Content Open(string file)
    {
        var stamp = StampOf(file);
        if (Known.TryGetValue(file, out var known) && known.Stamp == stamp) return known;
        for (var wrong = false; ; wrong = true)
        {
            var password = Passwords.GetValueOrDefault(file);
            try
            {
                var c = Read(file, stamp, password);
                // a .tar.gz: what one wants to see is what is in the tar
                if (c.Folders.Count == 1 && c.Folders[""] is [{ Folder: false } only] && only.Path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(file).ToLowerInvariant() is not (".zip" or ".7z" or ".rar" or ".tar"))
                {
                    var tar = Fetch(file, c, only, null);
                    c = Read(tar, stamp, null);
                }
                if (Known.Count > 12) Known.Clear();
                return Known[file] = c;
            }
            // a hidden list, or a wrong password for it
            catch (SevenZipException) when (Hides(file)) { Unlock(file, wrong || password is not null); }
            catch (Exception e) when (e is SevenZipException or ArgumentException or IndexOutOfRangeException or InvalidOperationException) { throw new InvalidDataException("This isn't an archive FileDeck can read, or it's damaged."); }
        }
    }

    private static void Unlock(string file, bool wrong)
    {
        Passwords.TryRemove(file, out _);
        Passwords[file] = AskPassword?.Invoke(Path.GetFileName(file), wrong) is { Length: > 0 } p ? p : throw new LockedException();
    }

    private static SevenZipExtractor Reader(string source, string? password) => password is null ? new(source) : new(source, password);

    private static Content Read(string source, string stamp, string? password)
    {
        using var x = Reader(source, password);
        var folders = new Dictionary<string, List<Item>>(StringComparer.OrdinalIgnoreCase) { [""] = [] };
        var there = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Put(Item i)
        {
            var cut = i.Path.LastIndexOf('\\');
            var parent = cut < 0 ? "" : i.Path[..cut];
            if (!there.Add(i.Path)) return;
            if (i.Folder) folders.TryAdd(i.Path, []);
            if (!folders.TryGetValue(parent, out var list))
            {
                Put(new(-1, parent, true, 0, default, false));
                list = folders[parent];
            }
            list.Add(i);
        }
        // folders first: then their own dates are known before their files tell of them
        foreach (var f in x.ArchiveFileData.OrderBy(f => !f.IsDirectory))
        {
            var raw = f.FileName ?? "";
            // (a .gz holds one file, often without a name)
            if (raw.Length == 0 || raw == "[no name]") raw = Path.GetFileNameWithoutExtension(source) + (Path.GetExtension(source).ToLowerInvariant() is ".tgz" or ".tbz2" or ".txz" ? ".tar" : "");
            if (Safe(raw) is { } p) Put(new(f.Index, p, f.IsDirectory, f.IsDirectory ? 0 : (long)f.Size, f.LastWriteTime, f.Encrypted));
        }
        return new() { Source = source, Stamp = stamp, Folders = folders, Password = password };
    }

    /// <summary>A way inside that can't lead anywhere else, or null: archives can hold "..\..\Windows".</summary>
    internal static string? Safe(string way)
    {
        var parts = new List<string>();
        foreach (var part in way.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".." ) return null;
            if (part == "." || parts.Count == 0 && part.Length == 2 && part[1] == ':') continue;
            var clean = string.Concat(part.Select(c => c < 32 || "<>:\"|?*".Contains(c) ? '_' : c)).TrimEnd('.', ' ');
            parts.Add(clean.Length > 0 ? clean : "_");
        }
        return parts.Count > 0 ? string.Join('\\', parts) : null;
    }

    private static bool Hides(string file)
    {
        try
        {
            Span<byte> head = stackalloc byte[6];
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return f.ReadAtLeast(head, 6, false) == 6 && (head.SequenceEqual((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]) || head[..4].SequenceEqual("Rar!"u8));
        }
        catch (IOException) { return false; }
    }

    private static Entry Entry(string file, Item i) => Files.Entry.Make(file + "|" + i.Path, Path.GetFileName(i.Path), i.Folder, i.Size, i.Modified, FileAttributes.ReadOnly);

    public static List<Entry> List(string path)
    {
        var (file, inside) = (FileOf(path), InsideOf(path));
        if (!Open(file).Folders.TryGetValue(inside, out var all)) throw new DirectoryNotFoundException();
        return [.. all.Select(i => Entry(file, i))];
    }

    /// <summary>Everything from there down, for a search.</summary>
    public static IEnumerable<Entry> Below(string path) => Under(Open(FileOf(path)), InsideOf(path)).Select(i => Entry(FileOf(path), i));

    private static IEnumerable<Item> Under(Content c, string folder)
    {
        var todo = new Stack<string>([folder]);
        while (todo.TryPop(out var at))
            foreach (var i in c.Folders.GetValueOrDefault(at) ?? [])
            {
                yield return i;
                if (i.Folder) todo.Push(i.Path);
            }
    }

    private static Item? One(Content c, string inside) => c.Folders.GetValueOrDefault(inside.LastIndexOf('\\') is > 0 and var i ? inside[..i] : "")?.Find(x => x.Path.Equals(inside, StringComparison.OrdinalIgnoreCase));

    // ---------- taking things out ----------

    public static readonly string Temp = Path.Combine(Path.GetTempPath(), Paths.TestCopy ? "FileDeck-test" : "FileDeck");

    /// <summary>A copy of one file, for programs and for looking at it; null when it's larger than <paramref name="most"/>, or
    /// locked and nobody may be asked. It is kept until FileDeck starts another day.</summary>
    public static string? Local(string path, long most = long.MaxValue, bool ask = true)
    {
        var (file, inside) = (FileOf(path), InsideOf(path));
        var c = Open(file);
        if (One(c, inside) is not { Folder: false } i || i.Size > most || i.Locked && c.Password is null && !Passwords.ContainsKey(file) && !ask) return null;
        for (var wrong = false; ; wrong = true)
        {
            if (i.Locked && Passwords.GetValueOrDefault(file) is null) Unlock(file, wrong);
            try { return Fetch(file, c, i, Passwords.GetValueOrDefault(file)); }
            catch (SevenZipException) when (i.Locked && ask) { Passwords.TryRemove(file, out _); }
            catch (SevenZipException e) { throw new InvalidDataException($"\"{Path.GetFileName(inside)}\" is damaged in the archive.", e); }
        }
    }

    private static string Fetch(string file, Content c, Item i, string? password)
    {
        var folder = Path.Combine(Temp, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.ToLowerInvariant() + c.Stamp)))[..12]);
        var to = Path.Combine(folder, i.Path);
        if (File.Exists(to)) return to;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        var part = to + "." + Guid.NewGuid().ToString("N")[..6];
        try
        {
            using (var x = Reader(c.Source, password))
            using (var f = File.Create(part)) x.ExtractFile(i.Index, f);
            Mark(ZoneOf(file), part);
            // changes made to it wouldn't come back into the archive: programs should say so
            File.SetAttributes(part, FileAttributes.ReadOnly);
            File.Move(part, to);
            return to;
        }
        catch { try { File.SetAttributes(part, FileAttributes.Normal); File.Delete(part); } catch { } throw; }
    }

    // what came from the internet stays marked, or Windows wouldn't warn of a program that was in the archive
    private static string? ZoneOf(string file) { try { return File.ReadAllText(file + ":Zone.Identifier"); } catch { return null; } }
    private static void Mark(string? zone, string file) { if (zone is not null) try { File.WriteAllText(file + ":Zone.Identifier", zone); } catch { } }

    /// <summary>
    /// Takes files and folders out into a new hidden folder in <paramref name="near"/>, and says where each of them is there.
    /// The caller puts them in their place and removes the hidden folder.
    /// </summary>
    public static (string Room, List<(string From, string There)> Out) Extract(Job job, IReadOnlyList<string> paths, string near)
    {
        var room = Path.Combine(near, "~filedeck-" + Guid.NewGuid().ToString("N")[..8]);
        var done = new List<(string, string)>();
        Directory.CreateDirectory(room).Attributes |= FileAttributes.Hidden;
        try
        {
            job.Run(() =>
            {
                var work = new List<(string File, Content C, List<Item> Items, string Room)>();
                foreach (var g in paths.GroupBy(FileOf, StringComparer.OrdinalIgnoreCase))
                {
                    var c = Open(g.Key);
                    var items = new HashSet<Item>();
                    var own = Path.Combine(room, work.Count.ToString());
                    foreach (var p in g)
                    {
                        if (InsideOf(p) is not { Length: > 0 } inside) { items.UnionWith(Under(c, "")); foreach (var t in c.Folders[""]) done.Add((g.Key + "|" + t.Path, Path.Combine(own, t.Path))); continue; }
                        if (One(c, inside) is not { } i) continue;
                        items.Add(i);
                        if (i.Folder) items.UnionWith(Under(c, i.Path));
                        done.Add((p, Path.Combine(own, i.Path)));
                    }
                    job.Count(items.Count);
                    work.Add((g.Key, c, [.. items], own));
                }
                if (!job.Begin(work.Sum(w => w.Items.Sum(i => i.Size)), work.Sum(w => w.Items.Count(i => !i.Folder)))) return 0;
                foreach (var (file, c, items, own) in work)
                {
                    Directory.CreateDirectory(own);
                    // (folders made here: 7-Zip leaves out those nobody wrote down)
                    foreach (var i in items.Where(i => i.Folder)) Directory.CreateDirectory(Path.Combine(own, i.Path));
                    var files = items.Where(i => !i.Folder).ToDictionary(i => i.Index);
                    if (files.Count > 0) Take(job, file, c, files, own);
                    if (job.Stopped) return 0;
                    var zone = ZoneOf(file);
                    if (zone is not null) Fast.Each([.. files.Values], i => Mark(zone, Path.Combine(own, i.Path)));
                    foreach (var i in items.Where(i => i.Folder && i.Modified.Year > 1980)) try { Directory.SetLastWriteTime(Path.Combine(own, i.Path), i.Modified); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                return 0;
            });
            return (room, job.Stopped ? [] : done);
        }
        catch { Remove(room); throw; }
    }

    private static void Take(Job job, string file, Content c, Dictionary<int, Item> files, string to)
    {
        var locked = files.Values.Any(i => i.Locked);
        for (var wrong = false; ; wrong = true)
        {
            if (locked && Passwords.GetValueOrDefault(file) is null) Unlock(file, wrong);
            if (Whole(job, file, c, files, to, locked)) break;
            Passwords.TryRemove(file, out _);
        }
        if (job.Stopped) return;
        foreach (var i in files.Values.Where(i => i.Modified.Year > 1980)) try { File.SetLastWriteTime(Path.Combine(to, i.Path), i.Modified); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>7-Zip writes all that is wanted in one go, under the names it has there. False = wrong password.</summary>
    private static bool Whole(Job job, string file, Content c, Dictionary<int, Item> files, string to, bool locked)
    {
        var (raw, all, told, n) = (to + "-raw", files.Values.Sum(i => i.Size), 0L, 0);
        try
        {
            using var x = Reader(c.Source, c.Source == file ? Passwords.GetValueOrDefault(file) : null);
            var names = x.ArchiveFileData.Where(f => files.ContainsKey(f.Index)).ToDictionary(f => f.Index, f => f.FileName);
            x.FileExtractionStarted += (_, e) => { job.At = Path.GetFileName(e.FileInfo.FileName); if (!job.Next()) e.Cancel = true; };
            x.FileExtractionFinished += (_, _) => { n++; job.Add(0, 1); };
            x.Extracting += (_, e) => { var now = all / 100 * e.PercentDone; if (now > told) { job.Add(now - told); told = now; } };
            x.ExtractFiles(raw, [.. files.Keys]);
            if (job.Stopped) return true;
            job.Add(all - told);
            foreach (var (nr, i) in files)
            {
                var from = Path.GetFullPath(Path.Combine(raw, names[nr].Replace('/', '\\')));
                if (!from.StartsWith(raw + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(from)) from = Path.Combine(raw, i.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(to, i.Path))!);
                File.Move(from, Path.Combine(to, i.Path));
            }
            return true;
        }
        catch (SevenZipException) when (job.Stopped) { return true; }
        catch (SevenZipException e) { job.Add(-told, -n); return locked ? false : throw new InvalidDataException("Part of the archive is damaged.", e); }
        finally { Remove(raw); }
    }

    public static void Remove(string folder)
    {
        for (var again = false; ; again = true)
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })) if (f.IsReadOnly) f.IsReadOnly = false;
                Directory.Delete(folder, true);
                return;
            }
            // (after a wrong password SevenZipSharp keeps its files open until they are collected)
            catch (Exception e) when (!again && e is (IOException or UnauthorizedAccessException)) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
    }

    /// <summary>What was fetched for looking at it on another day.</summary>
    public static void Sweep()
    {
        try { foreach (var d in Directory.GetDirectories(Temp)) if (Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) Remove(d); }
        catch (IOException) { }
    }

    /// <summary>An empty file of the same kind, which Windows has an icon for.</summary>
    public static string StandIn(Entry e)
    {
        var folder = Path.Combine(Temp, "icons");
        Directory.CreateDirectory(folder);
        if (e.Folder) return folder;
        var file = Path.Combine(folder, "x" + Safe(e.Extension));
        if (!File.Exists(file)) try { File.WriteAllBytes(file, []); } catch (IOException) { }
        return file;
    }
}
