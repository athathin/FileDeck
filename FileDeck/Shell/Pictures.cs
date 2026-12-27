using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDeck.Files;

namespace FileDeck.Shell;

/// <summary>
/// Icons and thumbnails, made by Windows on threads of their own. What was asked for last comes first, because that is what is
/// on the screen. Icons of ordinary files are kept once per ending; of the thumbnails only the last few hundred.
/// </summary>
internal static class Pictures
{
    private const int IconOnly = 4, Bigger = 1, MostThumbs = 500, MostWaiting = 400, Pending = unchecked((int)0x8000000A);
    private static readonly HashSet<string> OwnIcon = [".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".scr", ".msc", ".appref-ms", ".library-ms"];

    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, List<Entry>> IconWanted = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<Entry> Kept = [];
    private static readonly LinkedList<Job> Waiting = [];
    private static int _threads;

    private sealed record Job(Action Work, Action? Dropped);

    /// <summary>How many pixels of the screen one unit is; the window sets it.</summary>
    public static double Scale { get; set; } = 1;
    /// <summary>The side of a thumbnail in units.</summary>
    private static int Pixels(double units) => (int)Math.Ceiling(units * Scale);

    // ---------- for the window's thread ----------

    public static ImageSource? Icon(Entry e)
    {
        var special = !Arc.Is(e.Path) && (e.Folder ? Far.Shell(e.Path) ? Far.Parent(e.Path) == Far.Phones : System.IO.Path.GetDirectoryName(e.Path)?.EndsWith("\\CrossDevice", StringComparison.OrdinalIgnoreCase) == true || (e.Attributes & (System.IO.FileAttributes.ReadOnly | System.IO.FileAttributes.System)) != 0 || e.Path.Length <= 3 : OwnIcon.Contains(e.Extension));
        var key = special ? e.Path : e.Folder ? "|folder" : "|" + e.Extension;
        if (Icons.TryGetValue(key, out var known)) return known;
        if (IconWanted.TryGetValue(key, out var others)) { if (!others.Contains(e)) others.Add(e); return null; }
        IconWanted[key] = [e];
        // (one icon for all plain folders is asked of a plain folder, never of the first one that comes along: that may be a phone)
        var (path, size, ui) = (e.Folder && !special ? Arc.StandIn(e) : Real(e), Pixels(20), Dispatcher.CurrentDispatcher);
        Ask(() =>
        {
            var image = Get(path, size, IconOnly);
            ui.BeginInvoke(() =>
            {
                if (Icons.Count > 4000) Icons.Clear();
                if (image is not null || special) Icons[key] = image;
                if (IconWanted.Remove(key, out var all) && image is not null) foreach (var x in all) x.Tell(nameof(Entry.Icon));
            }, DispatcherPriority.Background);
        }, () => ui.BeginInvoke(() => IconWanted.Remove(key)));
        return null;
    }

    private static string Real(Entry e) => Arc.Is(e.Path) ? Arc.StandIn(e) : e.Path;

    public static double ThumbUnits { get; set; } = 96;

    public static ImageSource? Thumb(Entry e)
    {
        var size = Pixels(ThumbUnits);
        if (e.ThumbNow is not null && e.ThumbSize == size) return e.ThumbNow;
        if (e.ThumbAsked) return e.ThumbNow;
        e.ThumbAsked = true;
        var (path, online, ui) = (Real(e), e.Online || Arc.Is(e.Path), Dispatcher.CurrentDispatcher);
        Ask(() =>
        {
            var image = Get(path, size, online ? IconOnly : 0);
            ui.BeginInvoke(() =>
            {
                e.ThumbAsked = false;
                if (image is null) return;
                e.ThumbNow = image;
                e.ThumbSize = size;
                Kept.AddLast(e);
                while (Kept.Count > MostThumbs)
                {
                    // the picture stays on the screen as long as its tile does
                    if (Kept.First!.Value != e) Kept.First.Value.ThumbNow = null;
                    Kept.RemoveFirst();
                }
                e.Tell(nameof(Entry.Thumb));
            }, DispatcherPriority.Background);
        }, () => ui.BeginInvoke(() => e.ThumbAsked = false));
        return e.ThumbNow;
    }

    /// <summary>A large picture of one file, for the preview.</summary>
    public static Task<ImageSource?> Large(string path, double units, bool online)
    {
        var size = Pixels(units);
        return Com.Apart(() => Get(path, size, online ? IconOnly : Bigger));
    }

    /// <summary>"Text Document", as Windows calls it.</summary>
    public static string TypeName(string extension) => Types.GetOrAdd(extension, static ext =>
    {
        var info = new FileInfo();
        if (SHGetFileInfo("x" + ext, 0x80, ref info, (uint)Marshal.SizeOf<FileInfo>(), 0x400 | 0x10) != 0 && info.Type is { Length: > 0 }) return info.Type;
        return ext.Length > 1 ? ext[1..].ToUpperInvariant() + " file" : "File";
    });

    // ---------- the threads ----------

    /// <summary>Also for other things that are read for the rows on the screen.</summary>
    internal static void Ask(Action work, Action? dropped)
    {
        Job? old = null;
        lock (Waiting)
        {
            Waiting.AddFirst(new Job(work, dropped));
            if (Waiting.Count > MostWaiting) { old = Waiting.Last!.Value; Waiting.RemoveLast(); }
            if (_threads < 3)
            {
                _threads++;
                var t = new Thread(Loop) { IsBackground = true, Name = "pictures", Priority = ThreadPriority.BelowNormal };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
            else Monitor.Pulse(Waiting);
        }
        old?.Dropped?.Invoke();
    }

    private static void Loop()
    {
        while (true)
        {
            Job job;
            lock (Waiting)
            {
                while (Waiting.Count == 0)
                {
                    if (Monitor.Wait(Waiting, 20_000)) continue;
                    if (Waiting.Count > 0) break;
                    _threads--;
                    return;
                }
                job = Waiting.First!.Value;
                Waiting.RemoveFirst();
            }
            try { job.Work(); }
            catch (Exception e) { Log.Write(e, "Picture"); }
        }
    }

    private static ImageSource? Get(string path, int size, int flags)
    {
        IShellItemImageFactory? item = null;
        var bitmap = IntPtr.Zero;
        try
        {
            item = Com.Item<IShellItemImageFactory>(path);
            int result;
            // "not ready yet" is an answer too, mostly to the first few questions after the start
            for (var i = 0; (result = item.GetImage((long)size << 32 | (uint)size, flags, out bitmap)) == Pending && i < 20; i++) Thread.Sleep(25);
            if (result < 0 || Take(bitmap) is not { } p) return null;
            // small old icons come in a white frame when a large one is asked for, and folders now and then on a white sheet
            if (size > 48 && p.Framed) return Get(path, 48, IconOnly) ?? p.Image();
            if ((flags & IconOnly) == 0 && p.At(0, 0) >>> 24 == 255 && System.IO.Directory.Exists(path)) return Get(path, size, IconOnly) ?? p.Image();
            return p.Image();
        }
        catch { return null; }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (item is not null) Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>A symbol out of another program's menu, whose bitmap stays theirs. One without see-through parts loses its background.</summary>
    public static ImageSource? Copy(IntPtr bitmap)
    {
        try { return Take(bitmap) is { } p ? (p.Solid ? p.WithoutBackground() : p).Image() : null; }
        catch { return null; }
    }

    /// <summary>The pixels of a bitmap of Windows; WPF's own way of reading them loses the see-through parts.</summary>
    internal sealed record Raw(int Width, int Height, int[] All, bool Solid)
    {
        public int At(int x, int y) => All[y * Width + x];

        /// <summary>A line all around, and nothing just inside it.</summary>
        public bool Framed
        {
            get
            {
                if (Solid || Width < 16 || Height < 16) return false;
                for (var i = 0; i < Width; i++) if (!Line(At(i, 0)) || !Line(At(i, Height - 1))) return false;
                for (var i = 0; i < Height; i++) if (!Line(At(0, i)) || !Line(At(Width - 1, i))) return false;
                for (var i = 4; i < Width - 4; i++) if (At(i, 4) >>> 24 != 0 || At(i, Height - 5) >>> 24 != 0) return false;
                return true;
                static bool Line(int p) => p >>> 24 != 0;
            }
        }

        /// <summary>Clears what has the colour of all four corners and hangs together with the edge.</summary>
        public Raw WithoutBackground()
        {
            var back = At(0, 0) & 0xFFFFFF;
            if (new[] { At(Width - 1, 0), At(0, Height - 1), At(Width - 1, Height - 1) }.Any(p => (p & 0xFFFFFF) != back)) return this;
            var all = Array.ConvertAll(All, p => p | unchecked((int)0xFF000000));
            var todo = new Stack<(int X, int Y)>([(0, 0), (Width - 1, 0), (0, Height - 1), (Width - 1, Height - 1)]);
            while (todo.TryPop(out var at))
            {
                if (at.X < 0 || at.Y < 0 || at.X >= Width || at.Y >= Height) continue;
                ref var p = ref all[at.Y * Width + at.X];
                if (p == 0 || (p & 0xFFFFFF) != back) continue;
                p = 0;
                todo.Push((at.X - 1, at.Y)); todo.Push((at.X + 1, at.Y)); todo.Push((at.X, at.Y - 1)); todo.Push((at.X, at.Y + 1));
            }
            return new(Width, Height, all, false);
        }

        /// <summary>
        /// Windows gives some with the colours already multiplied by how solid they are, others without, and doesn't say which.
        /// A colour brighter than its pixel is solid can only be of the second kind. Taken for the first, soft edges turn into
        /// bright jagged ones and faint shadows into white. (Those of the first kind are off by up to 3 at times.)
        /// </summary>
        public BitmapSource Image()
        {
            var plain = false;
            if (!Solid)
                foreach (var p in All)
                {
                    var most = (p >>> 24) + 8;
                    if ((p >> 16 & 255) > most || (p >> 8 & 255) > most || (p & 255) > most) { plain = true; break; }
                }
            var image = BitmapSource.Create(Width, Height, 96, 96, Solid ? PixelFormats.Bgr32 : plain ? PixelFormats.Bgra32 : PixelFormats.Pbgra32, null, All, Width * 4);
            image.Freeze();
            return image;
        }
    }

    private static Raw? Take(IntPtr bitmap)
    {
        if (GetObject(bitmap, Marshal.SizeOf<Bitmap>(), out var b) == 0 || b.Width <= 0) return null;
        var (w, h) = (b.Width, Math.Abs(b.Height));
        var head = new Header { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
        var pixels = new int[w * h];
        var dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, bitmap, 0, (uint)h, pixels, ref head, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        // a picture without any alpha is a solid one
        return new(w, h, pixels, b.Bits != 32 || !pixels.AsSpan().ContainsAnyExceptInRange(0, 0x00FFFFFF));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int Type, Width, Height, Stride;
        public ushort Planes, Bits;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, ImageSize, X, Y, Used, Important;
        public int Colors;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(string path, uint attributes, ref FileInfo info, uint size, uint flags);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr handle, int size, out Bitmap bitmap);
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint first, uint lines, [Out] int[] pixels, ref Header header, uint usage);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
