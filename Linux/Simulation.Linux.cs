using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using static MozaG29Bridge.Native;

namespace MozaG29Bridge;

/// <summary>Linux part of 'simulate': the virtual G29's descriptors and reports, its USB/IP protocol against a fake kernel, and the evdev effect layout.</summary>
static partial class Simulation
{
    static unsafe void LinuxDeviceChecks()
    {
        var vg = new VirtualG29();
        var d = vg.Report;
        Check(d.InputReportBytes == 12 && d.ReportId == 0, $"G29 input report: {d.InputReportBytes} bytes, no report id");
        Check(d.OutputReportBytes >= 7, $"G29 output report: {d.OutputReportBytes} bytes (Linux's lg4ff driver needs at least 7)");
        var x = d.Find(1, 0x30);
        Check(x is { BitOffset: 32, BitSize: 16, LogicalMax: 65535 } && d.Find(1, 0x32) != null && d.Find(1, 0x35) != null && d.Find(1, 0x31) != null
              && d.Find(1, 0x39) is { BitSize: 4 } && d.Inputs.Count(f => f.UsagePage == 9) == 25,
            "descriptor fields: 16-bit X, Z/Rz/Y pedals, 4-bit hat, 25 buttons");

        var dev = vg.DeviceDescriptor;
        Check(dev.Length == 18 && BitConverter.ToUInt16(dev, 8) == 0x046D && BitConverter.ToUInt16(dev, 10) == 0xC24F && BitConverter.ToUInt16(dev, 12) == 0x8900,
            "USB device descriptor: 046D:C24F, bcdDevice 0x8900 (the revision GeForce NOW accepts)");
        var cfg = vg.ConfigDescriptor;
        Check(BitConverter.ToUInt16(cfg, 2) == cfg.Length && BitConverter.ToUInt16(cfg, 25) == d.Bytes.Length && cfg[14] == 3,
            $"configuration descriptor: {cfg.Length} bytes, one HID interface, report descriptor length {d.Bytes.Length}");

        var rest = vg.BuildInputReport(new G29State());
        Check(Convert.ToHexString(rest) == "080000000080FFFFFF000000",
            $"at rest: hat centred, no buttons, steering centre, pedals released ({Convert.ToHexString(rest)})");
        var busy = vg.BuildInputReport(new G29State { Steer = 1f, Throttle = 0f, Brake = 0.5f, Clutch = 1f, Buttons = 1u | 1u << 24, Hat = G29Hat.West });
        Check(Convert.ToHexString(busy) == "16000010FFFF0080FF000000",
            $"full right, throttle floored, brake half, buttons 0+24, d-pad west ({Convert.ToHexString(busy)})");

        UsbIpChecks();

        var profileVg = VirtualG29.FromProfileOrDefault(out var source);
        if (source != "built-in G29 descriptor")
        {
            var idle = profileVg.BuildInputReport(new G29State());
            Check(profileVg.DeviceDescriptor.AsSpan(8, 6).SequenceEqual(new byte[] { 0x6D, 0x04, 0x4F, 0xC2, 0x00, 0x89 }) && profileVg.ConfigDescriptor[4] >= 1,
                $"profiles/logitech-g29-usbip.json loads: 046D:C24F rev 8900, {profileVg.ConfigDescriptor[4]} interface(s), idle report {Convert.ToHexString(idle)}");
        }
        else Console.WriteLine("     (no profiles/logitech-g29-usbip.json: the built-in G29 layout is used)");

        Check(sizeof(FfEffect) == 48 && sizeof(InputEvent) == 24, "evdev structs have the 64-bit kernel layout (ff_effect 48, input_event 24 bytes)");
        var c = EvdevWheel.Effect(new FfbCommand { Kind = FfbKind.ConstantForce, Force = -10000 }, 3);
        Check(c.Type == FF_CONSTANT && c.Id == 3 && c.ConstantLevel == -32767 && c.Direction == 0x4000 && c.ReplayLength == 0,
            "constant force -> FF_CONSTANT, full scale, steering direction, infinite");
        var s = EvdevWheel.Effect(new FfbCommand { Kind = FfbKind.Spring, CoeffLeft = 10000, CoeffRight = 5000, DeadbandLow = -2000, DeadbandHigh = 4000 }, 1);
        Check(s.Type == FF_SPRING && s.Condition0.LeftCoeff == 32767 && s.Condition0.RightCoeff == 16383
              && s.Condition0.Center == 3276 && s.Condition0.Deadband == 19660 && s.Condition0.LeftSaturation == 0xFFFF,
            "spring -> FF_SPRING with the same coefficients, centre and deadband as the Windows build");
        Check(EvdevWheel.Effect(new FfbCommand { Kind = FfbKind.Damper, CoeffLeft = -8000 }, 1) is { Type: FF_DAMPER, Condition0.LeftCoeff: -26213 },
            "damper -> FF_DAMPER (negative coefficients kept)");

        var applied = 0;
        var h = new Program.FfbHandler(new Options(), _ => { applied++; throw new IOException("simulated driver error"); });
        h.Handle([0x11, 0x08, 0xC0, 0x80, 0, 0, 0]);
        h.Handle([0x11, 0x08, 0xC0, 0x80, 0, 0, 0]);
        h.StopHandling();
        h.Handle([0x11, 0x08, 0xC0, 0x80, 0, 0, 0]);
        Check(applied == 2, "a failing wheel doesn't stop the bridge, and nothing is applied after shutdown starts");
    }

