using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileDeck.Shell;

/// <summary>
/// Lets folders that other programs open, and new windows of File Explorer, come to FileDeck. These are entries of the user's own in
/// Windows' registry, over those that name File Explorer; without them everything is as it was. File Explorer's own windows and "explorer.exe folder" aren't touched.
/// </summary>
internal static class FolderOpener
{
    /// <summary>A test has its own.</summary>
    internal static string Root { get; set; } = @"Software\Classes\Folder\shell";
    /// <summary>The button of File Explorer on the taskbar, and Win+E where BarDeck doesn't take it.</summary>
    internal static string Button { get; set; } = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell";
    private static (string Key, string Command)[] Entries => [($@"{Root}\open", Command), ($@"{Root}\explore", Command), ($@"{Button}\opennewwindow", $"\"{Exe}\" {Word}")];
    public const string Word = "--opened", Again = "--opened-as-user";
    internal static string Exe { get; set; } = Environment.ProcessPath ?? "";
    private static string Command => $"\"{Exe}\" {Word} \"%1\"";

    private static string? Now(string key) { using var k = Registry.CurrentUser.OpenSubKey(key + @"\command"); return k?.GetValue(null) as string; }
    private static bool Ours(string? command) => command?.Contains($@"\FileDeck.exe"" {Word}", StringComparison.OrdinalIgnoreCase) == true;

    public static bool On => Ours(Now(Entries[0].Key));
    /// <summary>Some other program has them already.</summary>
    public static bool Taken => Array.Exists(Entries, e => Now(e.Key) is { } c && !Ours(c));

    /// <summary>False when it couldn't be changed.</summary>
    public static bool Set(bool on)
    {
        try
        {
            if (on && Taken) return false;
            foreach (var (key, command) in Entries)
                if (on)
                {
                    using var c = Registry.CurrentUser.CreateSubKey(key + @"\command");
                    c.SetValue(null, command);
                    // (Windows' own entry names a part of File Explorer here, which would come first)
                    c.SetValue("DelegateExecute", "");
                }
                else if (Ours(Now(key))) Registry.CurrentUser.DeleteSubKeyTree(key, false);
            return On == on;
        }
        catch (Exception e) { Log.Write(e, "Folders"); return false; }
    }

    /// <summary>FileDeck's own page for one of Windows' ("::{…}"); null when it has none.</summary>
    public static string? PageOf(string shell) => shell.ToUpperInvariant() switch
    {
        "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" => Pane.Home,
        "::{645FF040-5081-101B-9F08-00AA002F954E}" => Files.Far.Bin,
        "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}" => Files.Far.Network,
        _ => null
    };

    /// <summary>FileDeck lies somewhere else now: the entries have to follow, or folders wouldn't open at all.</summary>
    public static void Follow() { if (!Paths.TestCopy && On && Array.Exists(Entries, e => Now(e.Key) != e.Command)) Set(true); }

    // ---------- "Show in folder" ----------

    /// <summary>
    /// A browser's "Show in folder" opens the folder and then waits for a window of it that takes the names of the files to select. So
    /// for a moment FileDeck says it is one, and <paramref name="select"/> gets the files.
    /// </summary>
    public static void Listen(string folder, IntPtr window, Action<List<string>> select)
    {
        try
        {
            Com.SHParseDisplayName(folder, IntPtr.Zero, out var list, 0, out _);
            var bytes = new byte[ILGetSize(list)];
            Marshal.Copy(list, bytes, 0, bytes.Length);
            Marshal.FreeCoTaskMem(list);
            var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
            var asked = new List<string>();
            var end = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            var view = new ShownView(window, bytes, name =>
            {
                lock (asked) asked.Add(name);
                end.Dispatcher.BeginInvoke(() => { end.Stop(); end.Interval = TimeSpan.FromMilliseconds(250); end.Start(); });
            });
            windows.RegisterPending(GetCurrentThreadId(), bytes, null, 1);
            var cookie = windows.Register(new ShownWindow(window, view), (int)window, 1);
            windows.OnNavigate(cookie, bytes);
            end.Tick += (_, _) =>
            {
                end.Stop();
                // (never let go of by force: folders opened one after the other share this object)
                try { windows.Revoke(cookie); } catch (COMException) { }
                lock (asked) if (asked.Count > 0) select(asked);
            };
            end.Start();
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidCastException) { Log.Write(e, "Shown"); }
    }

