using System.IO;
using System.Reflection;

namespace FileDeck.Files;

/// <summary>Names and ways of folders, and where the user keeps things.</summary>
internal static class Places
{
    /// <summary>One way to write each folder: "C:\" for a disk, no backslash at the end of the others.</summary>
    public static string Tidy(string path)
    {
        if (path.Length == 0 || Far.Is(path)) return path.StartsWith(@"\\") ? path.TrimEnd('\\') : path;
        path = path.Replace('/', '\\');
        if (path.Length == 2 && path[1] == ':') path += "\\";
        try { path = Path.GetFullPath(path); } catch { return path; }
        path = Path.TrimEndingDirectorySeparator(path);
        return path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) + path[1..] : path;
    }

    public static string? Parent(string path) => Far.Is(path) ? Far.Parent(path) : path.StartsWith(@"\\") && Path.GetDirectoryName(path) is null ? path[..path.LastIndexOf('\\')] : Path.GetDirectoryName(path) is { Length: > 0 } p ? p : null;

    public static string NameOf(string path) => Far.Is(path) ? Far.NameOf(path) : Path.GetFileName(path) is { Length: > 0 } n ? n : path.TrimEnd('\\');

    /// <summary>The folders on the way to this one, itself included.</summary>
    public static List<(string Name, string Path)> Steps(string path)
    {
        var steps = new List<(string, string)>();
        for (var at = path.Length > 0 ? path : null; at is not null; at = Parent(at)) steps.Insert(0, (NameOf(at), at));
        return steps;
    }

    public static DriveType KindOf(string path)
    {
        try { return path.StartsWith(@"\\") ? DriveType.Network : new DriveInfo(Path.GetPathRoot(path)!).DriveType; }
        catch { return DriveType.Unknown; }
    }

    private static string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    private static string Profile => Of(Environment.SpecialFolder.UserProfile);

    public static List<string> Usual() => [.. new[]
    {
        Of(Environment.SpecialFolder.DesktopDirectory), Path.Combine(Profile, "Downloads"), Of(Environment.SpecialFolder.MyDocuments),
        Of(Environment.SpecialFolder.MyPictures), Of(Environment.SpecialFolder.MyMusic), Of(Environment.SpecialFolder.MyVideos)
    }.Where(p => p.Length > 0 && Directory.Exists(p)).Select(Tidy)];

    /// <summary>What is pinned in File Explorer, to begin with the same; the usual folders when that can't be found out.</summary>
    public static List<string> ExplorerPins()
    {
        var pins = new List<string>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic item in shell.Namespace("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}").Items())
                if (item.ExtendedProperty("System.Home.IsPinned") is true && item.Path is string p && Directory.Exists(p)) pins.Add(Tidy(p));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or TargetInvocationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException or NullReferenceException)
        {
            Log.Write(e, "Explorer's pins");
        }
        return pins.Count > 0 ? [.. pins.Distinct(StringComparer.OrdinalIgnoreCase)] : Usual();
    }

    public static string Glyph(string path)
    {
        if (path.Length == 0) return G.Home;
        if (Far.Is(path)) return Far.Glyph(path);
        if (path.Length <= 3) return KindOf(path) == DriveType.Removable ? G.Usb : G.Drive;
        bool Is(string p) => p.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(p), path, StringComparison.OrdinalIgnoreCase);
        if (Is(Of(Environment.SpecialFolder.DesktopDirectory))) return G.Desktop;
        if (Is(Path.Combine(Profile, "Downloads"))) return G.Download;
        if (Is(Of(Environment.SpecialFolder.MyDocuments))) return G.Document;
        if (Is(Of(Environment.SpecialFolder.MyPictures))) return G.Picture;
        if (Is(Of(Environment.SpecialFolder.MyMusic))) return G.Music;
        if (Is(Of(Environment.SpecialFolder.MyVideos))) return G.Video;
        return Is(Profile) ? G.User : G.Folder;
    }

    public sealed record Disk(string Path, string Name, long Free, long Total, DriveType Kind);

    /// <summary>The drives that are there now. One that sleeps or is far away takes its time: not for the window's thread.</summary>
    public static List<Disk> Disks()
    {
        var all = new List<Disk>();
        foreach (var d in DriveInfo.GetDrives())
            try
            {
                if (d.DriveType == DriveType.Network)
                {
                    // one that isn't there lets Windows wait for a long time; its letter can still be taken away
                    var there = Task.Run(() => d.IsReady);
                    if (!there.Wait(1500) || !there.Result) { all.Add(new(d.Name, $"Network drive ({d.Name.TrimEnd('\\')})", 0, 0, d.DriveType)); continue; }
                }
                else if (!d.IsReady) continue;
                var kind = d.DriveType switch { DriveType.Removable => "USB drive", DriveType.Network => "Network drive", DriveType.CDRom => "Disc", _ => "Local disk" };
                all.Add(new(d.Name, $"{(d.VolumeLabel is { Length: > 0 } l ? l : kind)} ({d.Name.TrimEnd('\\')})", d.AvailableFreeSpace, d.TotalSize, d.DriveType));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return all;
    }
}
