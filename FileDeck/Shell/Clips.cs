using System.Collections.Specialized;
using System.IO;
using System.Windows;

namespace FileDeck.Shell;

/// <summary>Files on the clipboard, in the form File Explorer and other programs use.</summary>
internal static class Clips
{
    private const string Own = "FileDeck.Paths";
    private const string Effect = "Preferred DropEffect";
    private static HashSet<string> _cut = [];
    private static uint _mine;

    public static event Action? Changed;

    /// <summary>Shown pale until it's pasted, or something else is copied.</summary>
    public static bool IsCut(string path) => _cut.Count > 0 && _cut.Contains(path);

    /// <summary>What lies in an archive becomes real files only when another program asks for them.</summary>
    private sealed class FromArchive(IReadOnlyList<string> paths) : IDataObject
    {
        private string[]? _files;
        private static bool Files(string format) => format is "FileDrop" or "FileNameW" or "FileName";
        public object? GetData(string format, bool convert)
        {
            if (format == Own) return string.Join('\n', paths);
            if (!Files(format)) return null;
            if (_files is null)
            {
                Directory.CreateDirectory(FileDeck.Files.Arc.Temp);
                try { _files = [.. FileDeck.Files.Arc.Extract(new("Taking files out of the archive"), paths, FileDeck.Files.Arc.Temp).Out.Select(o => o.There)]; }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { _files = []; }
            }
            return format == "FileDrop" ? _files : _files.Take(1).ToArray();
        }
        public object? GetData(string format) => GetData(format, true);
        public object? GetData(Type format) => null;
        public bool GetDataPresent(string format, bool convert) => format == Own || Files(format);
        public bool GetDataPresent(string format) => GetDataPresent(format, true);
        public bool GetDataPresent(Type format) => false;
        public string[] GetFormats(bool convert) => [Own, DataFormats.FileDrop];
        public string[] GetFormats() => GetFormats(true);
        public void SetData(object data) { }
        public void SetData(string format, object data) { }
        public void SetData(Type format, object data) { }
        public void SetData(string format, object data, bool convert) { }
    }

    /// <summary>For dragging: also files in archives can go to other programs.</summary>
    public static DataObject Dragged(IReadOnlyList<string> paths) => paths.Any(Files.Arc.Is) ? new DataObject(new FromArchive(paths)) : Data(paths, false);

    public static DataObject Data(IReadOnlyList<string> paths, bool cut)
    {
        // what lies on a phone or in an archive has no path other programs could use: only FileDeck itself understands these
        if (paths.Any(p => Files.Far.Shell(p) || Files.Arc.Is(p))) { var own = new DataObject(); own.SetData(Own, string.Join('\n', paths)); return own; }
        var files = new StringCollection();
        files.AddRange([.. paths]);
        var d = new DataObject();
        d.SetFileDropList(files);
        d.SetData(Effect, new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        return d;
    }

    public static bool Set(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return false;
        if (!Put(Data(paths, cut))) return false;
        _mine = GetClipboardSequenceNumber();
        Mark(cut ? new(paths, StringComparer.OrdinalIgnoreCase) : []);
        return true;
    }

    public static bool Text(string text) => Put(text);

    /// <summary>Clipboard managers read whatever is copied, and nobody else gets at it meanwhile: worth another try.</summary>
    private static bool Put(object what)
    {
        for (var left = 3; ; left--)
        {
            try { Clipboard.SetDataObject(what, true); return true; }
            catch (Exception) when (left > 1) { Thread.Sleep(80); }
            catch (Exception e) { Log.Write(e, "Clipboard"); return false; }
        }
    }

    private static void Mark(HashSet<string> cut)
    {
        if (cut.Count == 0 && _cut.Count == 0) return;
        _cut = cut;
        Changed?.Invoke();
    }

    /// <summary>Somebody else copied something: what was cut here no longer is.</summary>
    public static void Look()
    {
        if (_cut.Count > 0 && GetClipboardSequenceNumber() != _mine) Mark([]);
    }

    public static bool HasFiles
    {
        get
        {
            try { return Clipboard.ContainsFileDropList() || Clipboard.ContainsData(Own); }
            catch { return false; }
        }
    }

    public static (List<string> Paths, bool Cut)? Get()
    {
        for (var left = 3; ; left--)
        {
            try { return Clipboard.GetDataObject() is { } d ? Read(d) : null; }
            catch (Exception) when (left > 1) { Thread.Sleep(80); }
            catch (Exception e) { Log.Write(e, "Clipboard"); return null; }
        }
    }

    public static string[]? PathsOf(IDataObject d) => d.GetDataPresent(Own) ? (d.GetData(Own) as string)?.Split('\n') : d.GetData(DataFormats.FileDrop) as string[];

    public static (List<string> Paths, bool Cut)? Read(IDataObject d)
    {
        if (PathsOf(d) is not { Length: > 0 } files) return null;
        var cut = d.GetData(Effect) is MemoryStream { Length: >= 4 } m && (BitConverter.ToInt32(m.ToArray()) & 2) != 0;
        return ([.. files], cut);
    }

    /// <summary>What was cut has been moved, and can't be again.</summary>
    public static void Moved()
    {
        try { Clipboard.Clear(); } catch { }
        Mark([]);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
