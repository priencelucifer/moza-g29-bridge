using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using MozaG29Bridge;
using MozaG29Bridge.Gui;

// Checks for the desktop app that need no wheel and no screen. With a folder argument it also
// saves a screenshot of each page, rendered off-screen with the pretend wheel (--demo).

var failures = 0;
// Waits for an engine run to end. If it is still going after the timeout it is stopped, so a check
// fails instead of hanging; returns -1 when it had to be stopped.
async Task<int> Finish(EngineRun r, int seconds)
{
    if (await Task.WhenAny(r.Exited, Task.Delay(TimeSpan.FromSeconds(seconds))) == r.Exited) return await r.Exited;
    r.Stop();
    await Task.WhenAny(r.Exited, Task.Delay(TimeSpan.FromSeconds(10)));
    return -1;
}

void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
    if (!ok) failures++;
}

var shots = args.Length > 0 ? Directory.CreateDirectory(args[0]).FullName : null;

Console.WriteLine("== Setup finds steering and pedals");
{
    static Dictionary<string, int> A(int x = 32767, int y = 0, int z = 0, int rz = 65535) =>
        new() { ["X"] = x, ["Y"] = y, ["Z"] = z, ["RZ"] = rz };

    var d = new AxisDetector(0.2, [], waitForRelease: false);
    d.Add(A()); d.Add(A(x: 34000)); d.Add(A(y: 3000));
    Check(d.Found == null, "small movements and pedal noise don't count");
    d.Add(A(x: 50000));
    Check(d.Found == "X" && d.Done, "turning the wheel a quarter right finds steering (X) at once");

    d = new AxisDetector(0.6, ["X"]);
    d.Add(A()); d.Add(A(x: 0, y: 30000));
    Check(d.Found == null && d.Progress > 0.7 && d.Progress < 0.8, $"a half-pressed throttle shows progress ({d.Progress:0.00}) but doesn't count yet; steering is ignored");
    d.Add(A(y: 60000));
    Check(d.Found == "Y" && !d.Done && !d.Inverted, "a fully pressed throttle is found (Y), resting at 0");
    d.Add(A(y: 2000));
    Check(d.Done, "letting it go finishes the step");

    d = new AxisDetector(0.6, ["X", "Y", "Z"]);
    d.Add(A()); d.Add(A(z: 65535, rz: 1000));
    Check(d.Found == "RZ" && d.Inverted, "a pedal resting at 65535 is found and marked as reading backwards; taken axes are skipped");
}

Console.WriteLine("\n== Settings become bridge options");
{
    var s = new AppSettings { Steer = "X", Throttle = "Y", Brake = "Z", Clutch = "NONE", InvertBrake = true, InvertClutch = true, ForceFeedback = false, ReverseForce = true, HideMoza = false };
    var a = s.BridgeArgs();
    var o = MozaG29Bridge.Program.ParseOptions(a.ToArray());
    Check(o.Throttle == "Y" && o.Brake == "Z" && o.Clutch == "NONE" && o.InvertBrake && !o.InvertClutch && !o.Ffb && o.InvertFfb,
        $"the bridge accepts them: {string.Join(' ', a)}");
    Check(OperatingSystem.IsLinux() ? !o.Grab : a.Contains("--install-driver"),
        OperatingSystem.IsLinux() ? "\"hide the MOZA\" off -> --no-grab" : "driver not installed yet -> --install-driver");
    var g = new G29State();
    MozaG29Bridge.Program.MapInput(new WheelState(), o, g);
    Check(g.Clutch == 1f, "no clutch: the G29's clutch stays released");

    var path = Path.Combine(Path.GetTempPath(), $"appcheck-{Guid.NewGuid():N}.json");
    s.SetupDone = true;
    s.Save(path);
    var back = AppSettings.Load(path);
    Check(back.SetupDone && back.Clutch == "NONE" && back.InvertBrake && !back.ForceFeedback, "settings survive a restart");
    File.Delete(path);
}

