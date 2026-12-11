using System.Collections.Concurrent;
using System.Text.Json;

namespace MozaG29Bridge;

/// <summary>
/// Machine-readable mode for the desktop app (<c>--ipc</c>). The app starts this program as a child
/// process and reads one JSON object per line from stdout (<c>{"t":"status",...}</c>); every other
/// stdout/stderr line is a log line. The app stops the child by writing <c>stop</c> or closing stdin,
/// which works even when the child runs as root through pkexec and can't be signalled. Any other
/// line on stdin is a command for the running engine (see <see cref="Commands"/>).
/// </summary>
static class Ipc
{
    static readonly object Lock = new();

    public static bool Enabled { get; private set; }

    /// <summary>Lines the app wrote to stdin other than <c>stop</c>, such as <c>play left</c> for <c>test</c>.</summary>
    public static readonly ConcurrentQueue<string> Commands = new();

    /// <summary>Removes <c>--ipc</c> from the arguments; if it was there, switches IPC mode on.</summary>
    public static string[] Take(string[] args)
    {
        if (!args.Contains("--ipc", StringComparer.OrdinalIgnoreCase)) return args;
        Enabled = true;
        var watcher = new Thread(() =>
        {
            try
            {
                while (Console.In.ReadLine() is { } line)
                {
                    line = line.Trim();
                    if (line.Equals("stop", StringComparison.OrdinalIgnoreCase)) break;
                    if (line.Length > 0) Commands.Enqueue(line);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            Program.Stop.Cancel();
        }) { IsBackground = true, Name = "ipc-stdin" };
        watcher.Start();
        return args.Where(a => !a.Equals("--ipc", StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    /// <summary>One event line: <c>{"t":type, ...fields}</c>.</summary>
    public static string Format(string type, IReadOnlyDictionary<string, object?> fields)
    {
        var d = new Dictionary<string, object?> { ["t"] = type };
        foreach (var kv in fields) d[kv.Key] = kv.Value;
        return JsonSerializer.Serialize(d);
    }

    public static void Send(string type, IReadOnlyDictionary<string, object?> fields)
    {
        if (!Enabled) return;
        var line = Format(type, fields);
        lock (Lock) Console.Out.WriteLine(line);
    }

    public static void Send(string type) => Send(type, new Dictionary<string, object?>());

    /// <summary>Raw axes for the app's setup screens (probe).</summary>
    public static void SendAxes(WheelState s, IEnumerable<string> axisNames)
    {
        var axes = axisNames.ToDictionary(n => n, n => (object?)Program.Axis(s, n));
        var buttons = Enumerable.Range(0, s.Buttons.Length).Where(i => s.Buttons[i]).ToArray();
        Send("axes", new Dictionary<string, object?> { ["axes"] = axes, ["buttons"] = buttons, ["pov"] = s.Pov });
    }
}
