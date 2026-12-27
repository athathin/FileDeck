using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace FileDeck.Shell;

/// <summary>
/// Draws the pages of a PDF with the reader Windows itself has (Windows.Data.Pdf). It is spoken to directly, by the places of its
/// functions: the usual way there would make FileDeck 25 MB larger. Not for the window's thread.
/// </summary>
internal sealed unsafe class Pdf : IDisposable
{
    private static readonly Guid Statics = new("433A0B5F-C007-4788-90F2-08143D922599"), Options = new("3C98056F-B7CF-4C29-9A04-52D90267F425"),
        AsyncInfo = new("00000036-0000-0000-C000-000000000046"), RandomStream = new("905A0FE1-BC53-11DF-8C49-001E4FC686DA");
    private const long InMemory = 64 << 20;

    private IntPtr _document, _stream;
    public int Pages { get; private set; }

    /// <summary>Null when it isn't one, is broken, or is locked with a password.</summary>
    public static Pdf? Open(string path)
    {
        var pdf = new Pdf();
        IntPtr factory = 0, wait = 0;
        try
        {
            // a file that is only looked at stays free: small ones are read whole
            if (new FileInfo(path).Length <= InMemory)
            {
                var bytes = File.ReadAllBytes(path);
                if (!bytes.AsSpan(0, Math.Min(1024, bytes.Length)).IndexOf("%PDF"u8).Equals(-1)) fixed (byte* b = bytes) pdf._stream = Stream(SHCreateMemStream(b, (uint)bytes.Length));
            }
            else if (CreateRandomAccessStreamOnFile(path, 0, RandomStream, out pdf._stream) < 0) pdf._stream = 0;
            if (pdf._stream == 0) { pdf.Dispose(); return null; }
            factory = Factory("Windows.Data.Pdf.PdfDocument", Statics);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)Slot(factory, 8))(factory, pdf._stream, out wait));
            Finish(wait);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)Slot(wait, 8))(wait, out pdf._document));
            Check(((delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)Slot(pdf._document, 7))(pdf._document, out var n));
            pdf.Pages = (int)n;
            return pdf;
        }
        catch (Exception) { pdf.Dispose(); return null; }   // (Windows' numbers become exceptions of many kinds)
        finally { Free(factory); Free(wait); }
    }

    /// <summary>One page, so many pixels wide.</summary>
    public BitmapSource? Page(int index, int width)
    {
        IntPtr page = 0, options = 0, plain = 0, raw = 0, stream = 0, wait = 0;
        lock (this)
            try
            {
                if (_document == 0) return null;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)Slot(_document, 6))(_document, (uint)index, out page));
                using (var name = new Text("Windows.Data.Pdf.PdfPageRenderOptions")) Check(RoActivateInstance(name.Handle, out plain));
                Check(Marshal.QueryInterface(plain, Options, out options));
                Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(options, 9))(options, (uint)Math.Clamp(width, 16, 4000)));
                raw = SHCreateMemStream(null, 0);
                Marshal.AddRef(raw);
                stream = Stream(raw);
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, out IntPtr, int>)Slot(page, 7))(page, stream, options, out wait));
                Finish(wait);
                var all = (System.Runtime.InteropServices.ComTypes.IStream)Marshal.GetObjectForIUnknown(raw);
                all.Stat(out var about, 1);
                all.Seek(0, 0, 0);
                var bytes = new byte[about.cbSize];
                all.Read(bytes, bytes.Length, 0);
                Marshal.FinalReleaseComObject(all);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception) { return null; }
            finally { Free(wait); Free(stream); Free(raw); Free(options); Free(plain); Free(page); }
    }

    public void Dispose()
    {
        lock (this)
        {
            Free(_document);
            Free(_stream);
            (_document, _stream) = (0, 0);
        }
        GC.SuppressFinalize(this);
    }

    ~Pdf() { Free(_document); Free(_stream); }

    private static void* Slot(IntPtr o, int n) => (*(void***)o)[n];
    private static void Free(IntPtr o) { if (o != 0) Marshal.Release(o); }
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    /// <summary>Takes the plain stream over.</summary>
    private static IntPtr Stream(IntPtr plain)
    {
        if (plain == 0) return 0;
        try { return CreateRandomAccessStreamOverStream(plain, 0, RandomStream, out var s) < 0 ? 0 : s; }
        finally { Marshal.Release(plain); }
    }

    private static IntPtr Factory(string of, in Guid iid)
    {
        using var name = new Text(of);
        Check(RoGetActivationFactory(name.Handle, iid, out var f));
        return f;
    }

    private static void Finish(IntPtr what)
    {
        Check(Marshal.QueryInterface(what, AsyncInfo, out var info));
        try
        {
            var state = 0;
            var since = Environment.TickCount64;
            while (((delegate* unmanaged[Stdcall]<IntPtr, out int, int>)Slot(info, 7))(info, out state) >= 0 && state == 0)
            {
                if (Environment.TickCount64 - since > 20_000) throw new InvalidOperationException("The page took too long.");
                Thread.Sleep(1);
            }
            if (state != 1) throw new InvalidOperationException("The PDF couldn't be read.");
        }
        finally { Marshal.Release(info); }
    }

    private readonly struct Text : IDisposable
    {
        public readonly IntPtr Handle;
        public Text(string s) => Check(WindowsCreateString(s, s.Length, out Handle));
        public void Dispose() => WindowsDeleteString(Handle);
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, int length, out IntPtr text);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr text);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll")] private static extern int RoActivateInstance(IntPtr name, out IntPtr made);
    [DllImport("shcore.dll", CharSet = CharSet.Unicode)] private static extern int CreateRandomAccessStreamOnFile(string path, int mode, in Guid iid, out IntPtr stream);
    [DllImport("shcore.dll")] private static extern int CreateRandomAccessStreamOverStream(IntPtr plain, int options, in Guid iid, out IntPtr stream);
    [DllImport("shlwapi.dll")] private static extern IntPtr SHCreateMemStream(byte* bytes, uint count);
}
