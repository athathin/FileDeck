using System.IO;

namespace FileDeck.Files;

/// <summary>New names for several things at once.</summary>
internal static class Renames
{
    /// <summary>"Trip" for three files: Trip 1.jpg, Trip 2.jpg, Trip 3.jpg; with # the number goes there, as wide as there are #.</summary>
    public static List<string> Numbered(IReadOnlyList<(string Name, bool Folder)> old, string pattern, int from)
    {
        var width = pattern.Count(c => c == '#');
        var digits = Math.Max(width, 1);
        return [.. old.Select((o, i) =>
        {
            var n = (from + i).ToString().PadLeft(digits, '0');
            var at = pattern.IndexOf('#');
            var name = at < 0 ? $"{pattern} {n}" : pattern[..at] + n + pattern[at..].Replace("#", "");
            return name.Trim() + Ending(o);
        })];
    }

    public static List<string> Replaced(IReadOnlyList<(string Name, bool Folder)> old, string find, string with) =>
        [.. old.Select(o =>
        {
            if (find.Length == 0) return o.Name;
            var ending = Ending(o);
            return o.Name[..^ending.Length].Replace(find, with, StringComparison.CurrentCultureIgnoreCase).Trim() + ending;
        })];

    private static string Ending((string Name, bool Folder) o) => o.Folder || o.Name.LastIndexOf('.') <= 0 ? "" : Path.GetExtension(o.Name);

    /// <summary>Why a name can't be used, or null.</summary>
    public static string? Problem(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "A name can't be empty.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "A name can't have any of these: \\ / : * ? \" < > |";
        if (name.EndsWith('.') || name.EndsWith(' ')) return "A name can't end with a dot or a space.";
        return null;
    }

    /// <summary>The first problem of a whole set: a bad name, one given twice, or one another file in the folder has.</summary>
    public static string? Problem(IReadOnlyList<string> old, IReadOnlyList<string> now, Func<string, bool> exists)
    {
        var mine = new HashSet<string>(old, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in now)
        {
            if (Problem(n) is { } p) return p;
            if (!seen.Add(n)) return $"Two of them would be called \"{n}\".";
            if (!mine.Contains(n) && exists(n)) return $"There is already a \"{n}\" here.";
        }
        return null;
    }
}
