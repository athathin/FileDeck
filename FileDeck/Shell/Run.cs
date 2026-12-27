using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace FileDeck.Shell;

/// <summary>Opening files, and handing them to other programs. None of it holds the window up.</summary>
internal static class Run
{
    /// <summary>Opens a file as a double-click does. The answer is what went wrong, if anything.</summary>
    public static Task<string?> Open(string path, string? verb = null) => Com.Apart(() =>
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = verb ?? "", WorkingDirectory = Path.GetDirectoryName(path) ?? "" });
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return null; }   // the user said no
        catch (Win32Exception e) when (e.NativeErrorCode == 1155 && verb is null) { OpenWith(path); return null; }   // nothing opens it yet
        catch (Exception e) { return e.Message; }
    });

    public static void OpenWith(string path) => Start("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + path);

    public static void Properties(IntPtr owner, IReadOnlyList<string> paths)
    {
        if (paths.Count == 1) { SHObjectProperties(owner, 2, paths[0], null); return; }
        // several at once: Windows makes one window for all of them
        var lists = new List<IntPtr>();
        try
        {
            foreach (var p in paths)
            {
                Com.SHParseDisplayName(p, IntPtr.Zero, out var list, 0, out _);
                lists.Add(list);
            }
            var all = Com.SHCreateShellItemArrayFromIDLists((uint)lists.Count, [.. lists]);
            SHMultiFileProperties((System.Runtime.InteropServices.ComTypes.IDataObject)all.BindToHandler(IntPtr.Zero, DataObject, typeof(System.Runtime.InteropServices.ComTypes.IDataObject).GUID), 0);
        }
        catch (Exception e) { Log.Write(e, "Properties"); }
        finally { foreach (var l in lists) Marshal.FreeCoTaskMem(l); }
    }

    private static readonly Guid DataObject = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");

    /// <summary>With each argument as it is, whatever is in it.</summary>
    public static bool Tell(string exe, params IEnumerable<string> args)
    {
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = Process.Start(start);
            return p is not null;
        }
        catch (Exception e) { Log.Write(e, exe); return false; }
    }

    private static void Start(string exe, string args)
    {
        try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false })?.Dispose(); }
        catch (Exception e) { Log.Write(e, exe); }
    }

    public static void Terminal(string folder)
    {
        foreach (var exe in new[] { "wt.exe", "powershell.exe" })
            try
            {
                var start = new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = folder };
                if (exe == "wt.exe") { start.ArgumentList.Add("-d"); start.ArgumentList.Add(folder.EndsWith('\\') ? folder + "." : folder); }
                Process.Start(start)?.Dispose();
                return;
            }
            catch (Win32Exception) { }
    }

    /// <summary>Only when the user asks to see a folder there.</summary>
    public static void Explorer(string what) => Start("explorer.exe", what.Contains(' ') ? $"\"{what}\"" : what);

    /// <summary>The other Deck apps, next to this one.</summary>
    public static string? Deck(string name)
    {
        var family = Path.GetDirectoryName(Path.GetDirectoryName(Environment.ProcessPath));
        var exe = family is null ? null : Path.Combine(family, name, name + ".exe");
        return File.Exists(exe) ? exe : null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHObjectProperties(IntPtr owner, uint kind, string name, string? page);
    [DllImport("shell32.dll")]
    private static extern int SHMultiFileProperties(System.Runtime.InteropServices.ComTypes.IDataObject data, uint flags);
}
