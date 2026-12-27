using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FileDeck.Shell;

/// <summary>New files: empty ones as each program wants them, shortcuts, and files out of what is on the clipboard.</summary>
internal static class Fresh
{
    /// <summary>A name nothing in the folder has yet: "New.txt", "New (2).txt".</summary>
    public static string Free(string folder, string name)
    {
        var (stem, end) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
        var path = Path.Combine(folder, name);
        for (var i = 2; Ops.Exists(path); i++) path = Path.Combine(folder, $"{stem} ({i}){end}");
        return path;
    }

    /// <summary>What a new file of this kind begins with, from the same place as File Explorer's "New" menu. Null when a
    /// program wants to make it itself.</summary>
    public static byte[]? Template(string extension)
    {
        try
        {
            using var kind = Registry.ClassesRoot.OpenSubKey(extension);
            if (kind is null) return [];
            foreach (var name in kind.GetSubKeyNames().Prepend("").Select(n => n is "" or "ShellNew" ? "ShellNew" : n + @"\ShellNew").Distinct())
            {
                using var k = kind.OpenSubKey(name);
                if (k is null) continue;
                if (k.GetValue("Data") is { } data) return data as byte[] ?? System.Text.Encoding.Default.GetBytes(data.ToString()!);
                if (k.GetValue("FileName") is string file)
                {
                    file = Environment.ExpandEnvironmentVariables(file);
                    foreach (var at in new[] { file, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Templates), file), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates), file), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew", file) })
                        if (File.Exists(at)) return File.ReadAllBytes(at);
                }
                if (k.GetValue("NullFile") is not null) return [];
                if (k.GetValue("Command") is not null) return null;
            }
        }
        catch (Exception e) { Log.Write(e, "New " + extension); }
        return [];
    }

    /// <summary>Windows asks what it should lead to, and takes the file away again when nobody says.</summary>
    public static void ShortcutWizard(string folder)
    {
        var path = Free(folder, "New shortcut.lnk");
        File.WriteAllBytes(path, []);
        Process.Start(new ProcessStartInfo("rundll32.exe", $"appwiz.cpl,NewLinkHere {path}") { UseShellExecute = false })?.Dispose();
    }

    public static Task<Outcome> Shortcuts(IReadOnlyList<string> to, string folder) => Ops.Make(to.Count == 1 ? $"Shortcut to \"{Files.Places.NameOf(to[0])}\"" : $"{to.Count} shortcuts", () => Links(to, folder));

    private static IEnumerable<string> Links(IReadOnlyList<string> to, string folder)
    {
        foreach (var t in to)
        {
            var path = Free(folder, Files.Places.NameOf(t).Replace(":", "") + " - Shortcut.lnk");
            DeckUpdates.Shortcuts.Create(folder, Path.GetFileNameWithoutExtension(path), t);
            yield return path;
        }
    }

    // ---------- out of the clipboard ----------

    /// <summary>"picture" or "text" when there is one that could become a file.</summary>
    public static string? OnClipboard
    {
        get
        {
            try { return Clipboard.ContainsFileDropList() ? null : Clipboard.ContainsImage() ? "picture" : Clipboard.ContainsText() ? "text" : null; }
            catch { return null; }
        }
    }

    public static Task<Outcome>? FromClipboard(string folder)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
            {
                // (its transparency is often said to be nothing at all: without it the picture is what one saw)
                var plain = new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgr24, null, 0);
                plain.Freeze();
                return Ops.Make("Paste a picture", () => One(Free(folder, $"Picture {stamp}.png"), f => { var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(plain)); png.Save(f); }));
            }
            if (Clipboard.ContainsText() && Clipboard.GetText() is { Length: > 0 } text)
                return Ops.Make("Paste text", () => One(Free(folder, $"Text {stamp}.txt"), f => { using var w = new StreamWriter(f); w.Write(text); }));
        }
        catch (Exception e) { Log.Write(e, "Paste as a file"); }
        return null;
    }

    private static IEnumerable<string> One(string path, Action<Stream> write)
    {
        using (var f = new FileStream(path, FileMode.CreateNew)) write(f);
        yield return path;
    }
}
