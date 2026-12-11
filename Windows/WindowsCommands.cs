using System.Diagnostics;
using System.Security.Principal;
using System.Windows.Forms;
using HIDMaestro;
using SharpDX.DirectInput;

namespace MozaG29Bridge;

/// <summary>Windows: MOZA through DirectInput, virtual G29 through HIDMaestro's USB/IP backend.</summary>
static class PlatformCommands
{
    const string ProfileId = "logitech-g29-usbip";
    static readonly string[] AxisNames = ["X", "Y", "Z", "RX", "RY", "RZ", "S0", "S1"];

    public static int Probe(Options o)
    {
        using (var di = new DirectInput())
        {
            var found = MozaWheel.FindAll(di);
            Console.WriteLine(found.Count == 0 ? "No MOZA devices found." : "MOZA devices:");
            foreach (var d in found) Console.WriteLine($"  {d.ProductName.Trim()}  (force feedback driver: {(d.ForceFeedbackDriverGuid != Guid.Empty ? "yes" : "no")})");
            if (found.Count == 0)
            {
                Ipc.Send("nowheel", new Dictionary<string, object?> { ["denied"] = false });
                return 1;
            }
        }

        using var window = new Form();
        using var wheel = MozaWheel.Open(window.Handle, o.Device, TimeSpan.Zero);
        Ipc.Send("wheel", new Dictionary<string, object?> { ["name"] = wheel.Name, ["ffb"] = wheel.HasForceFeedback });
        Console.WriteLine($"Reading {wheel.Name}. Turn the wheel, press each pedal fully, then Ctrl+C.");
        Console.WriteLine("Raw values are 0..65535. Note which axis moves for each pedal and whether it is 0 or 65535 at rest.");
        var token = Program.Deadline(o);
        var last = DateTime.MinValue;
        while (!token.IsCancellationRequested)
        {
            var s = wheel.Read(50);
            if (s == null || DateTime.UtcNow - last < TimeSpan.FromMilliseconds(Ipc.Enabled ? 50 : 200)) continue;
            last = DateTime.UtcNow;
            if (Ipc.Enabled)
            {
                Ipc.SendAxes(MozaWheel.ToWheelState(s), AxisNames);
                continue;
            }
            var buttons = string.Join(",", s.Buttons.Select((b, i) => b ? i.ToString() : null).Where(x => x != null));
            Console.WriteLine($"X={s.X,5} Y={s.Y,5} Z={s.Z,5} RX={s.RotationX,5} RY={s.RotationY,5} RZ={s.RotationZ,5} S0={s.Sliders[0],5} S1={s.Sliders[1],5} POV={s.PointOfViewControllers[0],5} buttons=[{buttons}]");
        }
        return 0;
    }

