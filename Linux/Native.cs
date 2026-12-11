using System.Runtime.InteropServices;

namespace MozaG29Bridge;

/// <summary>The few libc calls and evdev ioctls the Linux build needs (64-bit Linux: x86-64 and arm64).</summary>
static unsafe class Native
{
    public const int O_RDONLY = 0, O_RDWR = 2, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;
    public const int EACCES = 13, ENODEV = 19, EINTR = 4, EAGAIN = 11;
    const short POLLIN = 1;

    [DllImport("libc", SetLastError = true)] public static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)] public static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] public static extern nint read(int fd, void* buf, nint count);
    [DllImport("libc", SetLastError = true)] public static extern nint write(int fd, void* buf, nint count);
    [DllImport("libc", SetLastError = true)] public static extern int ioctl(int fd, ulong request, void* arg);
    [DllImport("libc", SetLastError = true)] public static extern int geteuid();
    [DllImport("libc", SetLastError = true)] static extern int poll(PollFd* fds, ulong nfds, int timeout);

    [StructLayout(LayoutKind.Sequential)] struct PollFd { public int Fd; public short Events, Revents; }

    /// <summary>True when fd has data within the timeout.</summary>
    public static bool WaitReadable(int fd, int timeoutMs)
    {
        var p = new PollFd { Fd = fd, Events = POLLIN };
        return poll(&p, 1, timeoutMs) > 0 && (p.Revents & POLLIN) != 0;
    }

    public static string Error(int errno) => Marshal.GetPInvokeErrorMessage(errno);

    // ---- ioctl numbers (asm-generic encoding, used by x86-64 and arm64) --------------------
    const uint IOC_WRITE = 1, IOC_READ = 2;
    static ulong Ioc(uint dir, uint nr, uint size) => (ulong)(dir << 30 | size << 16 | (uint)'E' << 8 | nr);

    public static ulong EVIOCGID => Ioc(IOC_READ, 0x02, 8);
    public static ulong EVIOCGNAME(int len) => Ioc(IOC_READ, 0x06, (uint)len);
    public static ulong EVIOCGKEY(int len) => Ioc(IOC_READ, 0x18, (uint)len);
    public static ulong EVIOCGBIT(int ev, int len) => Ioc(IOC_READ, 0x20 + (uint)ev, (uint)len);
    public static ulong EVIOCGABS(int abs) => Ioc(IOC_READ, 0x40 + (uint)abs, 24);
    public static ulong EVIOCSFF => Ioc(IOC_WRITE, 0x80, (uint)sizeof(FfEffect));
    public static ulong EVIOCRMFF => Ioc(IOC_WRITE, 0x81, 4);
    public static ulong EVIOCGEFFECTS => Ioc(IOC_READ, 0x84, 4);
    public static ulong EVIOCGRAB => Ioc(IOC_WRITE, 0x90, 4);

    // ---- input event codes --------------------------------------------------------------------
    public const ushort EV_SYN = 0, EV_KEY = 1, EV_ABS = 3, EV_FF = 0x15;
    public const ushort ABS_X = 0, ABS_Y = 1, ABS_Z = 2, ABS_RX = 3, ABS_RY = 4, ABS_RZ = 5,
        ABS_THROTTLE = 6, ABS_RUDDER = 7, ABS_WHEEL = 8, ABS_GAS = 9, ABS_BRAKE = 10, ABS_HAT0X = 0x10, ABS_HAT0Y = 0x11, ABS_MAX = 0x3f;
    public const ushort BTN_JOYSTICK = 0x120, BTN_DIGI = 0x140, BTN_TRIGGER_HAPPY = 0x2c0, KEY_MAX = 0x2ff;
    public const ushort FF_CONSTANT = 0x52, FF_SPRING = 0x53, FF_DAMPER = 0x55, FF_GAIN = 0x60, FF_AUTOCENTER = 0x61, FF_MAX = 0x7f;

    [StructLayout(LayoutKind.Sequential)]
    public struct InputEvent { public long Sec, Usec; public ushort Type, Code; public int Value; } // 24 bytes on 64-bit

    [StructLayout(LayoutKind.Sequential)]
    public struct InputId { public ushort Bustype, Vendor, Product, Version; }

    [StructLayout(LayoutKind.Sequential)]
    public struct AbsInfo { public int Value, Minimum, Maximum, Fuzz, Flat, Resolution; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FfCondition { public ushort RightSaturation, LeftSaturation; public short RightCoeff, LeftCoeff; public ushort Deadband; public short Center; }

    /// <summary>struct ff_effect as laid out on 64-bit Linux (48 bytes: the union is 8-byte aligned).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    public struct FfEffect
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(2)] public short Id;
        [FieldOffset(4)] public ushort Direction;
        [FieldOffset(6)] public ushort TriggerButton;
        [FieldOffset(8)] public ushort TriggerInterval;
        [FieldOffset(10)] public ushort ReplayLength;
        [FieldOffset(12)] public ushort ReplayDelay;
        [FieldOffset(16)] public short ConstantLevel;     // u.constant.level (envelope left at 0)
        [FieldOffset(16)] public FfCondition Condition0;  // u.condition[0]: the steering axis
        [FieldOffset(28)] public FfCondition Condition1;
    }

    public static bool TestBit(byte[] bits, int n) => n / 8 < bits.Length && (bits[n / 8] & (1 << (n % 8))) != 0;

    public static byte[] GetBits(int fd, int ev, int max)
    {
        var bits = new byte[max / 8 + 1];
        fixed (byte* p = bits) if (ioctl(fd, EVIOCGBIT(ev, bits.Length), p) < 0) Array.Clear(bits);
        return bits;
    }

    public static string GetName(int fd)
    {
        var buf = new byte[256];
        fixed (byte* p = buf)
        {
            var n = ioctl(fd, EVIOCGNAME(buf.Length), p);
            if (n <= 0) return "";
            return System.Text.Encoding.UTF8.GetString(buf, 0, Array.IndexOf(buf, (byte)0) is var z and >= 0 ? z : n);
        }
    }

    public static InputId GetId(int fd)
    {
        InputId id;
        return ioctl(fd, EVIOCGID, &id) < 0 ? default : id;
    }

    public static AbsInfo? GetAbs(int fd, int code)
    {
        AbsInfo a;
        return ioctl(fd, EVIOCGABS(code), &a) < 0 ? null : a;
    }

    public static void WriteEvent(int fd, ushort type, ushort code, int value)
    {
        var e = new InputEvent { Type = type, Code = code, Value = value };
        if (write(fd, &e, sizeof(InputEvent)) < 0)
            throw new IOException($"writing event {type}/{code} failed: {Error(Marshal.GetLastPInvokeError())}");
    }
}
