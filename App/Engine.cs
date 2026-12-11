using System.Diagnostics;
using System.Text.Json;

namespace MozaG29Bridge.Gui;

/// <summary>One thing the engine said: a JSON event (<see cref="Type"/> set) or a log line.</summary>
sealed record EngineEvent(string? Type, JsonElement Data, string? Text, bool IsError)
{
    public static EngineEvent Log(string text, bool error) => new(null, default, text, error);

    /// <summary>Parses one stdout line: <c>{"t":...}</c> is an event, anything else a log line.</summary>
    public static EngineEvent FromLine(string line)
    {
        if (line.StartsWith("{\"t\":", StringComparison.Ordinal))
        {
            try
            {
                var doc = JsonDocument.Parse(line).RootElement.Clone();
                if (doc.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String)
                    return new EngineEvent(t.GetString(), doc, null, false);
            }
            catch (JsonException) { }
        }
        return Log(line, false);
    }

    public double Number(string name) =>
        Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    public bool Bool(string name) =>
        Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public string String(string name) =>
        Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>The axes of a probe "axes" event, by name.</summary>
    public Dictionary<string, int> Axes()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty("axes", out var a) && a.ValueKind == JsonValueKind.Object)
            foreach (var p in a.EnumerateObject())
                if (p.Value.TryGetInt32(out var v)) d[p.Name] = v;
        return d;
    }
}

/// <summary>A running engine command (probe, bridge, ...). Events arrive on a background thread.</summary>
abstract class EngineRun
{
    readonly List<string> _log = new();
    readonly Action<EngineEvent> _onEvent;

    /// <param name="onEvent">Called for every event, on a background thread. Set before the run starts, so nothing is missed.</param>
    protected EngineRun(Action<EngineEvent> onEvent) => _onEvent = onEvent;

    public abstract Task<int> Exited { get; }

    /// <summary>The last error line the engine printed, for the message shown when it fails.</summary>
    public string? LastError { get; private set; }

    public IReadOnlyList<string> Log { get { lock (_log) return _log.ToArray(); } }

    /// <summary>Asks the engine to stop; it removes the virtual wheel and exits.</summary>
    public abstract void Stop();

    /// <summary>Sends a command line to the running engine, such as <c>play left</c> or <c>set ffb-gain 80</c>.</summary>
    public abstract void Send(string line);

    protected void Raise(EngineEvent e)
    {
        if (e.Text != null)
        {
            lock (_log) { _log.Add(e.Text); if (_log.Count > 500) _log.RemoveAt(0); }
            if (e.IsError || e.Text.StartsWith("Error:", StringComparison.Ordinal))
                LastError = e.Text.StartsWith("Error: ", StringComparison.Ordinal) ? e.Text[7..] : e.Text;
        }
        _onEvent(e);
    }
}

interface IEngine
{
    /// <summary>Starts an engine command. <paramref name="admin"/>: it needs Administrator/root.</summary>
    EngineRun Start(string command, IReadOnlyList<string> args, bool admin, Action<EngineEvent> onEvent);
}

/// <summary>
/// Runs the bridge in a child copy of this program. Windows: the app already runs as
/// Administrator (app.manifest), and the child inherits it. Linux: commands that need root go
/// through pkexec, which shows the desktop's own password prompt.
/// </summary>
sealed class ProcessEngine(string? program = null, IReadOnlyList<string>? programArgs = null) : IEngine
{
    public EngineRun Start(string command, IReadOnlyList<string> args, bool admin, Action<EngineEvent> onEvent)
    {
        // Normally this program itself; the checks in tools/AppCheck run the built app with "dotnet <dll>".
        var self = program ?? Environment.ProcessPath ?? throw new InvalidOperationException("Can't find this program's own path.");
        var psi = new ProcessStartInfo
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var engineArgs = new List<string>(programArgs ?? []) { "--engine", command, "--ipc" };
        engineArgs.AddRange(args);
        if (OperatingSystem.IsLinux() && admin && !IsRoot())
        {
            psi.FileName = "pkexec";
            psi.ArgumentList.Add(self);
        }
        else psi.FileName = self;
        foreach (var a in engineArgs) psi.ArgumentList.Add(a);
        return new ProcessRun(psi, onEvent);
    }

    static bool IsRoot() => OperatingSystem.IsLinux() && Environment.UserName == "root";

    sealed class ProcessRun : EngineRun
    {
        readonly Process _p;
        readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ProcessRun(ProcessStartInfo psi, Action<EngineEvent> onEvent) : base(onEvent)
        {
            _p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var outDone = new TaskCompletionSource();
            var errDone = new TaskCompletionSource();
            _p.OutputDataReceived += (_, e) => { if (e.Data == null) outDone.TrySetResult(); else Raise(EngineEvent.FromLine(e.Data)); };
            _p.ErrorDataReceived += (_, e) => { if (e.Data == null) errDone.TrySetResult(); else Raise(EngineEvent.Log(e.Data, true)); };
            try
            {
                _p.Start();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Raise(EngineEvent.Log($"Error: couldn't start {psi.FileName}: {ex.Message}", true));
                _exit.SetResult(-1);
                return;
            }
            _p.BeginOutputReadLine();
            _p.BeginErrorReadLine();
            _ = Task.Run(async () =>
            {
                await _p.WaitForExitAsync();
                await Task.WhenAny(Task.WhenAll(outDone.Task, errDone.Task), Task.Delay(2000));
                _exit.TrySetResult(_p.ExitCode);
            });
        }

        public override Task<int> Exited => _exit.Task;

        public override void Send(string line)
        {
            if (_exit.Task.IsCompleted) return;
            try { lock (_p) _p.StandardInput.WriteLine(line); } catch (IOException) { } catch (InvalidOperationException) { }
        }

        public override void Stop()
        {
            if (_exit.Task.IsCompleted) return;
            // Closing stdin is the stop signal (see Ipc.cs). It also works for a root child under
            // pkexec, which this process isn't allowed to signal.
            try { lock (_p) { _p.StandardInput.WriteLine("stop"); _p.StandardInput.Close(); } } catch (IOException) { } catch (InvalidOperationException) { }
            _ = Task.Run(async () =>
            {
                if (await Task.WhenAny(_exit.Task, Task.Delay(15_000)) == _exit.Task) return;
                try { _p.Kill(entireProcessTree: true); } catch { /* not ours to kill (root), or already gone */ }
            });
        }
    }
}