    public static int Bridge(Options o)
    {
        if (!IsAdministrator()) throw new InvalidOperationException("bridge must run as Administrator (HIDMaestro creates a virtual USB device).");

        using var ctx = new HMContext();
        ctx.LoadDefaultProfiles();
        var profiles = Path.Combine(AppContext.BaseDirectory, "profiles");
        if (Directory.Exists(profiles)) ctx.LoadProfilesFromDirectory(profiles);
        if (o.InstallDriver)
        {
            Console.WriteLine("Installing/refreshing the HIDMaestro driver...");
            ctx.InstallDriver();
        }
        // The USB/IP profile matters: GeForce NOW only accepts the G29 at bcdDevice 0x8900.
        var profile = ctx.GetProfile(ProfileId)
            ?? throw new InvalidOperationException($"Profile '{ProfileId}' not found. Copy {ProfileId}.json into {profiles} (see docs/DEVELOPING.md).");

        PurgeStaleVirtualG29();
        Console.WriteLine($"Creating virtual wheel: {profile.Name}");
        using var target = ctx.CreateController(profile);
        ctx.FinalizeNames();

        // Open the MOZA only after the virtual device is up: creating it can re-enumerate USB.
        using var window = new Form();
        using var wheel = MozaWheel.Open(window.Handle, o.Device, TimeSpan.FromSeconds(15));
        Console.WriteLine($"Physical wheel: {wheel.Name}{(wheel.HasForceFeedback ? "" : " (no force-feedback actuator found!)")}");
        Console.WriteLine($"Axes: steer={o.Steer} throttle={o.Throttle} brake={o.Brake} clutch={o.Clutch}");

        var ffb = new Program.FfbHandler(o, wheel.Apply);
        target.OutputReceived += (_, packet) =>
        {
            // HIDMaestro's USB/IP backend puts byte 0 in ReportId even though the G29 has no report ids.
            var raw = packet.ReportId == 0
                ? packet.Data.ToArray()
                : new[] { packet.ReportId }.Concat(packet.Data.ToArray()).ToArray();
            ffb.Handle(raw);
        };

        var g = new G29State();
        var axes = new Dictionary<HMAxis, float>();
        var state = new HMGamepadState { Axes = axes, Hat = HMHat.None, Buttons = 0 };
        ToHM(g, axes, ref state);
        Console.WriteLine("Bridge running. Start GeForce NOW now. Ctrl+C removes the virtual wheel.");
        Ipc.Send("running", new Dictionary<string, object?> { ["wheel"] = wheel.Name, ["ffb"] = wheel.HasForceFeedback });

        var token = Program.Deadline(o);
        var status = new Program.StatusReporter(ffb);
        while (!token.IsCancellationRequested)
        {
            var s = wheel.Read(8); // ~ the wheel's report rate; on timeout we resubmit the last state
            if (s != null)
            {
                Program.MapInput(MozaWheel.ToWheelState(s), o, g);
                ToHM(g, axes, ref state);
            }
            target.SubmitState(in state);
            status.Tick(g);
            while (Ipc.Commands.TryDequeue(out var line)) WheelTest.ApplySetting(o, line); // strength / reverse from the app
        }
        // Stop handling force feedback before the wheel is released (the usings dispose the
        // wheel first, then the virtual G29); MozaWheel also ignores reports once disposed.
        ffb.StopHandling();
        Console.WriteLine("Stopping: releasing the wheel and removing the virtual G29.");
        return 0;
    }

    public static int Test(Options o)
    {
        using var window = new Form();
        using var wheel = MozaWheel.Open(window.Handle, o.Device, TimeSpan.FromSeconds(15));
        var ffb = new Program.FfbHandler(o, wheel.Apply);
        return Program.RunTest(o, ffb, wheel.Name, wheel.HasForceFeedback,
            () => wheel.Read(8) is { } s ? MozaWheel.ToWheelState(s) : null);
    }

    /// <summary>Shared G29 state -> HIDMaestro state (same axes the G29 profile uses: X steer, Z throttle, Rz brake, Y clutch).</summary>
    internal static void ToHM(G29State g, Dictionary<HMAxis, float> axes, ref HMGamepadState state)
    {
        axes[HMAxis.X] = g.Steer;
        axes[HMAxis.Z] = g.Throttle;
        axes[HMAxis.Rz] = g.Brake;
        axes[HMAxis.Y] = g.Clutch;
        state.Buttons = (HMButton)g.Buttons;
        state.Hat = g.Hat switch
        {
            G29Hat.North => HMHat.North, G29Hat.NorthEast => HMHat.NorthEast, G29Hat.East => HMHat.East,
            G29Hat.SouthEast => HMHat.SouthEast, G29Hat.South => HMHat.South, G29Hat.SouthWest => HMHat.SouthWest,
            G29Hat.West => HMHat.West, G29Hat.NorthWest => HMHat.NorthWest,
            _ => HMHat.None,
        };
    }

    public static int Cleanup()
    {
        if (!IsAdministrator()) throw new InvalidOperationException("cleanup must run as Administrator.");
        HMContext.RemoveAllVirtualControllers();
        PurgeStaleVirtualG29();
        Console.WriteLine("Done.");
        return 0;
    }

    // A leftover virtual G29 from a crashed run makes GeForce NOW ignore the new one.
    // shortcut: removes every 046D:C24F device, a real Logitech G29 included; fine while none is plugged in.
    static void PurgeStaleVirtualG29()
    {
        const string script =
            "Get-PnpDevice | Where-Object { $_.InstanceId -match 'VID_046D&PID_C24F' } | " +
            "ForEach-Object { pnputil /remove-device $_.InstanceId | Out-Null }";
        using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        if (!p.WaitForExit(30_000))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            Console.Error.WriteLine("Removing stale virtual G29 devices timed out; continuing.");
        }
    }

    static bool IsAdministrator() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}
