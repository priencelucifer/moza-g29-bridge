namespace MozaG29Bridge;

sealed class Options
{
    public bool InstallDriver = false; // Windows only
    public bool Ffb = true;
    public bool InvertFfb;
    public int FfbGain = 100; // percent of every force the game asks for
    public bool TraceOutput;
    public bool Grab = true; // Linux: hide the MOZA's own input from other programs while bridging
    public string? Device;
    public string Steer = "X", Throttle = "Y", Brake = "Z", Clutch = "RZ";
    public bool InvertThrottle, InvertBrake, InvertClutch;
    public int Seconds; // probe duration / bridge auto-stop, 0 = until Ctrl+C
}

static class Program
{
    internal static readonly CancellationTokenSource Stop = new();

    [STAThread]
    static int Main(string[] args) => Run(args);

    /// <summary>The command line. The desktop app calls this too, for its engine child process.</summary>
    internal static int Run(string[] args)
    {
        args = Ipc.Take(args);
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Stop.Cancel(); };
#if LINUX
        // systemd / kill send SIGTERM; treat it like Ctrl+C so the virtual G29 is removed cleanly.
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; Stop.Cancel(); });
#endif
        try
        {
            var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
            if (cmd == "simulate") return Simulation.Run(args.Skip(1).ToArray()); // args are trace files
            var o = ParseOptions(args.Skip(1).ToArray());
            return cmd switch
            {
                "selftest" => SelfTest.Run(),
                "probe" => PlatformCommands.Probe(o),
                "bridge" => PlatformCommands.Bridge(o),
                "cleanup" => PlatformCommands.Cleanup(),
                "test" => PlatformCommands.Test(o),
#if LINUX
                "devicetest" => PlatformCommands.DeviceTest(o),
                "setup" => PlatformCommands.Setup(),
#endif
                _ => Help(),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    static int Help()
    {
#if LINUX
        const string admin = "root, use sudo";
        const string extra = "\n  devicetest   Create the virtual G29 for a few seconds, check Linux sees it as a G29"
            + "\n               with force feedback, and send it a test force. No wheel needed (root)"
            + "\n  setup        One-time setup: install the udev rule and load vhci-hcd now and at boot (root)";
        const string driver = "";
        const string axes = "X Y Z RX RY RZ S0 S1 WHEEL GAS BRAKE";
        const string grab = "\n  --no-grab                     Let other programs keep reading the MOZA while bridging";
#else
        const string admin = "Administrator";
        const string extra = "";
        const string driver = "\n  --install-driver              First run only: install/refresh the HIDMaestro driver";
        const string axes = "X Y Z RX RY RZ S0 S1";
        const string grab = "";
#endif
        Console.WriteLine($"""
            MOZA -> virtual Logitech G29 bridge (for GeForce NOW)

              selftest     Check the Logitech force-feedback decoder
              simulate [trace files]
                           Run the bridge logic against a fake wheel (and replay GeForce NOW traces)
              probe        Show raw MOZA axes/buttons; use it to find your pedal axes
              bridge       Create the virtual G29 and feed it from the MOZA ({admin})
              cleanup      Remove leftover virtual G29 devices ({admin})
              test         Try the wheel without a game: plays test forces (pull left, pull right,
                           bumps, heavy steering, centre spring, back to centre) and shows the pedals.
                           No virtual G29, no {admin}{extra}

            Options:{driver}
              --steer/--throttle/--brake/--clutch <axis>
                                            {axes} NONE (defaults X, Y, Z, RZ;
                                            NONE = no such pedal, always released)
              --invert-throttle/--invert-brake/--invert-clutch
              --invert-ffb                  Flip force direction if the wheel pulls the wrong way
              --ffb-gain <percent>          Force feedback strength, 0-100 (default 100)
              --no-ffb                      Input only{grab}
              --device <text>               Pick a MOZA device whose name contains <text>
              --trace-output                Print every force-feedback report from GeForce NOW
              --seconds <n>                 Stop after n seconds
            """);
        return 0;
    }

    internal static Options ParseOptions(string[] a)
    {
        var o = new Options();
        for (var i = 0; i < a.Length; i++)
        {
            string Next() => i + 1 < a.Length ? a[++i] : throw new ArgumentException($"{a[i]} needs a value");
            switch (a[i].ToLowerInvariant())
            {
#if LINUX
                case "--install-driver": throw new ArgumentException("--install-driver is for Windows. On Linux, load the kernel module once with: sudo modprobe vhci-hcd");
                case "--no-grab": o.Grab = false; break;
#else
                case "--install-driver": o.InstallDriver = true; break;
#endif
                case "--no-ffb": o.Ffb = false; break;
                case "--invert-ffb": o.InvertFfb = true; break;
                case "--ffb-gain":
                    if (!int.TryParse(Next(), out o.FfbGain) || o.FfbGain is < 0 or > 100) throw new ArgumentException("--ffb-gain must be a whole number from 0 to 100");
                    break;
                case "--trace-output": o.TraceOutput = true; break;
                case "--device": o.Device = Next(); break;
                case "--steer": o.Steer = Next(); break;
                case "--throttle": o.Throttle = Next(); break;
                case "--brake": o.Brake = Next(); break;
                case "--clutch": o.Clutch = Next(); break;
                case "--invert-throttle": o.InvertThrottle = true; break;
                case "--invert-brake": o.InvertBrake = true; break;
                case "--invert-clutch": o.InvertClutch = true; break;
                case "--seconds":
                    if (!int.TryParse(Next(), out o.Seconds) || o.Seconds < 0) throw new ArgumentException("--seconds must be a whole number");
                    break;
                default: throw new ArgumentException($"Unknown option {a[i]} (run without arguments for help)");
            }
        }
        foreach (var axis in new[] { o.Steer, o.Throttle, o.Brake, o.Clutch }) Axis(new WheelState(), axis); // validate names now
        return o;
    }

    internal static int Axis(WheelState s, string name) => name.ToUpperInvariant() switch
    {
        "X" => s.X, "Y" => s.Y, "Z" => s.Z,
        "RX" => s.RotationX, "RY" => s.RotationY, "RZ" => s.RotationZ,
        "S0" => s.Sliders[0], "S1" => s.Sliders[1],
        "NONE" => 0, // a pedal the wheel doesn't have: 0 is "at rest", so it reads released
#if LINUX
        "WHEEL" => s.Wheel, "GAS" => s.Gas, "BRAKE" => s.BrakePedal,
        _ => throw new ArgumentException($"Unknown axis '{name}'. Use X Y Z RX RY RZ S0 S1 WHEEL GAS BRAKE NONE."),
#else
        _ => throw new ArgumentException($"Unknown axis '{name}'. Use X Y Z RX RY RZ S0 S1 NONE."),
#endif
    };

    internal static CancellationToken Deadline(Options o)
    {
        if (o.Seconds > 0) Stop.CancelAfter(TimeSpan.FromSeconds(o.Seconds));
        return Stop.Token;
    }

    /// <summary>MOZA state -> virtual G29 state.</summary>
    internal static void MapInput(WheelState s, Options o, G29State g)
    {
        g.Steer = Axis(s, o.Steer) / 65535f;
        g.Throttle = Pedal(s, o.Throttle, o.InvertThrottle);
        g.Brake = Pedal(s, o.Brake, o.InvertBrake);
        g.Clutch = Pedal(s, o.Clutch, o.InvertClutch);
        uint buttons = 0;
        for (var i = 0; i < 25 && i < s.Buttons.Length; i++) // the G29 report has 25 buttons
            if (s.Buttons[i]) buttons |= 1u << i;
        g.Buttons = buttons;
        g.Hat = Hat(s.Pov);
    }

    // The virtual G29 wants 1.0 released / 0.0 floored (Logitech convention; the G25 bridge
    // passes 255-at-rest straight through and games read it correctly). Assumes the MOZA rests
    // at 0 - unverified, check with 'probe' and use --invert-* if it rests at 65535.
    static float Pedal(WheelState s, string axis, bool invert) =>
        axis.Equals("NONE", StringComparison.OrdinalIgnoreCase) ? 1f : Pedal(Axis(s, axis), invert);

    static float Pedal(int raw, bool invert)
    {
        var pressed = raw / 65535f;
        return invert ? pressed : 1f - pressed;
    }

    static G29Hat Hat(int pov) => pov switch
    {
        0 => G29Hat.North, 4500 => G29Hat.NorthEast, 9000 => G29Hat.East, 13500 => G29Hat.SouthEast,
        18000 => G29Hat.South, 22500 => G29Hat.SouthWest, 27000 => G29Hat.West, 31500 => G29Hat.NorthWest,
        _ => G29Hat.None,
    };

    /// <summary>
    /// Decodes one G29 output report and hands it to the wheel. Shared by both platforms; runs on
    /// the virtual device's thread. An exception escaping here could end the process before the
    /// virtual G29 is removed, so everything is caught and reported once per type.
    /// </summary>
    internal sealed class FfbHandler(Options o, Action<FfbCommand> apply)
    {
        long _reports;
        readonly HashSet<int> _reportedUnknown = new();
        readonly HashSet<string> _reportedErrors = new();
        volatile bool _stopping;

        public long TakeCount() => Interlocked.Exchange(ref _reports, 0);
        public void StopHandling() => _stopping = true;

        public void Handle(byte[] raw)
        {
            if (_stopping) return;
            try
            {
                Interlocked.Increment(ref _reports);
                var cmd = LogitechFfb.Parse(raw);
                if (o.InvertFfb) cmd.Force = -cmd.Force;
                Scale(cmd, o.FfbGain);
                if (o.TraceOutput) Console.WriteLine($"FFB {Convert.ToHexString(raw)} -> {cmd}");
                lock (_reportedUnknown)
                    if (cmd.Kind == FfbKind.Unknown && raw.Length >= 2 && _reportedUnknown.Add(raw[0] << 8 | raw[1]))
                        Console.Error.WriteLine($"Unhandled force-feedback report {Convert.ToHexString(raw)} (shown once per type)");
                if (o.Ffb) apply(cmd);
            }
            catch (Exception ex)
            {
                lock (_reportedErrors)
                    if (_reportedErrors.Add(ex.GetType().FullName ?? ex.GetType().Name))
                        Console.Error.WriteLine($"Force-feedback report failed: {ex.GetType().Name}: {ex.Message} (shown once per error type)");
            }
        }
    }

    /// <summary>
    /// The <c>test</c> loop, shared by both systems: reads the wheel, plays test forces through
    /// <paramref name="ffb"/>, and reports steering and pedals the same way <c>bridge</c> does.
    /// </summary>
    internal static int RunTest(Options o, FfbHandler ffb, string wheelName, bool hasFfb, Func<WheelState?> read)
    {
        Console.WriteLine($"Testing {wheelName}. Nothing is sent to games while this runs.");
        if (!hasFfb) Console.Error.WriteLine("This wheel has no force feedback here, so the test forces won't move it.");
        Ipc.Send("testing", new Dictionary<string, object?> { ["wheel"] = wheelName, ["ffb"] = hasFfb });
        var test = new WheelTest(o, ffb.Handle, Ipc.Send, Console.WriteLine);
        if (!Ipc.Enabled) test.QueueScript();

        var g = new G29State();
        var token = Deadline(o);
        var status = new StatusReporter(ffb);
        while (!token.IsCancellationRequested)
        {
            if (read() is { } s) MapInput(s, o, g);
            while (Ipc.Commands.TryDequeue(out var line)) test.Command(line, g);
            test.Tick(g);
            status.Tick(g);
        }
        test.Command("play none", g);
        ffb.StopHandling();
        Console.WriteLine("Test finished.");
        return 0;
    }

    /// <summary>Applies the strength setting: every force, spring and damper at <paramref name="percent"/> of what the game asked.</summary>
    internal static void Scale(FfbCommand c, int percent)
    {
        if (percent >= 100) return;
        percent = Math.Max(0, percent);
        c.Force = c.Force * percent / 100;
        c.CoeffLeft = c.CoeffLeft * percent / 100;
        c.CoeffRight = c.CoeffRight * percent / 100;
        c.Strength = c.Strength * percent / 100;
    }

    internal static string Status(G29State g, long ffbPerSecond) =>
        $"steer={g.Steer:0.000} throttle={g.Throttle:0.00} brake={g.Brake:0.00} clutch={g.Clutch:0.00} ffb reports/s={ffbPerSecond}";

    /// <summary>
    /// Called every bridge loop. Prints the status line once a second on the command line; in
    /// <c>--ipc</c> mode sends it to the app about 15 times a second instead, for its live gauges.
    /// </summary>
    internal sealed class StatusReporter(FfbHandler ffb)
    {
        DateTime _rateStart = DateTime.UtcNow, _lastSent = DateTime.MinValue;
        long _ffbPerSecond;

        public void Tick(G29State g)
        {
            var now = DateTime.UtcNow;
            if (now - _rateStart >= TimeSpan.FromSeconds(1))
            {
                _ffbPerSecond = ffb.TakeCount();
                _rateStart = now;
                if (!Ipc.Enabled) Console.WriteLine(Status(g, _ffbPerSecond));
            }
            if (Ipc.Enabled && now - _lastSent >= TimeSpan.FromMilliseconds(66))
            {
                _lastSent = now;
                Ipc.Send("status", new Dictionary<string, object?>
                {
                    ["steer"] = g.Steer, ["throttle"] = g.Throttle, ["brake"] = g.Brake, ["clutch"] = g.Clutch,
                    ["buttons"] = g.Buttons, ["ffb"] = _ffbPerSecond,
                });
            }
        }
    }
}
