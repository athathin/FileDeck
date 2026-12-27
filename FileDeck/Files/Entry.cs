using System.ComponentModel;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace FileDeck.Files;

/// <summary>One file or folder in a list.</summary>
internal sealed class Entry : INotifyPropertyChanged
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public bool Folder { get; init; }
    public long Size { get; private set; }
    public DateTime Modified { get; private set; }
    public DateTime Created { get; private init; }
    public FileAttributes Attributes { get; private set; }

    /// <summary>Only in the cloud: looking inside would download it.</summary>
    public bool Online => ((int)Attributes & (0x1000 | 0x40000 | 0x400000)) != 0;
    public string Extension => Folder ? "" : System.IO.Path.GetExtension(Name).ToLowerInvariant();
    public string Display => Folder || Store.Current.ShowExtensions && Extension != ".lnk" || Name.LastIndexOf('.') is <= 0 ? Name : System.IO.Path.GetFileNameWithoutExtension(Name);
    public string SizeText => Folder ? Inside < 0 ? "" : Fmt.Size(Inside) : Fmt.Size(Size);
    /// <summary>What a folder holds, once it was counted; -1 before.</summary>
    public long Inside { get; set { if (field == value) return; field = value; Tell(nameof(SizeText)); } } = -1;
    public long Weight => Folder ? Math.Max(0, Inside) : Size;
    /// <summary>Against the largest one in the list, for the bar under the size.</summary>
    public double Share { get; set { if (Math.Abs(field - value) < 0.004) return; field = value; Tell(nameof(Bar)); } }
    public double Bar => Store.Current.FolderSizes ? Share * 76 : 0;
    /// <summary>What the file says about itself, for the column of that name.</summary>
    public string this[SortBy column] => Shell.Facts.Text(this, column);
    internal Shell.Facts.Of? Facts;
    internal bool FactsAsked, CloudAsked;
    internal long CloudState;
    /// <summary>For files OneDrive and the like look after.</summary>
    public Cloud.Sign? Cloud => Files.Cloud.Of(this);
    public ImageSource? Dots => Tags.Dots(Tags.Of(Path));
    public string DateText => Fmt.Date(Modified);
    public string Type => Folder ? "Folder" : Shell.Pictures.TypeName(Extension);
    /// <summary>For things in the bin: the folder they were in.</summary>
    private string? Was { get; init; }
    public string Where => Was ?? (Far.Is(Path) ? Far.Parent(Path) ?? "" : System.IO.Path.GetDirectoryName(Path) ?? "");
    /// <summary>For the results of a search: the folder it began in. The way there is the same for all of them.</summary>
    public string? Root { get; set; }
    public string Below => Root is null ? Where : Where.Length > Root.Length ? Where[Root.Length..].TrimStart('\\') : "Right here";
    public double Opacity => Shell.Clips.IsCut(Path) ? 0.45 : (Attributes & FileAttributes.Hidden) != 0 ? 0.6 : 1;
    public ImageSource? Icon => Shell.Pictures.Icon(this);
    public ImageSource? Thumb => Shell.Pictures.Thumb(this);

    /// <summary>Kept by <see cref="Shell.Pictures"/>.</summary>
    internal ImageSource? ThumbNow;
    internal int ThumbSize;
    internal bool ThumbAsked;

    /// <summary>Its name is being typed.</summary>
    public bool Editing { get; set { field = value; Tell(nameof(Editing)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Tell(string? property) => PropertyChanged?.Invoke(this, new(property));

    /// <summary>Takes over what is new about it; true when anything was.</summary>
    public bool Take(Entry now)
    {
        if (Size == now.Size && Modified == now.Modified && Attributes == now.Attributes) return false;
        if (Modified != now.Modified || Size != now.Size) (ThumbNow, ThumbAsked, Facts) = (null, false, now.Facts);
        CloudAsked = false;
        (Size, Modified, Attributes) = (now.Size, now.Modified, now.Attributes);
        Tell(null);
        return true;
    }

    internal static Entry From(ref FileSystemEntry e) => new()
    {
        Path = e.ToFullPath(),
        Name = e.FileName.ToString(),
        Folder = e.IsDirectory,
        Size = e.IsDirectory ? 0 : e.Length,
        Modified = e.LastWriteTimeUtc.LocalDateTime,
        Created = e.CreationTimeUtc.LocalDateTime,
        Attributes = e.Attributes,
    };

    /// <summary>For what isn't an ordinary file on a disk.</summary>
    internal static Entry Make(string path, string name, bool folder, long size, DateTime modified, FileAttributes attributes, string? was = null) =>
        new() { Path = path, Name = name, Folder = folder, Size = size, Modified = modified, Created = modified, Attributes = attributes, Was = was };

    /// <summary>Null when there is no such thing (any more).</summary>
    public static Entry? At(string path)
    {
        try
        {
            var i = new FileInfo(path);
            var a = i.Attributes;
            if ((int)a == -1) return null;
            var folder = (a & FileAttributes.Directory) != 0;
            return new()
            {
                Path = path, Name = i.Name.Length > 0 ? i.Name : path, Folder = folder, Size = folder ? 0 : i.Length,
                Modified = i.LastWriteTime, Created = i.CreationTime, Attributes = a,
            };
        }
        catch { return null; }
    }
}

/// <summary>Reading a folder, and the order its things are shown in.</summary>
internal static class Listing
{
    /// <summary>Hidden files, unless wanted; those Windows protects (hidden and system) have a switch of their own.</summary>
    public static bool Shown(FileAttributes a, Settings s)
    {
        if ((a & FileAttributes.Hidden) == 0) return true;
        return (a & FileAttributes.System) != 0 ? s.ShowSystem : s.ShowHidden;
    }

    /// <summary>Everything in a folder; throws when it can't be read.</summary>
    public static List<Entry> Read(string path, CancellationToken stop)
    {
        if (Far.Is(path)) return Far.Read(path, stop);
        var s = Store.Current;
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };
        var all = new FileSystemEnumerable<Entry>(path, (ref FileSystemEntry e) => Entry.From(ref e), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => Shown(e.Attributes, s)
        };
        var list = new List<Entry>();
        foreach (var e in all)
        {
            stop.ThrowIfCancellationRequested();
            list.Add(e);
        }
        return list;
    }

    /// <summary>Sorts a folder, after reading from its files what that takes. Not for the window's thread.</summary>
    public static void Arrange(List<Entry> all, Look look, CancellationToken stop)
    {
        if (Shell.Facts.Read(look.Sort)) Shell.Facts.Fill(all, stop);
        all.Sort(Order(look));
    }

    public static Comparison<Entry> Order(Look look)
    {
        var folders = Store.Current.FoldersFirst;
        var (group, now) = (look.View == View.Details ? look.Group : GroupBy.None, DateTime.Now);
        var known = new Dictionary<Entry, (int Rank, string Name)>();
        (int Rank, string Name) Of(Entry e) => known.TryGetValue(e, out var g) ? g : known[e] = GroupOf(e, group, now);
        return (a, b) =>
        {
            if (group != GroupBy.None)
            {
                var (x, y) = (Of(a), Of(b));
                var g = x.Rank != y.Rank ? x.Rank.CompareTo(y.Rank) : string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase);
                if (g != 0) return g;
            }
            if (folders && a.Folder != b.Folder) return a.Folder ? -1 : 1;
            var c = look.Sort switch
            {
                SortBy.Modified => a.Modified.CompareTo(b.Modified),
                SortBy.Size => a.Weight.CompareTo(b.Weight),
                SortBy.Type => string.Compare(a.Type, b.Type, StringComparison.CurrentCultureIgnoreCase),
                SortBy.Where => string.Compare(a.Where, b.Where, StringComparison.CurrentCultureIgnoreCase),
                >= SortBy.Created => Shell.Facts.Compare(a, b, look.Sort),
                _ => 0
            };
            if (c == 0) c = Natural(a.Name, b.Name);
            if (c == 0) c = string.CompareOrdinal(a.Path, b.Path);
            return look.Down ? -c : c;
        };
    }

    /// <summary>The group something belongs to, and how far up it stands.</summary>
    public static (int Rank, string Name) GroupOf(Entry e, GroupBy by, DateTime now)
    {
        switch (by)
        {
            case GroupBy.Type: return (e.Folder ? 0 : 1, e.Folder ? "Folders" : e.Type);
            case GroupBy.Letter:
                var c = Query.Fold(e.Name) is { Length: > 0 } n ? char.ToUpperInvariant(n[0]) : '#';
                return char.IsLetter(c) ? (1, c.ToString()) : (0, "0 – 9 and others");
            case GroupBy.Size:
                if (e.Folder) return (0, "Folders");
                const long mb = 1 << 20;
                return e.Size switch { > 1024 * mb => (1, "Over 1 GB"), > 100 * mb => (2, "100 MB – 1 GB"), > 10 * mb => (3, "10 – 100 MB"), > mb => (4, "1 – 10 MB"), > 100 * 1024 => (5, "100 KB – 1 MB"), > 0 => (6, "Up to 100 KB"), _ => (7, "Empty") };
            default:
                var (day, d) = (now.Date, e.Modified);
                if (d >= day.AddDays(1)) return (0, "In the future");
                if (d >= day) return (1, "Today");
                if (d >= day.AddDays(-1)) return (2, "Yesterday");
                if (d >= day.AddDays(-7)) return (3, "The last 7 days");
                if (d >= day.AddDays(-30)) return (4, "The last 30 days");
                return d.Year == now.Year ? (5, "Earlier this year") : (6 + now.Year - d.Year, d.Year.ToString());
        }
    }

    /// <summary>As File Explorer sorts names: "2" before "10".</summary>
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "StrCmpLogicalW")]
    public static extern int Natural(string a, string b);

    /// <summary>Where a new one belongs in a sorted list.</summary>
    public static int PlaceOf(IList<Entry> sorted, Entry e, Comparison<Entry> order)
    {
        int lo = 0, hi = sorted.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (order(sorted[mid], e) <= 0) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>What a folder holds in all, as it's counted; links to other places aren't followed.</summary>
    public static (long Bytes, long Files, long Folders) Measure(IEnumerable<string> paths, CancellationToken stop, Action<long, long>? step = null, int hands = 0)
    {
        long bytes = 0, files = 0, folders = 0;
        long at = Environment.TickCount64;
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true, BufferSize = 32 * 1024 };
        Shell.Fast.Walk(paths, hands > 0 ? hands : Math.Clamp(Environment.ProcessorCount / 2, 2, 8), stop, (dir, next) =>
        {
            long b = 0, f = 0, d = 0;
            try
            {
                var all = new FileSystemEnumerable<(long Size, string? Inside)>(dir, (ref FileSystemEntry e) => e.IsDirectory ? (-1, Search.IsLink(ref e) ? null : e.ToFullPath()) : (e.Length, null), options);
                foreach (var (size, inside) in all)
                {
                    if (size < 0) d++; else { f++; b += size; }
                    if (inside is not null) next(inside);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var (nb, nf) = (Interlocked.Add(ref bytes, b), Interlocked.Add(ref files, f));
            Interlocked.Add(ref folders, d);
            var last = Interlocked.Read(ref at);
            if (step is not null && Environment.TickCount64 - last >= 200 && Interlocked.CompareExchange(ref at, Environment.TickCount64, last) == last) step(nb, nf);
        });
        return (bytes, files, folders);
    }
}
