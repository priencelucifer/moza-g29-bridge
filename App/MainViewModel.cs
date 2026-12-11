using System.Collections.ObjectModel;
using Avalonia.Threading;

namespace MozaG29Bridge.Gui;

enum Page { Setup, Home, Settings, Test }

enum SetupStep { Checks, Connect, Steering, Throttle, Brake, Clutch, Done }

/// <summary>
/// Everything the window shows. Setup (first run): check the computer, find the wheel, then
/// find steering and each pedal by asking the user to move them. Home: one Start/Stop button and
/// live gauges. Settings: the few choices that matter, and manual pedal axes for experts.
/// Test: try steering, pedals and force feedback without a game, and tune the strength.
/// The wheel is watched with the engine's probe whenever the bridge and the test aren't running.
/// </summary>
sealed class MainViewModel : ObservableObject
{
    readonly IEngine _engine;
    readonly Action<Action> _ui;
    readonly string _settingsPath;

    EngineRun? _probe, _bridge, _test;
    bool _bridgeStopRequested, _closing;
    AxisDetector? _detector;
    CancellationTokenSource? _probeRetry;

    public AppSettings Settings { get; }

    public MainViewModel(IEngine engine, string settingsPath, Action<Action>? ui = null)
    {
        _engine = engine;
        _settingsPath = settingsPath;
        _ui = ui ?? (a => Dispatcher.UIThread.Post(a));
        Settings = AppSettings.Load(settingsPath);

        StartStop = new Command(() => { if (BridgeActive) StopBridge(); else _ = StartBridge(); }, () => !_stopping && !TestActive && (!SetupNeeded || BridgeActive));
        Continue = new Command(NextStep, () => CanContinue);
        Back = new Command(PreviousStep, () => SetupStep > SetupStep.Checks);
        SkipClutch = new Command(() => { Settings.Clutch = "NONE"; Settings.InvertClutch = false; StepFound = "No clutch: it will always read released."; GoTo(SetupStep.Done); });
        Retry = new Command(RestartStep);
        Recheck = new Command(RunChecks);
        RunSetup = new Command(() => { if (BridgeActive) return; CurrentPage = Page.Setup; GoTo(SetupStep.Checks); }, () => !BridgeActive);
        OpenSettings = new Command(() =>
        {
            Raise(nameof(ForceFeedback), nameof(ReverseForce), nameof(FfbStrength), nameof(FfbStrengthText), nameof(HideMoza), nameof(ReinstallDriver), nameof(SteerAxis), nameof(ThrottleAxis),
                nameof(BrakeAxis), nameof(ClutchAxis), nameof(InvertThrottle), nameof(InvertBrake), nameof(InvertClutch), nameof(SettingsNote));
            CurrentPage = Page.Settings;
        });
        CloseSettings = new Command(() => { SaveSettings(); CurrentPage = SetupNeeded ? Page.Setup : Page.Home; });
        Finish = new Command(FinishSetup);
        Fix = new Command<CheckItem>(c => _ = FixCheck(c));
        Cleanup = new Command(() => _ = RunCleanup(), () => !BridgeActive && !Busy);
        ToggleDetails = new Command(() => ShowDetails = !ShowDetails);
        OpenTest = new Command(() => _ = StartTest(), () => !BridgeActive && !TestActive && !Busy && !SetupNeeded);
        CloseTest = new Command(() => _ = StopTest(goHome: true));
        PlayTest = new Command<string>(PlayEffect);
        ResetPeaks = new Command(() => { ThrottlePeak = BrakePeak = ClutchPeak = 0; });

        RunChecks();
        CurrentPage = Settings.SetupDone ? Page.Home : Page.Setup;
        StartProbe();
    }

    // ---------------------------------------------------------------- pages

    Page _page;
    public Page CurrentPage
    {
        get => _page;
        set { if (Set(ref _page, value)) Raise(nameof(IsSetupPage), nameof(IsHomePage), nameof(IsSettingsPage), nameof(IsTestPage), nameof(ShowSettingsButton)); }
    }
    public bool IsTestPage => CurrentPage == Page.Test;
    public bool ShowSettingsButton => CurrentPage is Page.Home or Page.Setup;
    public bool IsSetupPage => CurrentPage == Page.Setup;
    public bool IsHomePage => CurrentPage == Page.Home;
    public bool IsSettingsPage => CurrentPage == Page.Settings;
    public bool SetupNeeded => !Settings.SetupDone;

