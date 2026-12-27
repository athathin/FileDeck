using System.Collections.Concurrent;
using System.IO;
using System.Text;
using FileDeck.Shell;

namespace FileDeck.Files;

/// <summary>
/// Places that are no folders of a disk, as FileDeck shows them: the Recycle Bin, phones, the network. The bin is read from its
/// own notes; the others through Windows' shell, whose names for things ("::{…}\…") serve as their paths.
/// </summary>
internal static class Far
{
    public const string Bin = "bin:", Phones = "phones:", Network = "network:";

    private static readonly ConcurrentDictionary<string, (string Name, string Parent)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Something only the shell can reach (a phone's folder, a file on it).</summary>
    public static bool Shell(string path) => path.StartsWith("::", StringComparison.Ordinal);
    private static bool Computer(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) && path.Length > 2 && path.TrimEnd('\\').LastIndexOf('\\') == 1;
    /// <summary>A page of real files from several folders: those of a colour, those of a library.</summary>
    public static bool Gathered(string path) => Tags.Is(path) || Library.Is(path);
    public static bool Is(string path) => path is Bin or Phones or Network or Library.All || Arc.Is(path) || Gathered(path) || Shell(path) || Computer(path);

    public static string NameOf(string path) => path switch
    {
        Bin => "Recycle Bin", Phones => "Phones", Network => "Network",
        _ when Arc.Is(path) => Arc.NameOf(path),
        _ when Tags.Is(path) => Tags.NameOf(path),
        _ when path == Library.All || Library.Is(path) => Library.NameOf(path),
        _ => Known.TryGetValue(path, out var k) ? k.Name : Computer(path) ? path.Trim('\\') : "Folder"
    };

    public static string? Parent(string path) => path is Bin or Phones or Network or Library.All || Tags.Is(path) ? null : Library.Is(path) ? Library.All : Arc.Is(path) ? Arc.Parent(path) : Known.TryGetValue(path, out var k) ? k.Parent : Computer(path) ? Network : Phones;

    public static string Glyph(string path) => path switch { Bin => G.Bin, Phones => G.Phone, Network => G.Network, _ when Arc.Is(path) => Arc.InsideOf(path).Length == 0 ? G.Zip : G.Folder, _ when Tags.Is(path) => G.Tag, _ when path == Library.All || Library.Is(path) => G.Library, _ => Computer(path) ? G.Desktop : G.Folder };

    /// <summary>Those worth opening again another day; a phone may not be there.</summary>
    public static bool Lasting(string path) => !Shell(path) && !(Arc.Is(path) && path.StartsWith(Arc.Temp, StringComparison.OrdinalIgnoreCase));

    public static List<Entry> Read(string path, CancellationToken stop) => path switch
    {
        Bin => ReadBin(),
        _ when Arc.Is(path) => Arc.List(path),
        _ when Tags.Is(path) => [.. Tags.With(Tags.Bit(Tags.NameOf(path))).Select(Entry.At).OfType<Entry>()],
        Library.All => Library.List(),
        _ when Library.Is(path) => Library.Read(path, stop),
        Phones => [.. Mirrors(), .. Inside("shell:MyComputerFolder", Phones, stop, devices: true)],
        Network => Inside("shell:NetworkPlacesFolder", Network, stop),
        _ => Inside(path, path, stop)
    };

    /// <summary>Phones that Windows itself keeps as a folder ("Link to Windows"): those are there without a cable.</summary>
    private static IEnumerable<Entry> Mirrors()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "CrossDevice");
        string[] all;
        try { all = Directory.GetDirectories(root); } catch { yield break; }
        foreach (var d in all)
            if (!Path.GetFileName(d).StartsWith('.') && Entry.At(d) is { } e) yield return e;
    }

    private static List<Entry> Inside(string of, string parent, CancellationToken stop, bool devices = false) => Com.Apart(() =>
    {
        const uint folder = 0x20000000, onDisk = 0x40000000, stream = 0x400000;
        var list = new List<Entry>();
        var all = (IEnumShellItems)Com.Item<IShellItem>(of).BindToHandler(IntPtr.Zero, Com.EnumItems, typeof(IEnumShellItems).GUID);
        while (all.Next(1, out var item, out var got) == 0 && got == 1)
        {
            stop.ThrowIfCancellationRequested();
            item.GetAttributes(folder | onDisk | stream, out var a);
            if (devices && ((a & onDisk) != 0 || (a & folder) == 0)) continue;
            var (path, name) = (item.GetDisplayName(0x80028000), item.GetDisplayName(0));
            var more = item as IShellItem2;
            long size = 0;
            var time = default(System.Runtime.InteropServices.ComTypes.FILETIME);
            if (more is not null && more.GetUInt64(Com.Size, out var s) >= 0) size = (long)s;
            var dated = more is not null && more.GetFileTime(Com.Modified, out time) >= 0;
            var isFolder = (a & folder) != 0 && (a & stream) == 0;
            Known[path] = (name, parent);
            list.Add(Entry.Make(path, name, isFolder, size, dated ? DateTime.FromFileTime((long)time.dwHighDateTime << 32 | (uint)time.dwLowDateTime) : default, Shell(path) ? FileAttributes.Offline | FileAttributes.ReadOnly : FileAttributes.Normal));
        }
        return list;
    }).GetAwaiter().GetResult();

    // ---------- the Recycle Bin ----------

    private static readonly string Sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "";

    public static List<string> Bins()
    {
        var all = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
            try { if (d.DriveType == DriveType.Fixed && Path.Combine(d.Name, "$Recycle.Bin", Sid) is var b && Directory.Exists(b)) all.Add(b); } catch { }
        return all;
    }

    /// <summary>A thing lying in the bin, wherever it is shown.</summary>
    public static bool Binned(string path) => path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase);

    public static string NoteOf(string thing) => Path.Combine(Path.GetDirectoryName(thing)!, "$I" + Path.GetFileName(thing)[2..]);

    /// <summary>What is in the bins of all drives, by the names and folders it had. <see cref="Entry.Modified"/> is when it was deleted.</summary>
    private static List<Entry> ReadBin()
    {
        var list = new List<Entry>();
        foreach (var bin in Bins())
            foreach (var note in Directory.GetFiles(bin, "$I*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
                try
                {
                    var thing = Path.Combine(bin, "$R" + Path.GetFileName(note)[2..]);
                    if ((Entry.At(thing) ?? Again(thing)) is not { } e || Note(Patient(note)) is not var (was, size, when)) continue;
                    list.Add(Entry.Make(thing, Path.GetFileName(was) is { Length: > 0 } n ? n : was, e.Folder, size, when, FileAttributes.Normal, Path.GetDirectoryName(was) ?? ""));
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return list;
    }

    private static Entry? Again(string thing) { Thread.Sleep(15); return Entry.At(thing); }

    /// <summary>A virus scanner may just be looking at it; the thing itself mustn't vanish from the list for that.</summary>
    private static byte[] Patient(string note)
    {
        for (var tries = 0; ; tries++)
            try
            {
                using var f = new FileStream(note, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                var b = new byte[Math.Min(f.Length, 70_000)];
                f.ReadExactly(b);
                return b;
            }
            catch (IOException) when (tries < 5 && File.Exists(note)) { Thread.Sleep(20); }
    }

    /// <summary>Reads what Windows (or <see cref="Fast.Note"/>) wrote beside a deleted thing; before Windows 10 the name had a fixed room.</summary>
    internal static (string Was, long Size, DateTime When)? Note(byte[] b)
    {
        if (b.Length < 28) return null;
        var from = BitConverter.ToInt64(b) switch { 1 => 24, 2 => 28, _ => -1 };
        if (from < 0) return null;
        var name = Encoding.Unicode.GetString(b, from, (b.Length - from) & ~1).Split('\0')[0];
        try { return name.Length < 3 ? null : (name, BitConverter.ToInt64(b, 8), DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16)).ToLocalTime()); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
