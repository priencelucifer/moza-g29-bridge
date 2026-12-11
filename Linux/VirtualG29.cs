using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace MozaG29Bridge;

/// <summary>
/// The virtual Logitech G29 on Linux: a USB device emulated in this process and plugged into the
/// kernel's USB/IP virtual host controller (vhci_hcd), the Linux counterpart of HIDMaestro's
/// USB/IP backend on Windows. Because Linux sees a real USB device (046D:C24F, bcdDevice 0x8900),
/// the kernel's own hid-logitech / hid-lg4ff driver binds to it, exactly as for a real G29: games
/// and apps get a normal joystick (evdev, with force feedback) and a hidraw node, and every
/// force-feedback command arrives here as a classic Logitech output report.
/// </summary>
sealed class VirtualG29 : IDisposable
{
    public const ushort VendorId = 0x046D, ProductId = 0xC24F;
    public const ushort BcdDevice = 0x8900;  // the G29 revision GeForce NOW accepts (and hid-lg4ff reads as native G29 mode)
    public const uint DevId = 0x4D5A0029;    // our USB/IP device id ("MZ" bus, device 0x29): marks our vhci ports
    const string Vhci = "/sys/devices/platform/vhci_hcd.0";

    // Logitech G29 (PS3/PC mode, 046D:C24F) report descriptor, 123 bytes, from HIDMaestro's
    // built-in "logitech-g29" profile (MIT, lib/LICENSE-HIDMaestro.txt). Input report (12 bytes):
    // hat(4) + 25 buttons + pad, X 16-bit, Z/Rz/Y 8-bit pedals, 3 vendor bytes. Output report 16 bytes.
    public static readonly byte[] DefaultReportDescriptor = Convert.FromHexString(
        "05010904a1010939150025073500463b0165147504950181420509190129196500250145017501951981027501950381030501" +
        "093027ffff000047ffff000075109501810209320935093126ff0046ff007508950381020600ff0901950281020600ff0901" +
        "950181020600ff090226ff0046ff00951075089102c0");

    public HidDescriptor Report { get; }
    public string Product { get; }
    public string Manufacturer { get; }
    public byte[] DeviceDescriptor { get; }
    public byte[] ConfigDescriptor { get; }

    /// <summary>Raw output reports (force feedback, range, LEDs) as the host sent them, without a report id.</summary>
    public event Action<byte[]>? OutputReceived;

    readonly HidDescriptor.Field? _x, _z, _rz, _y, _hat;
    readonly List<HidDescriptor.Field> _buttons;
    readonly (int index, byte value)[] _inputDefaults;
    readonly Dictionary<int, byte[]> _reportDescriptors = new(); // by interface number; 0 is the wheel
    readonly Dictionary<int, byte[]> _hidClassDescriptors = new();
    readonly int _inEp, _outEp;                                  // the wheel interface's endpoint numbers
    readonly HashSet<int> _otherInEps = new();                   // other interfaces' IN endpoints: never answered

    // USB/IP connection state
    Stream? _stream;
    readonly object _writeLock = new();
    readonly object _inLock = new();
    readonly Queue<uint> _pendingIn = new(); // seqnums of interrupt-IN URBs waiting for a report
    readonly HashSet<uint> _parked = new();  // polls on endpoints that never report
    byte[] _report;
    bool _dirty = true;
    long _lastInTicks;                       // Environment.TickCount64 of the last input report sent
    Timer? _repeat;
    Thread? _reader;
    Socket? _kernelSide, _ourSide;
    int _port = -1;
    volatile bool _closing;

