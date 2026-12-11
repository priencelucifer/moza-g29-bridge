namespace MozaG29Bridge;

/// <summary>
/// The <c>test</c> command: lets someone check the wheel before playing, without a game and
/// without the virtual G29. Each test force is built as the Logitech G29 report a game would send
/// and goes through the same path as in <c>bridge</c> (<see cref="LogitechFfb"/>, the strength and
/// reverse settings in <see cref="Program.FfbHandler"/>, <see cref="FfbSlots{T}"/>, the MOZA), so
/// what it shows is what a game will get.
/// <para>
/// In the Logitech protocol a level above 0x80 pushes the wheel left: Linux's hid-lg4ff sends
/// <c>start_level + 0x80</c>, and a positive level with direction 0x4000 is "left" in Linux's
/// force-feedback API. "Pull left" and "back to centre" rely on that, which is exactly what they
/// check on the real wheel: if it goes the other way, "Reverse force" is needed.
/// </para>
/// Commands (from the app over stdin, see <see cref="Ipc"/>): <c>play left|right|centre|bumps|heavy|spring|none</c>
/// and <c>set ffb-gain|invert-ffb|invert-throttle|invert-brake|invert-clutch &lt;value&gt;</c>.
/// </summary>
sealed class WheelTest
{
    public static readonly string[] Effects = ["left", "right", "bumps", "heavy", "spring", "centre"];

    const float PullLevel = 0.25f, BumpLevel = 0.3f, CentreMaxLevel = 0.4f;
    const int SpringCoeff = 10, DamperCoeff = 10;
    const double FullTurn = 900; // degrees, as on a G29

    readonly Options _o;
    readonly Action<byte[]> _report;
    readonly Action<string, IReadOnlyDictionary<string, object?>> _send;
    readonly Action<string> _say;
    readonly Func<DateTime> _now;
    readonly Queue<string> _script = new();

    string? _effect;
    DateTime _start, _lastReport, _nextScripted;
    double _startDegrees;
    bool _bumpLeft, _askedToTurn, _toldToLetGo;

    public WheelTest(Options o, Action<byte[]> report, Action<string, IReadOnlyDictionary<string, object?>> send,
        Action<string> say, Func<DateTime>? clock = null)
    {
        _o = o;
        _report = report;
        _send = send;
        _say = say;
        _now = clock ?? (() => DateTime.UtcNow);
        _nextScripted = _now();
    }

    /// <summary>The effect playing now, or null.</summary>
    public string? Playing => _effect;

    /// <summary>Command line: play every test once, with instructions in between.</summary>
    public void QueueScript()
    {
        foreach (var e in Effects) _script.Enqueue(e);
        _nextScripted = _now() + TimeSpan.FromSeconds(2);
        _say("Let go of the wheel. The test plays each force in turn.");
    }

