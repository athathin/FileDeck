using System.Buffers;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;

namespace FileDeck.Files;

/// <summary>
/// What is looked for: every word must be in the name, in any order, whatever its capitals and accents. With * or ? the whole
/// name has to fit ("*.pdf"); several patterns can be given, and one that fits is enough. Filters go with it:
/// type: ext: size: dm: tag: file: folder: content: and folder\name.
/// </summary>
internal sealed partial class Query
{
    private readonly List<string> _words = [], _patterns = [], _ways = [], _texts = [];
    private HashSet<string>? _types;
    private bool? _folders;
    private long _least = -1, _most = long.MaxValue;
    private DateTime _from = DateTime.MinValue, _to = DateTime.MaxValue;
    private bool _bySize, _byDate;

    /// <summary>The first filter that says nothing FileDeck knows.</summary>
    public string? Problem { get; private set; }

    public Query(string text, DateTime? now = null)
    {
        foreach (Match m in Part().Matches(text))
        {
            var (key, value) = (m.Groups["k"].Value.ToLowerInvariant(), (m.Groups["q"].Success ? m.Groups["q"] : m.Groups["v"]).Value);
            var ok = key switch
            {
                "" => Word(value, m.Groups["q"].Success),
                "type" or "kind" => Types(value),
                "ext" => Extensions(value),
                "size" => Sizes(value),
                "dm" or "date" => Dates(value, now ?? DateTime.Now),
                "file" => Only(false, value),
                "folder" => Only(true, value),
                "content" => Text(value),
                "tag" or "colour" or "color" => Coloured(value),
                _ => Word(m.Value, false)
            };
            if (!ok) Problem ??= m.Value;
        }
    }

    [GeneratedRegex("""(?:(?<k>[A-Za-z]+):)?"(?<q>[^"]*)"?|(?<k>[A-Za-z]{2,}):(?<v>\S*)|(?<v>\S+)""")]
    private static partial Regex Part();

    private bool Word(string w, bool quoted)
    {
        w = Fold(w);
        if (!quoted && w.LastIndexOf('\\') is >= 0 and var i)
        {
            _ways.AddRange(w[..i].Split('\\', StringSplitOptions.RemoveEmptyEntries));
            w = w[(i + 1)..];
        }
        if (w.Length > 0) (w.AsSpan().ContainsAny('*', '?') ? _patterns : _words).Add(w);
        return true;
    }

    private int _tags;
    /// <summary>Only things with one of these colours; 0 = whatever.</summary>
    public int Tagged => _tags;
    private bool Coloured(string value) { foreach (var v in Split(value)) { if (Tags.Bit(v) is not (> 0 and var b)) return false; _tags |= b; } return _tags != 0; }

    private bool Only(bool folders, string word) { _folders = folders; return Word(word, false); }
    private bool Text(string t) { if (t.Length > 0) { _texts.Add(t); _folders = false; } return true; }

    public static readonly (string Name, string Label, string Ends)[] Kinds =
    [
        ("folder", "Folders", ""),
        ("document", "Documents", ".pdf .doc .docx .odt .rtf .txt .md .xls .xlsx .ods .csv .ppt .pptx .odp .epub .one .tex .log"),
        ("image", "Pictures", ".jpg .jpeg .png .gif .bmp .webp .heic .heif .avif .tif .tiff .svg .ico .raw .cr2 .cr3 .nef .arw .dng .psd .jxl"),
        ("video", "Videos", ".mp4 .mkv .avi .mov .wmv .webm .m4v .mpg .mpeg .flv .3gp .ts .m2ts .vob"),
        ("audio", "Music", ".mp3 .flac .wav .m4a .aac .ogg .opus .wma .aiff .mid .ape"),
        ("archive", "Archives", ".zip .rar .7z .tar .gz .bz2 .xz .zst .cab .iso .tgz .jar .wim"),
        ("code", "Code", ".cs .rs .py .js .jsx .tsx .c .h .cpp .hpp .java .kt .go .php .rb .swift .html .css .scss .json .xml .xaml .yml .yaml .toml .sql .sh .ps1 .bat .cmd .lua .vb .ini"),
        ("app", "Programs", ".exe .msi .msix .appx .lnk .apk .com .scr"),
    ];

    private bool Types(string value)
    {
        foreach (var v in Split(value))
        {
            var kind = Kinds.FirstOrDefault(k => k.Name == v || k.Name + "s" == v || k.Label.Equals(v, StringComparison.OrdinalIgnoreCase));
            if (kind.Name is null) return false;
            if (kind.Name == "folder") { _folders = true; continue; }
            _types ??= new(StringComparer.OrdinalIgnoreCase);
            _types.UnionWith(kind.Ends.Split(' '));
            _folders ??= false;
        }
        return value.Length > 0;
    }