    public VirtualG29(byte[]? reportDescriptor = null, string product = "G29 Driving Force Racing Wheel", string manufacturer = "Logitech",
        byte[]? deviceDescriptor = null, byte[]? configDescriptor = null, Dictionary<int, byte[]>? otherReportDescriptors = null,
        (int index, byte value)[]? inputDefaults = null)
    {
        Report = new HidDescriptor(reportDescriptor ?? DefaultReportDescriptor);
        Product = product;
        Manufacturer = manufacturer;
        _inputDefaults = inputDefaults ?? [];
        _x = Report.Find(0x01, 0x30); _z = Report.Find(0x01, 0x32); _rz = Report.Find(0x01, 0x35);
        _y = Report.Find(0x01, 0x31); _hat = Report.Find(0x01, 0x39);
        _buttons = Report.Inputs.Where(f => f.UsagePage == 0x09).OrderBy(f => f.Usage).ToList();
        if (_x == null) throw new InvalidOperationException("The G29 report descriptor has no X axis.");

        DeviceDescriptor = deviceDescriptor ??
        [
            18, 1, 0x00, 0x02,         // USB 2.0
            0, 0, 0, 64,               // class from interface, 64-byte EP0
            VendorId & 0xFF, VendorId >> 8, ProductId & 0xFF, ProductId >> 8,
            BcdDevice & 0xFF, BcdDevice >> 8,
            1, 2, 0, 1,                // manufacturer, product, no serial, 1 configuration
        ];
        if (DeviceDescriptor.Length != 18 || BitConverter.ToUInt16(DeviceDescriptor, 8) != VendorId || BitConverter.ToUInt16(DeviceDescriptor, 10) != ProductId)
            throw new InvalidOperationException("The profile's device descriptor isn't an 18-byte 046D:C24F descriptor.");
        var rd = Report.Bytes.Length;
        ConfigDescriptor = configDescriptor ??
        [
            9, 2, 41, 0, 1, 1, 0, 0x80, 100,         // 1 interface, bus powered, 200 mA
            9, 4, 0, 0, 2, 3, 0, 0, 0,               // interface 0: HID, 2 endpoints
            9, 0x21, 0x11, 0x01, 0, 1, 0x22, (byte)rd, (byte)(rd >> 8), // HID 1.11, report descriptor length
            7, 5, 0x81, 3, 16, 0, 2,                 // EP1 IN interrupt, 16 bytes, 2 ms
            7, 5, 0x01, 3, 64, 0, 2,                 // EP1 OUT interrupt, 64 bytes, 2 ms
        ];

        // Walk the configuration: endpoints and HID descriptors per interface.
        _reportDescriptors[0] = Report.Bytes;
        foreach (var (iface, bytes) in otherReportDescriptors ?? new()) _reportDescriptors[iface] = bytes;
        int current = -1, inEp = -1, outEp = -1;
        for (var i = 0; i + 1 < ConfigDescriptor.Length && ConfigDescriptor[i] > 0; i += ConfigDescriptor[i])
        {
            var len = ConfigDescriptor[i];
            if (i + len > ConfigDescriptor.Length) throw new InvalidOperationException("The configuration descriptor is malformed.");
            switch (ConfigDescriptor[i + 1])
            {
                case 4: current = ConfigDescriptor[i + 2]; break;
                case 0x21: _hidClassDescriptors[current] = ConfigDescriptor[i..(i + len)]; break;
                case 5:
                    var addr = ConfigDescriptor[i + 2];
                    if (current == 0 && (addr & 0x80) != 0) inEp = addr & 0x0F;
                    else if (current == 0) outEp = addr & 0x0F;
                    else if ((addr & 0x80) != 0) _otherInEps.Add(addr & 0x0F);
                    break;
            }
        }
        if (inEp < 0) throw new InvalidOperationException("The configuration has no interrupt IN endpoint on interface 0.");
        _inEp = inEp;
        _outEp = outEp;
        if (BitConverter.ToUInt16(ConfigDescriptor, 2) != ConfigDescriptor.Length)
            throw new InvalidOperationException("The configuration descriptor's total length doesn't match its size.");
        foreach (var (iface, hid) in _hidClassDescriptors)
            if (hid.Length >= 9 && BitConverter.ToUInt16(hid, 7) != (_reportDescriptors.TryGetValue(iface, out var r) ? r.Length : -1))
                throw new InvalidOperationException($"Interface {iface}'s HID descriptor length doesn't match its report descriptor.");

        _report = BuildInputReport(new G29State());
    }