    public Command StartStop { get; }
    public Command Continue { get; }
    public Command Back { get; }
    public Command SkipClutch { get; }
    public Command Retry { get; }
    public Command Recheck { get; }
    public Command RunSetup { get; }
    public Command OpenSettings { get; }
    public Command CloseSettings { get; }
    public Command Finish { get; }
    public Command<CheckItem> Fix { get; }
    public Command Cleanup { get; }
    public Command ToggleDetails { get; }
    public Command OpenTest { get; }
    public Command CloseTest { get; }
    public Command<string> PlayTest { get; }
    public Command ResetPeaks { get; }

    // ---------------------------------------------------------------- the wheel

    bool _wheelConnected, _wheelDenied;
    string _wheelName = "";
    Dictionary<string, int> _axes = new(StringComparer.OrdinalIgnoreCase);

    public bool WheelConnected { get => _wheelConnected; private set { if (Set(ref _wheelConnected, value)) { Raise(nameof(WheelText)); RefreshCommands(); } } }
    public string WheelName { get => _wheelName; private set { if (Set(ref _wheelName, value)) Raise(nameof(WheelText)); } }
    public string WheelText => WheelConnected ? $"{WheelName} connected"
        : _wheelDenied ? "Wheel found, but the app isn't allowed to read it yet"
        : "Looking for your MOZA wheel…";

    void StartProbe()
    {
        if (_closing || _probe != null || _bridge != null || _test != null) return;
        EngineRun? run = null;
        run = _engine.Start("probe", Array.Empty<string>(), admin: false, e => _ui(() => OnProbeEvent(run!, e)));
        _probe = run;
        _ = run.Exited.ContinueWith(t => _ui(() => OnProbeExited(run, t.Result)), TaskScheduler.Default);
    }

    void OnProbeEvent(EngineRun run, EngineEvent e)
    {
        if (run != _probe) return;
        switch (e.Type)
        {
            case "wheel":
                WheelName = e.String("name");
                _wheelDenied = false;
                WheelConnected = true;
                break;
            case "nowheel":
                _wheelDenied = e.Bool("denied");
                WheelConnected = false;
                Raise(nameof(WheelText));
                break;
            case "axes":
                _axes = e.Axes();
                OnAxes();
                break;
            case null when e.Text != null:
                AddLog(e.Text);
                break;
        }
    }

    void OnProbeExited(EngineRun run, int code)
    {
        if (run != _probe) return;
        _probe = null;
        WheelConnected = false;
        if (_closing || _bridge != null || _test != null) return;
        // Not found or unplugged: look again shortly.
        _probeRetry?.Cancel();
        _probeRetry = new CancellationTokenSource();
        var token = _probeRetry.Token;
        _ = Task.Delay(2000, token).ContinueWith(t => { if (!t.IsCanceled) _ui(StartProbe); }, TaskScheduler.Default);
    }

    async Task StopProbe()
    {
        _probeRetry?.Cancel();
        var p = _probe;
        _probe = null;
        if (p == null) return;
        p.Stop();
        await Task.WhenAny(p.Exited, Task.Delay(5000));
    }

    void OnAxes()
    {
        if (CurrentPage == Page.Setup && _detector != null) Detect();
        if (_bridge == null) ShowGauges(MapRaw(_axes));
    }

    /// <summary>Raw axes -> what the virtual G29 would show, with the current settings.</summary>
    G29State MapRaw(Dictionary<string, int> axes)
    {
        var s = new WheelState();
        int A(string n) => axes.TryGetValue(n, out var v) ? v : 0;
        s.X = A("X"); s.Y = A("Y"); s.Z = A("Z");
        s.RotationX = A("RX"); s.RotationY = A("RY"); s.RotationZ = A("RZ");
        s.Sliders[0] = A("S0"); s.Sliders[1] = A("S1");
#if LINUX
        s.Wheel = A("WHEEL"); s.Gas = A("GAS"); s.BrakePedal = A("BRAKE");
#endif
        var g = new G29State();
        try { Program.MapInput(s, Program.ParseOptions(Settings.BridgeArgs().Where(a => a != "--install-driver").ToArray()), g); }
        catch (ArgumentException) { }
        return g;
    }

