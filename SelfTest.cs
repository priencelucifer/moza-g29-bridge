// Parser checks against reports from a real GeForce NOW session (Wreckfest capture
// in hicwic/g25-w11-driver docs/ffb-protocol.md). C# 5 syntax, see LogitechFfb.cs.
using System;

namespace MozaG29Bridge
{
    public static class SelfTest
    {
        static int failures;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
            if (!ok) failures++;
        }

        static FfbCommand P(params byte[] r) { return LogitechFfb.Parse(r); }

        public static int Run()
        {
            failures = 0;
            FfbCommand c;

            c = P(0x11, 0x08, 0x80, 0x80, 0, 0, 0);
            Check(c.Kind == FfbKind.ConstantForce && c.Force == 0 && c.SlotMask == 1 && c.StartNow, "variable force 0x80 = zero force on slot 0");
            c = P(0x11, 0x08, 0xFF, 0x80, 0, 0, 0);
            Check(c.Force == 10000, "variable force 0xFF = +full");
            c = P(0x11, 0x08, 0x00, 0x80, 0, 0, 0);
            Check(c.Force == -10000, "variable force 0x00 = -full (clamped)");
            c = P(0x11, 0x08, 0x1B, 0x80, 0, 0, 0);
            Check(c.Force < -7000 && c.Force > -8500, "captured low level 0x1B is about -79% (" + c.Force + ")");

            c = P(0x11, 0x00, 0xC0, 0, 0, 0, 0);
            Check(c.Kind == FfbKind.ConstantForce && c.Force > 0, "lg4ff constant force, slot 0 level at byte 2");
            c = P(0x21, 0x00, 0x80, 0xC0, 0, 0, 0);
            Check(c.Force > 0 && c.SlotMask == 2, "lg4ff constant force, slot 1 level at byte 3");

            c = P(0x21, 0x0C, 0x0C, 0x00, 0x0C, 0x00, 0x01);
            Check(c.Kind == FfbKind.Damper && c.SlotMask == 2 && c.CoeffLeft == 8000 && c.CoeffRight == 8000, "captured damper 21 0C 0C 00 0C 00 01");
            c = P(0x21, 0x0C, 0x0F, 0x01, 0x07, 0x00, 0x01);
            Check(c.CoeffLeft == -10000 && c.CoeffRight == 4666, "damper sign bit and scale");

            // spring: d1 = d2 = 1023 (centre), k1 = 15, k2 = 15, both positive
            c = P(0x11, 0x0B, 0x7F, 0x7F, 0xFF, 0xEE, 0xFF);
            Check(c.Kind == FfbKind.Spring && c.CoeffLeft == 10000 && c.CoeffRight == 10000, "spring coefficients");
            Check(Math.Abs(c.DeadbandLow) < 20 && Math.Abs(c.DeadbandHigh) < 20, "spring deadband edges at centre (" + c.DeadbandLow + "," + c.DeadbandHigh + ")");

            c = P(0x13, 0, 0, 0, 0, 0, 0);
            Check(c.Kind == FfbKind.Stop && c.SlotMask == 1, "13 = stop slot 0");
            c = P(0x23, 0x0C, 0x0C, 0x00, 0x0C, 0x00, 0x01);
            Check(c.Kind == FfbKind.Stop && c.SlotMask == 2, "23 0C .. = stop slot 1");
            c = P(0xF3, 0, 0, 0, 0, 0, 0);
            Check(c.Kind == FfbKind.Stop && c.SlotMask == 0xF, "F3 = stop all");
            c = P(0x14, 0, 0, 0, 0, 0, 0);
            Check(c.Kind == FfbKind.AutocenterOn, "14 = autocentre on");
            c = P(0xF5, 0, 0, 0, 0, 0, 0);
            Check(c.Kind == FfbKind.AutocenterOff, "F5 = autocentre off");
            c = P(0xFE, 0x0D, 0, 0, 0, 0, 0);
            Check(c.Kind == FfbKind.AutocenterStrength && c.Strength == 0, "FE 0D zeros = autocentre strength 0");
            c = P(0xF8, 0x81, 0x84, 0x03, 0, 0, 0);
            Check(c.Kind == FfbKind.Ignore, "F8 extended (range) is ignored");

            Check(P(0x11, 0x08).Kind == FfbKind.Unknown, "short report is Unknown, not a crash");
            Check(P(0x11, 0x0E, 0, 0, 0, 0, 0).Kind == FfbKind.Unknown, "unsupported effect type is Unknown");

            Console.WriteLine(failures == 0 ? "All parser checks passed." : failures + " parser check(s) FAILED.");
            return failures == 0 ? 0 : 1;
        }
    }
}
