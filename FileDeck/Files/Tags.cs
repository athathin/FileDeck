using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace FileDeck.Files;

/// <summary>
/// Colours for files and folders. They are kept by path in a list of FileDeck's own, so nothing is written into the files; what
/// FileDeck itself renames, moves, deletes or brings back keeps its colours.
/// </summary>
internal static class Tags
{
    public const string Page = "tag:";
    public static readonly (string Name, Color Color)[] All =
        [("Red", Color.FromRgb(0xE5, 0x48, 0x4D)), ("Orange", Color.FromRgb(0xF5, 0x84, 0x24)), ("Yellow", Color.FromRgb(0xE8, 0xC2, 0x2E)), ("Green", Color.FromRgb(0x3D, 0xC6, 0x7C)), ("Blue", Color.FromRgb(0x3B, 0x9B, 0xF5)), ("Purple", Color.FromRgb(0xA8, 0x6B, 0xF0))];

    private static readonly Lock Gate = new();
    private static readonly string Kept = Path.Combine(Paths.Data, "tags.json");
    private static Dictionary<string, int> Map => field ??= Read();
    /// <summary>Read by every row on the screen: most people tag little, and then nothing has to be looked up.</summary>
    private static volatile bool _any;
    private static readonly ImageSource?[] Pictures = new ImageSource?[1 << 6];

    public static event Action? Changed;

    private static Dictionary<string, int> Read()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try { foreach (var (p, t) in DeckUpdates.SafeFile.Load(Kept, f => JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(f))) ?? []) map[p] = t & 63; }
        catch (Exception e) { Log.Write(e, "Tags"); }
        _any = map.Count > 0;
        return map;
    }

    private static void Save()
    {
        _any = Map.Count > 0;
        try
        {
            Directory.CreateDirectory(Paths.Data);
            DeckUpdates.SafeFile.Write(Kept, JsonSerializer.Serialize(Map));
        }
        catch (Exception e) { Log.Write(e, "Tags"); }
    }

    /// <summary>Reads the list once, before anything is shown.</summary>
    public static void Load() { lock (Gate) _ = Map.Count; }

    public static int Of(string path) { if (!_any) return 0; lock (Gate) return Map.GetValueOrDefault(path); }

    public static bool Is(string path) => path.StartsWith(Page, StringComparison.Ordinal);
    public static int Bit(string name) => Array.FindIndex(All, t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? 1 << i : 0;
    public static string NameOf(string page) => page[Page.Length..];

    /// <summary>Which colours are in use.</summary>
    public static int Used { get { if (!_any) return 0; lock (Gate) return Map.Values.Aggregate(0, (a, b) => a | b); } }

    public static List<string> With(int bits) { lock (Gate) return [.. Map.Where(x => (x.Value & bits) != 0).Select(x => x.Key)]; }

    public static void Set(IEnumerable<string> paths, int bit, bool on)
    {
        lock (Gate)
        {
            foreach (var p in paths)
            {
                var now = on ? Map.GetValueOrDefault(p) | bit : Map.GetValueOrDefault(p) & ~bit;
                if (now == 0) Map.Remove(p); else Map[p] = now;
            }
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Something has another place now, and everything in it as well.</summary>
    public static void Moved(IEnumerable<(string From, string To)> all)
    {
        if (!_any) return;
        var any = false;
        lock (Gate)
        {
            foreach (var (from, to) in all)
                foreach (var (p, t) in Map.Where(x => x.Key.Equals(from, StringComparison.OrdinalIgnoreCase) || x.Key.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    Map.Remove(p);
                    Map[to + p[from.Length..]] = t;
                    any = true;
                }
            if (any) Save();
        }
        if (any) Changed?.Invoke();
    }

    /// <summary>The dots beside a name; each mixture is drawn once.</summary>
    public static ImageSource? Dots(int bits)
    {
        if (bits == 0) return null;
        if (Pictures[bits] is { } known) return known;
        var group = new DrawingGroup();
        double x = 0;
        for (var i = 0; i < All.Length; i++)
        {
            if ((bits & 1 << i) == 0) continue;
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(All[i].Color), null, new EllipseGeometry(new Point(x + 5, 5), 5, 5)));
            x += 8;
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return Pictures[bits] = image;
    }
}
