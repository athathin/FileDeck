using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace FileDeck.Files;

/// <summary>Windows' libraries: several folders shown as one. Their files are the real ones, wherever they lie.</summary>
internal static class Library
{
    public const string All = "libraries:";
    private const string One = "library:";
    /// <summary>Where Windows keeps them; a test has its own.</summary>
    internal static string Home { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Libraries");

    public static bool Is(string path) => path.StartsWith(One, StringComparison.Ordinal);
    public static string FileOf(string path) => Path.Combine(Home, path[One.Length..] + ".library-ms");

    /// <summary>"CameraRoll" is how Windows writes "Camera Roll" there.</summary>
    public static string NameOf(string path) => path == All ? "Libraries" : string.Concat(path[One.Length..].Select((c, i) => i > 0 && char.IsUpper(c) && char.IsLower(path[One.Length + i - 1]) ? " " + c : c.ToString()));

    public static List<Entry> List()
    {
        if (!Directory.Exists(Home)) return [];
        return [.. Directory.GetFiles(Home, "*.library-ms").Select(f => One + Path.GetFileNameWithoutExtension(f)).Select(p => Entry.Make(p, NameOf(p), true, 0, File.GetLastWriteTime(FileOf(p)), FileAttributes.Normal))];
    }

    public static List<string> Folders(string path)
    {
        var all = new List<string>();
        foreach (var url in XDocument.Load(FileOf(path)).Descendants().Where(x => x.Name.LocalName == "url").Select(x => x.Value.Trim()))
        {
            var at = url.StartsWith("knownfolder:", StringComparison.OrdinalIgnoreCase) ? Guid.TryParse(url[12..], out var id) ? Known(id) : null : Environment.ExpandEnvironmentVariables(url);
            if (at is not null && Path.IsPathFullyQualified(at) && !all.Contains(at, StringComparer.OrdinalIgnoreCase)) all.Add(at);
        }
        return all;
    }

    /// <summary>What is in all of its folders that are there.</summary>
    public static List<Entry> Read(string path, CancellationToken stop) => [.. Folders(path).Where(Directory.Exists).SelectMany(f => Listing.Read(f, stop)).DistinctBy(e => e.Path, StringComparer.OrdinalIgnoreCase)];

    private static string? Known(Guid id)
    {
        try { return SHGetKnownFolderPath(id, 0x4000, 0, out var p) < 0 ? null : Take(p); }
        catch (COMException) { return null; }
        static string? Take(IntPtr p) { try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr user, out IntPtr path);
}