Console.WriteLine("\n== App <-> engine protocol");
{
    var e = EngineEvent.FromLine(Ipc.Format("status", new Dictionary<string, object?> { ["steer"] = 0.25f, ["throttle"] = 1f, ["ffb"] = 42L }));
    Check(e.Type == "status" && Math.Abs(e.Number("steer") - 0.25) < 1e-6 && e.Number("ffb") == 42, "status events parse");
    e = EngineEvent.FromLine(Ipc.Format("axes", new Dictionary<string, object?> { ["axes"] = new Dictionary<string, int> { ["X"] = 5, ["RZ"] = 65535 } }));
    Check(e.Axes() is { } ax && ax["x"] == 5 && ax["RZ"] == 65535, "axes events parse (names case-insensitive)");
    e = EngineEvent.FromLine("Bridge running. Start GeForce NOW now.");
    Check(e.Type == null && e.Text != null, "plain lines are log lines");
    e = EngineEvent.FromLine("{\"t\":broken");
    Check(e.Type == null && e.Text == "{\"t\":broken", "broken JSON is kept as a log line");

    // The real engine: this check program runs the built app with "dotnet MozaG29Bridge.dll".
    var dll = Path.Combine(AppContext.BaseDirectory, "MozaG29Bridge.dll");
    var engine = new ProcessEngine("dotnet", [dll]);
    var events = new List<EngineEvent>();
    var run = engine.Start("selftest", [], admin: false, ev => { lock (events) events.Add(ev); });
    var code = await Finish(run, 60);
    Check(code == 0 && run.Log.Any(l => l.Contains("All parser checks passed")), "the app runs the bridge's selftest as its engine");

    // probe: with no wheel it reports "nowheel" and exits. With a real MOZA wheel plugged in it keeps
    // reading the wheel, so stop it once the first answer arrives and check that instead.
    events.Clear();
    var answered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    run = engine.Start("probe", [], admin: false, ev =>
    {
        lock (events) events.Add(ev);
        if (ev.Type is "wheel" or "nowheel") answered.TrySetResult(ev.Type);
    });
    await Task.WhenAny(answered.Task, run.Exited, Task.Delay(TimeSpan.FromSeconds(60)));
    var wheelPlugged = answered.Task.IsCompleted && answered.Task.Result == "wheel";
    if (wheelPlugged)
    {
        code = await Finish(run, 15);
        Check(true, "probe finds the real MOZA wheel that is plugged in (the no-wheel checks are skipped)");
    }
    else
    {
        code = await Finish(run, 60);
        lock (events)
            Check(code == 1 && events.Any(x => x.Type == "nowheel"), "probe with no wheel plugged in tells the app (nowheel), exit code 1");
    }

    run = engine.Start("probe", ["--throttle", "W"], admin: false, _ => { });
    code = await Finish(run, 60);
    Check(code == 1 && run.LastError?.Contains("Unknown axis 'W'") == true, $"an engine error reaches the app ({run.LastError})");

    // Never play test forces on a real wheel from here: someone may be holding it.
    if (!wheelPlugged)
    {
        run = engine.Start("test", ["--seconds", "30"], admin: false, _ => { });
        code = await Finish(run, 60);
        Check(code == 1 && run.LastError?.Contains("No MOZA wheel") == true, "the test screen's engine with no wheel says so");
    }

    Check(Friendly.Error("No MOZA wheel base found (USB vendor 346E). Plug in...", 1).StartsWith("Your MOZA wheel wasn't found"),
        "errors are reworded for non-technical users");
    if (OperatingSystem.IsLinux())
    {
        Check(Friendly.Error(null, 126).Contains("password prompt was closed"), "closing Linux's password prompt is explained");
        Check(Friendly.SetupError(null, 126).Contains("setup didn't finish") && Friendly.SetupError(null, 126).Contains("Set it up"),
            "closing the password prompt during setup says how to retry setup");
        Check(Friendly.SetupError("Couldn't load vhci-hcd. On Ubuntu it's in the linux-modules-extra package; ...", 1).Contains("linux-modules-extra"),
            "a missing virtual USB driver during setup names the package to install");
    }
}

