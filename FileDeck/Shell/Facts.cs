using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FileDeck.Files;

namespace FileDeck.Shell;

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(); void GetAt();
    [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    [PreserveSig] int SetValue(in PropertyKey key, in PropVariant value);
    [PreserveSig] int Commit();
}

[ComImport, Guid("c8e2d566-186e-4d49-bf41-6909ead56acc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStoreCapabilities { [PreserveSig] int IsPropertyWritable(in PropertyKey key); }

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant { public ushort Kind, A, B, C; public IntPtr Value, More; }

/// <summary>
/// What files say about themselves (a song's artist, a photo's size), through Windows' own readers. It is read by a thread apart
/// for the rows on the screen, and for a whole folder only when the list is sorted by it.
/// </summary>
internal static class Facts
{
    public sealed record Column(SortBy By, string Label, double Width, string Property);
    private sealed record Field(string Property, string Label);

    /// <summary>The columns beyond the usual ones, in the order they stand.</summary>
    public static readonly Column[] Columns =
    [
        new(SortBy.Created, "Date created", 136, ""),
        new(SortBy.Taken, "Date taken", 136, "System.Photo.DateTaken"),
        new(SortBy.Dimensions, "Dimensions", 104, "System.Image.HorizontalSize"),
        new(SortBy.Length, "Length", 72, "System.Media.Duration"),
        new(SortBy.Title, "Title", 170, "System.Title"),
        new(SortBy.Artist, "Artist", 150, "System.Music.Artist"),
        new(SortBy.Album, "Album", 150, "System.Music.AlbumTitle"),
        new(SortBy.Track, "Track", 56, "System.Music.TrackNumber"),
        new(SortBy.Genre, "Genre", 100, "System.Music.Genre"),
        new(SortBy.Year, "Year", 56, "System.Media.Year"),
        new(SortBy.Rate, "Bit rate", 80, "System.Audio.EncodingBitrate"),
        new(SortBy.Camera, "Camera", 130, "System.Photo.CameraModel"),
        new(SortBy.Author, "Author", 130, "System.Author"),
        new(SortBy.Pages, "Pages", 60, "System.Document.PageCount"),
        new(SortBy.Keywords, "Tags", 130, "System.Keywords"),
    ];

    /// <summary>Read from the file itself, and not from its folder.</summary>
    public static bool Read(SortBy by) => by >= SortBy.Taken;

    /// <summary>One value: as it is shown, and as it is sorted (numbers) when it isn't by its text.</summary>
    public readonly record struct Fact(string Text, long Weight);
    public sealed class Of : Dictionary<SortBy, Fact>;

    private static readonly Of None = [];
    private static readonly ConcurrentDictionary<string, (long Stamp, Of Facts)> Known = new(StringComparer.OrdinalIgnoreCase);

    private static bool Can(Entry e) => !e.Folder && !e.Online && !Far.Is(e.Path);
    private static long Stamp(Entry e) => e.Modified.Ticks ^ e.Size;

    /// <summary>For a cell: empty until it is known, and then the cell is told.</summary>
    public static string Text(Entry e, SortBy by)
    {
        if (by == SortBy.Created) return Fmt.Date(e.Created);
        if (e.Facts is null)
        {
            if (!Can(e)) e.Facts = None;
            else if (Known.TryGetValue(e.Path, out var k) && k.Stamp == Stamp(e)) e.Facts = k.Facts;
            else if (!e.FactsAsked)
            {
                e.FactsAsked = true;
                var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                Pictures.Ask(() => { Fill(e); ui.BeginInvoke(() => { e.FactsAsked = false; e.Tell("Item[]"); }, System.Windows.Threading.DispatcherPriority.Background); }, () => ui.BeginInvoke(() => e.FactsAsked = false));
            }
        }
        return e.Facts is { } f && f.TryGetValue(by, out var x) ? x.Text : "";
    }

    private static void Fill(Entry e)
    {
        if (e.Facts is not null) return;
        if (!Can(e)) { e.Facts = None; return; }
        var stamp = Stamp(e);
        if (Known.TryGetValue(e.Path, out var k) && k.Stamp == stamp) { e.Facts = k.Facts; return; }
        var facts = Look(e.Path);
        if (Known.Count > 50_000) Known.Clear();
        Known[e.Path] = (stamp, facts);
        e.Facts = facts;
    }

    /// <summary>All of a folder, before it can be sorted. A few threads of the kind Windows' readers want.</summary>
    public static void Fill(IReadOnlyList<Entry> all, CancellationToken stop = default)
    {
        var next = -1;
        var threads = Enumerable.Range(0, Math.Clamp(all.Count / 20, 1, 6)).Select(_ =>
        {
            var t = new Thread(() => { while (!stop.IsCancellationRequested && Interlocked.Increment(ref next) is var i && i < all.Count) Fill(all[i]); }) { IsBackground = true, Name = "facts" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return t;
        }).ToList();
        foreach (var t in threads) t.Join();
        stop.ThrowIfCancellationRequested();
    }

    /// <summary>Everything the columns can show of one file.</summary>
    public static Of Look(string path)
    {
        var facts = new Of();
        if (Open(path, 0) is not { } store) return facts;
        try
        {
            foreach (var c in Columns)
            {
                if (c.Property.Length == 0) continue;
                Fact? f = c.By switch
                {
                    SortBy.Taken => Time(store, c.Property) is > 0 and var t && DateTime.FromFileTime(t) is var d ? new(Fmt.Date(d), t) : null,
                    SortBy.Dimensions => Size(store),
                    SortBy.Length => Number(store, c.Property) is > 0 and var n ? new(Duration(TimeSpan.FromTicks(n)), n) : null,
                    SortBy.Rate => Number(store, c.Property) is > 0 and var n ? new($"{n / 1000:N0} kbit/s", n) : null,
                    SortBy.Track or SortBy.Year or SortBy.Pages => Number(store, c.Property) is > 0 and var n ? new(n.ToString(), n) : null,
                    _ => Words(store, c.Property) is { Length: > 0 } s ? new(s, 0) : null
                };
                if (f is { } value) facts[c.By] = value;
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException) { }
        finally { Marshal.FinalReleaseComObject(store); }
        return facts;
    }

    internal static string Duration(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : t.ToString(@"m\:ss");

    private static Fact? Size(IPropertyStore s)
    {
        foreach (var (w, h) in new[] { ("System.Image.HorizontalSize", "System.Image.VerticalSize"), ("System.Video.FrameWidth", "System.Video.FrameHeight") })
            if (Number(s, w) is > 0 and var x && Number(s, h) is > 0 and var y) return new($"{x} × {y}", x * y);
        return null;
    }

    public static int Compare(Entry a, Entry b, SortBy by)
    {
        if (by == SortBy.Created) return a.Created.CompareTo(b.Created);
        var (x, y) = (a.Facts?.GetValueOrDefault(by) ?? default, b.Facts?.GetValueOrDefault(by) ?? default);
        return x.Weight != y.Weight ? x.Weight.CompareTo(y.Weight) : string.Compare(x.Text ?? "", y.Text ?? "", StringComparison.CurrentCultureIgnoreCase);
    }

    // ---------- changing them ----------

    private static readonly Field Title = new("System.Title", "Title"), Author = new("System.Author", "Author"), Tags = new("System.Keywords", "Tags"), Comment = new("System.Comment", "Comment");
    private static readonly Field[] Song = [Title, new("System.Music.Artist", "Artist"), new("System.Music.AlbumTitle", "Album"), new("System.Music.TrackNumber", "Track"), new("System.Media.Year", "Year"), new("System.Music.Genre", "Genre"), Comment];
    private static readonly Field[] Photo = [Title, Tags, Author, Comment], Film = [Title, new("System.Media.Year", "Year"), Comment], Office = [Title, Author, Tags, Comment];

    private static Field[]? FieldsOf(string extension) => extension switch
    {
        ".mp3" or ".m4a" or ".wma" or ".flac" => Song,
        ".jpg" or ".jpeg" or ".tif" or ".tiff" => Photo,
        ".mp4" or ".m4v" or ".mov" or ".wmv" => Film,
        ".docx" or ".xlsx" or ".pptx" => Office,
        _ => null
    };

    /// <summary>A file of a kind whose details Windows can write.</summary>
    public static bool Editable(Entry e) => Can(e) && FieldsOf(e.Extension) is not null;

    /// <summary>What can be changed about it, and what it is now. Several values are parted by "; ".</summary>
    public static Task<List<(string Property, string Label, string Value)>> Details(Entry e) => Com.Apart(() =>
    {
        var all = new List<(string, string, string)>();
        if (Open(e.Path, 0) is not { } store) return all;
        try
        {
            var can = store as IPropertyStoreCapabilities;
            foreach (var f in FieldsOf(e.Extension) ?? [])
                if (can?.IsPropertyWritable(Key(f.Property)) is null or 0) all.Add((f.Property, f.Label, Words(store, f.Property) ?? ""));
        }
        finally { Marshal.FinalReleaseComObject(store); }
        return all;
    });

    /// <summary>Writes details into the file; the answer is what went wrong, if anything.</summary>
    public static Task<string?> Change(string path, IReadOnlyList<(string Property, string Value)> changes) => Com.Apart(() =>
    {
        var hr = SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 2, typeof(IPropertyStore).GUID, out var o);
        if (hr < 0 || o is not IPropertyStore store) return Why(hr);
        try
        {
            foreach (var (property, value) in changes)
            {
                var v = default(PropVariant);
                try
                {
                    var key = Key(property);
                    if (value.Trim().Length > 0)
                    {
                        (v.Kind, v.Value) = (31, Marshal.StringToCoTaskMemUni(value.Trim()));
                        if (PSCoerceToCanonicalValue(key, ref v) < 0) return $"\"{value}\" doesn't fit there.";
                    }
                    if ((hr = store.SetValue(key, v)) < 0) return Why(hr);
                }
                finally { PropVariantClear(ref v); }
            }
            hr = store.Commit();
            Known.TryRemove(path, out _);
            return hr < 0 ? Why(hr) : null;
        }
        finally { Marshal.FinalReleaseComObject(store); }
        static string Why(int hr) => hr switch
        {
            unchecked((int)0x80070020) or unchecked((int)0x80030020) or unchecked((int)0x80030021) => "Another program is using the file.",
            unchecked((int)0x80070005) or unchecked((int)0x80030005) => "Windows doesn't let FileDeck write to it. It may be write-protected.",
            _ => Marshal.GetExceptionForHR(hr)?.Message ?? "Windows couldn't write to this file."
        };
    });

    // ---------- Windows' side ----------

    private static readonly ConcurrentDictionary<string, PropertyKey> Keys = new();
    private static PropertyKey Key(string name) => Keys.GetOrAdd(name, static n => PSGetPropertyKeyFromName(n, out var k) >= 0 ? k : default);

    private static IPropertyStore? Open(string path, int flags)
    {
        try { return SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, flags, typeof(IPropertyStore).GUID, out var o) >= 0 ? o as IPropertyStore : null; }
        catch (Exception e) when (e is COMException or InvalidCastException) { return null; }
    }

    private static T? Get<T>(IPropertyStore s, string property, Func<PropVariant, T?> take)
    {
        if (s.GetValue(Key(property), out var v) < 0) return default;
        try { return v.Kind == 0 ? default : take(v); }
        finally { PropVariantClear(ref v); }
    }

    private static string? Words(IPropertyStore s, string property) => Get(s, property, v =>
    {
        if (PropVariantToStringAlloc(v, out var p) < 0) return null;
        try { return Marshal.PtrToStringUni(p)?.Trim(); }
        finally { Marshal.FreeCoTaskMem(p); }
    });

    private static long Number(IPropertyStore s, string property) => Get(s, property, v => PropVariantToUInt64(v, out var n) >= 0 ? (long)n : 0);
    private static long Time(IPropertyStore s, string property) => Get(s, property, v => PropVariantToFileTime(v, 0, out var t) >= 0 ? t : 0);

    /// <summary>A number Windows knows about a file or folder, such as whether OneDrive is done with it.</summary>
    public static long Number(string path, string property)
    {
        if (Open(path, 0) is not { } s) return 0;
        try { return Number(s, property); }
        finally { Marshal.FinalReleaseComObject(s); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bind, int flags, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? store);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    private static extern int PSGetPropertyKeyFromName(string name, out PropertyKey key);
    [DllImport("propsys.dll")]
    private static extern int PSCoerceToCanonicalValue(in PropertyKey key, ref PropVariant value);
    [DllImport("propsys.dll")]
    private static extern int PropVariantToStringAlloc(in PropVariant value, out IntPtr text);
    [DllImport("propsys.dll")]
    private static extern int PropVariantToUInt64(in PropVariant value, out ulong number);
    [DllImport("propsys.dll")]
    private static extern int PropVariantToFileTime(in PropVariant value, int kind, out long time);
    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}
