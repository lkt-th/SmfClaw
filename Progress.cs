using System.Diagnostics;

namespace SmfClaw;

/// <summary>One status line that is redrawn in place. Silent when output goes to a file or pipe.</summary>
public static class Progress
{
    // SMFCLAW_PROGRESS=1 forces it on, for the tests.
    private static readonly bool Enabled =
        !Console.IsOutputRedirected || Environment.GetEnvironmentVariable("SMFCLAW_PROGRESS") == "1";
    private static readonly Lock Gate = new();
    private static readonly Stopwatch Clock = new();
    private static readonly Queue<(double Time, long Bytes)> Samples = [];
    private static int _shown;

    /// <summary>When set, receives the fraction and text instead of the console line.</summary>
    public static Action<double, string>? Listener { get; set; }

    /// <summary>Begins a new phase: speed and time left are measured from here.</summary>
    public static void Start(long bytes)
    {
        lock (Gate)
        {
            Samples.Clear();
            Samples.Enqueue((0, bytes));
            Clock.Restart();
        }
    }

    public static void Show(double fraction, string text, long bytes)
    {
        if (!Enabled && Listener is null) return;
        const int size = 20;
        fraction = Math.Clamp(fraction, 0, 1);
        var filled = (int)(fraction * size);
        lock (Gate)
        {
            if (Listener is { } listener)
            {
                listener(fraction, text + Rate(fraction, bytes));
                return;
            }
            var line = $"[{new string('#', filled)}{new string('-', size - filled)}] {(int)(fraction * 100),3}% {text}{Rate(fraction, bytes)}";
            // A line that wraps could not be redrawn in place.
            line = line[..Math.Min(line.Length, Width() - 1)];
            Console.Write("\r" + line.PadRight(_shown));
            _shown = line.Length;
        }
    }

    /// <summary>Speed over the last 10 seconds, and time left at the average pace of this phase.</summary>
    private static string Rate(double fraction, long bytes)
    {
        var now = Clock.Elapsed.TotalSeconds;
        Samples.Enqueue((now, bytes));
        while (Samples.Count > 2 && now - Samples.Peek().Time > 10) Samples.Dequeue();
        if (now < 1) return ""; // too early to mean anything
        var (since, before) = Samples.Peek();
        var speed = now > since ? (bytes - before) / (now - since) / 1024 : 0;
        var text = speed >= 1024 ? $", {speed / 1024:0.0} MB/s" : $", {speed:0} KB/s";
        if (fraction <= 0) return text;
        var left = TimeSpan.FromSeconds(Math.Min(now * (1 - fraction) / fraction, 359999));
        return text + (left.TotalHours >= 1 ? $", {(int)left.TotalHours}:{left:mm\\:ss} left" : $", {left:m\\:ss} left");
    }

    /// <summary>Removes the status line; call before writing anything else.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            if (_shown == 0) return;
            Console.Write("\r" + new string(' ', _shown) + "\r");
            _shown = 0;
        }
    }

    private static int Width()
    {
        try { return Console.WindowWidth is > 1 and var width ? width : 80; }
        catch (IOException) { return 80; }
    }
}
