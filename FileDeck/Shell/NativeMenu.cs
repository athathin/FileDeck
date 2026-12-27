using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace FileDeck.Shell;

/// <summary>Windows' own right-click menu with everything other programs have put into it.</summary>
internal static class NativeMenu
{
    private const uint First = 1, Last = 0x7FFF;

    /// <summary>The menu of these files, or of the empty space of a folder. Gives back the verb when it's one the window
    /// does itself ("rename", "delete", "cut", "copy", "paste"), else null after Windows has done it.</summary>
    public static string? Show(HwndSource window, IReadOnlyList<string> files, string folder, int x, int y)
    {
        IContextMenu? menu = null;
        var handle = IntPtr.Zero;
        var owner = window.Handle;
        try
        {
            menu = Com.MenuOf(owner, files, folder);
            handle = CreatePopupMenu();
            // with "rename", and with what Shift shows
            if (menu.QueryContextMenu(handle, 0, First, Last, 0x10 | 0x100) < 0) return null;

            // parts of the menu that draw or fill themselves need the window's messages
            var (two, three) = (menu as IContextMenu2, menu as IContextMenu3);
            IntPtr Hook(IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled)
            {
                if (message is not (0x117 or 0x2B or 0x2C or 0x120)) return IntPtr.Zero;   // init popup, draw, measure, letter
                if (three is not null)
                {
                    if (three.HandleMenuMsg2(message, w, l, out var result) >= 0) { handled = true; return result; }
                }
                else if (two is not null && two.HandleMenuMsg(message, w, l) >= 0) handled = true;
                return IntPtr.Zero;
            }
            window.AddHook(Hook);
            uint id;
            try { id = TrackPopupMenuEx(handle, 0x100 | 0x2, x, y, owner, IntPtr.Zero); }
            finally { window.RemoveHook(Hook); }
            if (id < First) return null;

            var name = Com.VerbOf(menu, id - First);
            if (name is "rename" or "delete" or "cut" or "copy" or "paste") return name;

            Com.Run(menu, id - First, owner, folder, x, y);
            return null;
        }
        catch (Exception e)
        {
            Log.Write(e, "Windows' menu");
            return null;
        }
        finally
        {
            if (handle != IntPtr.Zero) DestroyMenu(handle);
            if (menu is not null) Marshal.ReleaseComObject(menu);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);
}