    // ---------------------------------------------------------------- gauges

    double _steer = 0.5, _throttle, _brake, _clutch;
    long _ffbRate;
    public double Steer { get => _steer; private set { if (Set(ref _steer, value)) Raise(nameof(SteerDegrees)); } }
    /// <summary>Steering as degrees on a 900° wheel, for the steering gauge.</summary>
    public double SteerDegrees => (Steer - 0.5) * 900;
    public double Throttle { get => _throttle; private set => Set(ref _throttle, value); }
    public double Brake { get => _brake; private set => Set(ref _brake, value); }
    public double Clutch { get => _clutch; private set => Set(ref _clutch, value); }
    public bool HasClutch => !Settings.Clutch.Equals("NONE", StringComparison.OrdinalIgnoreCase);
    public long FfbRate { get => _ffbRate; private set { if (Set(ref _ffbRate, value)) Raise(nameof(FfbText), nameof(FfbActive)); } }
    public bool FfbActive => BridgeRunning && FfbRate > 0;
    public string FfbText => !BridgeRunning ? "Force feedback starts when the bridge runs"
        : !Settings.ForceFeedback ? "Force feedback is off (Settings)"
        : FfbRate > 0 ? $"Force feedback active ({FfbRate} updates a second)" : "Waiting for the game's force feedback";

    void ShowGauges(G29State g)
    {
        // The G29 reports pedals as 1 = released; show how far each is pressed.
        Steer = g.Steer;
        Throttle = 1 - g.Throttle;
        Brake = 1 - g.Brake;
        Clutch = 1 - g.Clutch;
    }

    // ---------------------------------------------------------------- the bridge

