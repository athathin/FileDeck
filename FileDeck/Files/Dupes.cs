using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileDeck.Shell;

namespace FileDeck.Files;

/// <summary>Finds files whose content is exactly the same. Their names and dates don't matter.</summary>
internal static class Dupes
{
    public sealed record Copy(string Path, long Size, DateTime Modified);
    public sealed record Group(long Size, List<Copy> Files) { public long Wasted => Size * (Files.Count - 1); }

    /// <summary>How far it is: files looked at, then bytes compared of all that have to be.</summary>
    public sealed class Progress { public long Files, Done, Total; }

    /// <summary>The groups that waste the most come first. Hidden files Windows protects, cloud files and links are left out.</summary>
    public static List<Group> Find(string root, long least, Progress at, CancellationToken stop)
    {
        // Windows and programs need their copies: only who looks right there gets to see them
        var leave = new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }.Select(Environment.GetFolderPath)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData")).Where(f => !Ops.Same(root, f) && !root.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sizes = new ConcurrentDictionary<long, ConcurrentBag<Copy>>();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true, BufferSize = 32 * 1024 };
        Fast.Walk([root], Math.Clamp(Environment.ProcessorCount / 2, 2, 8), stop, (dir, next) =>
        {
            try
            {
                foreach (var (path, size, time, folder) in new FileSystemEnumerable<(string, long, DateTime, bool)>(dir, (ref FileSystemEntry e) => (e.ToFullPath(), e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.UtcDateTime, e.IsDirectory), options)
                    { ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory ? !Search.IsLink(ref e) && !Leave(ref e) : e.Length >= Math.Max(1, least) && ((int)e.Attributes & (0x1000 | 0x40000 | 0x400000 | 0x400)) == 0 && (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != (FileAttributes.Hidden | FileAttributes.System) })
                {
                    if (folder) { if (!leave.Contains(path)) next(path); continue; }
                    Interlocked.Increment(ref at.Files);
                    sizes.GetOrAdd(size, _ => []).Add(new(path, size, time));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });

        // the same size, then the same beginning and end, and only then all of it
        const int bit = 16 * 1024;
        var same = sizes.Values.Where(g => g.Count > 1).ToList();
        at.Total = same.Sum(g => (long)g.Count * Math.Min(g.First().Size, 2 * bit));
        var ends = Split(same, f => Hash(f, bit, at, stop), stop);
        at.Total += ends.Where(g => g[0].Size > 2 * bit).Sum(g => g.Count * g[0].Size);
        var whole = ends.Where(g => g[0].Size <= 2 * bit).Concat(Split(ends.Where(g => g[0].Size > 2 * bit), f => Hash(f, 0, at, stop), stop));
        return [.. whole.Select(g => new Group(g[0].Size, [.. g.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)])).OrderByDescending(g => g.Wasted)];
    }

    private static bool Leave(ref FileSystemEntry e) => e.FileName.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) || e.FileName.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase);

    private static List<List<Copy>> Split(IEnumerable<IReadOnlyCollection<Copy>> groups, Func<Copy, string?> key, CancellationToken stop)
    {
        var found = new ConcurrentBag<List<Copy>>();
        var all = groups.SelectMany((g, i) => g.Select(f => (Group: i, File: f))).ToList();
        var keys = new string?[all.Count];
        Parallel.For(0, all.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop }, i => keys[i] = key(all[i].File));
        foreach (var g in all.Select((x, i) => (x.Group, x.File, Key: keys[i])).Where(x => x.Key is not null).GroupBy(x => (x.Group, x.Key)))
        {
            // two names of one and the same file (a hard link) waste nothing
            var files = g.Select(x => x.File).DistinctBy(f => Identity(f.Path)).ToList();
            if (files.Count > 1) found.Add(files);
        }
        return [.. found];
    }

    private static string? Hash(Copy f, int ends, Progress at, CancellationToken stop)
    {
        try
        {
            using var s = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, ends > 0 ? FileOptions.RandomAccess : FileOptions.SequentialScan);
            if (s.Length != f.Size) return null;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var room = new byte[ends > 0 ? ends : 1 << 20];
            void Some(long most)
            {
                for (int n; most > 0 && (n = s.Read(room, 0, (int)Math.Min(room.Length, most))) > 0; most -= n)
                {
                    stop.ThrowIfCancellationRequested();
                    sha.AppendData(room, 0, n);
                    Interlocked.Add(ref at.Done, n);
                }
            }
            if (ends == 0 || f.Size <= 2 * ends) Some(f.Size);
            else { Some(ends); s.Position = f.Size - ends; Some(ends); }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static (uint, uint, uint, string) Identity(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (GetFileInformationByHandle(h, out var i)) return (i.Volume, i.High, i.Low, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (0, 0, 0, path);
    }

    /// <summary>Still what it was when it was found.</summary>
    public static bool Unchanged(Copy f) => new FileInfo(f.Path) is { Exists: true } i && i.Length == f.Size && i.LastWriteTimeUtc == f.Modified;

    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public uint Attributes; public long Created, Read, Written; public uint Volume, SizeHigh, SizeLow, Links, High, Low; }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out Info info);
}
