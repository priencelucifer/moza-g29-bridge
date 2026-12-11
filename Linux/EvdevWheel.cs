using System.Runtime.InteropServices;
using static MozaG29Bridge.Native;

namespace MozaG29Bridge;

/// <summary>An evdev force-feedback effect: just the id the kernel gave it.</summary>
sealed class EvdevEffect { public short Id = -1; public ushort Type; }

/// <summary>
/// The physical MOZA base on Linux through evdev (/dev/input/event*): reads axes and buttons and
/// plays force-feedback effects through the kernel's FF interface. The kernel's
/// hid-universal-pidff driver (Linux 6.15+) gives MOZA bases force feedback; on older kernels the
/// wheel may show up without it (input still works).
/// </summary>
sealed unsafe class EvdevWheel : IDisposable, IFfbDevice<EvdevEffect>
{
    public const ushort MozaVendorId = 0x346E;

    readonly int _fd;
    readonly object _lock = new();
    readonly FfbSlots<EvdevEffect> _ffb;
    readonly Dictionary<ushort, AbsInfo> _abs = new();
    readonly WheelState _state = new();
    readonly ushort[] _buttonCodes;
    readonly HashSet<ushort> _ffTypes = new();
    bool _lost, _disposed;
    int _hatX, _hatY;

    public string Name { get; }
    public string Path { get; }
    public bool HasForceFeedback { get; }
    public int MaxEffects { get; }
    public IReadOnlyCollection<ushort> ForceFeedbackTypes => _ffTypes;

    public record Info(string Path, string Name, ushort Product, bool HasAbs, bool HasFfb);

    /// <summary>Every /dev/input/event* node of a MOZA device that this user can open.</summary>
    public static List<Info> FindAll(out List<string> denied)
    {
        var found = new List<Info>();
        denied = new List<string>();
        if (!Directory.Exists("/dev/input")) return found; // no input devices at all (containers, some VMs)
        foreach (var path in Directory.GetFiles("/dev/input", "event*").OrderBy(p => int.TryParse(p[16..], out var n) ? n : 0))
        {
            var fd = open(path, O_RDONLY | O_NONBLOCK | O_CLOEXEC);
            if (fd < 0)
            {
                if (Marshal.GetLastPInvokeError() == EACCES) denied.Add(path);
                continue;
            }
            try
            {
                var id = GetId(fd);
                if (id.Vendor != MozaVendorId) continue;
                var ev = GetBits(fd, 0, 0x1f);
                found.Add(new Info(path, GetName(fd), id.Product, TestBit(ev, EV_ABS), TestBit(ev, EV_FF)));
            }
            finally { close(fd); }
        }
        return found;
    }

