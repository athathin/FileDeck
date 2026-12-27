using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileDeck.Shell;

/// <summary>One line that Windows or another program has for a file.</summary>
internal sealed class OtherItem
{
    public string Text = "", Verb = "";
    public uint Id;
    public bool Enabled = true, Checked, Line;
    public ImageSource? Icon;
    public List<OtherItem>? Inside;
}

/// <summary>
/// The lines other programs have put into Windows' right-click menu, read out of it so that they can stand in FileDeck's own.
/// It lives on a thread of its own: a slow program holds up its own lines and nothing else.
/// </summary>
internal sealed class OtherMenu
{
    private const uint First = 1, Last = 0x7FFF;
    private static readonly Lazy<Dispatcher> Home = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true, Name = "menus" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ready.Task.Result;
    });

    private IContextMenu? _menu;
    private IntPtr _handle;
    private string _folder = "";
    public List<OtherItem> Items { get; private set; } = [];

    /// <summary>Null when Windows has nothing for them.</summary>
    public static async Task<OtherMenu?> Ask(IntPtr owner, IReadOnlyList<string> files, string folder, bool extended = false)
    {
        try { return await Home.Value.InvokeAsync(() => Build(owner, files, folder, extended)); }
        catch (Exception e) { Log.Write(e, "Other programs' menu"); return null; }
    }

    private static OtherMenu Build(IntPtr owner, IReadOnlyList<string> files, string folder, bool extended)
    {
        var m = new OtherMenu { _folder = folder };
        try
        {
            m._menu = Com.MenuOf(owner, files, folder);
            m._handle = CreatePopupMenu();
            if (m._menu.QueryContextMenu(m._handle, 0, First, Last, extended ? 0x100u : 0) >= 0) m.Items = m.Read(m._handle, 0);
            return m;
        }
        catch { m.Free(); throw; }
    }

    private List<OtherItem> Read(IntPtr menu, int depth)
    {
        var all = new List<OtherItem>();
        for (var i = 0; i < GetMenuItemCount(menu); i++)
        {
            var text = Marshal.AllocHGlobal(1024);
            try
            {
                Marshal.WriteInt16(text, 0);
                var info = new ItemInfo { Size = Marshal.SizeOf<ItemInfo>(), Mask = 0x1 | 0x2 | 0x4 | 0x40 | 0x80 | 0x100, Text = text, Length = 511 };
                if (!GetMenuItemInfo(menu, (uint)i, true, ref info)) continue;
                if ((info.Type & 0x800) != 0) { if (all.Count > 0 && !all[^1].Line) all.Add(new() { Line = true }); continue; }
                var item = new OtherItem
                {
                    Text = (Marshal.PtrToStringUni(text) ?? "").Split('\t')[0], Id = info.Id, Enabled = (info.State & 3) == 0, Checked = (info.State & 8) != 0,
                    Icon = (long)info.Bitmap is < -1 or > 32 ? Pictures.Copy(info.Bitmap) : null, Verb = VerbOf(info.Id)
                };
                if (info.Sub != 0 && depth < 3)
                {
                    // it may only be filled when it's about to open
                    try { if (_menu is IContextMenu3 m3) m3.HandleMenuMsg2(0x117, info.Sub, i, out _); else if (_menu is IContextMenu2 m2) m2.HandleMenuMsg(0x117, info.Sub, i); } catch { }
                    item.Inside = Read(info.Sub, depth + 1);
                }
                if (item.Text.Length > 0) all.Add(item);
            }
            finally { Marshal.FreeHGlobal(text); }
        }
        if (all.Count > 0 && all[^1].Line) all.RemoveAt(all.Count - 1);
        return all;
    }

    private string VerbOf(uint id) => id is < First or > Last ? "" : Com.VerbOf(_menu!, id - First);

    public void Run(OtherItem item, IntPtr owner, int x, int y) => Home.Value.BeginInvoke(() =>
    {
        if (_menu is null) return;
        try { Com.Run(_menu, item.Id - First, owner, _folder, x, y); }
        catch (Exception e) { Log.Write(e, "Menu: " + item.Text); }
    });

    /// <summary>After the menu has closed; a line that was picked has had its turn by then.</summary>
    public void Close() => Home.Value.BeginInvoke(Free, DispatcherPriority.Background);

    private void Free()
    {
        if (_handle != IntPtr.Zero) DestroyMenu(_handle);
        _handle = IntPtr.Zero;
        if (_menu is not null) Marshal.ReleaseComObject(_menu);
        _menu = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ItemInfo { public int Size; public uint Mask, Type, State, Id; public IntPtr Sub, On, Off, Data, Text; public uint Length; public IntPtr Bitmap; }
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMenuItemInfoW")] private static extern bool GetMenuItemInfo(IntPtr menu, uint item, bool byPosition, ref ItemInfo info);
}