Console.WriteLine("\n== Pages (pretend wheel)");
AppBuilder.Configure<GuiApp>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont()
    .SetupWithoutStarting();
{
    var t = 0.0;
    var demo = new DemoEngine { Clock = () => t };
    var settingsPath = Path.Combine(Path.GetTempPath(), $"appcheck-ui-{Guid.NewGuid():N}.json");
    var vm = new MainViewModel(demo, settingsPath);
    var window = new MainWindow(vm);
    window.Show();

    void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(15);
        }
    }
    void At(double time, int ms = 300) { t = time; Pump(ms); }
    void Shot(string name)
    {
        Pump(150);
        if (shots == null) return;
        var frame = window.CaptureRenderedFrame();
#pragma warning disable CS0618 // the newer Save overload needs encoder options we don't care about
        frame?.Save(Path.Combine(shots, name + ".png"));
#pragma warning restore CS0618
        Console.WriteLine($"     saved {name}.png");
    }

    Pump(600);
    Check(vm.IsSetupPage && vm.SetupStep == SetupStep.Checks, "first start opens setup at \"Check your computer\"");
    Check(vm.WheelConnected, $"the pretend wheel is found ({vm.WheelText})");
    Shot("1-setup-check-computer");

    vm.GoTo(SetupStep.Connect);
    Check(vm.Continue.CanExecute(null), "\"Connect your wheel\" lets you continue once the wheel is there");
    Shot("2-setup-connect");

    vm.Continue.Execute(null);
    At(0.5);
    At(1.8);
    Check(vm.Settings.Steer == "X", "turning the wheel sets steering to X");
    Pump(1100);
    Check(vm.SetupStep == SetupStep.Throttle, "setup moves on to the throttle by itself");
    At(2.8);
    At(3.6);
    Check(vm.StepFound.StartsWith("Found it"), $"pressing the throttle is noticed ({vm.StepFound})");
    Shot("3-setup-throttle");
    At(4.6);
    Pump(1100);
    Check(vm.Settings.Throttle == "Y" && !vm.Settings.InvertThrottle && vm.SetupStep == SetupStep.Brake, "throttle = Y, then on to the brake");
    At(4.8); At(5.7); At(6.6); Pump(1100);
    Check(vm.Settings.Brake == "Z" && vm.SetupStep == SetupStep.Clutch, "brake = Z, then on to the clutch");
    At(6.8); At(7.7); At(8.6); Pump(1100);
    Check(vm.Settings.Clutch == "RZ" && vm.Settings.InvertClutch && vm.SetupStep == SetupStep.Done,
        "clutch = RZ, found to read backwards (it rests at 65535)");
    Shot("4-setup-done");

    vm.Finish.Execute(null);
    At(2.0, 500);
    Check(vm.IsHomePage && vm.Headline == "Ready to start", $"Finish opens the home page ({vm.Headline})");
    Shot("5-home-ready");

    vm.StartStop.Execute(null);
    Pump(900);
    At(5.6, 600);
    Check(vm.BridgeRunning && vm.Brake > 0.8 && vm.Throttle < 0.05, $"Start runs the bridge; the brake gauge follows the pedal ({vm.Brake:0.00})");
    Check(vm.FfbActive, $"force feedback activity is shown ({vm.FfbText})");
    Shot("6-home-running");

    vm.OpenSettings.Execute(null);
    Shot("7-settings");
    vm.CloseSettings.Execute(null);

    vm.StartStop.Execute(null);
    Pump(800);
    Check(!vm.BridgeActive && !vm.HasError, "Stop stops the bridge without an error");
    Check(AppSettings.Load(settingsPath).SetupDone, "setup is remembered");

    // ---- Test page: the pretend wheel turns with the test forces (see DemoEngine.Test)
    Pump(600);
    Check(vm.OpenTest.CanExecute(null), "\"Test wheel and pedals\" is available while the bridge is stopped");
    vm.OpenTest.Execute(null);
    Pump(1200);
    Check(vm.IsTestPage && vm.TestReady && vm.TestActive, $"the test page connects to the wheel ({vm.TestStatus})");
    Check(!vm.StartStop.CanExecute(null), "Start is off while testing");

    void Play(string effect, int ms = 2600) { vm.PlayTest.Execute(effect); Pump(ms); }
    Play("left");
    Check(vm.TestResultTone == 1 && vm.TestResult.Contains("to the left, as it should"), $"Pull left: {vm.TestResult}");
    Play("right");
    Check(vm.TestResultTone == 1 && vm.TestResult.Contains("to the right"), $"Pull right: {vm.TestResult}");
    vm.ReverseForce = true;
    Pump(200);
    Play("left");
    Check(vm.TestResultTone == -1 && vm.TestResult.Contains("Turn on Reverse force"), $"with the force reversed, the test says so: {vm.TestResult}");
    vm.ReverseForce = false;
    vm.FfbStrength = 0;
    Pump(200);
    Play("left");
    Check(vm.TestResult.Contains("hardly moved"), $"strength 0%: {vm.TestResult}");
    vm.FfbStrength = 70;
    Pump(200);
    Play("centre", 4000);
    Check(vm.TestResultTone == 1 && vm.TestResult.Contains("came back to the centre"), $"Back to centre: {vm.TestResult}");
    At(5.6, 600);
    Check(vm.BrakePeak > 0.8 && vm.BrakePeakText.Contains("best"), $"pedals show how far they go ({vm.BrakePeakText})");
    vm.PlayTest.Execute("bumps");
    Pump(400);
    Check(vm.IsTestPlaying, $"a playing test force is shown ({vm.TestPlaying})");
    Pump(2600);
    Play("centre", 4000);
    Shot("8-test");

    vm.CloseTest.Execute(null);
    Pump(1200);
    Check(vm.IsHomePage && !vm.TestActive && vm.WheelConnected, "Done goes home and watches the wheel again");
    var saved = AppSettings.Load(settingsPath);
    Check(saved.FfbStrength == 70 && saved.BridgeArgs().Contains("--ffb-gain") && saved.BridgeArgs().Contains("70"),
        "the strength chosen in the test is saved and passed to the bridge (--ffb-gain 70)");
    File.Delete(settingsPath);
}

Console.WriteLine(failures == 0 ? "\nALL APP CHECKS PASSED" : $"\n{failures} APP CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
