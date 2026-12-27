using System.IO;
using FileDeck.Shell;
using Microsoft.Win32;

namespace FileDeck.Files;

/// <summary>Folders that OneDrive and others like it keep the same as the ones on the internet, and how far each file is.</summary>
internal static class Cloud
{
    public sealed record Sign(string Glyph, string Words);
    private const FileAttributes Pinned = (FileAttributes)0x80000;
    private static readonly Sign Far_ = new("\uE753", "Only online: opening it downloads it"), Here = new("\uE73E", "On this PC and online"), Kept = new("\uE840", "Always kept on this PC"),
        Busy = new("\uE895", "Being synchronised"), Wrong = new("\uE783", "It couldn't be synchronised");

    /// <summary>With a backslash at the end of each.</summary>
    internal static string[] Roots { get => field ??= Find(); set; }

    public static bool Has(string path) => Roots.Length > 0 && Array.Exists(Roots, r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase));

    private static string[] Find()
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "OneDriveConsumer", "OneDriveCommercial" }) if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } p) all.Add(p);
        try
        {
            using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            foreach (var one in list?.GetSubKeyNames() ?? [])
            {
                using var users = list!.OpenSubKey(one + @"\UserSyncRoots");
                foreach (var v in users?.GetValueNames() ?? []) if (users!.GetValue(v) is string p) all.Add(p);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return [.. all.Select(p => p.TrimEnd('\\') + "\\")];
    }

    /// <summary>What Windows says about the way there (System.StorageProviderState): 4-6 and 10 are on the way, 7 and 8 went wrong.</summary>
    internal static Sign Of(FileAttributes a, long state) => state switch
    {
        4 or 5 or 6 or 10 => Busy,
        7 or 8 => Wrong,
        _ when ((int)a & (0x1000 | 0x40000 | 0x400000)) != 0 => Far_,
        _ when (a & Pinned) != 0 => Kept,
        _ => Here
    };

    public static Sign? Of(Entry e)
    {
        if (Roots.Length == 0 || !Has(e.Path)) return null;
        if (!e.CloudAsked)
        {
            e.CloudAsked = true;
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            void Again(int ms) => _ = Task.Delay(ms).ContinueWith(_ => ui.BeginInvoke(() => { e.CloudAsked = false; e.Tell(nameof(Entry.Cloud)); }));
            Pictures.Ask(() =>
            {
                var state = Facts.Number(e.Path, "System.StorageProviderState");
                ui.BeginInvoke(() =>
                {
                    var before = Of(e.Attributes, e.CloudState);
                    e.CloudState = state;
                    var now = Of(e.Attributes, state);
                    if (now != before) e.Tell(nameof(Entry.Cloud));
                    // it goes on without the file changing: looked at again as long as it's on the screen
                    if (now == Busy) Again(3000);
                });
            }, () => ui.BeginInvoke(() => e.CloudAsked = false));
        }
        return Of(e.Attributes, e.CloudState);
    }
}
