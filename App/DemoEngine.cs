namespace MozaG29Bridge.Gui;

/// <summary>
/// A pretend wheel for trying the app without hardware (<c>--demo</c>) and for the screenshot
/// checks. Its "driver" turns the wheel right, then presses the throttle, the brake and the
/// clutch in turn, so the setup screens see each one. The clutch rests at 65535, as some
/// pedals do, to show that setup finds which way each pedal reads.
/// </summary>
sealed class DemoEngine : IEngine
{
    /// <summary>Seconds since the demo started; the screenshot checks replace it to freeze time.</summary>
    public Func<double> Clock { get; set; }

    public DemoEngine()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Clock = () => sw.Elapsed.TotalSeconds;
    }

    public const double Cycle = 10;

    /// <summary>The pretend MOZA's raw axes (0..65535) at time <paramref name="t"/>.</summary>
    public static Dictionary<string, int> Sample(double t)
    {
        t %= Cycle;
        static int Press(double t, double start) =>
            t < start || t > start + 1.4 ? 0 : (int)(65535 * Math.Sin(Math.PI * (t - start) / 1.4));
        var steer = t is > 1 and < 2.6 ? 32767 + (int)(32767 * Math.Sin(Math.PI * (t - 1) / 1.6)) : 32767;
        return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["X"] = Math.Clamp(steer, 0, 65535),
            ["Y"] = Press(t, 3),
            ["Z"] = Press(t, 5),
            ["RX"] = 0,
            ["RY"] = 0,
            ["RZ"] = 65535 - Press(t, 7),
            ["S0"] = 0,
            ["S1"] = 0,
        };
    }

    public EngineRun Start(string command, IReadOnlyList<string> args, bool admin, Action<EngineEvent> onEvent) =>
        new DemoRun(this, command, args, onEvent);

    sealed class DemoRun : EngineRun
    {
        readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly CancellationTokenSource _stop = new();

        public DemoRun(DemoEngine engine, string command, IReadOnlyList<string> args, Action<EngineEvent> onEvent) : base(onEvent)
        {
            _ = Task.Run(async () =>
            {
                try { _exit.TrySetResult(await Run(engine, command, args, _stop.Token)); }
                catch (OperationCanceledException) { _exit.TrySetResult(0); }
            });
        }

        readonly System.Collections.Concurrent.ConcurrentQueue<string> _commands = new();

        public override Task<int> Exited => _exit.Task;
        public override void Stop() => _stop.Cancel();
        public override void Send(string line) => _commands.Enqueue(line);

        void Emit(string line) => Raise(EngineEvent.FromLine(line));
        void Say(string text) => Raise(EngineEvent.Log(text, false));

        async Task<int> Run(DemoEngine engine, string command, IReadOnlyList<string> args, CancellationToken token)
        {
            await Task.Delay(150, token);
            switch (command)
            {
                case "probe":
                    Say("MOZA devices:\n  Demo MOZA R3 (pretend wheel)");
                    Emit(Ipc.Format("wheel", new Dictionary<string, object?> { ["name"] = "MOZA R3 Base (demo)", ["ffb"] = true }));
                    while (!token.IsCancellationRequested)
                    {
                        var axes = Sample(engine.Clock());
                        Emit(Ipc.Format("axes", new Dictionary<string, object?> { ["axes"] = axes, ["buttons"] = Array.Empty<int>(), ["pov"] = -1 }));
                        await Task.Delay(50, token);
                    }
                    return 0;
                case "bridge":
                    var o = Program.ParseOptions(args.ToArray());
                    Say("Creating virtual wheel: Logitech G29 Driving Force Racing Wheel (demo)");
                    await Task.Delay(400, token);
                    Say($"Axes: steer={o.Steer} throttle={o.Throttle} brake={o.Brake} clutch={o.Clutch}");
                    Emit(Ipc.Format("running", new Dictionary<string, object?> { ["wheel"] = "MOZA R3 Base (demo)", ["ffb"] = true }));
                    var g = new G29State();
                    while (!token.IsCancellationRequested)
                    {
                        var t = engine.Clock();
                        var a = Sample(t);
                        var s = new WheelState { X = a["X"], Y = a["Y"], Z = a["Z"], RotationZ = a["RZ"] };
                        Program.MapInput(s, o, g);
                        Emit(Ipc.Format("status", new Dictionary<string, object?>
                        {
                            ["steer"] = g.Steer, ["throttle"] = g.Throttle, ["brake"] = g.Brake, ["clutch"] = g.Clutch,
                            ["buttons"] = g.Buttons, ["ffb"] = o.Ffb ? 60 + (int)(40 * Math.Sin(t)) : 0,
                        }));
                        await Task.Delay(66, token);
                    }
                    Say("Stopping: releasing the wheel and removing the virtual G29.");
                    return 0;
                case "test":
                    return await Test(engine, Program.ParseOptions(args.ToArray()), token);
                default:
                    Say($"(demo) {command} done.");
                    return 0;
            }
        }

        /// <summary>
        /// The test screen with a pretend wheel that really reacts: the real test code builds each
        /// force as a G29 report, the real handler and slot logic play it on a pretend motor, and
        /// the pretend wheel turns with the force (positive = left, the Logitech convention).
        /// </summary>
        async Task<int> Test(DemoEngine engine, Options o, CancellationToken token)
        {
            var motor = new DemoMotor();
            var ffb = new Program.FfbHandler(o, new FfbSlots<DemoEffect>(motor).Apply);
            var test = new WheelTest(o, ffb.Handle, (type, f) => Emit(Ipc.Format(type, f)), Say);
            Say("Testing MOZA R3 Base (demo). Nothing is sent to games while this runs.");
            Emit(Ipc.Format("testing", new Dictionary<string, object?> { ["wheel"] = "MOZA R3 Base (demo)", ["ffb"] = true }));
            var g = new G29State();
            double degrees = 0, speed = 0;
            var lastStatus = DateTime.MinValue;
            var last = DateTime.UtcNow;
            while (!token.IsCancellationRequested)
            {
                var now = DateTime.UtcNow;
                var dt = Math.Min(0.05, (now - last).TotalSeconds);
                last = now;
                // Motor torque (constant force and spring push, damper resists speed), wheel with some friction.
                var torque = -motor.Force / 10000.0 - motor.Spring / 10000.0 * degrees / 200 - motor.Damper / 10000.0 * speed / 300;
                speed = (speed + torque * 1500 * dt) * Math.Pow(0.02, dt);
                degrees = Math.Clamp(degrees + speed * dt, -450, 450);

                while (_commands.TryDequeue(out var line))
                {
                    // The pretend driver turns the wheel before "back to centre", as the screen asks.
                    if (line == "play centre" && Math.Abs(degrees) < 30) { degrees = 90; speed = 0; g.Steer = 0.6f; }
                    test.Command(line, g);
                }
                var a = Sample(engine.Clock());
                var s = new WheelState { X = (int)(32767.5 + degrees / 900 * 65535), Y = a["Y"], Z = a["Z"], RotationZ = a["RZ"] };
                Program.MapInput(s, o, g);
                test.Tick(g);
                if (now - lastStatus >= TimeSpan.FromMilliseconds(66))
                {
                    lastStatus = now;
                    Emit(Ipc.Format("status", new Dictionary<string, object?>
                    {
                        ["steer"] = g.Steer, ["throttle"] = g.Throttle, ["brake"] = g.Brake, ["clutch"] = g.Clutch,
                        ["buttons"] = (engine.Clock() % DemoEngine.Cycle) is > 8.5 and < 9.5 ? 1u << 4 : 0u, ["ffb"] = ffb.TakeCount(),
                    }));
                }
                await Task.Delay(10, token);
            }
            test.Command("play none", g);
            return 0;
        }
    }

    sealed class DemoEffect
    {
        public FfbCommand Command = new();
        public bool Playing;
    }

    /// <summary>A pretend force-feedback motor: what is playing, summed up.</summary>
    sealed class DemoMotor : IFfbDevice<DemoEffect>
    {
        readonly List<DemoEffect> _effects = new();
        double Sum(FfbKind kind, Func<FfbCommand, int> value)
        {
            lock (_effects) return _effects.Where(e => e.Playing && e.Command.Kind == kind).Sum(e => value(e.Command));
        }
        public double Force => Sum(FfbKind.ConstantForce, c => c.Force);
        public double Spring => Sum(FfbKind.Spring, c => c.CoeffLeft);
        public double Damper => Sum(FfbKind.Damper, c => c.CoeffLeft);

        public DemoEffect Create(FfbCommand c) { var e = new DemoEffect { Command = c }; lock (_effects) _effects.Add(e); return e; }
        public void Update(DemoEffect e, FfbCommand c) => e.Command = c;
        public void Start(DemoEffect e) => e.Playing = true;
        public void Stop(DemoEffect e) => e.Playing = false;
        public void Release(DemoEffect e) { e.Playing = false; lock (_effects) _effects.Remove(e); }
    }
}
