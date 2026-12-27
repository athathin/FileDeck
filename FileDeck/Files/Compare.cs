using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using FileDeck.Shell;

namespace FileDeck.Files;

internal enum Which { OnlyLeft, OnlyRight, LeftNewer, RightNewer, Different }
internal enum Way { ToRight, Both, Mirror }

/// <summary>What two folders have in common, and what they don't.</summary>
internal static class Compare
{
    public readonly record struct Side(long Size, DateTime Modified);
    /// <summary>A file by its way below both folders. A side that hasn't got it is null.</summary>
    public sealed record Difference(string Below, Which Which, Side? Left, Side? Right);
    public sealed record Result(List<Difference> All, long Same, List<string> FoldersLeft, List<string> FoldersRight, int LeftOut);

    private sealed class Listed
    {
        public readonly ConcurrentDictionary<string, Side> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly ConcurrentDictionary<string, bool> Folders = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Links, cloud files, and what Windows keeps for itself: neither copied nor missed.</summary>
        public readonly ConcurrentDictionary<string, bool> Out = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A folder that can't be read ends it all: its files would seem to be missing, and an exact copy would delete them.</summary>
    private static Listed List(string root, Action<int> count, CancellationToken stop)
    {
        var all = new Listed();
        var cut = root.TrimEnd('\\').Length + 1;
        Fast.Walk([root], Fast.Threads, stop, (dir, next) =>
        {
            var n = 0;
            foreach (var (path, size, time, folder, a) in new FileSystemEnumerable<(string, long, DateTime, bool, FileAttributes)>(dir, (ref FileSystemEntry e) => (e.ToFullPath(), e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.UtcDateTime, e.IsDirectory, e.Attributes), Fast.Everything))
            {
                n++;
                var below = path[cut..];
                if (Fast.Odd(a) || below.EndsWith(Fast.Part, StringComparison.Ordinal) || dir.Length <= 3 && folder && Path.GetFileName(path) is "$RECYCLE.BIN" or "$Recycle.Bin" or "System Volume Information") all.Out[below] = true;
                else if (folder) { all.Folders[below] = true; next(path); }
                else all.Files[below] = new(size, time);
            }
            count(n);
        });
        return all;
    }

    public static Result Folders(string left, string right, Action<int> count, CancellationToken stop)
    {
        var other = Task.Run(() => List(right, count, stop), stop);
        Listed l, r;
        try { l = List(left, count, stop); }
        finally { try { other.Wait(CancellationToken.None); } catch (AggregateException) { } }
        r = other.GetAwaiter().GetResult();
        bool Out(string below)
        {
            if (l.Out.IsEmpty && r.Out.IsEmpty) return false;
            for (var at = below; at.Length > 0; at = at.LastIndexOf('\\') is > 0 and var i ? at[..i] : "") if (l.Out.ContainsKey(at) || r.Out.ContainsKey(at)) return true;
            return false;
        }
        var all = new List<Difference>();
        long same = 0;
        foreach (var (below, a) in l.Files)
        {
            if (Out(below)) continue;
            if (!r.Files.TryGetValue(below, out var b)) { all.Add(new(below, Which.OnlyLeft, a, null)); continue; }
            // sticks and memory cards know the time only to two seconds
            var by = (a.Modified - b.Modified).TotalSeconds;
            if (Math.Abs(by) <= 2) { if (a.Size == b.Size) same++; else all.Add(new(below, Which.Different, a, b)); }
            else all.Add(new(below, by > 0 ? Which.LeftNewer : Which.RightNewer, a, b));
        }
        foreach (var (below, b) in r.Files) if (!l.Files.ContainsKey(below) && !Out(below)) all.Add(new(below, Which.OnlyRight, null, b));
        all.Sort((x, y) => Listing.Natural(x.Below, y.Below));
        return new(all, same, [.. l.Folders.Keys.Where(f => !r.Folders.ContainsKey(f) && !Out(f))], [.. r.Folders.Keys.Where(f => !l.Folders.ContainsKey(f) && !Out(f))], l.Out.Count + r.Out.Count);
    }

    internal enum Act { None, Right, Left, Delete }

    /// <summary>What a difference leads to; and whether that is wanted without being asked for.</summary>
    public static (Act Act, bool On) Do(Difference d, Way way) => way switch
    {
        Way.ToRight => d.Which switch { Which.OnlyLeft or Which.LeftNewer => (Act.Right, true), Which.OnlyRight => (Act.None, false), _ => (Act.Right, false) },
        Way.Mirror => d.Which == Which.OnlyRight ? (Act.Delete, true) : (Act.Right, true),
        _ => d.Which switch { Which.OnlyLeft or Which.LeftNewer => (Act.Right, true), Which.OnlyRight or Which.RightNewer => (Act.Left, true), _ => (Act.Right, false) }
    };
}