    bool _bridgeRunning, _stopping;
    string? _error;
    public bool BridgeActive => _bridge != null;
    public bool BridgeRunning { get => _bridgeRunning; private set { if (Set(ref _bridgeRunning, value)) Raise(nameof(FfbText), nameof(FfbActive)); } }
    public string StartStopText => _stopping ? "Stopping…" : BridgeActive ? "Stop" : "Start";
    public string Headline => _stopping ? "Stopping the bridge…"
        : BridgeRunning ? "Your wheel is ready for GeForce NOW"
        : BridgeActive ? "Starting the bridge…"
        : Error != null ? "The bridge isn't running"
        : WheelConnected ? "Ready to start" : "Plug in your wheel";
    public string SubHeadline => BridgeRunning ? "Open GeForce NOW and start a racing game. It sees your MOZA as a Logitech G29. Keep this window open while you play."
        : BridgeActive ? (OperatingSystem.IsLinux() ? "Enter your password if Linux asks for it." : "This takes a few seconds.")
        : Error != null ? Error
        : WheelConnected ? "Press Start, then open GeForce NOW."
        : "Connect your MOZA wheel by USB and switch it on.";
    public string? Error { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError), nameof(Headline), nameof(SubHeadline)); } }
    public bool HasError => Error != null;

    async Task StartBridge()
    {
        if (BridgeActive) return;
        Error = null;
        SaveSettings();
        await StopProbe();
        _bridgeStopRequested = false;
        AddLog($"--- Starting the bridge ({DateTime.Now:t})");
        EngineRun? run = null;
        run = _engine.Start("bridge", Settings.BridgeArgs(), admin: true, e => _ui(() => OnBridgeEvent(run!, e)));
        _bridge = run;
        _ = run.Exited.ContinueWith(t => _ui(() => OnBridgeExited(run, t.Result)), TaskScheduler.Default);
        RefreshBridge();
    }

    void OnBridgeEvent(EngineRun run, EngineEvent e)
    {
        if (run != _bridge) return;
        switch (e.Type)
        {
            case "running":
                WheelName = e.String("wheel");
                WheelConnected = true;
                BridgeRunning = true;
                if (!Settings.DriverInstalled && OperatingSystem.IsWindows())
                {
                    Settings.DriverInstalled = true;
                    SaveSettings();
                    RunChecks();
                }
                RefreshBridge();
                break;
            case "status":
                Steer = e.Number("steer");
                Throttle = 1 - e.Number("throttle");
                Brake = 1 - e.Number("brake");
                Clutch = 1 - e.Number("clutch");
                FfbRate = (long)e.Number("ffb");
                break;
            case null when e.Text != null:
                AddLog(e.Text);
                break;
        }
    }

    void OnBridgeExited(EngineRun run, int code)
    {
        if (run != _bridge) return;
        _bridge = null;
        _stopping = false;
        BridgeRunning = false;
        FfbRate = 0;
        if (!_bridgeStopRequested || code != 0) Error = Friendly.Error(run.LastError, code);
        AddLog($"--- The bridge stopped (code {code})");
        RefreshBridge();
        if (_closing) { ClosedCleanly?.Invoke(); return; }
        StartProbe();
    }

    void StopBridge()
    {
        if (_bridge == null || _stopping) return;
        _bridgeStopRequested = true;
        _stopping = true;
        _bridge.Stop();
        RefreshBridge();
    }

    void RefreshBridge()
    {
        Raise(nameof(BridgeActive), nameof(StartStopText), nameof(Headline), nameof(SubHeadline), nameof(FfbText));
        RefreshCommands();
    }

    void RefreshCommands()
    {
        StartStop.Refresh(); Continue.Refresh(); Back.Refresh(); RunSetup.Refresh(); Cleanup.Refresh(); OpenTest.Refresh();
        Raise(nameof(Headline), nameof(SubHeadline), nameof(CanContinue), nameof(StepFound));
    }

    /// <summary>Raised once the bridge has removed the virtual wheel after <see cref="Close"/>.</summary>
    public event Action? ClosedCleanly;

    /// <summary>Window closing: stops the engine. Returns false if the window must wait for <see cref="ClosedCleanly"/>.</summary>
    public bool Close()
    {
        _closing = true;
        _probeRetry?.Cancel();
        _probe?.Stop();
        _test?.Stop(); // nothing to remove: it stops its test forces when stdin closes
        SaveSettings();
        if (_bridge == null) return true;
        StopBridge();
        return false;
    }

    // ---------------------------------------------------------------- setup

    SetupStep _step;
    string _stepFound = "";
    double _stepProgress;
    bool _busy;
    string _busyText = "";

    public ObservableCollection<CheckItem> Checks { get; } = new();
    public SetupStep SetupStep { get => _step; private set { if (Set(ref _step, value)) RaiseStep(); } }
    public string StepFound { get => _stepFound; private set => Set(ref _stepFound, value); }
    public double StepProgress { get => _stepProgress; private set => Set(ref _stepProgress, value); }
    public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) { Raise(nameof(CanContinue)); RefreshCommands(); } } }
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }

    public bool ShowChecks => SetupStep == SetupStep.Checks;
    public bool ShowConnect => SetupStep == SetupStep.Connect;
    public bool ShowDetect => SetupStep is SetupStep.Steering or SetupStep.Throttle or SetupStep.Brake or SetupStep.Clutch;
    public bool ShowSummary => SetupStep == SetupStep.Done;
    public bool ShowSteerVisual => SetupStep == SetupStep.Steering;
    public bool ShowPedalVisual => SetupStep is SetupStep.Throttle or SetupStep.Brake or SetupStep.Clutch;
    public string PedalName => SetupStep switch { SetupStep.Throttle => "Throttle", SetupStep.Brake => "Brake", _ => "Clutch" };
    public bool ShowSkip => SetupStep == SetupStep.Clutch;
    public bool ShowContinue => SetupStep is SetupStep.Checks or SetupStep.Connect;
    public bool ShowFinish => SetupStep == SetupStep.Done;
    public bool ChecksOk => Checks.All(c => c.State != CheckState.Problem);

    public bool CanContinue => !Busy && SetupStep switch
    {
        SetupStep.Checks => ChecksOk,
        SetupStep.Connect => WheelConnected,
        _ => false,
    };

    public string StepNumber => $"Step {(int)SetupStep + 1} of {(int)SetupStep.Done + 1}";

    public string StepTitle => SetupStep switch
    {
        SetupStep.Checks => "Check your computer",
        SetupStep.Connect => "Connect your wheel",
        SetupStep.Steering => "Turn the wheel",
        SetupStep.Throttle => "Press the throttle",
        SetupStep.Brake => "Press the brake",
        SetupStep.Clutch => "Press the clutch",
        _ => "All set",
    };

    public string StepText => SetupStep switch
    {
        SetupStep.Checks => OperatingSystem.IsLinux()
            ? "A few things Linux needs before the bridge can run. Fix anything marked red."
            : "A few things Windows needs before the bridge can run. Fix anything marked red.",
        SetupStep.Connect => "Plug your MOZA wheel base into the computer by USB and switch it on. "
            + "In MOZA Pit House (or Boxflat on Linux), set the steering range to 900°, the same as a Logitech G29.",
        SetupStep.Steering => "Turn the wheel a quarter turn to the right.",
        SetupStep.Throttle => "Press the throttle (right pedal) all the way down, then let it go.",
        SetupStep.Brake => "Press the brake (middle pedal) all the way down, then let it go.",
        SetupStep.Clutch => "Press the clutch (left pedal) all the way down, then let it go. No clutch? Press \"I have no clutch\".",
        _ => "Your wheel is set up. Press Finish, then Start whenever you want to play.",
    };

    public string Summary =>
        $"Steering: axis {Settings.Steer}\n" +
        $"Throttle: axis {Settings.Throttle}{(Settings.InvertThrottle ? " (reads backwards, fixed)" : "")}\n" +
        $"Brake: axis {Settings.Brake}{(Settings.InvertBrake ? " (reads backwards, fixed)" : "")}\n" +
        $"Clutch: {(HasClutch ? $"axis {Settings.Clutch}{(Settings.InvertClutch ? " (reads backwards, fixed)" : "")}" : "none")}";

    void RaiseStep() => Raise(nameof(ShowChecks), nameof(ShowConnect), nameof(ShowDetect), nameof(ShowSummary), nameof(ShowSkip), nameof(ShowSteerVisual), nameof(ShowPedalVisual), nameof(PedalName),
        nameof(ShowContinue), nameof(ShowFinish), nameof(CanContinue), nameof(StepNumber), nameof(StepTitle), nameof(StepText), nameof(Summary));

    void RunChecks()
    {
        Checks.Clear();
        foreach (var c in SystemChecks.Run(Settings)) Checks.Add(c);
        Raise(nameof(ChecksOk), nameof(CanContinue));
        Continue.Refresh();
    }

    internal void GoTo(SetupStep step)
    {
        SetupStep = step;
        StepProgress = 0;
        _detector = step switch
        {
            SetupStep.Steering => new AxisDetector(0.2, Array.Empty<string>(), waitForRelease: false),
            SetupStep.Throttle => new AxisDetector(0.6, [Settings.Steer]),
            SetupStep.Brake => new AxisDetector(0.6, [Settings.Steer, Settings.Throttle]),
            SetupStep.Clutch => new AxisDetector(0.6, [Settings.Steer, Settings.Throttle, Settings.Brake]),
            _ => null,
        };
        if (step != SetupStep.Done) StepFound = "";
        if (step == SetupStep.Checks) RunChecks();
        RefreshCommands();
    }

    void NextStep()
    {
        if (!CanContinue) return;
        GoTo(SetupStep + 1);
    }

    void PreviousStep()
    {
        if (SetupStep == SetupStep.Checks) return;
        StepFound = "";
        GoTo(SetupStep - 1);
    }

    void RestartStep()
    {
        StepFound = "";
        GoTo(SetupStep);
    }

    void Detect()
    {
        var d = _detector!;
        d.Add(_axes);
        StepProgress = d.Progress;
        if (d.Found != null && !d.Done) StepFound = $"Found it (axis {d.Found}). Now let it go.";
        if (!d.Done) return;
        _detector = null;
        var step = SetupStep;
        switch (step)
        {
            case SetupStep.Steering: Settings.Steer = d.Found!; break;
            case SetupStep.Throttle: Settings.Throttle = d.Found!; Settings.InvertThrottle = d.Inverted; break;
            case SetupStep.Brake: Settings.Brake = d.Found!; Settings.InvertBrake = d.Inverted; break;
            case SetupStep.Clutch: Settings.Clutch = d.Found!; Settings.InvertClutch = d.Inverted; break;
        }
        StepFound = $"Got it: axis {d.Found}.";
        _ = Task.Delay(900).ContinueWith(_ => _ui(() => { if (SetupStep == step) { StepFound = ""; GoTo(step + 1); } }));
    }

    void FinishSetup()
    {
        Settings.SetupDone = true;
        SaveSettings();
        Raise(nameof(SetupNeeded), nameof(HasClutch), nameof(AxisSettingsText));
        CurrentPage = Page.Home;
        RefreshCommands();
    }

    async Task FixCheck(CheckItem c)
    {
        if (Busy) return;
        Busy = true;
        try
        {
            switch (c.Fix)
            {
                case CheckFix.DownloadProfile:
                    BusyText = "Downloading the G29 profile…";
                    try { await SystemChecks.DownloadProfile(CancellationToken.None); }
                    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
                    {
                        AddLog($"Download failed: {e.Message}");
                        BusyText = "The download didn't work. Check the internet connection and try again.";
                        return;
                    }
                    break;
                case CheckFix.LinuxSetup:
                    BusyText = "Setting up Linux. Enter your password if asked…";
                    await StopProbe();
                    var run = _engine.Start("setup", Array.Empty<string>(), admin: true, e => { if (e.Text != null) _ui(() => AddLog(e.Text)); });
                    var code = await run.Exited;
                    if (code != 0)
                    {
                        BusyText = Friendly.SetupError(run.LastError, code);
                        return;
                    }
                    BusyText = "Done. If the wheel is plugged in, unplug it and plug it back in.";
                    StartProbe();
                    break;
            }
            if (c.Fix == CheckFix.DownloadProfile) BusyText = "";
        }
        finally
        {
            Busy = false;
            RunChecks();
            StartProbe();
        }
    }

    // ---------------------------------------------------------------- test page

    bool _testReady, _testStopRequested;
    string _testStatus = "", _testResult = "", _testPlaying = "", _lastButton = "";
    int _testResultTone; // 0 neutral, 1 good, -1 needs a fix
    double _throttlePeak, _brakePeak, _clutchPeak;

    public bool TestActive => _test != null;
    public bool TestReady { get => _testReady; private set { if (Set(ref _testReady, value)) PlayTestRefresh(); } }
    public string TestStatus { get => _testStatus; private set => Set(ref _testStatus, value); }
    /// <summary>What the last test force showed, in plain words.</summary>
    public string TestResult { get => _testResult; private set => Set(ref _testResult, value); }
    public int TestResultTone { get => _testResultTone; private set => Set(ref _testResultTone, value); }
    public string TestPlaying { get => _testPlaying; private set { if (Set(ref _testPlaying, value)) Raise(nameof(IsTestPlaying)); } }
    public bool IsTestPlaying => TestPlaying.Length > 0;
    public string LastButton { get => _lastButton; private set => Set(ref _lastButton, value); }
    public double ThrottlePeak { get => _throttlePeak; private set { if (Set(ref _throttlePeak, value)) Raise(nameof(ThrottlePeakText)); } }
    public double BrakePeak { get => _brakePeak; private set { if (Set(ref _brakePeak, value)) Raise(nameof(BrakePeakText)); } }
    public double ClutchPeak { get => _clutchPeak; private set { if (Set(ref _clutchPeak, value)) Raise(nameof(ClutchPeakText)); } }
    public string ThrottlePeakText => PeakText(Throttle, ThrottlePeak);
    public string BrakePeakText => PeakText(Brake, BrakePeak);
    public string ClutchPeakText => PeakText(Clutch, ClutchPeak);
    static string PeakText(double now, double peak) => $"{now * 100:0}% · best {peak * 100:0}%";
    public string SteerText => Math.Abs(SteerDegrees) < 2 ? "Centred" : $"{Math.Abs(SteerDegrees):0}° {(SteerDegrees < 0 ? "left" : "right")}";

    void PlayTestRefresh() => Raise(nameof(TestReady));

    async Task StartTest()
    {
        if (BridgeActive || TestActive || Busy) return;
        SaveSettings();
        CurrentPage = Page.Test;
        TestReady = false;
        TestStatus = "Connecting to your wheel…";
        TestResult = "";
        TestResultTone = 0;
        TestPlaying = "";
        LastButton = "";
        ThrottlePeak = BrakePeak = ClutchPeak = 0;
        await StopProbe();
        _testStopRequested = false;
        AddLog($"--- Testing the wheel ({DateTime.Now:t})");
        EngineRun? run = null;
        run = _engine.Start("test", Settings.TestArgs(), admin: false, e => _ui(() => OnTestEvent(run!, e)));
        _test = run;
        _ = run.Exited.ContinueWith(t => _ui(() => OnTestExited(run, t.Result)), TaskScheduler.Default);
        Raise(nameof(TestActive));
        RefreshCommands();
    }

    void OnTestEvent(EngineRun run, EngineEvent e)
    {
        if (run != _test) return;
        switch (e.Type)
        {
            case "testing":
                WheelName = e.String("wheel");
                WheelConnected = true;
                TestReady = true;
                TestStatus = e.Bool("ffb")
                    ? $"Testing {WheelName}. Games don't see the wheel while this screen is open."
                    : $"Testing {WheelName}. Force feedback isn't available, so the test forces won't move it.";
                break;
            case "status":
                Steer = e.Number("steer");
                Throttle = 1 - e.Number("throttle");
                Brake = 1 - e.Number("brake");
                Clutch = 1 - e.Number("clutch");
                ThrottlePeak = Math.Max(ThrottlePeak, Throttle);
                BrakePeak = Math.Max(BrakePeak, Brake);
                ClutchPeak = Math.Max(ClutchPeak, Clutch);
                Raise(nameof(ThrottlePeakText), nameof(BrakePeakText), nameof(ClutchPeakText), nameof(SteerText));
                var buttons = (uint)e.Number("buttons");
                if (buttons != 0) LastButton = $"Button {System.Numerics.BitOperations.TrailingZeroCount(buttons) + 1} pressed";
                break;
            case "effect":
                var name = e.String("name");
                if (e.String("state") == "playing")
                {
                    TestPlaying = $"Playing: {WheelTest.Title(name)}…";
                    TestResult = "";
                    TestResultTone = 0;
                }
                else
                {
                    TestPlaying = "";
                    var result = e.String("result");
                    TestResult = WheelTest.Describe(name, result, e.Number("moved"));
                    TestResultTone = result is "ok" ? 1 : result is "reversed" or "away" ? -1 : 0;
                }
                break;
            case null when e.Text != null:
                AddLog(e.Text);
                break;
        }
    }

    void OnTestExited(EngineRun run, int code)
    {
        if (run != _test) return;
        _test = null;
        TestReady = false;
        TestPlaying = "";
        WheelConnected = false;
        AddLog($"--- The test stopped (code {code})");
        if (!_testStopRequested && CurrentPage == Page.Test)
        {
            TestStatus = Friendly.Error(run.LastError, code);
            TestResultTone = -1;
        }
        Raise(nameof(TestActive));
        RefreshCommands();
        if (!_closing) StartProbe();
    }

    void PlayEffect(string name)
    {
        if (_test == null || !TestReady) return;
        _test.Send($"play {name}");
    }

    async Task StopTest(bool goHome)
    {
        SaveSettings();
        if (goHome) CurrentPage = SetupNeeded ? Page.Setup : Page.Home;
        var t = _test;
        if (t == null) { StartProbe(); return; }
        _testStopRequested = true;
        t.Stop();
        await Task.WhenAny(t.Exited, Task.Delay(5000));
    }

    // ---------------------------------------------------------------- settings page

    public static IReadOnlyList<string> AxisChoices { get; } = OperatingSystem.IsLinux()
        ? ["X", "Y", "Z", "RX", "RY", "RZ", "S0", "S1", "WHEEL", "GAS", "BRAKE"]
        : ["X", "Y", "Z", "RX", "RY", "RZ", "S0", "S1"];
    public static IReadOnlyList<string> ClutchChoices { get; } = [.. AxisChoices, "NONE"];
    public bool IsLinux => OperatingSystem.IsLinux();
    public bool IsWindows => OperatingSystem.IsWindows();
    public string AxisSettingsText => "Setup fills these in for you. Change them only if a pedal does the wrong thing.";

    public bool ForceFeedback { get => Settings.ForceFeedback; set { Settings.ForceFeedback = value; Raise(); Raise(nameof(FfbText)); } }
    public bool ReverseForce { get => Settings.ReverseForce; set { Settings.ReverseForce = value; Raise(); SendLive($"set invert-ffb {(value ? 1 : 0)}"); } }
    /// <summary>Force feedback strength in percent (a double, for the slider).</summary>
    public double FfbStrength
    {
        get => Settings.FfbStrength;
        set
        {
            var percent = (int)Math.Clamp(Math.Round(value), 0, 100);
            if (Settings.FfbStrength == percent) return;
            Settings.FfbStrength = percent;
            Raise(); Raise(nameof(FfbStrengthText));
            SendLive($"set ffb-gain {percent}");
        }
    }
    public string FfbStrengthText => $"{Settings.FfbStrength}%";
    public bool HideMoza { get => Settings.HideMoza; set { Settings.HideMoza = value; Raise(); } }
    public bool ReinstallDriver { get => !Settings.DriverInstalled; set { Settings.DriverInstalled = !value; Raise(); } }
    public string SteerAxis { get => Settings.Steer; set { Settings.Steer = value; Raise(); } }
    public string ThrottleAxis { get => Settings.Throttle; set { Settings.Throttle = value; Raise(); } }
    public string BrakeAxis { get => Settings.Brake; set { Settings.Brake = value; Raise(); } }
    public string ClutchAxis { get => Settings.Clutch; set { Settings.Clutch = value; Raise(); Raise(nameof(HasClutch)); } }
    public bool InvertThrottle { get => Settings.InvertThrottle; set { Settings.InvertThrottle = value; Raise(); SendLive($"set invert-throttle {(value ? 1 : 0)}"); } }
    public bool InvertBrake { get => Settings.InvertBrake; set { Settings.InvertBrake = value; Raise(); SendLive($"set invert-brake {(value ? 1 : 0)}"); } }
    public bool InvertClutch { get => Settings.InvertClutch; set { Settings.InvertClutch = value; Raise(); SendLive($"set invert-clutch {(value ? 1 : 0)}"); } }
    public string SettingsNote => BridgeActive ? "Strength, reverse force and \"reads backwards\" apply right away. The other changes apply the next time you press Start." : "";

    /// <summary>Passes a setting to the running bridge or test, so it applies without a restart.</summary>
    void SendLive(string line)
    {
        _bridge?.Send(line);
        _test?.Send(line);
    }

    async Task RunCleanup()
    {
        if (BridgeActive || Busy) return;
        Busy = true;
        BusyText = "Removing any leftover virtual wheel…";
        try
        {
            await StopProbe();
            var run = _engine.Start("cleanup", Array.Empty<string>(), admin: true, e => { if (e.Text != null) _ui(() => AddLog(e.Text)); });
            var code = await run.Exited;
            BusyText = code == 0 ? "Done. Any leftover virtual wheel has been removed." : Friendly.Error(run.LastError, code);
        }
        finally
        {
            Busy = false;
            StartProbe();
        }
    }

    void SaveSettings() => Settings.Save(_settingsPath);

    // ---------------------------------------------------------------- details

    readonly List<string> _log = new();
    bool _showDetails;
    public string LogText => string.Join(Environment.NewLine, _log);
    public bool ShowDetails { get => _showDetails; set { if (Set(ref _showDetails, value)) Raise(nameof(DetailsButtonText)); } }
    public string DetailsButtonText => ShowDetails ? "Hide details" : "Show details";

    void AddLog(string line)
    {
        foreach (var l in line.Split('\n'))
        {
            _log.Add(l.TrimEnd('\r'));
            if (_log.Count > 400) _log.RemoveAt(0);
        }
        Raise(nameof(LogText));
    }
}

sealed class Command<T>(Action<T> run) : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => parameter is T;
    public void Execute(object? parameter) { if (parameter is T t) run(t); }
}
