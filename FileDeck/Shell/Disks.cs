using System.IO;
using System.Runtime.InteropServices;

namespace FileDeck.Shell;

/// <summary>Letters for folders on the network, and formatting. Windows' own dialogs do both, with their own questions.</summary>
internal static class Disks
{
    /// <summary>Windows' "Map network drive"; true when a drive came of it.</summary>
    public static Task<bool> Connect(IntPtr owner, string? folder = null) => Com.Apart(() =>
    {
        var name = Marshal.StringToHGlobalUni(folder);
        var about = Marshal.AllocHGlobal(Marshal.SizeOf<Resource>());
        try
        {
            Marshal.StructureToPtr(new Resource { Kind = 1, Remote = name }, about, false);
            var ask = new Ask { Size = Marshal.SizeOf<Ask>(), Owner = owner, About = about, Flags = folder is null ? 0 : 1 };
            return WNetConnectionDialog1(ref ask) == 0;
        }
        finally { Marshal.FreeHGlobal(about); Marshal.FreeHGlobal(name); }
    });

    /// <summary>Takes the letter away, also for the next start of Windows; 0, or Windows' number for what is in the way.</summary>
    public static Task<int> Disconnect(string drive, bool force) => Task.Run(() => WNetCancelConnection2(drive.TrimEnd('\\'), 1, force));

    /// <summary>Files on it are open.</summary>
    public static bool InUse(int error) => error is 2401 or 2404;

    /// <summary>Not the drive Windows or the user's own folders are on.</summary>
    public static bool CanFormat(string drive, DriveType kind)
    {
        bool On(Environment.SpecialFolder f) => Environment.GetFolderPath(f).StartsWith(drive, StringComparison.OrdinalIgnoreCase);
        return kind is DriveType.Removable or DriveType.Fixed && drive is [>= 'A' and <= 'Z', ':', ..]
            && !On(Environment.SpecialFolder.Windows) && !On(Environment.SpecialFolder.UserProfile) && Environment.ProcessPath?.StartsWith(drive, StringComparison.OrdinalIgnoreCase) != true;
    }

    /// <summary>Opens Windows' window for it. Nothing happens before the user has pressed Start there and confirmed.</summary>
    public static Task<uint> Format(IntPtr owner, string drive) => Com.Apart(() => SHFormatDrive(owner, (uint)(char.ToUpperInvariant(drive[0]) - 'A'), 0xFFFF, 0));

    [StructLayout(LayoutKind.Sequential)]
    private struct Resource { public int Scope, Kind, Display, Usage; public IntPtr Local, Remote, Comment, Provider; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Ask { public int Size; public IntPtr Owner, About; public int Flags, Number; }

    [DllImport("mpr.dll")]
    private static extern int WNetConnectionDialog1(ref Ask ask);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2(string name, int flags, bool force);
    [DllImport("shell32.dll")]
    private static extern uint SHFormatDrive(IntPtr owner, uint drive, uint id, uint options);
}