    /// <summary>One command line from the app; returns false if it wasn't understood.</summary>
    public bool Command(string line, G29State g)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && parts[0].Equals("play", StringComparison.OrdinalIgnoreCase))
        {
            Play(parts[1].ToLowerInvariant(), g);
            return true;
        }
        if (ApplySetting(_o, line)) return true;
        _say($"Unknown test command: {line}");
        return false;
    }

    /// <summary><c>set &lt;name&gt; &lt;value&gt;</c>: changes a setting while running (test and bridge).</summary>
    public static bool ApplySetting(Options o, string line)
    {
        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length != 3 || !p[0].Equals("set", StringComparison.OrdinalIgnoreCase)) return false;
        bool On() => p[2] is "1" or "true" or "on";
        switch (p[1].ToLowerInvariant())
        {
            case "ffb-gain" when int.TryParse(p[2], out var gain) && gain is >= 0 and <= 100: o.FfbGain = gain; return true;
            case "invert-ffb": o.InvertFfb = On(); return true;
            case "invert-throttle": o.InvertThrottle = On(); return true;
            case "invert-brake": o.InvertBrake = On(); return true;
            case "invert-clutch": o.InvertClutch = On(); return true;
            default: return false;
        }
    }

    void Play(string name, G29State g)
    {
        if (_effect != null) End(g, "stopped");
        if (name == "none") return;
        if (Array.IndexOf(Effects, name) < 0) { _say($"Unknown test force: {name}"); return; }

        var now = _now();
        _startDegrees = Degrees(g);
        if (name == "centre" && Math.Abs(_startDegrees) < 30)
        {
            Result(name, "nostart", 0);
            return;
        }
        _effect = name;
        _start = now;
        _lastReport = DateTime.MinValue;
        _report(StopAll);
        switch (name)
        {
            case "left": _report(Constant(PullLevel, start: true)); break;
            case "right": _report(Constant(-PullLevel, start: true)); break;
            case "heavy": _report(Damper(DamperCoeff)); break;
            case "spring": _report(Spring(SpringCoeff)); break;
            // bumps and centre are updated on every tick
        }
        _send("effect", new Dictionary<string, object?> { ["name"] = name, ["state"] = "playing" });
        if (!Ipc.Enabled) _say($"Playing: {Title(name)}");
    }

    /// <summary>Called on every loop with the wheel's current state.</summary>
    public void Tick(G29State g)
    {
        var now = _now();
        if (_effect == null)
        {
            if (_script.Count > 0 && now >= _nextScripted)
            {
                var next = _script.Peek();
                if (next == "centre" && Math.Abs(Degrees(g)) < 30)
                {
                    // Give them time to turn the wheel first; it starts once the wheel is turned.
                    if (!_askedToTurn) _say("Last one: turn the wheel about a quarter turn either way and hold it there.");
                    _askedToTurn = true;
                    if (now - _nextScripted < TimeSpan.FromSeconds(20)) return;
                }
                if (next == "centre" && _askedToTurn && !_toldToLetGo)
                {
                    _say("Now let go of the wheel.");
                    _toldToLetGo = true;
                    _nextScripted = now + TimeSpan.FromSeconds(1.5);
                    return;
                }
                _script.Dequeue();
                Play(next, g);
            }
            return;
        }

        var elapsed = (now - _start).TotalSeconds;
        var degrees = Degrees(g);
        switch (_effect)
        {
            case "left" or "right":
            {
                // Ends as soon as the direction is clear, so the wheel doesn't swing far.
                var moved = degrees - _startDegrees;
                var wanted = _effect == "left" ? -1 : 1;
                if (elapsed >= 1.5 || Math.Abs(moved) >= 45)
                    End(g, moved * wanted >= 15 ? "ok" : moved * wanted <= -15 ? "reversed" : "still", moved);
                break;
            }
            case "bumps":
                if (elapsed >= 2.5) { End(g, "done"); break; }
                if (now - _lastReport >= TimeSpan.FromMilliseconds(62))
                {
                    _bumpLeft = !_bumpLeft;
                    _report(Constant(_bumpLeft ? BumpLevel : -BumpLevel, start: _lastReport == DateTime.MinValue));
                    _lastReport = now;
                }
                break;
            case "centre":
                // What a game does: push back towards the middle, harder the further out the wheel is.
                // Pushed further out instead: the force is reversed. Stop before it goes far.
                if (Math.Abs(degrees) >= Math.Abs(_startDegrees) + 45) { End(g, "away", degrees - _startDegrees); break; }
                if (Math.Abs(degrees) < 15) { End(g, "ok", degrees - _startDegrees); break; }
                if (elapsed >= 6) { End(g, "still", degrees - _startDegrees); break; }
                if (now - _lastReport >= TimeSpan.FromMilliseconds(15))
                {
                    var level = (float)Math.Clamp(degrees / 150, -CentreMaxLevel, CentreMaxLevel); // right of centre -> push left
                    _report(Constant(level, start: _lastReport == DateTime.MinValue));
                    _lastReport = now;
                }
                break;
            default:
                if (elapsed >= 6) End(g, "done");
                break;
        }
    }

    void End(G29State g, string result, double moved = 0)
    {
        var name = _effect!;
        _effect = null;
        _report(StopAll);
        Result(name, result, moved);
        _nextScripted = _now() + TimeSpan.FromSeconds(_script.Count > 0 && _script.Peek() == "centre" ? 0 : 1.5);
    }

    void Result(string name, string result, double moved)
    {
        _send("effect", new Dictionary<string, object?>
        {
            ["name"] = name, ["state"] = "done", ["result"] = result, ["moved"] = Math.Round(moved),
        });
        if (!Ipc.Enabled || _script.Count > 0) _say(Describe(name, result, moved));
    }

    static double Degrees(G29State g) => (g.Steer - 0.5) * FullTurn;

    public static string Title(string name) => name switch
    {
        "left" => "Pull left",
        "right" => "Pull right",
        "centre" => "Back to centre",
        "bumps" => "Road bumps",
        "heavy" => "Heavy steering",
        "spring" => "Centre spring",
        _ => name,
    };

    /// <summary>What a test's result means, in plain words (the app and the command line show this).</summary>
    public static string Describe(string name, string result, double moved)
    {
        var deg = $"{Math.Abs(Math.Round(moved)):0}°";
        return (name, result) switch
        {
            ("left" or "right", "ok") => $"The wheel turned {deg} to the {name}, as it should.",
            ("left" or "right", "reversed") => $"The wheel turned {deg} to the {(name == "left" ? "right" : "left")} instead. Turn on Reverse force, then try again.",
            ("left" or "right", "still") => "The wheel hardly moved. Let go of it and try again. If it still doesn't move, raise the strength, or check that force feedback is on in Pit House.",
            ("centre", "ok") => "The wheel came back to the centre, as it should.",
            ("centre", "away") => "Stopped: the wheel was pushed away from the centre instead. If you'd let go, the force is reversed: turn on Reverse force, then try again.",
            ("centre", "still") => "The wheel didn't come back to the centre. Let go of it and try again, or raise the strength.",
            ("centre", "nostart") => "Turn the wheel about a quarter turn first and hold it, then press Back to centre and let go.",
            (_, "stopped") => $"{Title(name)} stopped.",
            ("bumps", _) => "Did you feel quick bumps? If not, raise the strength.",
            ("heavy", _) => "Did the wheel feel heavy to turn? That's the resistance games add at speed.",
            ("spring", _) => "Did the wheel pull back to the middle when you turned it? Some games use this spring.",
            _ => $"{Title(name)}: {result}",
        };
    }

    // ---- G29 force-feedback reports (the layouts LogitechFfb decodes)

    static readonly byte[] StopAll = [0xF3, 0, 0, 0, 0, 0, 0];

    /// <summary>Variable force on slot 0, as GeForce NOW sends it; level -1..1, positive = left.</summary>
    internal static byte[] Constant(float level, bool start)
    {
        var b = (byte)Math.Clamp((int)Math.Round(0x80 + level * 127), 0, 255);
        return [(byte)(start ? 0x11 : 0x1C), 0x08, b, 0x80, 0, 0, 0];
    }

    internal static byte[] Damper(int k) => [0x11, 0x0C, (byte)k, 0, (byte)k, 0, 0];

    /// <summary>High-res spring centred on the middle (deadband 1023..1024 of 2047), strength k on both sides.</summary>
    internal static byte[] Spring(int k) => [0x11, 0x0B, 1023 >> 3, 1024 >> 3, (byte)(k << 4 | k), ((1024 & 7) << 5) | ((1023 & 7) << 1), 0xFF];
}
