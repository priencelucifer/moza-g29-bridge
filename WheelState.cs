namespace MozaG29Bridge;

/// <summary>
/// The physical wheel's input in DirectInput terms, on both platforms: axes 0..65535,
/// buttons, and the d-pad in hundredths of a degree (-1 = centred). Windows fills it from
/// DirectInput, Linux from evdev (scaled with each axis's own min/max).
/// </summary>
sealed class WheelState
{
    public int X, Y, Z, RotationX, RotationY, RotationZ;
    public readonly int[] Sliders = new int[2];
#if LINUX
    // Linux only: axes the kernel reports as ABS_WHEEL / ABS_GAS / ABS_BRAKE (HID "simulation
    // controls" usages). DirectInput has no separate names for these.
    public int Wheel, Gas, BrakePedal;
#endif
    public readonly bool[] Buttons = new bool[128];
    public int Pov = -1;
}

enum G29Hat { None, North, NorthEast, East, SouthEast, South, SouthWest, West, NorthWest }

/// <summary>
/// What the virtual G29 reports. Steering 0..1 (0.5 centre); pedals 1.0 released, 0.0 floored
/// (Logitech convention); 25 buttons; d-pad. Each platform turns this into its own device state.
/// </summary>
sealed class G29State
{
    public float Steer = 0.5f, Throttle = 1f, Brake = 1f, Clutch = 1f;
    public uint Buttons;
    public G29Hat Hat = G29Hat.None;

    public G29State Clone() => (G29State)MemberwiseClone();
}
