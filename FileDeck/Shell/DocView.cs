using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FileDeck.Shell;

[ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPreviewHandler
{
    [PreserveSig] int SetWindow(IntPtr parent, in DocView.Box box);
    [PreserveSig] int SetRect(in DocView.Box box);
    [PreserveSig] int DoPreview();
    [PreserveSig] int Unload();
}

[ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInitializeWithFile { [PreserveSig] int Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode); }

[ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInitializeWithStream { [PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] object stream, uint mode); }

[ComImport, Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInitializeWithItem { [PreserveSig] int Initialize(IShellItem item, uint mode); }

/// <summary>
/// A document as File Explorer's preview shows it: Word, Excel and others draw it themselves, each in a process of its own, into
/// a small window inside ours. None of their code runs in FileDeck, and none of it is waited for by FileDeck's window.
/// </summary>
internal sealed class DocView(string path, Guid by) : HwndHost
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Box { public int Left, Top, Right, Bottom; }

    private static readonly SemaphoreSlim One = new(1);
    private IPreviewHandler? _handler;
    private volatile bool _gone;
    private Box _box;

    /// <summary>It is there (true), or it couldn't be shown.</summary>
    public event Action<bool>? Shown;

    /// <summary>The program that shows files like this; null when there is none.</summary>
    public static Guid? For(string extension)
    {
        if (extension.Length < 2) return null;
        var text = new char[64];
        var room = text.Length;
        return AssocQueryString(0, 16, extension, "{8895b1c6-b41f-4c1c-a562-0d564250836f}", text, ref room) == 0 && Guid.TryParse(new string(text, 0, Math.Max(0, room - 1)), out var id) ? id : null;
    }

    /// <summary>It came from the internet or a mail: like Windows, FileDeck doesn't open it without being told to.</summary>
    public static bool Foreign(string path)
    {
        try { return File.ReadLines(path + ":Zone.Identifier").Any(l => l.Trim() is "ZoneId=3" or "ZoneId=4"); }
        catch { return false; }
    }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        var h = CreateWindowEx(0, "static", "", 0x40000000 | 0x10000000 | 0x02000000, 0, 0, Math.Max(1, _box.Right), Math.Max(1, _box.Bottom), parent.Handle, 0, 0, 0);
        _ = Task.Run(() => Begin(h));
        return new(this, h);
    }

    private void Begin(IntPtr window)
    {
        var ok = false;
        One.Wait();
        try
        {
            if (_gone) return;
            // only as a program of its own (4), never inside FileDeck
            Marshal.ThrowExceptionForHR(CoCreateInstance(by, IntPtr.Zero, 4, typeof(IPreviewHandler).GUID, out var o));
            var h = (IPreviewHandler)o!;
            _handler = h;
            ok = Feed(o!) && h.SetWindow(window, _box) >= 0 && h.SetRect(_box) >= 0 && h.DoPreview() >= 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or IOException or UnauthorizedAccessException) { }
        finally
        {
            One.Release();
            if (_gone || !ok) End();
            if (!_gone) Dispatcher.BeginInvoke(() => { if (!_gone) Shown?.Invoke(ok); });
        }
    }

    private bool Feed(object h)
    {
        if (h is IInitializeWithStream s && Stream() is { } stream && s.Initialize(stream, 0) >= 0) return true;
        if (h is IInitializeWithFile f && f.Initialize(path, 0) >= 0) return true;
        return h is IInitializeWithItem i && i.Initialize(Com.Item<IShellItem>(path), 0) >= 0;
    }

    /// <summary>Of all but the largest files a copy in memory: the file itself can be renamed or deleted meanwhile.</summary>
    private System.Runtime.InteropServices.ComTypes.IStream? Stream()
    {
        if (new FileInfo(path).Length > 64 << 20) return SHCreateStreamOnFileEx(path, 0x40, 0, false, IntPtr.Zero, out var stream) >= 0 ? stream : null;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return SHCreateMemStream(bytes, bytes.Length);
    }

    private void End()
    {
        if (Interlocked.Exchange(ref _handler, null) is not { } h) return;
        try { h.Unload(); Marshal.FinalReleaseComObject(h); }
        catch (Exception e) when (e is COMException or InvalidComObjectException or InvalidCastException) { }
    }

    protected override void OnWindowPositionChanged(Rect r)
    {
        base.OnWindowPositionChanged(r);
        var box = new Box { Right = (int)r.Width, Bottom = (int)r.Height };
        if (box.Right == _box.Right && box.Bottom == _box.Bottom) return;
        _box = box;
        if (_handler is { } h) _ = Task.Run(() => { try { h.SetRect(_box); } catch (Exception e) when (e is COMException or InvalidComObjectException) { } });
    }

    protected override void DestroyWindowCore(HandleRef window)
    {
        _gone = true;
        // its window lies in ours: it should be gone first, but nobody waits long for that
        if (_handler is not null) Task.Run(End).Wait(400);
        DestroyWindow(window.Handle);
    }

    /// <summary>Until the document is there its window would be white.</summary>
    protected override IntPtr WndProc(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message is not (0x14 or 0xF)) return base.WndProc(window, message, w, l, ref handled);
        var color = (Application.Current.Resources["Panel"] as System.Windows.Media.SolidColorBrush)?.Color ?? default;
        var (dc, brush) = (GetDC(window), CreateSolidBrush(color.R | color.G << 8 | color.B << 16));
        var all = new Box { Right = _box.Right, Bottom = _box.Bottom };
        FillRect(dc, all, brush);
        DeleteObject(brush);
        ReleaseDC(window, dc);
        ValidateRect(window, IntPtr.Zero);
        handled = true;
        return 1;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, in Box box, IntPtr brush);
    [DllImport("user32.dll")] private static extern bool ValidateRect(IntPtr window, IntPtr box);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(int color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("shlwapi.dll")] private static extern System.Runtime.InteropServices.ComTypes.IStream? SHCreateMemStream(byte[] bytes, int count);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int what, string of, string? extra, [Out] char[] text, ref int room);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string path, uint mode, uint attributes, bool create, IntPtr template, [MarshalAs(UnmanagedType.Interface)] out System.Runtime.InteropServices.ComTypes.IStream? stream);
    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid id, IntPtr outer, int where, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? made);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int ex, string kind, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr module, IntPtr param);
    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);
}