    [DllImport("shell32.dll")] private static extern uint ILGetSize(IntPtr list);
    [DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
}

[ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindows
{
    void Count(); void Item(); void NewEnum();
    int Register([MarshalAs(UnmanagedType.IDispatch)] object o, int window, int kind);
    int RegisterPending(int thread, in object folder, in object? root, int kind);
    void Revoke(int cookie);
    void OnNavigate(int cookie, in object folder);
}

[ComImport, ComVisible(true), Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IServiceSource { [PreserveSig] int QueryService(in Guid service, in Guid iid, out IntPtr result); }

/// <summary>A window as programs see one of File Explorer. Only two of these are ever asked for.</summary>
[ComImport, ComVisible(true), Guid("0002DF05-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IWindowApp
{
    void GoBack(); void GoForward(); void GoHome(); void GoSearch();
    void Navigate(IntPtr url, IntPtr a, IntPtr b, IntPtr c, IntPtr d);
    void Refresh(); void Refresh2(IntPtr level); void Stop();
    void Application(out IntPtr o); void Parent(out IntPtr o); void Container(out IntPtr o);
    [return: MarshalAs(UnmanagedType.IDispatch)] object Document();
    void TopLevel(out short v); void Kind(out IntPtr s);
    void GetLeft(out int v); void PutLeft(int v); void GetTop(out int v); void PutTop(int v); void GetWidth(out int v); void PutWidth(int v); void GetHeight(out int v); void PutHeight(int v);
    void LocationName(out IntPtr s); void LocationURL(out IntPtr s); void Busy(out short v);
    void Quit(); void ClientToWindow(IntPtr x, IntPtr y); void PutProperty(IntPtr name, object v); void GetProperty(IntPtr name, IntPtr v); void Name(out IntPtr s);
    IntPtr HWND();
}

[ComImport, ComVisible(true), Guid("E7A1AF80-4D96-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IFolderPage { void Application(out IntPtr o); void Parent(out IntPtr o); void Folder(out IntPtr o); void SelectedItems(out IntPtr o); void FocusedItem(out IntPtr o); void SelectItem(IntPtr item, int flags); }

[ComImport, ComVisible(true), Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IFolderView
{
    [PreserveSig] int GetWindow(out IntPtr window);
    [PreserveSig] int Help(int on); [PreserveSig] int Accelerator(IntPtr message); [PreserveSig] int Modeless(int on); [PreserveSig] int Activate(uint state); [PreserveSig] int Refresh();
    [PreserveSig] int Create(IntPtr before, IntPtr settings, IntPtr browser, IntPtr box, out IntPtr window); [PreserveSig] int Destroy(); [PreserveSig] int Info(IntPtr settings);
    [PreserveSig] int Pages(uint n, IntPtr add, IntPtr param); [PreserveSig] int Save();
    [PreserveSig] int SelectItem(IntPtr item, uint flags);
    [PreserveSig] int ItemObject(uint which, in Guid iid, out IntPtr o);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None), ComDefaultInterface(typeof(IWindowApp))]
public sealed class ShownWindow(IntPtr window, ShownView view) : IWindowApp
{
    private const int No = unchecked((int)0x80004001);
    private static Exception Not() => new COMException("", No);
    public object Document() => view;
    public IntPtr HWND() => window;
    public void GoBack() => throw Not(); public void GoForward() => throw Not(); public void GoHome() => throw Not(); public void GoSearch() => throw Not();
    public void Navigate(IntPtr url, IntPtr a, IntPtr b, IntPtr c, IntPtr d) => throw Not(); public void Refresh() => throw Not(); public void Refresh2(IntPtr level) => throw Not(); public void Stop() => throw Not();
    public void Application(out IntPtr o) => throw Not(); public void Parent(out IntPtr o) => throw Not(); public void Container(out IntPtr o) => throw Not();
    public void TopLevel(out short v) => throw Not(); public void Kind(out IntPtr s) => throw Not();
    public void GetLeft(out int v) => throw Not(); public void PutLeft(int v) => throw Not(); public void GetTop(out int v) => throw Not(); public void PutTop(int v) => throw Not();
    public void GetWidth(out int v) => throw Not(); public void PutWidth(int v) => throw Not(); public void GetHeight(out int v) => throw Not(); public void PutHeight(int v) => throw Not();
    public void LocationName(out IntPtr s) => throw Not(); public void LocationURL(out IntPtr s) => throw Not(); public void Busy(out short v) => v = 0;
    public void Quit() => throw Not(); public void ClientToWindow(IntPtr x, IntPtr y) => throw Not(); public void PutProperty(IntPtr name, object v) => throw Not(); public void GetProperty(IntPtr name, IntPtr v) => throw Not(); public void Name(out IntPtr s) => throw Not();
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None), ComDefaultInterface(typeof(IFolderPage))]
public sealed class ShownView(IntPtr window, byte[] folder, Action<string> select) : IFolderPage, IServiceSource, IFolderView
{
    private const int No = unchecked((int)0x80004001), NoInterface = unchecked((int)0x80004002);

    public int QueryService(in Guid service, in Guid iid, out IntPtr result)
    {
        result = 0;
        if (iid != typeof(IFolderView).GUID) return NoInterface;
        result = Marshal.GetComInterfaceForObject(this, typeof(IFolderView));
        return 0;
    }

    public int GetWindow(out IntPtr w) { w = window; return 0; }

    /// <summary>The name comes as Windows writes it inside the folder; its whole path is the folder's and this together.</summary>
    public int SelectItem(IntPtr item, uint flags)
    {
        if (item == 0 || (flags & 1) == 0) return 0;
        var parent = Marshal.AllocHGlobal(folder.Length);
        Marshal.Copy(folder, 0, parent, folder.Length);
        var whole = ILCombine(parent, item);
        try
        {
            var text = new char[32768];
            if (SHGetPathFromIDListEx(whole, text, text.Length, 0)) select(new string(text, 0, Array.IndexOf(text, '\0')));
        }
        finally { Marshal.FreeHGlobal(parent); Marshal.FreeCoTaskMem(whole); }
        return 0;
    }

    public int Help(int on) => No; public int Accelerator(IntPtr message) => No; public int Modeless(int on) => No; public int Activate(uint state) => 0; public int Refresh() => 0;
    public int Create(IntPtr before, IntPtr settings, IntPtr browser, IntPtr box, out IntPtr w) { w = 0; return No; }
    public int Destroy() => No; public int Info(IntPtr settings) => No; public int Pages(uint n, IntPtr add, IntPtr param) => No; public int Save() => No;
    public int ItemObject(uint which, in Guid iid, out IntPtr o) { o = 0; return No; }
    private static Exception Not() => new COMException("", No);
    void IFolderPage.Application(out IntPtr o) => throw Not(); void IFolderPage.Parent(out IntPtr o) => throw Not(); void IFolderPage.Folder(out IntPtr o) => throw Not();
    void IFolderPage.SelectedItems(out IntPtr o) => throw Not(); void IFolderPage.FocusedItem(out IntPtr o) => throw Not(); void IFolderPage.SelectItem(IntPtr item, int flags) => throw Not();

    [DllImport("shell32.dll")] private static extern IntPtr ILCombine(IntPtr a, IntPtr b);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDListEx(IntPtr list, [Out] char[] path, int room, int flags);
}
