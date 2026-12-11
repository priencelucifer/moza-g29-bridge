using SharpDX;
using SharpDX.DirectInput;

namespace MozaG29Bridge;

/// <summary>
/// The physical MOZA base through DirectInput: reads axes/buttons and plays
/// force-feedback effects. MOZA's own driver turns these into the wheel's
/// protocol, so nothing here is R3-specific beyond the vendor id.
/// </summary>
sealed class MozaWheel : IDisposable, IFfbDevice<Effect>
{
    const int MozaVendorId = 0x346E;

    readonly DirectInput _di;
    readonly Joystick _stick;
    readonly AutoResetEvent _changed = new(false);
    // Input is polled on the main loop, effects are driven from HIDMaestro's output thread.
    readonly object _lock = new();
    readonly int _actuator;
    readonly FfbSlots<Effect> _ffb;
    bool _lost;
    // Set under _lock by Dispose. GeForce NOW keeps sending force-feedback reports until the
    // virtual G29 is removed, which happens after this wheel is disposed, so Apply must ignore them.
    bool _disposed;

    public string Name { get; }
    public bool HasForceFeedback { get; }

    MozaWheel(DirectInput di, DeviceInstance inst, IntPtr hwnd)
    {
        _di = di;
        _ffb = new FfbSlots<Effect>(this);
        Name = inst.ProductName.Trim();
        _stick = new Joystick(di, inst.InstanceGuid);
        // Exclusive is required by DirectInput for force feedback.
        _stick.SetCooperativeLevel(hwnd, CooperativeLevel.Exclusive | CooperativeLevel.Background);
        try { _stick.Properties.AutoCenter = false; } catch (SharpDXException) { /* not every driver exposes it */ }
        foreach (var o in _stick.GetObjects(DeviceObjectTypeFlags.Axis))
            _stick.GetObjectPropertiesById(o.ObjectId).Range = new InputRange(0, 65535);

        var actuators = _stick.GetObjects()
            .Where(o => (o.ObjectId.Flags & DeviceObjectTypeFlags.ForceFeedbackActuator) != 0)
            .Select(o => o.Offset).ToArray();
        HasForceFeedback = actuators.Length > 0;
        _actuator = HasForceFeedback ? actuators[0] : 0; // first actuator is the steering axis

        _stick.SetNotification(_changed);
        _stick.Acquire();
    }