    private bool Extensions(string value)
    {
        _types ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var v in Split(value)) _types.Add("." + v.TrimStart('*', '.'));
        _folders = false;
        return _types.Count > 0;
    }

    private static string[] Split(string s) => s.ToLowerInvariant().Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private bool Sizes(string v)
    {
        const long k = 1024, m = k * k;
        (long, long)? range = v.ToLowerInvariant() switch
        {
            "empty" => (0, 0), "tiny" => (1, 10 * k), "small" => (10 * k + 1, 100 * k), "medium" => (100 * k + 1, m), "large" => (m + 1, 16 * m),
            "huge" => (16 * m + 1, 128 * m), "gigantic" => (128 * m + 1, long.MaxValue), _ => null
        };
        if (range is null)
        {
            var (low, high, more, less) = Range(v);
            if (Bytes(low) is not { } a || Bytes(high) is not { } b) return false;
            range = (low.Length == 0 ? 0 : a + (more ? 1 : 0), high.Length == 0 ? long.MaxValue : b - (less ? 1 : 0));
        }
        (_least, _most) = (Math.Max(_least, range.Value.Item1), Math.Min(_most, range.Value.Item2));
        _folders ??= false;
        return _bySize = true;
    }

    /// <summary>"&gt;a", "&lt;=b", "a..b" or "a": its two ends, and whether they themselves are outside.</summary>
    private static (string Low, string High, bool More, bool Less) Range(string v) =>
        v.Split("..") is [var a, var b] ? (a, b, false, false)
        : v.StartsWith(">=") ? (v[2..], "", false, false) : v.StartsWith('>') ? (v[1..], "", true, false)
        : v.StartsWith("<=") ? ("", v[2..], false, false) : v.StartsWith('<') ? ("", v[1..], false, true) : (v, v, false, false);

    private static long? Bytes(string s)
    {
        if (s.Length == 0) return 0;
        var m = Regex.Match(s, @"^(\d+(?:[.,]\d+)?)\s*([kmgt]?)b?$", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var n = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        return (long)(n * Math.Pow(1024, " kmgt".IndexOf(m.Groups[2].Value.Length == 0 ? ' ' : char.ToLowerInvariant(m.Groups[2].Value[0]))));
    }

    private bool Dates(string v, DateTime now)
    {
        var (low, high, more, less) = Range(v.ToLowerInvariant());
        if (low.Length > 0)
        {
            if (Span(low, now) is not { } a) return false;
            _from = more ? a.To : a.From;
        }
        if (high.Length > 0)
        {
            if (Span(high, now) is not { } b) return false;
            _to = less ? b.From : b.To;
        }
        return _byDate = low.Length + high.Length > 0;
    }

    /// <summary>From the first moment up to, and without, the last.</summary>
    private static (DateTime From, DateTime To)? Span(string v, DateTime now)
    {
        var day = now.Date;
        var week = day.AddDays(-(((int)day.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7));
        var month = new DateTime(day.Year, day.Month, 1);
        switch (v)
        {
            case "today": return (day, day.AddDays(1));
            case "yesterday": return (day.AddDays(-1), day);
            case "week" or "thisweek": return (week, week.AddDays(7));
            case "lastweek": return (week.AddDays(-7), week);
            case "month" or "thismonth": return (month, month.AddMonths(1));
            case "lastmonth": return (month.AddMonths(-1), month);
            case "year" or "thisyear": return (new(day.Year, 1, 1), new(day.Year + 1, 1, 1));
            case "lastyear": return (new(day.Year - 1, 1, 1), new(day.Year, 1, 1));
        }
        if (Regex.Match(v, @"^(\d{1,4})([hdw])$") is { Success: true } m)
        {
            var n = int.Parse(m.Groups[1].Value);
            return (m.Groups[2].Value switch { "h" => now.AddHours(-n), "d" => now.AddDays(-n), _ => now.AddDays(-7 * n) }, DateTime.MaxValue);
        }
        if (DateTime.TryParseExact(v, "yyyy-M-d", CultureInfo.InvariantCulture, 0, out var d)) return (d, d.AddDays(1));
        if (DateTime.TryParseExact(v, "yyyy-M", CultureInfo.InvariantCulture, 0, out d)) return (d, d.AddMonths(1));
        if (DateTime.TryParseExact(v, "yyyy", CultureInfo.InvariantCulture, 0, out d)) return (d, d.AddYears(1));
        return null;
    }

    // ---------- asking ----------

    public bool Empty => _words.Count == 0 && _patterns.Count == 0 && !HasFilter && _ways.Count == 0;
    public bool HasPattern => _patterns.Count > 0;
    public bool HasFilter => _types is not null || _folders is not null || _bySize || _byDate || _texts.Count > 0 || _tags != 0;
    public bool Inside => _texts.Count > 0;
    /// <summary>Only words: a list of names can answer that alone.</summary>
    public bool Plain => !HasPattern && !HasFilter && _ways.Count == 0;

    /// <summary>What surely is in the name of everything that fits, for a list of names; empty when there is nothing like that.</summary>
    public string Sure => string.Join(' ', _words.Concat(_patterns.Count == 1 ? _patterns[0].Split('*', '?').Where(p => p.Length > 1) : []).Concat(_patterns.Count == 0 && _types is { Count: 1 } ? _types : []));

    public bool Fits(ReadOnlySpan<char> name)
    {
        if (_words.Count == 0 && _patterns.Count == 0) return true;
        // plain names, which most are, need no work of their own
        if (!Ascii.IsValid(name)) name = Fold(name.ToString());
        foreach (var w in _words) if (!name.Contains(w, StringComparison.OrdinalIgnoreCase)) return false;
        if (_patterns.Count == 0) return true;
        // "*.*" means everything, as it always has
        foreach (var p in _patterns) if (p == "*.*" || FileSystemName.MatchesSimpleExpression(p, name)) return true;
        return false;
    }

    /// <summary>All but what is written inside of it.</summary>
    public bool Fits(ref FileSystemEntry e) =>
        (_folders is not { } f || f == e.IsDirectory || f && _types is not null) && (!_bySize || !e.IsDirectory && e.Length >= _least && e.Length <= _most)
        && TypeFits(e.FileName, e.IsDirectory) && Fits(e.FileName) && (!_byDate || DateFits(e.LastWriteTimeUtc.LocalDateTime)) && WayFits(e.Directory);

    public bool Fits(Entry e) =>
        (_folders is not { } f || f == e.Folder || f && _types is not null) && (!_bySize || !e.Folder && e.Size >= _least && e.Size <= _most)
        && TypeFits(e.Name, e.Folder) && Fits(e.Name) && (!_byDate || DateFits(e.Modified)) && WayFits(e.Where);

    private bool DateFits(DateTime d) => d >= _from && d < _to;

    private bool TypeFits(ReadOnlySpan<char> name, bool folder)
    {
        if (_types is null) return true;
        if (folder) return _folders == true;
        var end = Path.GetExtension(name);
        return end.Length > 0 && _types.GetAlternateLookup<ReadOnlySpan<char>>().Contains(end);
    }

    private bool WayFits(ReadOnlySpan<char> folder)
    {
        if (_ways.Count == 0) return true;
        // "docs\\report": the folder it lies in, and with more of them those above it
        var way = Fold(folder.ToString()).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (way.Length < _ways.Count) return false;
        for (var i = 1; i <= _ways.Count; i++) if (!way[^i].Contains(_ways[^i], StringComparison.Ordinal)) return false;
        return true;
    }

    // ---------- inside files ----------

    private const long Longest = 32 << 20;
    private static readonly SearchValues<string> Office = SearchValues.Create([".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".docm", ".xlsm"], StringComparison.OrdinalIgnoreCase);

    public bool FitsInside(Entry e)
    {
        if (_texts.Count == 0) return true;
        if (e.Folder || e.Online || e.Size == 0 || e.Size > Longest) return false;
        try
        {
            var text = Office.Contains(e.Extension) ? Documents(e.Path) : Read(e.Path);
            return text is not null && _texts.TrueForAll(t => text.Contains(t, StringComparison.CurrentCultureIgnoreCase));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    private static string? Read(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        var n = (int)Math.Min(f.Length, Longest);
        var room = ArrayPool<byte>.Shared.Rent(n);
        try
        {
            // the beginning tells whether it is text at all
            var got = f.ReadAtLeast(room.AsSpan(0, Math.Min(n, 4096)), Math.Min(n, 4096), false);
            var head = room.AsSpan(0, got);
            var wide = head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]);
            if (!wide && head.Contains((byte)0)) return null;
            got += f.ReadAtLeast(room.AsSpan(got, n - got), n - got, false);
            var all = room.AsSpan(0, got);
            if (wide) return Encoding.Unicode.GetString(all[2..]);
            return System.Text.Unicode.Utf8.IsValid(all) ? Encoding.UTF8.GetString(all) : Encoding.Latin1.GetString(all);
        }
        finally { ArrayPool<byte>.Shared.Return(room); }
    }

    /// <summary>Word, Excel, PowerPoint and OpenDocument files are archives with their text in XML.</summary>
    private static string Documents(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(f);
        var b = new StringBuilder();
        foreach (var e in zip.Entries)
        {
            var n = e.FullName;
            if (!(n is "content.xml" or "xl/sharedStrings.xml" || n.StartsWith("word/") && n.EndsWith(".xml") || n.StartsWith("ppt/slides/slide") || n.StartsWith("xl/worksheets/sheet")) || e.Length > Longest) continue;
            using var r = new StreamReader(e.Open());
            // the end of a paragraph parts words, any other mark doesn't
            b.Append(System.Net.WebUtility.HtmlDecode(Mark().Replace(r.ReadToEnd(), m => m.Value is "</w:p>" or "</a:p>" or "</text:p>" or "</si>" or "</v>" ? "\n" : ""))).Append('\n');
        }
        return b.ToString();
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Mark();

    /// <summary>Small letters without accents; the Greek ς at the end of a word is a σ.</summary>
    public static string Fold(string s)
    {
        if (Ascii.IsValid(s)) return s.ToLowerInvariant();
        var b = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(c == 'ς' ? 'σ' : char.ToLowerInvariant(c));
        return b.ToString();
    }
}
