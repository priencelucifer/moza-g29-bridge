using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using static MozaG29Bridge.Native;

namespace MozaG29Bridge;

/// <summary>Linux: MOZA through evdev, virtual G29 through the kernel's USB/IP host (vhci_hcd).</summary>
static unsafe class PlatformCommands
{
    static readonly (string name, ushort code)[] AxisNames =
    [
        ("X", ABS_X), ("Y", ABS_Y), ("Z", ABS_Z), ("RX", ABS_RX), ("RY", ABS_RY), ("RZ", ABS_RZ),
        ("S0", ABS_THROTTLE), ("S1", ABS_RUDDER), ("WHEEL", ABS_WHEEL), ("GAS", ABS_GAS), ("BRAKE", ABS_BRAKE),
    ];

    public static int Probe(Options o)
    {
        var found = EvdevWheel.FindAll(out var denied);
        Console.WriteLine(found.Count == 0 ? "No MOZA devices found." : "MOZA devices:");
        foreach (var d in found)
            Console.WriteLine($"  {d.Name}  {d.Path}  (346E:{d.Product:X4}, axes: {(d.HasAbs ? "yes" : "no")}, force feedback: {(d.HasFfb ? "yes" : "no")})");
        if (denied.Count > 0)
            Console.WriteLine($"Could not open {string.Join(", ", denied)}: permission denied. Install the udev rule (see docs/DEVELOPING.md) or run with sudo.");
        if (!found.Any(d => d.HasAbs))
        {
            Ipc.Send("nowheel", new Dictionary<string, object?> { ["denied"] = denied.Count > 0 });
            return 1;
        }

        using var wheel = EvdevWheel.Open(o.Device, TimeSpan.Zero, grab: false);
        Ipc.Send("wheel", new Dictionary<string, object?> { ["name"] = wheel.Name, ["ffb"] = wheel.HasForceFeedback });
        var present = AxisNames.Where(a => wheel.Axes.ContainsKey(a.code)).ToArray();
        Console.WriteLine($"Reading {wheel.Name} ({wheel.Path}), {wheel.ButtonCount} buttons, force feedback: {Ffb(wheel)}.");
        foreach (var (name, code) in present)
            Console.WriteLine($"  axis {name,-5} kernel range {wheel.Axes[code].Minimum}..{wheel.Axes[code].Maximum}");
        Console.WriteLine("Turn the wheel, press each pedal fully, then Ctrl+C.");
        Console.WriteLine("Values are scaled to 0..65535. Note which axis moves for each pedal and whether it is 0 or 65535 at rest.");
        var token = Program.Deadline(o);
        var last = DateTime.MinValue;
        while (!token.IsCancellationRequested)
        {
            var s = wheel.Read(50);
            if (s == null || DateTime.UtcNow - last < TimeSpan.FromMilliseconds(Ipc.Enabled ? 50 : 200)) continue;
            last = DateTime.UtcNow;
            if (Ipc.Enabled)
            {
                Ipc.SendAxes(s, present.Select(a => a.name));
                continue;
            }
            var axes = string.Join(" ", present.Select(a => $"{a.name}={Program.Axis(s, a.name),5}"));
            var buttons = string.Join(",", s.Buttons.Select((b, i) => b ? i.ToString() : null).Where(x => x != null));
            Console.WriteLine($"{axes} POV={s.Pov,5} buttons=[{buttons}]");
        }
        return 0;
    }

    static string Ffb(EvdevWheel w) => w.HasForceFeedback
        ? $"yes ({string.Join(", ", w.ForceFeedbackTypes.Select(t => t switch { FF_CONSTANT => "constant", FF_SPRING => "spring", FF_DAMPER => "damper", FF_GAIN => "gain", FF_AUTOCENTER => "autocentre", _ => t.ToString("X") }))}; {w.MaxEffects} effects)"
        : "no (needs Linux 6.15+ for MOZA force feedback, see docs/DEVELOPING.md)";

    static void RequireRoot(string what)
    {
        if (geteuid() != 0) throw new InvalidOperationException($"{what} must run as root (sudo): it plugs a virtual USB device into the kernel.");
    }