    public static List<DeviceInstance> FindAll(DirectInput di) =>
        di.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly)
          .Where(d => (BitConverter.ToInt32(d.ProductGuid.ToByteArray(), 0) & 0xFFFF) == MozaVendorId)
          .ToList();

    /// <summary>Opens the first attached MOZA game controller, waiting up to <paramref name="wait"/>.</summary>
    public static MozaWheel Open(IntPtr hwnd, string? nameFilter, TimeSpan wait)
    {
        var di = new DirectInput();
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            var inst = FindAll(di).FirstOrDefault(d =>
                nameFilter == null || d.ProductName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase));
            if (inst != null) return new MozaWheel(di, inst, hwnd);
            if (DateTime.UtcNow >= deadline)
            {
                di.Dispose();
                throw new InvalidOperationException(
                    "No MOZA wheel base found (USB vendor 346E). Plug in the R3, power it on, and check it shows in Pit House. "
                    + "Run 'probe' to list what DirectInput sees.");
            }
            Thread.Sleep(500);
        }
    }

    /// <summary>Waits for new input (or the timeout) and returns the current state, or null while the wheel is lost.</summary>
    public JoystickState? Read(int timeoutMs)
    {
        _changed.WaitOne(timeoutMs);
        lock (_lock)
        {
            try
            {
                if (_lost) Reacquire();
                _stick.Poll();
                return _stick.GetCurrentState();
            }
            catch (SharpDXException e) when (e.ResultCode == ResultCode.InputLost || e.ResultCode == ResultCode.NotAcquired)
            {
                if (!_lost) Console.Error.WriteLine("Wheel input lost (unplugged or taken by another app); retrying...");
                _lost = true;
                return null;
            }
        }
    }

    /// <summary>DirectInput state -> the platform-neutral state <see cref="Program.MapInput"/> reads.</summary>
    public static WheelState ToWheelState(JoystickState s)
    {
        var w = new WheelState
        {
            X = s.X, Y = s.Y, Z = s.Z,
            RotationX = s.RotationX, RotationY = s.RotationY, RotationZ = s.RotationZ,
            Pov = s.PointOfViewControllers[0],
        };
        w.Sliders[0] = s.Sliders[0];
        w.Sliders[1] = s.Sliders[1];
        Array.Copy(s.Buttons, w.Buttons, Math.Min(s.Buttons.Length, w.Buttons.Length));
        return w;
    }

    // Caller holds _lock. Effects do not survive a lost device, so drop them;
    // the next game report recreates whatever is needed.
    void Reacquire()
    {
        _stick.Acquire();
        _lost = false;
        _ffb.Clear();
        Console.Error.WriteLine("Wheel input reacquired.");
    }

    public void Apply(FfbCommand c)
    {
        if (!HasForceFeedback) return;
        lock (_lock)
        {
            if (_lost || _disposed) return;
            try { _ffb.Apply(c); }
            catch (SharpDXException e)
            {
                Console.Error.WriteLine($"Force feedback '{c.Kind}' failed: {e.ResultCode}");
                _ffb.Clear();
            }
        }
    }

    // IFfbDevice<Effect>: DirectInput side of FfbSlots. Called with _lock held.
    Effect IFfbDevice<Effect>.Create(FfbCommand c)
    {
        var guid = c.Kind switch
        {
            FfbKind.ConstantForce => EffectGuid.ConstantForce,
            FfbKind.Damper => EffectGuid.Damper,
            _ => EffectGuid.Spring,
        };
        return new Effect(_stick, guid, Params(c)); // creates and downloads, does not start
    }

    void IFfbDevice<Effect>.Update(Effect e, FfbCommand c) => e.SetParameters(Params(c), EffectParameterFlags.TypeSpecificParameters);
    void IFfbDevice<Effect>.Start(Effect e) => e.Start(1);
    void IFfbDevice<Effect>.Stop(Effect e) => e.Stop();
    void IFfbDevice<Effect>.Release(Effect e)
    {
        try { e.Dispose(); } catch (SharpDXException) { /* device already gone */ }
    }

    EffectParameters Params(FfbCommand c)
    {
        var p = new EffectParameters
        {
            Flags = EffectFlags.Cartesian | EffectFlags.ObjectOffsets,
            Duration = -1,            // INFINITE: the game stops it
            SamplePeriod = 0,
            Gain = 10000,
            TriggerButton = -1,       // DIEB_NOTRIGGER
            TriggerRepeatInterval = 0,
            StartDelay = 0,
            Parameters = c.Kind == FfbKind.ConstantForce
                ? new ConstantForce { Magnitude = c.Force }
                : new ConditionSet { Conditions = new[] { Condition(c) } },
        };
        p.SetAxes(new[] { _actuator }, new[] { 1 });
        return p;
    }

    internal static Condition Condition(FfbCommand c) => new()
    {
        Offset = (c.DeadbandLow + c.DeadbandHigh) / 2,
        DeadBand = Math.Clamp((c.DeadbandHigh - c.DeadbandLow) / 2, 0, 10000),
        NegativeCoefficient = c.CoeffLeft,
        PositiveCoefficient = c.CoeffRight,
        NegativeSaturation = 10000,
        PositiveSaturation = 10000,
    };

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            // Leave the wheel limp, not holding the last force.
            try { if (!_lost) _stick.SendForceFeedbackCommand(ForceFeedbackCommand.StopAll); } catch (SharpDXException) { }
            _ffb.Clear();
            try { _stick.Unacquire(); } catch (SharpDXException) { }
            _stick.Dispose();
            _di.Dispose();
            _changed.Dispose();
        }
    }
}
