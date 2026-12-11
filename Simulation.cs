#if !LINUX
using HIDMaestro;
#endif

namespace MozaG29Bridge;

/// <summary>
/// Runs the bridge logic without hardware: a fake force-feedback wheel, synthetic
/// MOZA input, and replays of real GeForce NOW sessions ("OUT ... raw=HEX" trace lines,
/// UTF-8 or UTF-16 as the g25 bridge writes them).
/// </summary>
static partial class Simulation
{
    static int _failures;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        if (!ok) _failures++;
    }

    public static int Run(string[] traceFiles)
    {
        _failures = 0;
        Console.WriteLine("== Decoder");
        if (SelfTest.Run() != 0) _failures++;
        Console.WriteLine("\n== Effect slots (fake wheel)");
        EffectScenarios();
        Console.WriteLine("\n== Input mapping (synthetic MOZA input)");
        InputScenarios();
        Console.WriteLine("\n== Command-line options");
        OptionScenarios();
        Console.WriteLine("\n== Wheel test (test command, fake wheel that turns with the force)");
        WheelTestScenarios();
#if LINUX
        Console.WriteLine("\n== Virtual G29 (Linux USB/IP device, no kernel needed)");
        LinuxDeviceChecks();
#else
        Console.WriteLine("\n== Virtual G29 profile");
        ProfileCheck();
#endif
        foreach (var f in traceFiles)
        {
            Console.WriteLine($"\n== Replay {Path.GetFileName(f)}");
            Replay(f);
        }
        Console.WriteLine(_failures == 0 ? "\nALL SIMULATIONS PASSED" : $"\n{_failures} SIMULATION CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    // ---- fake force-feedback device -------------------------------------------------

    sealed class FakeEffect
    {
        public FfbKind Kind;
        public FfbCommand Last = new();
        public bool Playing, Released;
    }

    sealed class FakeWheel : IFfbDevice<FakeEffect>
    {
        public readonly List<FakeEffect> All = new();
        public int Creates, Updates, Starts, Stops, Releases, Restarts, UseAfterRelease, KindMismatch;

        public FakeEffect Create(FfbCommand c) { Creates++; var e = new FakeEffect { Kind = c.Kind, Last = c }; All.Add(e); return e; }
        public void Update(FakeEffect e, FfbCommand c) { Touch(e); Updates++; if (c.Kind != e.Kind) KindMismatch++; e.Last = c; }
        public void Start(FakeEffect e) { Touch(e); Starts++; if (e.Playing) Restarts++; e.Playing = true; }
        public void Stop(FakeEffect e) { Touch(e); Stops++; e.Playing = false; }
        public void Release(FakeEffect e) { Touch(e); Releases++; e.Released = true; e.Playing = false; }
        void Touch(FakeEffect e) { if (e.Released) UseAfterRelease++; }

        public IEnumerable<FakeEffect> Live => All.Where(e => !e.Released);
        public IEnumerable<FakeEffect> Playing(FfbKind k) => Live.Where(e => e.Playing && e.Kind == k);
        // What the driver would be pushing right now: sum of playing constant forces.
        public int Force => Playing(FfbKind.ConstantForce).Sum(e => e.Last.Force);
        public bool Healthy => Restarts == 0 && UseAfterRelease == 0 && KindMismatch == 0;
    }

    static FfbCommand P(params byte[] r) => LogitechFfb.Parse(r.Concat(new byte[7]).Take(Math.Max(7, r.Length)).ToArray());

    static void EffectScenarios()
    {
        var w = new FakeWheel(); var s = new FfbSlots<FakeEffect>(w);
        s.Apply(P(0x10, 0x00, 0xC0)); // download only
        Check(w.Creates == 1 && !w.All[0].Playing, "download-only creates the effect without starting it");
        s.Apply(P(0x12));             // play slot 0
        Check(w.All[0].Playing && w.Force > 0, $"play starts it (force {w.Force})");

        w = new FakeWheel(); s = new FfbSlots<FakeEffect>(w);
        for (var level = 0; level < 256; level++) s.Apply(P(0x11, 0x08, (byte)level, 0x80));
        Check(w.Creates == 1 && w.Updates == 255 && w.Starts == 1 && w.Healthy,
            $"256 constant-force updates: 1 create, 255 in-place updates, no restarts ({w.Creates}/{w.Updates}/{w.Starts})");
        Check(w.Force == 10000, "last update (0xFF) is full force");

        s.Apply(P(0x21, 0x0C, 0x0C, 0x00, 0x0C, 0x00, 0x01));
        Check(w.Playing(FfbKind.ConstantForce).Count() == 1 && w.Playing(FfbKind.Damper).Count() == 1,
            "constant (slot 0) and damper (slot 1) play together");

        s.Apply(P(0x21, 0x0B, 0x7F, 0x7F, 0xFF, 0xEE, 0xFF)); // slot 1 changes type
        Check(w.Playing(FfbKind.Damper).Count() == 0 && w.Playing(FfbKind.Spring).Count() == 1 && w.Releases == 1 && w.Healthy,
            "slot 1 damper -> spring: old effect released, spring playing");

        s.Apply(P(0xFE, 0x0D, 0, 0, 0xFF)); // autocentre strength 100%
        s.Apply(P(0x14));
        var ac = w.All.Last();
        Check(ac.Kind == FfbKind.Spring && ac.Playing && ac.Last.CoeffLeft == 10000, "autocentre on: spring at the strength FE 0D set");
        var starts = w.Starts;
        s.Apply(P(0x14));
        Check(w.Starts == starts && w.Healthy, "repeated autocentre-on does not restart it (GeForce NOW sends it ~60x per session)");
        s.Apply(P(0xFE, 0x0D, 0, 0, 0));
        Check(ac.Playing && ac.Last.CoeffLeft == 0, "autocentre strength change updates it while playing");

        s.Apply(P(0xF3)); // stop all
        Check(!w.Live.Any(e => e.Playing && e != ac) && ac.Playing, "F3 stops every slot effect, autocentre keeps running");
        s.Apply(P(0xF5));
        Check(!ac.Playing, "F5 turns autocentre off");
        s.Apply(P(0x14));
        Check(ac.Playing && w.Healthy, "autocentre can be turned back on");

        s.Apply(P(0x13)); s.Apply(P(0x43)); s.Apply(P(0x82)); // stop/play slots with nothing in them
        Check(w.Healthy && !w.Playing(FfbKind.ConstantForce).Any(), "stop slot 0, then stop/play on empty slots 2 and 3: harmless");

        s.Apply(P(0x11, 0x08, 0x40, 0x80));
        Check(w.Playing(FfbKind.ConstantForce).Count() == 1 && w.Force < 0, $"constant force restarts after a stop (force {w.Force})");

        s.Apply(P(0x31, 0x00, 0xC0, 0xC0)); // slots 0 and 1 in one report
        Check(w.Playing(FfbKind.ConstantForce).Count() == 2, "one report can drive two slots");

        var live = w.Live.Count();
        s.Clear();
        Check(!w.Live.Any() && w.Releases >= live && w.Healthy, "Clear (wheel lost / exit) releases every effect");
        s.Apply(P(0x11, 0x08, 0xC0, 0x80));
        Check(w.Playing(FfbKind.ConstantForce).Count() == 1 && w.Healthy, "effects are recreated after Clear");

        foreach (var junk in new[] { new byte[] { 0x11 }, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, new byte[16] })
            s.Apply(LogitechFfb.Parse(junk));
        Check(w.Healthy, "garbage reports do not break the slot state");
    }

    // ---- input ------------------------------------------------------------------------

    static G29State Map(WheelState ws, params string[] args)
    {
        var g = new G29State();
        Program.MapInput(ws, Program.ParseOptions(args), g);
        return g;
    }

    static bool Near(float a, float b) => Math.Abs(a - b) < 0.001f;

    /// <summary>
    /// Runs one test force against a fake wheel whose angle follows the force (positive = pushes
    /// left, the Logitech convention), with a fake clock. Returns the "effect" result it reported.
    /// </summary>
    internal static (string Result, double Moved, double EndDegrees) RunWheelTest(string effect, double startDegrees, params string[] args)
    {
        var o = Program.ParseOptions(args);
        var w = new FakeWheel();
        var slots = new FfbSlots<FakeEffect>(w);
        var ffb = new Program.FfbHandler(o, slots.Apply);
        var clock = new DateTime(2026, 1, 1);
        string result = "", name = "";
        double moved = 0;
        var test = new WheelTest(o, ffb.Handle, (type, f) =>
        {
            if (type == "effect" && f["state"] as string == "done") { result = (string)f["result"]!; name = (string)f["name"]!; moved = Convert.ToDouble(f["moved"]); }
        }, _ => { }, () => clock);
        var degrees = startDegrees;
        var g = new G29State { Steer = (float)(0.5 + degrees / 900) };
        test.Command($"play {effect}", g);
        for (var i = 0; i < 1000 && result == ""; i++)
        {
            clock += TimeSpan.FromMilliseconds(10);
            degrees -= w.Force / 10000.0 * 300 * 0.01; // 300°/s at full force
            g.Steer = (float)(0.5 + degrees / 900);
            test.Tick(g);
        }
        Check(name == effect || result == "", $"result is for {effect}");
        Check(!w.Live.Any(e => e.Playing) && w.Healthy, $"{effect}: nothing left playing afterwards");
        return (result, moved, degrees);
    }

    static void WheelTestScenarios()
    {
        var left = LogitechFfb.Parse(WheelTest.Constant(0.4f, start: true));
        var right = LogitechFfb.Parse(WheelTest.Constant(-0.4f, start: false));
        Check(left.Kind == FfbKind.ConstantForce && left.StartNow && left.Force > 0 && right.Force == -left.Force,
            $"pull left/right are opposite constant forces ({left.Force}/{right.Force})");
        var spring = LogitechFfb.Parse(WheelTest.Spring(10));
        Check(spring.Kind == FfbKind.Spring && spring.CoeffLeft > 6000 && spring.CoeffRight == spring.CoeffLeft
            && Math.Abs(spring.DeadbandLow) <= 10 && Math.Abs(spring.DeadbandHigh) <= 10, $"centre spring report: {spring}");
        var damper = LogitechFfb.Parse(WheelTest.Damper(10));
        Check(damper.Kind == FfbKind.Damper && damper.CoeffLeft > 6000 && damper.CoeffLeft == damper.CoeffRight, "heavy steering is a damper");

        var c = LogitechFfb.Parse(WheelTest.Constant(1, true));
        Program.Scale(c, 50);
        Check(c.Force == 5000, "--ffb-gain 50 halves the force");
        var o = Program.ParseOptions(["--ffb-gain", "30"]);
        Check(o.FfbGain == 30 && WheelTest.ApplySetting(o, "set ffb-gain 75") && o.FfbGain == 75
            && WheelTest.ApplySetting(o, "set invert-ffb 1") && o.InvertFfb && WheelTest.ApplySetting(o, "set invert-brake 0") && !o.InvertBrake
            && !WheelTest.ApplySetting(o, "set ffb-gain 300") && o.FfbGain == 75, "--ffb-gain and live 'set' commands");

        var r = RunWheelTest("left", 0);
        Check(r.Result == "ok" && r.Moved < -15 && r.Moved > -50, $"pull left turns the fake wheel left and stops soon ({r.Moved:0}°)");
        r = RunWheelTest("right", 0);
        Check(r.Result == "ok" && r.Moved > 15, $"pull right turns it right ({r.Moved:0}°)");
        r = RunWheelTest("left", 0, "--invert-ffb");
        Check(r.Result == "reversed", "with the force reversed, pull left is reported as reversed");
        r = RunWheelTest("left", 0, "--ffb-gain", "0");
        Check(r.Result == "still", "at 0% strength the wheel doesn't move");
        r = RunWheelTest("centre", 90);
        Check(r.Result == "ok" && Math.Abs(r.EndDegrees) < 15, $"back to centre from 90° ends at {r.EndDegrees:0}°");
        r = RunWheelTest("centre", -90);
        Check(r.Result == "ok", "back to centre from the left too");
        r = RunWheelTest("centre", 90, "--invert-ffb");
        Check(r.Result == "away" && r.EndDegrees >= 135 && r.EndDegrees < 140, $"reversed: stops once the wheel is pushed 45° further out ({r.EndDegrees:0}°)");
        r = RunWheelTest("centre", -300);
        Check(r.Result == "ok", "back to centre also works from far out");
        r = RunWheelTest("centre", 5);
        Check(r.Result == "nostart", "back to centre asks to turn the wheel first");
        foreach (var e in new[] { "bumps", "heavy", "spring" })
            Check(RunWheelTest(e, 0).Result == "done", $"{e} plays and ends");
    }

    static void InputScenarios()
    {
        var js = new WheelState();
        js.X = 0;
        Check(Near(Map(js).Steer, 0f), "steering full left -> 0.0");
        js.X = 32767;
        Check(Near(Map(js).Steer, 0.5f), "steering centre -> 0.5");
        js.X = 65535;
        Check(Near(Map(js).Steer, 1f), "steering full right -> 1.0");

        js.Y = 0; js.Z = 65535; js.RotationZ = 32768;
        var a = Map(js);
        Check(Near(a.Throttle, 1f) && Near(a.Brake, 0f) && Near(a.Clutch, 0.5f),
            "pedals (default Y/Z/RZ): rest 0 -> 1.0 released, 65535 -> 0.0 floored, half -> 0.5");
        a = Map(js, "--invert-throttle", "--invert-brake");
        Check(Near(a.Throttle, 0f) && Near(a.Brake, 1f), "--invert-* flips pedals that rest at 65535");

        js = new WheelState();
        js.RotationY = 65535; js.Sliders[0] = 0; js.RotationX = 16384;
        a = Map(js, "--throttle", "RY", "--brake", "S0", "--clutch", "rx");
        Check(Near(a.Throttle, 0f) && Near(a.Brake, 1f) && Math.Abs(a.Clutch - 0.75f) < 0.001f,
            "custom pedal axes (RY / S0 / rx, case-insensitive)");
        js = new WheelState();
        js.Z = 65535;
        a = Map(js, "--brake", "Z", "--clutch", "none", "--invert-clutch");
        Check(Near(a.Clutch, 1f) && Near(a.Brake, 0f), "--clutch none: clutch always released, even with --invert-clutch");
#if LINUX
        js = new WheelState { Wheel = 65535, Gas = 65535, BrakePedal = 0 };
        a = Map(js, "--steer", "wheel", "--throttle", "GAS", "--brake", "BRAKE");
        Check(Near(a.Steer, 1f) && Near(a.Throttle, 0f) && Near(a.Brake, 1f), "Linux-only axes WHEEL / GAS / BRAKE");
#endif

        js = new WheelState();
        js.Buttons[0] = js.Buttons[5] = js.Buttons[24] = js.Buttons[25] = js.Buttons[100] = true;
        Check(Map(js).Buttons == (1u | 1u << 5 | 1u << 24), "buttons 0,5,24 forwarded; 25+ dropped (G29 has 25)");

        var hats = new (int pov, G29Hat hat)[] { (-1, G29Hat.None), (0, G29Hat.North), (9000, G29Hat.East), (13500, G29Hat.SouthEast), (31500, G29Hat.NorthWest), (12345, G29Hat.None) };
        var hatOk = hats.All(h => Map(new WheelState { Pov = h.pov }).Hat == h.hat);
        Check(hatOk, "d-pad: centred, 8 directions, odd angles -> none");
#if !LINUX
        // The Windows build hands this to HIDMaestro with the G29 profile's axes.
        var hm = new Dictionary<HMAxis, float>();
        var st = new HMGamepadState { Axes = hm };
        PlatformCommands.ToHM(new G29State { Steer = 0.25f, Throttle = 0.1f, Brake = 0.2f, Clutch = 0.3f, Buttons = 5, Hat = G29Hat.West }, hm, ref st);
        Check(Near(hm[HMAxis.X], 0.25f) && Near(hm[HMAxis.Z], 0.1f) && Near(hm[HMAxis.Rz], 0.2f) && Near(hm[HMAxis.Y], 0.3f)
            && (uint)st.Buttons == 5 && st.Hat == HMHat.West, "G29 state -> HIDMaestro: X steer, Z throttle, Rz brake, Y clutch, buttons, d-pad");
#endif
    }

    static void OptionScenarios()
    {
        bool Throws(params string[] args) { try { Program.ParseOptions(args); return false; } catch (ArgumentException) { return true; } }
        Check(Throws("--throttle", "W"), "unknown axis name is rejected");
        Check(Throws("--bogus"), "unknown option is rejected");
        Check(Throws("--seconds", "-1") && Throws("--seconds", "abc"), "bad --seconds is rejected");
        Check(Throws("--steer"), "option missing its value is rejected");
        var o = Program.ParseOptions(new[] { "--no-ffb", "--invert-ffb", "--device", "R3", "--seconds", "5" });
        Check(!o.Ffb && o.InvertFfb && o.Device == "R3" && o.Seconds == 5, "valid options parse");
        Check(!Throws("--throttle", "NONE", "--clutch", "none"), "NONE is a valid pedal axis");

        // The desktop app reads these lines; keep the shape stable.
        var line = Ipc.Format("status", new Dictionary<string, object?> { ["steer"] = 0.5f, ["ffb"] = 12L });
        Check(line == "{\"t\":\"status\",\"steer\":0.5,\"ffb\":12}", $"app event line format ({line})");
    }

#if !LINUX
    static void ProfileCheck()
    {
        try
        {
            using var ctx = new HMContext();
            ctx.LoadDefaultProfiles();
            ctx.LoadProfilesFromDirectory(Path.Combine(AppContext.BaseDirectory, "profiles"));
            var p = ctx.GetProfile("logitech-g29-usbip");
            Check(p != null, "logitech-g29-usbip profile loads");
            if (p != null)
                Check(p.VendorId == 0x046D && p.ProductId == 0xC24F, $"profile is a Logitech G29 ({p.VendorId:X4}:{p.ProductId:X4}), an ID on GeForce NOW's wheel list");
        }
        catch (Exception ex)
        {
            Check(false, $"HIDMaestro profile load threw {ex.GetType().Name}: {ex.Message}");
        }
    }
#endif

    // ---- replay -------------------------------------------------------------------------

    static void Replay(string file)
    {
        var lines = File.ReadAllLines(file); // detects the UTF-16 BOM
        var reports = lines.Select(l => l.IndexOf("raw=", StringComparison.Ordinal))
            .Zip(lines, (i, l) => i < 0 || !l.Contains("OUT") ? null : l[(i + 4)..].Split(' ')[0])
            .Where(h => h != null).Select(h => Convert.FromHexString(h!)).ToList();
        Check(reports.Count > 0, $"{reports.Count} force-feedback reports found");
        if (reports.Count == 0) return;

        var w = new FakeWheel();
        var s = new FfbSlots<FakeEffect>(w);
        var kinds = new Dictionary<FfbKind, int>();
        var unknown = new HashSet<string>();
        int min = 0, max = 0, invariantBreaks = 0;
        foreach (var raw in reports)
        {
            var c = LogitechFfb.Parse(raw);
            kinds[c.Kind] = kinds.GetValueOrDefault(c.Kind) + 1;
            if (c.Kind == FfbKind.Unknown) unknown.Add(Convert.ToHexString(raw[..Math.Min(2, raw.Length)]));
            s.Apply(c);

            // After every report, the fake wheel must be in the state the report asked for.
            var ok = c.Kind switch
            {
                FfbKind.ConstantForce when c.StartNow && c.SlotMask == 1 => w.Playing(FfbKind.ConstantForce).Count() == 1 && w.Force == c.Force,
                FfbKind.Damper when c.StartNow => w.Playing(FfbKind.Damper).Any(e => e.Last == c),
                FfbKind.Stop when (c.SlotMask & 1) != 0 => !w.Playing(FfbKind.ConstantForce).Any(),
                FfbKind.AutocenterOff => !w.Playing(FfbKind.Spring).Any(),
                _ => true,
            };
            if (!ok) invariantBreaks++;
            min = Math.Min(min, w.Force); max = Math.Max(max, w.Force);
        }

        Console.WriteLine("     decoded: " + string.Join(", ", kinds.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}")));
        Check(unknown.Count == 0, unknown.Count == 0 ? "every report understood" : "unhandled report types: " + string.Join(" ", unknown));
        Check(invariantBreaks == 0, $"wheel state matched every report ({invariantBreaks} mismatches)");
        Check(w.Healthy, $"no restarts, no use of released effects (restarts {w.Restarts}, after-release {w.UseAfterRelease})");
        Check(w.Creates <= 4, $"effects created once and reused: {w.Creates} creates for {reports.Count} reports, {w.Updates} in-place updates");
        Check(min < 0 && max > 0 && min >= -10000 && max <= 10000, $"forces in both directions, within range: {min}..{max} (DirectInput units)");
    }
}
