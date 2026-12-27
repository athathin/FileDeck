using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Text;

namespace FileDeck.Files;

internal static class Search
{
    public const int Most = 5000;

    /// <summary>A folder that only stands for another place (a junction, a symbolic link), and not one of OneDrive's.</summary>
    public static bool IsLink(ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) != 0 && ((int)e.Attributes & 0x400000) == 0 && Target(e.ToFullPath());

    private static bool Target(string path)
    {
        try { return new DirectoryInfo(path).LinkTarget is not null; }
        catch { return true; }
    }

    /// <summary>Goes through a folder with several hands, what is near first. <paramref name="found"/> gets a handful at a time.
    /// False when there was more than fits.</summary>
    public static bool Below(IEnumerable<string> roots, Query q, Action<List<Entry>> found, CancellationToken stop, int most = Most)
    {
        var s = Store.Current;
        // what has a colour is on a list: no disk has to be gone through
        if (q.Tagged != 0)
        {
            var under = roots.Select(r => r.TrimEnd('\\') + "\\").ToList();
            var all = Tags.With(q.Tagged).Where(p => under.Exists(r => p.StartsWith(r, StringComparison.OrdinalIgnoreCase))).Select(Entry.At).OfType<Entry>().Where(e => Listing.Shown(e.Attributes, s) && q.Fits(e) && q.FitsInside(e)).Take(most).ToList();
            found(all);
            return all.Count < most;
        }
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true, BufferSize = 32 * 1024 };
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var gate = new Lock();
        var some = new List<Entry>();
        var n = 0;
        long at = 0;
        void Put(Entry e) { lock (gate) if (n < most) { some.Add(e); if (++n >= most) enough.Cancel(); } }
        try
        {
            Shell.Fast.Walk(roots, Math.Clamp(Environment.ProcessorCount, 4, 16), enough.Token, (dir, next) =>
            {
                var folders = new List<string>();
                var here = new List<Entry>();
                try
                {
                    here.AddRange(new FileSystemEnumerable<Entry>(dir, (ref FileSystemEntry e) => Entry.From(ref e), options)
                    {
                        ShouldIncludePredicate = (ref FileSystemEntry e) =>
                        {
                            if (!Listing.Shown(e.Attributes, s)) return false;
                            if (e.IsDirectory && !IsLink(ref e)) folders.Add(e.ToFullPath());
                            return q.Fits(ref e);
                        }
                    });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (!q.Inside) here.ForEach(Put);
                else if (here.Count > 0) Parallel.ForEach(here, (e, state) => { if (enough.IsCancellationRequested) state.Stop(); else if (q.FitsInside(e)) Put(e); });
                folders.ForEach(next);
                List<Entry>? now = null;
                lock (gate)
                {
                    // the first ones at once, then every now and then
                    if (some.Count > 0 && Environment.TickCount64 - at >= 100) (now, some, at) = (some, [], Environment.TickCount64);
                    if (now is not null) found(now);
                }
            });
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        if (some.Count > 0) found(some);
        return n < most;
    }

    /// <summary>On the whole PC: from BarDeck's list where it can answer, else through the disks. Says where it is from.</summary>
    public static string Everywhere(Query q, string text, Action<List<Entry>> found, CancellationToken stop)
    {
        // the list knows names only; for the rest it gives what may fit, as long as that is all of it
        const int best = 500, may = 5000;   // (BarDeck gives no more than that)
        if (!q.Inside && q.Tagged == 0 && (q.Plain ? text : q.Sure) is { Length: > 1 } ask && BarNames.Find(ask, q.Plain ? best : may) is { } names && (q.Plain || names.Count < may))
        {
            stop.ThrowIfCancellationRequested();
            var s = Store.Current;
            var all = names.AsParallel().AsOrdered().WithCancellation(stop).Select(Entry.At).OfType<Entry>().Where(e => Listing.Shown(e.Attributes, s) && (q.Plain || q.Fits(e))).Take(Most).ToList();
            found(all);
            return q.Plain && names.Count >= best ? $"The {best} best matches, from BarDeck's list of all files" : "From BarDeck's list of all files";
        }
        return Below(Disks(), q, found, stop) ? "" : $"Only the first {Most:N0} are shown";
    }

    public static IEnumerable<string> Disks()
    {
        foreach (var d in DriveInfo.GetDrives())
            if (d.DriveType == DriveType.Fixed) yield return d.Name;
    }
}

/// <summary>
/// BarDeck's list of every file on the PC, asked through a small helper of it (<c>bardeck.exe --names</c>: a line in, paths out,
/// an empty line at the end). It reads what changed since the list was made, so new files are found too. The helper ends a
/// minute after the last question. Without BarDeck, or without its list, the disks are gone through instead.
/// </summary>
internal static class BarNames
{
    private static readonly Lock Gate = new();
    private static Process? _helper;
    private static Timer? _rest;
    private static long _notBefore;

    private static string? Exe
    {
        get
        {
            if (Environment.GetEnvironmentVariable("FILEDECK_BARDECK") is { Length: > 0 } test) return File.Exists(test) ? test : null;
            var family = Path.GetDirectoryName(Path.GetDirectoryName(Environment.ProcessPath));
            var exe = family is null ? null : Path.Combine(family, "BarDeck", "bardeck.exe");
            return File.Exists(exe) ? exe : null;
        }
    }

    /// <summary>The best names first; null when there is no list to ask. Not for the window's thread.</summary>
    public static List<string>? Find(string query, int max)
    {
        lock (Gate)
        {
            if (Environment.TickCount64 < _notBefore) return null;
            try
            {
                if (_helper is null or { HasExited: true })
                {
                    _helper?.Dispose();
                    _helper = null;
                    if (Exe is not { } exe) return null;
                    _helper = Process.Start(new ProcessStartInfo(exe, "--names")
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                        StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
                    });
                    if (_helper is null) return null;
                }
                _helper.StandardInput.WriteLine($"{max} {query.ReplaceLineEndings(" ")}");
                _helper.StandardInput.Flush();
                var list = new List<string>();
                while (true)
                {
                    var line = _helper.StandardOutput.ReadLine();
                    if (line is null) { _notBefore = Environment.TickCount64 + 30_000; Stop(); return null; }   // an older BarDeck, no list, or one it is just making anew
                    if (line.Length == 0) break;
                    list.Add(line);
                }
                _rest ??= new Timer(_ => { lock (Gate) Stop(); });
                _rest.Change(60_000, Timeout.Infinite);
                return list;
            }
            catch (Exception e)
            {
                Log.Write(e, "BarDeck's list");
                Stop();
                return null;
            }
        }
    }

    /// <summary>With its input closed the helper ends by itself.</summary>
    private static void Stop()
    {
        try { _helper?.StandardInput.Close(); } catch { }
        _helper?.Dispose();
        _helper = null;
    }

    /// <summary>Its list may have been made since: ask again next time.</summary>
    public static void TryAgain() => _notBefore = 0;
}
