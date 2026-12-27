using System.IO;
using System.Text.Json;

namespace FileDeck.Shell;

/// <summary>
/// Copies that were begun. One is written down before its first file and crossed out after its last, so whatever ends it (Stop,
/// a stick pulled out, the power) leaves a note that it can be gone on with.
/// </summary>
internal static class Unfinished
{
    public sealed record Note(string Id, List<string> Paths, string Folder, bool Move, DateTime When, long Done, long Of);

    private static readonly Lock Gate = new();
    private static readonly string Kept = Path.Combine(Paths.Data, "copies.json");
    private static List<Note> All => field ??= Read();
    private static readonly HashSet<string> Running = [];
    public static event Action? Changed;

    private static List<Note> Read()
    {
        try { return DeckUpdates.SafeFile.Load(Kept, f => JsonSerializer.Deserialize<List<Note>>(File.ReadAllText(f))) ?? []; }
        catch (Exception e) { Log.Write(e, "Copies"); return []; }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            DeckUpdates.SafeFile.Write(Kept, JsonSerializer.Serialize(All));
        }
        catch (Exception e) { Log.Write(e, "Copies"); }
    }

    public static string Begin(IReadOnlyList<string> paths, string folder, bool move, long files)
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        lock (Gate)
        {
            // the same once more takes the place of the old one
            All.RemoveAll(n => Same(n, paths, folder));
            if (All.Count > 9) All.RemoveAt(0);
            All.Add(new(id, [.. paths], folder, move, DateTime.Now, 0, files));
            Running.Add(id);
            Save();
        }
        return id;
    }

    private static bool Same(Note n, IReadOnlyList<string> paths, string folder) => Ops.Same(n.Folder, folder) && n.Paths.Count == paths.Count && n.Paths.All(p => paths.Contains(p, StringComparer.OrdinalIgnoreCase));

    /// <summary>It's through, or it stopped with so many files done.</summary>
    public static void End(string id, bool through, long done)
    {
        lock (Gate)
        {
            Running.Remove(id);
            var i = All.FindIndex(n => n.Id == id);
            if (i < 0) return;
            if (through) All.RemoveAt(i); else All[i] = All[i] with { Done = done };
            Save();
        }
        Changed?.Invoke();
    }

    public static void Forget(string id)
    {
        Note? note;
        lock (Gate) { note = All.Find(n => n.Id == id); All.RemoveAll(n => n.Id == id); Save(); }
        // the piece of the large file it was at is of no use to anybody
        if (note is not null) Task.Run(() =>
        {
            foreach (var p in note.Paths)
                try
                {
                    var to = Path.Combine(note.Folder, Path.GetFileName(p));
                    File.Delete(to + Fast.Part);
                    if (Directory.Exists(to)) foreach (var f in Directory.EnumerateFiles(to, "*" + Fast.Part, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) File.Delete(f);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
        Changed?.Invoke();
    }

    /// <summary>Those that could go on now: both sides are there, and a part of it as well (what was undone isn't unfinished).</summary>
    public static List<Note> Ready()
    {
        List<Note> all;
        lock (Gate) all = [.. All.Where(n => !Running.Contains(n.Id))];
        return [.. all.Where(n => Directory.Exists(n.Folder) && n.Paths.Any(Ops.Exists) && n.Paths.Any(p => Ops.Exists(Path.Combine(n.Folder, Path.GetFileName(p)))))];
    }
}