    /// <summary>
    /// Report descriptor and names for the device: profiles/logitech-g29-usbip.json (the file the
    /// Windows build uses) when it is there, otherwise the built-in G29 descriptor.
    /// </summary>
    public static VirtualG29 FromProfileOrDefault(out string source)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "profiles", "logitech-g29-usbip.json");
        if (File.Exists(path))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var hex = Str("descriptor");
            if (!string.IsNullOrWhiteSpace(hex))
            {
                // The USB/IP profile also describes the physical G29's USB layout (two interfaces,
                // endpoint sizes) and the idle values of its vendor bytes; use them as given.
                byte[]? dev = null, cfg = null;
                var others = new Dictionary<int, byte[]>();
                if (root.TryGetProperty("usbConfiguration", out var usb) && usb.ValueKind == JsonValueKind.Object)
                {
                    if (usb.TryGetProperty("deviceDescriptor", out var dd) && dd.GetString() is { } dh) dev = Convert.FromHexString(dh);
                    if (usb.TryGetProperty("configurationDescriptor", out var cd) && cd.GetString() is { } ch) cfg = Convert.FromHexString(ch);
                    if (usb.TryGetProperty("interfaces", out var ifs) && ifs.ValueKind == JsonValueKind.Array)
                        foreach (var itf in ifs.EnumerateArray())
                            if (itf.TryGetProperty("interfaceNumber", out var num) && num.GetInt32() != 0
                                && itf.TryGetProperty("altSettings", out var alts) && alts.ValueKind == JsonValueKind.Array)
                                foreach (var alt in alts.EnumerateArray())
                                    if (alt.TryGetProperty("reportDescriptor", out var rdesc) && rdesc.GetString() is { } rh)
                                        others[num.GetInt32()] = Convert.FromHexString(rh);
                }
                var defaults = new List<(int, byte)>();
                if (root.TryGetProperty("inputDefaults", out var defs) && defs.ValueKind == JsonValueKind.Array)
                    foreach (var e in defs.EnumerateArray())
                        defaults.Add((e.GetProperty("byte").GetInt32(), (byte)e.GetProperty("value").GetInt32()));
                source = path;
                return new VirtualG29(Convert.FromHexString(hex.Replace(" ", "")),
                    Str("productString") ?? "G29 Driving Force Racing Wheel", Str("manufacturerString") ?? "Logitech",
                    dev, cfg, others, defaults.ToArray());
            }
        }
        source = "built-in G29 descriptor";
        return new VirtualG29();
    }

    // ---- input reports -----------------------------------------------------------------------

    public byte[] BuildInputReport(G29State g)
    {
        var r = new byte[Report.InputReportBytes];
        foreach (var (index, value) in _inputDefaults)
            if (index < r.Length) r[index] = value;
        if (Report.ReportId != 0) r[0] = (byte)Report.ReportId;
        // Vendor bytes and anything else: leave at 0. Pedal axes follow the Logitech convention (max = released).
        if (_x != null) Report.PutScaled(r, _x, g.Steer);
        if (_z != null) Report.PutScaled(r, _z, g.Throttle);
        if (_rz != null) Report.PutScaled(r, _rz, g.Brake);
        if (_y != null) Report.PutScaled(r, _y, g.Clutch);
        if (_hat != null)
            Report.Put(r, _hat, g.Hat == G29Hat.None ? _hat.LogicalMax + 1 : _hat.LogicalMin + (int)g.Hat - 1);
        for (var i = 0; i < _buttons.Count; i++)
            Report.Put(r, _buttons[i], ((g.Buttons >> i) & 1) != 0 ? 1 : 0);
        return r;
    }

    /// <summary>
    /// How often an unchanged report is sent again to a waiting poll. The kernel can drop the first report
    /// (it may arrive while the Logitech driver is still starting), and until a report gets through the joystick
    /// reads 0 on every pedal, which on a G29 means fully pressed. Repeating it fixes that without waiting for the
    /// wheel to move. Infinite turns repeating off.
    /// </summary>
    public TimeSpan RepeatInterval { get; set; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Publishes a new state. The host gets it with its next interrupt-IN poll; unchanged states are not resent.</summary>
    public void SubmitState(G29State g)
    {
        var r = BuildInputReport(g);
        lock (_inLock)
        {
            if (r.AsSpan().SequenceEqual(_report) && !_dirty) return;
            _report = r;
            _dirty = true;
            if (_pendingIn.Count > 0) CompleteIn(_pendingIn.Dequeue());
        }
    }

    // Caller holds _inLock.
    void CompleteIn(uint seq)
    {
        _dirty = false;
        _lastInTicks = Environment.TickCount64;
        SendRetSubmit(seq, 0, _report);
    }

    // ---- USB/IP protocol (device side) ----------------------------------------------------------

    const uint CMD_SUBMIT = 1, CMD_UNLINK = 2, RET_SUBMIT = 3, RET_UNLINK = 4;
    const int EPIPE = -32, ECONNRESET = -104;

    /// <summary>Serves USB/IP requests from <paramref name="stream"/> on a background thread until it closes.</summary>
    public void Serve(Stream stream)
    {
        _stream = stream;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "usbip" };
        _reader.Start();
        _repeat = new Timer(_ => RepeatReport(), null, 20, 20);
    }

    void RepeatReport()
    {
        if (_closing || RepeatInterval == Timeout.InfiniteTimeSpan) return;
        lock (_inLock)
        {
            if (_pendingIn.Count > 0 && Environment.TickCount64 - _lastInTicks >= (long)RepeatInterval.TotalMilliseconds)
                try { CompleteIn(_pendingIn.Dequeue()); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
    }

    public bool Connected => _reader is { IsAlive: true };

    void ReadLoop()
    {
        var hdr = new byte[48];
        try
        {
            while (!_closing)
            {
                if (!ReadExactly(hdr)) break;
                var cmd = BinaryPrimitives.ReadUInt32BigEndian(hdr);
                var seq = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(4));
                var dirIn = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(12)) == 1;
                var ep = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(16));
                if (cmd == CMD_SUBMIT)
                {
                    var length = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(24));
                    var packets = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(32));
                    var setup = hdr.AsSpan(40, 8).ToArray();
                    var data = Array.Empty<byte>();
                    if (!dirIn && length > 0)
                    {
                        data = new byte[length];
                        if (!ReadExactly(data)) break;
                    }
                    if (packets > 0 && packets != -1) // isochronous: never used by a HID device; skip descriptors and fail it
                    {
                        if (!ReadExactly(new byte[16 * packets])) break;
                        SendRetSubmit(seq, EPIPE, []);
                        continue;
                    }
                    Submit(seq, ep, dirIn, length, setup, data);
                }
                else if (cmd == CMD_UNLINK)
                {
                    var victim = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(20));
                    bool removed;
                    lock (_inLock)
                    {
                        var before = _pendingIn.Count;
                        var keep = _pendingIn.Where(s => s != victim).ToList();
                        _pendingIn.Clear();
                        foreach (var s in keep) _pendingIn.Enqueue(s);
                        removed = keep.Count != before | _parked.Remove(victim);
                    }
                    var ret = new byte[48];
                    BinaryPrimitives.WriteUInt32BigEndian(ret, RET_UNLINK);
                    BinaryPrimitives.WriteUInt32BigEndian(ret.AsSpan(4), seq);
                    BinaryPrimitives.WriteInt32BigEndian(ret.AsSpan(20), removed ? ECONNRESET : 0);
                    Send(ret);
                }
                else
                {
                    throw new InvalidDataException($"unexpected USB/IP command {cmd:X}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException or InvalidDataException)
        {
            if (!_closing) Console.Error.WriteLine($"Virtual G29 connection ended: {ex.Message}");
        }
    }

    bool ReadExactly(byte[] buf)
    {
        try { _stream!.ReadExactly(buf); return true; }
        catch (EndOfStreamException) { return false; }
    }

    void Submit(uint seq, uint ep, bool dirIn, int length, byte[] setup, byte[] data)
    {
        switch (ep)
        {
            case 0:
                var (status, reply) = Control(setup, data);
                SendRetSubmit(seq, status, dirIn ? reply.AsSpan(0, Math.Min(reply.Length, length)).ToArray() : [], dirIn ? -1 : data.Length);
                break;
            case var e when e == _inEp && dirIn: // interrupt IN: answer now if there is news, otherwise when SubmitState has some
                lock (_inLock)
                {
                    if (_dirty) CompleteIn(seq);
                    else _pendingIn.Enqueue(seq);
                }
                break;
            case var e when e == _outEp && !dirIn: // interrupt OUT: an output report
                SendRetSubmit(seq, 0, [], data.Length);
                Output(data);
                break;
            case var e when dirIn && _otherInEps.Contains((int)e): // the G29's second interface: nothing to report
                lock (_inLock) _parked.Add(seq);
                break;
            default:
                SendRetSubmit(seq, EPIPE, []);
                break;
        }
    }

    (int status, byte[] reply) Control(byte[] s, byte[] data)
    {
        int type = s[0], req = s[1], value = s[2] | s[3] << 8, index = s[4] | s[5] << 8;
        switch ((type, req))
        {
            case (0x80, 6): // GET_DESCRIPTOR (device)
            case (0x81, 6): // GET_DESCRIPTOR (interface: HID class descriptors)
                return (value >> 8) switch
                {
                    1 => (0, DeviceDescriptor),
                    2 => (0, ConfigDescriptor),
                    3 => String(value & 0xFF),
                    0x21 => _hidClassDescriptors.TryGetValue(index, out var h) ? (0, h) : (EPIPE, []),
                    0x22 => _reportDescriptors.TryGetValue(index, out var r) ? (0, r) : (EPIPE, []),
                    _ => (EPIPE, []),
                };
            case (0x80, 0): case (0x81, 0): case (0x82, 0): return (0, [0, 0]); // GET_STATUS
            case (0x80, 8): return (0, [1]);                                     // GET_CONFIGURATION
            case (0x81, 10): return (0, [0]);                                    // GET_INTERFACE
            case (0x00, 9): case (0x01, 11): case (0x00, 1): case (0x02, 1): case (0x00, 3): case (0x02, 3):
                return (0, []);                                                  // SET_CONFIGURATION/INTERFACE, CLEAR/SET_FEATURE
            case (0x21, 0x0A): case (0x21, 0x0B): return (0, []);                // HID SET_IDLE, SET_PROTOCOL
            case (0xA1, 0x01):                                                   // HID GET_REPORT (input)
                lock (_inLock) return (0, _report);
            case (0x21, 0x09):                                                   // HID SET_REPORT
                if (value >> 8 == 2) Output(data);
                return (0, []);
            default:
                return (EPIPE, []);
        }
    }

    (int, byte[]) String(int index)
    {
        if (index == 0) return (0, [4, 3, 0x09, 0x04]); // English (US)
        var text = index switch { 1 => Manufacturer, 2 => Product, _ => null };
        if (text == null) return (EPIPE, []);
        var bytes = System.Text.Encoding.Unicode.GetBytes(text);
        return (0, [(byte)(bytes.Length + 2), 3, .. bytes]);
    }

    void Output(byte[] data)
    {
        if (Report.ReportId != 0 && data.Length > 0) data = data[1..];
        try { OutputReceived?.Invoke(data); }
        catch (Exception ex) { Console.Error.WriteLine($"Output report handler failed: {ex.Message}"); }
    }

    void SendRetSubmit(uint seq, int status, byte[] payload, int actualLength = -1)
    {
        var ret = new byte[48 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(ret, RET_SUBMIT);
        BinaryPrimitives.WriteUInt32BigEndian(ret.AsSpan(4), seq);
        BinaryPrimitives.WriteInt32BigEndian(ret.AsSpan(20), status);
        BinaryPrimitives.WriteInt32BigEndian(ret.AsSpan(24), actualLength >= 0 ? actualLength : payload.Length);
        payload.CopyTo(ret, 48);
        Send(ret);
    }

    void Send(byte[] buf)
    {
        lock (_writeLock)
        {
            try { _stream?.Write(buf); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                if (!_closing) Console.Error.WriteLine($"Virtual G29: sending to the kernel failed: {ex.Message}");
            }
        }
    }

    // ---- vhci_hcd --------------------------------------------------------------------------------

    public static bool VhciAvailable => File.Exists(Path.Combine(Vhci, "attach"));

    record VhciPort(string Hub, int Port, int Status, uint DevId);

    static IEnumerable<VhciPort> VhciPorts()
    {
        foreach (var file in Directory.GetFiles(Vhci, "status*").OrderBy(f => f, StringComparer.Ordinal))
            foreach (var line in File.ReadLines(file).Skip(1))
            {
                var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 5 || !int.TryParse(p[1], out var port)) continue;
                yield return new VhciPort(p[0], port, int.Parse(p[2]), Convert.ToUInt32(p[4], 16));
            }
    }

    /// <summary>Unplugs virtual G29s left on vhci_hcd by an earlier run. Returns how many.</summary>
    public static int DetachStale()
    {
        if (!VhciAvailable) return 0;
        var n = 0;
        foreach (var p in VhciPorts().Where(p => p.DevId == DevId && p.Status != 4))
        {
            try { File.WriteAllText(Path.Combine(Vhci, "detach"), p.Port.ToString()); n++; }
            catch (IOException) { /* already gone */ }
        }
        return n;
    }

    /// <summary>Plugs the device into vhci_hcd (needs root and the vhci-hcd module) and starts serving it.</summary>
    public void Attach()
    {
        if (!VhciAvailable)
            throw new InvalidOperationException("The kernel's USB/IP host driver isn't loaded. Load it with: sudo modprobe vhci-hcd "
                + "(on Ubuntu it is in the linux-modules-extra package for your kernel).");
        var free = VhciPorts().FirstOrDefault(p => p.Hub == "hs" && p.Status == 4)
            ?? throw new InvalidOperationException("No free USB/IP port. Run 'cleanup', or unplug other USB/IP devices (usbip port / usbip detach).");

        // A connected TCP pair on loopback: the kernel takes one end, we serve the other.
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        _kernelSide = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        _kernelSide.Connect(listener.LocalEndPoint!);
        _ourSide = listener.Accept();
        _ourSide.NoDelay = true;
        Serve(new NetworkStream(_ourSide, ownsSocket: false));

        var fd = (long)_kernelSide.SafeHandle.DangerousGetHandle();
        const int UsbSpeedFull = 2;
        try { File.WriteAllText(Path.Combine(Vhci, "attach"), $"{free.Port} {fd} {DevId} {UsbSpeedFull}"); }
        catch (UnauthorizedAccessException) { throw new InvalidOperationException("Creating the virtual G29 needs root: run with sudo."); }
        catch (IOException ex) { throw new InvalidOperationException($"vhci_hcd refused the virtual G29 on port {free.Port}: {ex.Message}"); }
        _port = free.Port;
        // The kernel holds its own reference to the socket now; keep ours open until Dispose anyway,
        // so nothing on the .NET side can shut it down early.
    }

    /// <summary>Waits until a hid driver has bound to the device; returns the sysfs hid device directory and driver name.</summary>
    public static (string? hidDevice, string? driver) WaitForKernel(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            foreach (var dir in Directory.Exists("/sys/bus/hid/devices") ? Directory.GetDirectories("/sys/bus/hid/devices") : [])
            {
                // Names look like 0003:046D:C24F.0007. Our device sits under vhci_hcd.
                var name = Path.GetFileName(dir);
                if (!name.StartsWith("0003:046D:C24F.", StringComparison.OrdinalIgnoreCase)) continue;
                var real = new DirectoryInfo(dir).ResolveLinkTarget(true)?.FullName ?? dir;
                if (!real.Contains("vhci_hcd")) continue;
                var drv = Path.Combine(dir, "driver");
                var driver = Directory.Exists(drv) ? Path.GetFileName(new DirectoryInfo(drv).ResolveLinkTarget(true)?.FullName) : null;
                if (driver != null || DateTime.UtcNow >= deadline) return (dir, driver);
            }
            if (DateTime.UtcNow >= deadline) return (null, null);
            Thread.Sleep(100);
        }
    }

    public void Dispose()
    {
        _closing = true;
        _repeat?.Dispose();
        if (_port >= 0)
        {
            try { File.WriteAllText(Path.Combine(Vhci, "detach"), _port.ToString()); } catch (IOException) { }
            _port = -1;
        }
        try { _ourSide?.Shutdown(SocketShutdown.Both); } catch (SocketException) { } catch (ObjectDisposedException) { }
        _ourSide?.Dispose();
        _kernelSide?.Dispose();
        _stream?.Dispose();
        _reader?.Join(2000);
    }
}
