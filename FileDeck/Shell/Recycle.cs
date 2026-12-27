using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileDeck.Shell;

/// <summary>Whether something can go to the Recycle Bin at all. Windows deletes for good what can't, so FileDeck asks first.</summary>
internal static class Recycle
{
    /// <summary>Why this item can't go to the Recycle Bin, or null when it can.</summary>
    public static string? NoBin(string path, long size)
    {
        if (Files.Far.Shell(path)) return "Phones have no Recycle Bin.";
        var root = Path.GetPathRoot(path) ?? "";
        if (root.Length == 0 || root.StartsWith(@"\\")) return "Network locations have no Recycle Bin.";
        try
        {
            switch (new DriveInfo(root).DriveType)
            {
                case DriveType.Network: return "Network drives have no Recycle Bin.";
                case DriveType.Removable: return "Removable drives (USB sticks, memory cards) have no Recycle Bin.";
                case DriveType.CDRom: return "This drive has no Recycle Bin.";
            }
        }
        catch { }
        try
        {
            using var global = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket");
            var sb = new System.Text.StringBuilder(64);
            RegistryKey? vol = null;
            if (GetVolumeNameForVolumeMountPoint(root.EndsWith('\\') ? root : root + "\\", sb, sb.Capacity))
            {
                var name = sb.ToString();
                var i = name.IndexOf('{');
                if (i >= 0) vol = global?.OpenSubKey(@"Volume\" + name[i..].TrimEnd('\\'));
            }
            using (vol)
            {
                if (((vol?.GetValue("NukeOnDelete") ?? global?.GetValue("NukeOnDelete")) as int?) == 1)
                    return "The Recycle Bin on this drive is set to delete files at once.";
                if ((vol?.GetValue("MaxCapacity") ?? global?.GetValue("MaxCapacity")) is int mb && mb > 0 && size > mb * 1024L * 1024L)
                    return $"It's bigger than this drive's Recycle Bin ({Fmt.Size(mb * 1024L * 1024L)}), so Windows can't keep it there.";
            }
        }
        catch { }
        return null;
    }

    /// <summary>Whether this much more goes into a drive's bin without anything old being thrown out for it.</summary>
    public static bool Fits(string root, long more)
    {
        if (NoBin(root + "x", more) is not null) return false;
        try
        {
            var info = new BinInfo { Size = Marshal.SizeOf<BinInfo>() };
            if (SHQueryRecycleBin(root, ref info) != 0) return false;
            using var global = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket");
            var sb = new System.Text.StringBuilder(64);
            var room = 0L;
            if (GetVolumeNameForVolumeMountPoint(root, sb, sb.Capacity) && sb.ToString() is var name && name.IndexOf('{') is >= 0 and var i)
            {
                using var vol = global?.OpenSubKey(@"Volume\" + name[i..].TrimEnd('\\'));
                if (vol?.GetValue("MaxCapacity") is int mb) room = mb * 1024L * 1024L;
            }
            // (without a number of its own a bin holds about a twentieth of the drive)
            if (room == 0) room = new DriveInfo(root).TotalSize / 20;
            return info.Bytes + more < room;
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BinInfo { public int Size; public long Bytes, Items; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
    private static extern int SHQueryRecycleBin(string root, ref BinInfo info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, System.Text.StringBuilder name, int size);
}