    /// <summary>Creates the virtual G29 and waits for the kernel to pick it up. Prints what bound to it.</summary>
    static VirtualG29 CreateVirtualG29(Action<byte[]>? onOutput)
    {
        var stale = VirtualG29.DetachStale();
        if (stale > 0) Console.WriteLine($"Removed {stale} leftover virtual G29(s).");
        var vg = VirtualG29.FromProfileOrDefault(out var source);
        if (onOutput != null) vg.OutputReceived += onOutput;
        Console.WriteLine($"Creating virtual wheel: Logitech {vg.Product} ({VirtualG29.VendorId:X4}:{VirtualG29.ProductId:X4}, bcdDevice {VirtualG29.BcdDevice:X4}, {source})");
        try
        {
            vg.Attach();
            var (hid, driver) = VirtualG29.WaitForKernel(TimeSpan.FromSeconds(10));
            if (hid == null) throw new InvalidOperationException("The kernel didn't create a HID device for the virtual G29 within 10 seconds (see 'sudo dmesg').");
            if (driver == "logitech") Console.WriteLine($"Linux bound its Logitech wheel driver (hid-logitech / lg4ff) to it: {string.Join(" ", Nodes(hid))}");
            else Console.Error.WriteLine($"Linux bound '{driver ?? "no driver"}' instead of 'logitech'. Force feedback from games needs hid-logitech: sudo modprobe hid-logitech");
            return vg;
        }
        catch
        {
            vg.Dispose();
            throw;
        }
    }

    /// <summary>/dev nodes of a sysfs hid device: hidrawN and input/eventN.</summary>
    static IEnumerable<string> Nodes(string hidDir)
    {
        var hidraw = Path.Combine(hidDir, "hidraw");
        if (Directory.Exists(hidraw)) foreach (var d in Directory.GetDirectories(hidraw)) yield return "/dev/" + Path.GetFileName(d);
        foreach (var ev in EventNodes(hidDir)) yield return ev;
    }

    static IEnumerable<string> EventNodes(string hidDir)
    {
        var input = Path.Combine(hidDir, "input");
        if (!Directory.Exists(input)) yield break;
        foreach (var i in Directory.GetDirectories(input))
            foreach (var e in Directory.GetDirectories(i, "event*"))
                yield return "/dev/input/" + Path.GetFileName(e);
    }

    public static int Bridge(Options o)
    {
        RequireRoot("bridge");
        EvdevWheel? wheel = null;
        var ffb = new Program.FfbHandler(o, c => wheel?.Apply(c));
        using var target = CreateVirtualG29(ffb.Handle);

        // Open the MOZA after the virtual device is up, as on Windows.
        using var w = EvdevWheel.Open(o.Device, TimeSpan.FromSeconds(15), o.Grab);
        wheel = w;
        Console.WriteLine($"Physical wheel: {w.Name} ({w.Path}), force feedback: {Ffb(w)}");
        Console.WriteLine($"Axes: steer={o.Steer} throttle={o.Throttle} brake={o.Brake} clutch={o.Clutch}");

        var g = new G29State();
        target.SubmitState(g);
        Console.WriteLine("Bridge running. Start GeForce NOW now. Ctrl+C removes the virtual wheel.");
        Ipc.Send("running", new Dictionary<string, object?> { ["wheel"] = w.Name, ["ffb"] = w.HasForceFeedback });

        var token = Program.Deadline(o);
        var status = new Program.StatusReporter(ffb);
        while (!token.IsCancellationRequested)
        {
            var s = w.Read(8);
            if (s != null) Program.MapInput(s, o, g);
            target.SubmitState(g); // only sent when it changed

            if (!target.Connected)
            {
                Console.Error.WriteLine("The kernel dropped the virtual G29; stopping.");
                break;
            }
            status.Tick(g);
            while (Ipc.Commands.TryDequeue(out var line)) WheelTest.ApplySetting(o, line); // strength / reverse from the app
        }
        // Stop handling force feedback before the wheel is released (the usings dispose the
        // wheel first, then the virtual G29); EvdevWheel also ignores commands once disposed.
        ffb.StopHandling();
        Console.WriteLine("Stopping: releasing the wheel and removing the virtual G29.");
        return 0;
    }