    // ---- USB/IP: play the kernel's side against the virtual G29 over a loopback socket ----------

    static void UsbIpChecks()
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        using var host = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        host.Connect(listener.LocalEndPoint!);
        using var dev = listener.Accept();
        using var hs = new NetworkStream(host);
        host.ReceiveTimeout = 2000;

        var outputs = new List<byte[]>();
        var vg = new VirtualG29 { RepeatInterval = Timeout.InfiniteTimeSpan }; // repeats are checked on their own below
        vg.OutputReceived += r => { lock (outputs) outputs.Add(r); };
        vg.Serve(new NetworkStream(dev));
        uint seq = 0;

        (int status, byte[] data) Ctl(byte type, byte req, ushort value, ushort index, ushort length, byte[]? outData = null)
        {
            var dirIn = (type & 0x80) != 0;
            Send(hs, ++seq, 0, dirIn, outData?.Length ?? length, [type, req, (byte)value, (byte)(value >> 8), (byte)index, (byte)(index >> 8), (byte)length, (byte)(length >> 8)], outData);
            return Receive(hs, seq, dirIn);
        }

        try
        {
            var (st, data) = Ctl(0x80, 6, 0x0100, 0, 18);
            Check(st == 0 && data.AsSpan().SequenceEqual(vg.DeviceDescriptor), "kernel reads the device descriptor");
            (st, data) = Ctl(0x80, 6, 0x0200, 0, 9);
            var total = BitConverter.ToUInt16(data, 2);
            (st, data) = Ctl(0x80, 6, 0x0200, 0, total);
            Check(st == 0 && data.Length == total && total == vg.ConfigDescriptor.Length, "kernel reads the configuration (9-byte header, then all of it)");
            (st, data) = Ctl(0x80, 6, 0x0302, 0x0409, 255);
            Check(st == 0 && System.Text.Encoding.Unicode.GetString(data, 2, data.Length - 2) == vg.Product, $"product string reads \"{vg.Product}\"");
            Check(Ctl(0x00, 9, 1, 0, 0).status == 0 && Ctl(0x21, 0x0A, 0, 0, 0).status == 0, "SET_CONFIGURATION and HID SET_IDLE are accepted");
            (st, data) = Ctl(0x81, 6, 0x2200, 0, (ushort)(vg.Report.Bytes.Length + 64));
            Check(st == 0 && data.AsSpan().SequenceEqual(vg.Report.Bytes), "kernel reads the HID report descriptor");
            Check(Ctl(0x80, 6, 0x0F00, 0, 5).status == -32, "unsupported requests stall, as on real hardware");

            // Interrupt IN: the first poll gets the current report, the next waits for a change.
            Send(hs, ++seq, 1, true, 64, new byte[8], null);
            (st, data) = Receive(hs, seq, true);
            Check(st == 0 && data.Length == 12, "first input poll returns the 12-byte report");
            var waiting = ++seq;
            Send(hs, waiting, 1, true, 64, new byte[8], null);
            Thread.Sleep(100);
            Check(host.Available == 0, "the next poll waits while nothing changes");
            vg.SubmitState(new G29State { Steer = 1f });
            (st, data) = Receive(hs, waiting, true);
            Check(st == 0 && data[4] == 0xFF && data[5] == 0xFF, "a new state completes the waiting poll");

            // Unlink of a waiting poll (what the kernel does when the last reader closes the device).
            var victim = ++seq;
            Send(hs, victim, 1, true, 64, new byte[8], null);
            var unlink = new byte[48];
            BinaryPrimitives.WriteUInt32BigEndian(unlink, 2);
            BinaryPrimitives.WriteUInt32BigEndian(unlink.AsSpan(4), ++seq);
            BinaryPrimitives.WriteUInt32BigEndian(unlink.AsSpan(20), victim);
            hs.Write(unlink);
            var ret = new byte[48];
            hs.ReadExactly(ret);
            Check(BinaryPrimitives.ReadUInt32BigEndian(ret) == 4 && BinaryPrimitives.ReadUInt32BigEndian(ret.AsSpan(4)) == seq
                  && BinaryPrimitives.ReadInt32BigEndian(ret.AsSpan(20)) == -104, "unlinking a waiting poll answers ECONNRESET");
            vg.SubmitState(new G29State { Steer = 0f });
            Thread.Sleep(100);
            Check(host.Available == 0, "the unlinked poll is never completed afterwards");

            // Repeats: an unchanged report is sent again, so a report the kernel dropped can't leave the pedals "pressed".
            vg.RepeatInterval = TimeSpan.FromMilliseconds(50);
            var repeated = ++seq;
            Send(hs, repeated, 1, true, 64, new byte[8], null);
            (st, data) = Receive(hs, repeated, true);
            Check(st == 0 && data[4] == 0 && data[5] == 0 && data[6] == 0xFF, "a waiting poll gets the unchanged report again after the repeat interval");
            vg.RepeatInterval = Timeout.InfiniteTimeSpan;

            // Force feedback arrives on the interrupt OUT endpoint, or as SET_REPORT on EP0.
            Send(hs, ++seq, 1, false, 7, new byte[8], [0x11, 0x08, 0xC0, 0x80, 0, 0, 0]);
            (st, _) = Receive(hs, seq, false);
            Check(Ctl(0x21, 0x09, 0x0200, 0, 7, [0x13, 0, 0, 0, 0, 0, 0]).status == 0 && st == 0, "output reports on the OUT endpoint and by SET_REPORT are acknowledged");
            Thread.Sleep(50);
            lock (outputs)
                Check(outputs.Count == 2 && LogitechFfb.Parse(outputs[0]).Kind == FfbKind.ConstantForce && LogitechFfb.Parse(outputs[1]).Kind == FfbKind.Stop,
                    "both reach the force-feedback decoder (constant force, then stop)");
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            Check(false, $"USB/IP exchange failed: {ex.Message}");
        }
        finally
        {
            vg.Dispose();
        }
    }

    static void Send(Stream s, uint seq, uint ep, bool dirIn, int length, byte[] setup, byte[]? data)
    {
        var h = new byte[48 + (dirIn ? 0 : data?.Length ?? 0)];
        BinaryPrimitives.WriteUInt32BigEndian(h, 1);
        BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(4), seq);
        BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(8), VirtualG29.DevId);
        BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(12), dirIn ? 1u : 0u);
        BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(16), ep);
        BinaryPrimitives.WriteInt32BigEndian(h.AsSpan(24), length);
        BinaryPrimitives.WriteInt32BigEndian(h.AsSpan(32), -1); // not isochronous, as current kernels send it
        setup.CopyTo(h, 40);
        if (!dirIn) data?.CopyTo(h, 48);
        s.Write(h);
    }

    static (int status, byte[] data) Receive(Stream s, uint expectSeq, bool dirIn)
    {
        var h = new byte[48];
        s.ReadExactly(h);
        if (BinaryPrimitives.ReadUInt32BigEndian(h) != 3 || BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(4)) != expectSeq)
            throw new IOException($"expected RET_SUBMIT {expectSeq}, got command {BinaryPrimitives.ReadUInt32BigEndian(h)} seq {BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(4))}");
        var status = BinaryPrimitives.ReadInt32BigEndian(h.AsSpan(20));
        var len = BinaryPrimitives.ReadInt32BigEndian(h.AsSpan(24));
        // Data follows only for IN transfers; for OUT, actual_length counts what was written.
        var data = dirIn && len > 0 ? new byte[len] : [];
        s.ReadExactly(data);
        return (status, data);
    }
}
