using System.Diagnostics;
using System.IO;

namespace FileDeck.Shell;

/// <summary>
/// Something that takes a while: how far it is, how long it still takes, and a way to hold it up or end it.
/// The time is known from the first moment: it begins with how fast the same drives were last time (or usually are), and
/// what is really measured takes over within seconds.
/// </summary>
internal sealed class Job(string named, string way = "")
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ManualResetEventSlim _go = new(true);
    private readonly Stopwatch _time = new();
    private long _done, _files, _found;
    private int _hands;
    private bool _mine, _learned;

    private string key = way;
    public string Title { get; private set; } = named;
    /// <summary>Works on this drive.</summary>
    public bool Uses(char drive) => key.Split(' ') is [_, var d] && d.Contains(char.ToUpperInvariant(drive));
    public long Total, TotalFiles;
    /// <summary>The file it is at.</summary>
    public volatile string? At;
    public long Done => Interlocked.Read(ref _done);
    public long Files => Interlocked.Read(ref _files);
    /// <summary>How many things have been counted, before the work itself begins.</summary>
    public long Found => Interlocked.Read(ref _found);
    public bool Counting { get; private set; } = true;
    public bool Waiting { get; private set; }
    public bool Paused => !_go.IsSet;
    public bool Stopped => _stop.IsCancellationRequested;
    public CancellationToken Token => _stop.Token;
    public TimeSpan Time => _time.Elapsed;

    public void Add(long bytes, int files = 0)
    {
        Interlocked.Add(ref _done, bytes);
        if (files != 0) Interlocked.Add(ref _files, files);
    }
    /// <summary>How many files are being copied at this moment.</summary>
    public int Hands => Volatile.Read(ref _hands);
    public void Busy(int by) => Interlocked.Add(ref _hands, by);
    public void Count(int things) => Interlocked.Add(ref _found, things);

    public void Stop() { _stop.Cancel(); _go.Set(); }
    /// <summary>The copies are there and are only being read back: this can be left out without losing anything.</summary>
    public bool Checking { get; private set; }
    public bool Skipped { get; private set; }
    public void Skip() { if (Checking) { Skipped = true; Pause(false); } }
    public void Checked() => Checking = false;
    public void Pause(bool on) { if (on) { _go.Reset(); _time.Stop(); } else { _go.Set(); if (!Waiting) _time.Start(); } }

    /// <summary>Between two pieces of work: waits while it's held up. False when it was ended.</summary>
    public bool Next()
    {
        if (!_go.IsSet) try { _go.Wait(_stop.Token); } catch (OperationCanceledException) { }
        return !Stopped && !(Checking && Skipped);
    }

    // ---------- how long it takes ----------

    // seconds for a byte and for a file, as they are expected before anything is measured
    private double[] _cost = Cost(way);
    private static double[] Cost(string key) => Store.Current.Speeds.TryGetValue(key, out var known) && known is [> 0, > 0] ? known : Usual(key);
    private readonly Queue<(double Time, double Work)> _last = new();
    private double _left = -1, _leftAt;

    private static double[] Usual(string key)
    {
        bool Slow(char c) { try { return char.IsLetter(c) && new DriveInfo(c + ":").DriveType != DriveType.Fixed; } catch { return true; } }
        var slow = key.Split(' ')[^1].Any(Slow);
        return key.Split(' ')[0] switch { "check" => slow ? [1 / 60e6, 0.002] : [1 / 1500e6, 0.0002], "copy" => slow ? [1 / 10e6, 0.004] : [1 / 900e6, 0.00025], "delete" => [1e-15, slow ? 0.002 : 0.0001], _ => [1e-15, 0.0007] };
    }

    private double Work(long bytes, long files) => bytes * _cost[0] + files * _cost[1];

    /// <summary>By the time it takes, and not by the number of files: a film is more work than a note.</summary>
    public double Share => Work(Total, TotalFiles) is > 0 and var all ? Math.Clamp(Work(Done, Files) / all, 0, 1) : 0;

    /// <summary>How many seconds are left; to be asked now and then, by one thread.</summary>
    public double Left() { lock (_last) return LeftNow(); }

    private double LeftNow()
    {
        var (t, work, rest) = (Time.TotalSeconds, Work(Done, Files), Work(Math.Max(0, Total - Done), Math.Max(0, TotalFiles - Files)));
        while (_last.Count > 1 && t - _last.Peek().Time > 30) _last.Dequeue();
        // how it went lately (a stick gets slower the more is written to it), or since the beginning
        var (since, from) = _last.Count > 0 && _last.Peek() is var p && work > p.Work ? p : (0, 0);
        if (_last.Count == 0 || t - _last.Last().Time >= 0.1) _last.Enqueue((t, work));
        // what was expected fades within a few seconds
        var pace = work > from && t > since ? Math.Pow((t - since) / (work - from), 1 - Math.Exp(-t / 1.5)) : 1 + t;
        var left = pace * rest;
        // a number that jumps about helps nobody: it runs down like a clock, and is put right a little at a time
        if (_left >= 0) { var clock = Math.Max(0, _left - (t - _leftAt)); left = clock + (left - clock) * Math.Clamp((t - _leftAt) / Math.Clamp(t / 2, 0.2, 3), 0, 1); }
        (_left, _leftAt) = (left, t);
        return left;
    }

    /// <summary>Remembers how fast it went, for the next time between the same drives.</summary>
    public void Learn()
    {
        if (_learned || key.Length == 0 || Time.TotalSeconds < 3 || Work(Done, Files) is not (> 0 and var work)) return;
        _learned = true;
        var pace = Time.TotalSeconds / work;
        Store.Update(s => { if (s.Speeds.Count > 60) s.Speeds.Clear(); s.Speeds[key] = [Math.Max(1e-15, _cost[0] * pace), _cost[1] * pace]; });
    }

    /// <summary>The same job goes on with reading back what it copied, which has a time of its own.</summary>
    public void Again(string named, string how, long bytes, long files)
    {
        Learn();
        (Title, key, At, _learned, Checking) = (named, how, null, false, true);
        Interlocked.Exchange(ref _done, 0);
        Interlocked.Exchange(ref _files, 0);
        (Total, TotalFiles) = (bytes, files);
        lock (_last) { _cost = Cost(how); _last.Clear(); (_left, _leftAt) = (-1, 0); }
        if (Paused) _time.Reset(); else _time.Restart();
    }

    // ---------- all of them ----------

    private static readonly List<Job> All = [];
    private static readonly SemaphoreSlim Big = new(1);
    public static List<Job> Now { get { lock (All) return [.. All]; } }
    public static event Action? Began;

    public T Run<T>(Func<T> work)
    {
        lock (All) All.Add(this);
        Began?.Invoke();
        try { return work(); }
        finally
        {
            _time.Stop();
            if (_mine) { _mine = false; Big.Release(); }
            lock (All) All.Remove(this);
        }
    }

    /// <summary>All is counted, and the work begins. Large ones go one after the other: two at once would only slow each other
    /// down. False when it was ended before its turn came.</summary>
    public bool Begin(long bytes, long files, bool large = false)
    {
        (Total, TotalFiles, Counting) = (Total + bytes, TotalFiles + files, false);
        if (large && !_mine && !(_mine = Big.Wait(0)))
        {
            Waiting = true;
            try { Big.Wait(_stop.Token); _mine = true; } catch (OperationCanceledException) { }
            Waiting = false;
        }
        if (!Paused) _time.Start();
        return Next();
    }
}