    /// <summary>No root needed: the udev rule lets the user open the MOZA, force feedback included.</summary>
    public static int Test(Options o)
    {
        using var w = EvdevWheel.Open(o.Device, TimeSpan.FromSeconds(15), grab: false);
        Console.WriteLine($"Physical wheel: {w.Name} ({w.Path}), force feedback: {Ffb(w)}");
        var ffb = new Program.FfbHandler(o, w.Apply);
        return Program.RunTest(o, ffb, w.Name, w.HasForceFeedback, () => w.Read(8));
    }

    public const string UdevRulePath = "/etc/udev/rules.d/70-moza-g29-bridge.rules";
    public const string ModulesLoadPath = "/etc/modules-load.d/vhci-hcd.conf";

    /// <summary>
    /// One-time setup, so nobody has to type the README's commands: installs the udev rule (the
    /// logged-in user can then read the MOZA without sudo), and loads vhci-hcd now and at every boot.
    /// </summary>
    public static int Setup()
    {
        RequireRoot("setup");
        Directory.CreateDirectory(Path.GetDirectoryName(UdevRulePath)!);
        using (var rule = typeof(PlatformCommands).Assembly.GetManifestResourceStream("70-moza-g29-bridge.rules")
            ?? throw new InvalidOperationException("The udev rule is missing from this build."))
        using (var file = File.Create(UdevRulePath))
            rule.CopyTo(file);
        Console.WriteLine($"Installed {UdevRulePath}.");
        Run("udevadm", "control --reload");
        Run("udevadm", "trigger");
        Console.WriteLine("If the wheel was plugged in, unplug it and plug it back in.");

        Directory.CreateDirectory(Path.GetDirectoryName(ModulesLoadPath)!);
        File.WriteAllText(ModulesLoadPath, "vhci-hcd\n");
        Console.WriteLine($"Wrote {ModulesLoadPath}, so vhci-hcd loads at every boot.");
        if (!VirtualG29.VhciAvailable && !Run("modprobe", "vhci-hcd"))
            Console.Error.WriteLine("Couldn't load vhci-hcd. On Ubuntu it's in the linux-modules-extra package; " +
                "install it with: sudo apt install linux-modules-extra-$(uname -r)");
        var ok = VirtualG29.VhciAvailable;
        Console.WriteLine(ok ? "vhci-hcd is loaded. Setup done." : "Setup incomplete: vhci-hcd isn't loaded.");
        return ok ? 0 : 1;

        static bool Run(string file, string args)
        {
            try
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args) { UseShellExecute = false })!;
                p.WaitForExit(30_000);
                if (p.HasExited && p.ExitCode == 0) return true;
                Console.Error.WriteLine($"'{file} {args}' failed{(p.HasExited ? $" (exit code {p.ExitCode})" : " (timed out)")}.");
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                Console.Error.WriteLine($"Couldn't run {file}: {e.Message}");
            }
            return false;
        }
    }

    public static int Cleanup()
    {
        RequireRoot("cleanup");
        if (!VirtualG29.VhciAvailable) { Console.WriteLine("vhci_hcd isn't loaded, so there is nothing to remove."); return 0; }
        Console.WriteLine($"Removed {VirtualG29.DetachStale()} virtual G29(s). Done.");
        return 0;
    }

    /// <summary>
    /// End-to-end check of the Linux virtual G29 with no wheel: the kernel must see a G29, bind
    /// its Logitech driver, show our input, and turn a force-feedback effect into a G29 report.
    /// </summary>
    public static int DeviceTest(Options o)
    {
        RequireRoot("devicetest");
        var failures = 0;
        void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) failures++; }

        var reports = new BlockingCollection<byte[]>();
        using var vg = CreateVirtualG29(r => reports.Add(r));
        var (hid, driver) = VirtualG29.WaitForKernel(TimeSpan.FromSeconds(1));
        Check(driver == "logitech", $"Linux's Logitech wheel driver bound to it (driver: {driver ?? "none"})");
        var ev = hid == null ? null : EventNodes(hid).FirstOrDefault();
        Check(ev != null, $"it has a joystick event device ({ev ?? "none"})");
        if (ev == null) return Done(failures);

        var fd = open(ev, O_RDWR | O_NONBLOCK | O_CLOEXEC);
        Check(fd >= 0, $"{ev} opens");
        if (fd < 0) return Done(failures);
        try
        {
            var id = GetId(fd);
            Check(id.Vendor == VirtualG29.VendorId && id.Product == VirtualG29.ProductId && id.Bustype == 3,
                $"it reports itself as {GetName(fd)} {id.Vendor:X4}:{id.Product:X4} version {id.Version:X4} on USB");
            var ffBits = GetBits(fd, EV_FF, FF_MAX);
            Check(TestBit(ffBits, FF_CONSTANT) && TestBit(ffBits, FF_AUTOCENTER), "it offers constant force and autocentre to games");

            // Input: steer full right and press button 0; the kernel must report both.
            Drain(fd);
            vg.SubmitState(new G29State { Steer = 1f, Buttons = 1 });
            var absX = GetAbs(fd, ABS_X);
            var sawX = WaitForEvent(fd, e => e.Type == EV_ABS && e.Code == ABS_X && absX is { } a && e.Value == a.Maximum, 2000);
            Check(sawX, $"steering input reaches the joystick (ABS_X at its maximum {absX?.Maximum})");
            vg.SubmitState(new G29State());

            // Force feedback: a constant force through evdev must come back as a G29 report.
            while (reports.TryTake(out _)) { }
            var e = EvdevWheel.Effect(new FfbCommand { Kind = FfbKind.ConstantForce, Force = 5000 }, -1);
            var uploaded = ioctl(fd, EVIOCSFF, &e) >= 0;
            Check(uploaded, $"a constant-force effect uploads{(uploaded ? "" : ": " + Error(Marshal.GetLastPInvokeError()))}");
            if (uploaded)
            {
                WriteEvent(fd, EV_FF, (ushort)e.Id, 1);
                var cmd = Take(reports, c => c.Kind == FfbKind.ConstantForce && c.Force != 0, 2000);
                Check(cmd != null, $"playing it sends the virtual G29 a force report ({cmd})");
                if (cmd != null) Console.WriteLine($"     a positive evdev level (direction 0x4000) arrives as force {cmd.Force:+0;-0}");
                WriteEvent(fd, EV_FF, (ushort)e.Id, 0);
                var stop = Take(reports, c => c.Kind == FfbKind.Stop || (c.Kind == FfbKind.ConstantForce && c.Force == 0), 2000);
                Check(stop != null, "stopping it sends a stop/zero-force report");
                ioctl(fd, EVIOCRMFF, (void*)(nint)e.Id);
            }
        }
        finally { close(fd); }
        return Done(failures);

        static int Done(int failures)
        {
            Console.WriteLine(failures == 0 ? "\nVIRTUAL G29 WORKS" : $"\n{failures} CHECK(S) FAILED");
            return failures == 0 ? 0 : 1;
        }
    }

    static FfbCommand? Take(BlockingCollection<byte[]> reports, Func<FfbCommand, bool> match, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (!reports.TryTake(out var raw, deadline - DateTime.UtcNow is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero)) break;
            var c = LogitechFfb.Parse(raw);
            if (match(c)) return c;
        }
        return null;
    }

    static void Drain(int fd)
    {
        InputEvent e;
        while (read(fd, &e, sizeof(InputEvent)) > 0) { }
    }

    static bool WaitForEvent(int fd, Func<InputEvent, bool> match, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        InputEvent e;
        while (DateTime.UtcNow < deadline)
        {
            if (!WaitReadable(fd, 50)) continue;
            while (read(fd, &e, sizeof(InputEvent)) > 0)
                if (match(e)) return true;
        }
        return false;
    }
}