    /// <summary>Opens the first MOZA device with axes (the wheel base), waiting up to <paramref name="wait"/>.</summary>
    public static EvdevWheel Open(string? nameFilter, TimeSpan wait, bool grab)
    {
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            var all = FindAll(out var denied);
            var inst = all.FirstOrDefault(d => d.HasAbs && (nameFilter == null || d.Name.Contains(nameFilter, StringComparison.OrdinalIgnoreCase)));
            if (inst != null) return new EvdevWheel(inst, grab);
            if (DateTime.UtcNow >= deadline)
            {
                var hint = denied.Count > 0
                    ? $" {denied.Count} input device(s) could not be opened ({string.Join(", ", denied)}): install the udev rule from Linux/udev (see docs/DEVELOPING.md), or run with sudo."
                    : "";
                throw new InvalidOperationException(
                    "No MOZA wheel base found (USB vendor 346E). Plug in the R3, power it on, and check 'lsusb' lists 346e." + hint);
            }
            Thread.Sleep(500);
        }
    }

    EvdevWheel(Info inst, bool grab)
    {
        Path = inst.Path;
        Name = inst.Name;
        _ffb = new FfbSlots<EvdevEffect>(this);
        _fd = open(Path, O_RDWR | O_NONBLOCK | O_CLOEXEC);
        if (_fd < 0)
        {
            // Read-only still gives input (no force feedback).
            var err = Marshal.GetLastPInvokeError();
            _fd = open(Path, O_RDONLY | O_NONBLOCK | O_CLOEXEC);
            if (_fd < 0) throw new InvalidOperationException($"Can't open {Path}: {Error(err)}");
            Console.Error.WriteLine($"{Path} opened read-only ({Error(err)}): no force feedback. Install the udev rule or run with sudo.");
        }
        else
        {
            var ev = GetBits(_fd, 0, 0x1f);
            var ff = GetBits(_fd, EV_FF, FF_MAX);
            foreach (var t in new[] { FF_CONSTANT, FF_SPRING, FF_DAMPER, FF_GAIN, FF_AUTOCENTER })
                if (TestBit(ff, t)) _ffTypes.Add(t);
            int n;
            MaxEffects = ioctl(_fd, EVIOCGEFFECTS, &n) < 0 ? 0 : n;
            HasForceFeedback = TestBit(ev, EV_FF) && _ffTypes.Contains(FF_CONSTANT) && MaxEffects > 0;
            if (HasForceFeedback)
            {
                // Full gain, and the driver's own centring spring off: the game's spring replaces it.
                if (_ffTypes.Contains(FF_GAIN)) WriteEvent(_fd, EV_FF, FF_GAIN, 0xFFFF);
                if (_ffTypes.Contains(FF_AUTOCENTER)) WriteEvent(_fd, EV_FF, FF_AUTOCENTER, 0);
            }
        }

        var absBits = GetBits(_fd, EV_ABS, ABS_MAX);
        for (ushort c = 0; c <= ABS_MAX; c++)
            if (TestBit(absBits, c) && GetAbs(_fd, c) is { } a) _abs[c] = a;
        // Buttons in kernel order: joystick/gamepad codes first, then the extra "trigger happy" ones.
        var keys = GetBits(_fd, EV_KEY, KEY_MAX);
        _buttonCodes = Enumerable.Range(BTN_JOYSTICK, BTN_DIGI - BTN_JOYSTICK)
            .Concat(Enumerable.Range(BTN_TRIGGER_HAPPY, 40))
            .Concat(Enumerable.Range(0, BTN_JOYSTICK)) // keyboard-range codes some descriptors use
            .Where(c => TestBit(keys, c)).Select(c => (ushort)c).ToArray();
        foreach (var (code, info) in _abs) SetAbs(code, info.Value);

        if (grab)
        {
            var one = 1;
            if (ioctl(_fd, EVIOCGRAB, &one) < 0)
                Console.Error.WriteLine($"Couldn't take {Path} for exclusive use ({Error(Marshal.GetLastPInvokeError())}); other programs will also see the MOZA.");
        }
    }

    public IReadOnlyDictionary<ushort, AbsInfo> Axes => _abs;
    public int ButtonCount => _buttonCodes.Length;

    static int Scale(int v, AbsInfo a) =>
        a.Maximum <= a.Minimum ? 0 : (int)Math.Clamp(((long)v - a.Minimum) * 65535 / ((long)a.Maximum - a.Minimum), 0, 65535);

    void SetAbs(ushort code, int value)
    {
        if (code is ABS_HAT0X) { _hatX = value; UpdatePov(); return; }
        if (code is ABS_HAT0Y) { _hatY = value; UpdatePov(); return; }
        if (!_abs.TryGetValue(code, out var a)) return;
        var v = Scale(value, a);
        switch (code)
        {
            case ABS_X: _state.X = v; break;
            case ABS_Y: _state.Y = v; break;
            case ABS_Z: _state.Z = v; break;
            case ABS_RX: _state.RotationX = v; break;
            case ABS_RY: _state.RotationY = v; break;
            case ABS_RZ: _state.RotationZ = v; break;
            case ABS_THROTTLE: _state.Sliders[0] = v; break; // HID Slider
            case ABS_RUDDER: _state.Sliders[1] = v; break;   // HID Dial
            case ABS_WHEEL: _state.Wheel = v; break;
            case ABS_GAS: _state.Gas = v; break;
            case ABS_BRAKE: _state.BrakePedal = v; break;
        }
    }

    void UpdatePov() => _state.Pov = (_hatX, Math.Sign(_hatY)) switch
    {
        (0, -1) => 0, (> 0, -1) => 4500, (> 0, 0) => 9000, (> 0, 1) => 13500,
        (0, 1) => 18000, (< 0, 1) => 22500, (< 0, 0) => 27000, (< 0, -1) => 31500,
        _ => -1,
    };

    /// <summary>Waits for input (or the timeout), applies it, and returns the current state; null while the wheel is unplugged.</summary>
    public WheelState? Read(int timeoutMs)
    {
        if (_lost) { Thread.Sleep(timeoutMs); return null; }
        if (!WaitReadable(_fd, timeoutMs)) return Snapshot();
        var events = stackalloc InputEvent[64];
        while (true)
        {
            var n = read(_fd, events, sizeof(InputEvent) * 64);
            if (n < 0)
            {
                var err = Marshal.GetLastPInvokeError();
                if (err == EAGAIN || err == EINTR) break;
                if (err == ENODEV)
                {
                    Console.Error.WriteLine("Wheel unplugged. Restart the bridge after plugging it back in.");
                    lock (_lock) { _lost = true; _ffb.Clear(); }
                    return null;
                }
                throw new IOException($"reading {Path} failed: {Error(err)}");
            }
            if (n == 0) break;
            for (var i = 0; i < n / sizeof(InputEvent); i++)
            {
                var e = events[i];
                if (e.Type == EV_ABS) SetAbs(e.Code, e.Value);
                else if (e.Type == EV_KEY)
                {
                    var idx = Array.IndexOf(_buttonCodes, e.Code);
                    if (idx >= 0 && idx < _state.Buttons.Length) _state.Buttons[idx] = e.Value != 0;
                }
            }
        }
        return Snapshot();
    }

    WheelState Snapshot()
    {
        var w = new WheelState
        {
            X = _state.X, Y = _state.Y, Z = _state.Z, RotationX = _state.RotationX, RotationY = _state.RotationY,
            RotationZ = _state.RotationZ, Wheel = _state.Wheel, Gas = _state.Gas, BrakePedal = _state.BrakePedal, Pov = _state.Pov,
        };
        _state.Sliders.CopyTo(w.Sliders, 0);
        _state.Buttons.CopyTo(w.Buttons, 0);
        return w;
    }

    // ---- force feedback --------------------------------------------------------------------------

    public void Apply(FfbCommand c)
    {
        if (!HasForceFeedback) return;
        lock (_lock)
        {
            if (_lost || _disposed) return;
            try { _ffb.Apply(c); }
            catch (IOException e)
            {
                Console.Error.WriteLine($"Force feedback '{c.Kind}' failed: {e.Message}");
                _ffb.Clear();
            }
        }
    }

    // DirectInput units (-10000..10000) -> evdev (-32767..32767).
    static short S16(int v) => (short)Math.Clamp((long)v * 32767 / 10000, -32767, 32767);

    /// <summary>The evdev effect for a command, with the steering axis as the only axis.</summary>
    internal static FfEffect Effect(FfbCommand c, short id)
    {
        var e = new FfEffect
        {
            Id = id,
            // 0x4000 is the "left/right" direction: positive levels push along +X, which is how
            // hid-lg4ff and Wine map a one-axis wheel. If the wheel pulls the wrong way, --invert-ffb.
            Direction = 0x4000,
            ReplayLength = 0, // infinite: the game stops it
        };
        switch (c.Kind)
        {
            case FfbKind.ConstantForce:
                e.Type = FF_CONSTANT;
                e.ConstantLevel = S16(c.Force);
                break;
            default:
            {
                var cond = MozaWheelCondition(c);
                e.Type = c.Kind == FfbKind.Damper ? FF_DAMPER : FF_SPRING;
                e.Condition0 = cond;
                e.Condition1 = cond;
                break;
            }
        }
        return e;
    }

    // Same numbers as the Windows build's DirectInput condition, in evdev units.
    internal static FfCondition MozaWheelCondition(FfbCommand c)
    {
        var offset = (c.DeadbandLow + c.DeadbandHigh) / 2;
        var deadband = Math.Clamp((c.DeadbandHigh - c.DeadbandLow) / 2, 0, 10000);
        return new FfCondition
        {
            LeftCoeff = S16(c.CoeffLeft),
            RightCoeff = S16(c.CoeffRight),
            LeftSaturation = 0xFFFF,
            RightSaturation = 0xFFFF,
            Deadband = (ushort)Math.Clamp((long)deadband * 65535 / 10000, 0, 65535),
            Center = S16(offset),
        };
    }

    void Upload(ref FfEffect e)
    {
        fixed (FfEffect* p = &e)
            if (ioctl(_fd, EVIOCSFF, p) < 0)
                throw new IOException($"uploading effect type 0x{e.Type:X2}: {Error(Marshal.GetLastPInvokeError())}");
    }

    // IFfbDevice<EvdevEffect>: called with _lock held.
    EvdevEffect IFfbDevice<EvdevEffect>.Create(FfbCommand c)
    {
        var e = Effect(c, -1);
        if (!_ffTypes.Contains(e.Type)) return new EvdevEffect { Type = e.Type }; // unsupported: a no-op effect
        Upload(ref e);
        return new EvdevEffect { Id = e.Id, Type = e.Type };
    }

    void IFfbDevice<EvdevEffect>.Update(EvdevEffect fx, FfbCommand c)
    {
        if (fx.Id < 0) return;
        var e = Effect(c, fx.Id);
        Upload(ref e); // re-uploading an existing id updates it in place, playing or not
    }

    void IFfbDevice<EvdevEffect>.Start(EvdevEffect fx) { if (fx.Id >= 0) WriteEvent(_fd, EV_FF, (ushort)fx.Id, 1); }
    void IFfbDevice<EvdevEffect>.Stop(EvdevEffect fx) { if (fx.Id >= 0) WriteEvent(_fd, EV_FF, (ushort)fx.Id, 0); }

    void IFfbDevice<EvdevEffect>.Release(EvdevEffect fx)
    {
        if (fx.Id < 0 || _lost) return;
        ioctl(_fd, EVIOCRMFF, (void*)(nint)fx.Id); // the id is passed by value; errors mean it's already gone
        fx.Id = -1;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            // Leave the wheel limp, not holding the last force: removing an effect stops it.
            _ffb.Clear();
            close(_fd); // also releases the grab
        }
    }
}
