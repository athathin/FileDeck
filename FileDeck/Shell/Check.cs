using System.IO;
using System.Runtime.InteropServices;

namespace FileDeck.Shell;

/// <summary>What came of a copy, besides what can be undone.</summary>
internal sealed class Report
{
    /// <summary>Every copy is read back and compared.</summary>
    public bool Check;
    public long Checked, Skipped, Copied;
    public void Did() => Interlocked.Increment(ref Copied);
    /// <summary>Files whose copy wasn't the same, also at the second try. Those copies are gone again.</summary>
    public readonly List<string> Bad = [];
    /// <summary>A drive went away in the middle of it.</summary>
    public string? Lost;
}

internal static unsafe class Check
{
    private const int Room = 1 << 20;

    /// <summary>
    /// Compares two files byte by byte. The copy is read past Windows' memory, from the disk or stick itself: otherwise one would
    /// only compare the original with what was meant to be written. Null when it was stopped.
    /// </summary>
    public static bool? Same(string from, string to, Job job, bool count = true)
    {
        byte* a = (byte*)NativeMemory.AlignedAlloc(Room, 4096), b = (byte*)NativeMemory.AlignedAlloc(Room, 4096);
        long told = 0;
        try
        {
            using var x = File.OpenHandle(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
            using var y = File.OpenHandle(to, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, (FileOptions)0x20000000);
            var size = RandomAccess.GetLength(x);
            if (RandomAccess.GetLength(y) != size) return false;
            while (told < size)
            {
                if (!job.Next()) return null;
                var (n, m) = (Fill(x, a, told, size), Fill(y, b, told, size));
                if (n != m || n == 0 || !new ReadOnlySpan<byte>(a, n).SequenceEqual(new(b, n))) { if (count) job.Add(-told); return false; }
                told += n;
                if (count) job.Add(n);
            }
            if (count) job.Add(0, 1);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (count) job.Add(-told); return false; }
        finally { NativeMemory.AlignedFree(a); NativeMemory.AlignedFree(b); }
    }

    private static int Fill(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte* room, long at, long size)
    {
        var (want, got) = ((int)Math.Min(Room, size - at), 0);
        // (whole pieces only: past the memory a disk gives nothing smaller)
        while (got < want && RandomAccess.Read(h, new Span<byte>(room + got, Room - got), at + got) is > 0 and var n) got += n;
        return Math.Min(got, want);
    }
}
