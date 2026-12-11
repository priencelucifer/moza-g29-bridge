// Decodes the Logitech "classic" force-feedback reports that GeForce NOW (and
// games) write to a G29 into wheel-agnostic commands with DirectInput units.
// Byte layouts follow the Linux hid-lg4ff driver (lg4ff_update_slot) and the
// GeForce NOW capture published in hicwic/g25-w11-driver (docs/ffb-protocol.md).
// Kept to C# 5 syntax on purpose so it compiles with the csc.exe that ships with
// Windows for the self-test.
using System;

namespace MozaG29Bridge
{
    public enum FfbKind
    {
        Unknown,          // not understood: logged so it can be added later
        Ignore,           // understood, nothing to do (LEDs, range, mode switch)
        ConstantForce,    // Force
        Damper,           // CoeffLeft / CoeffRight
        Spring,           // CoeffLeft / CoeffRight / DeadbandLow / DeadbandHigh
        Play,             // resume effects in SlotMask
        Stop,             // stop effects in SlotMask
        AutocenterOn,
        AutocenterOff,
        AutocenterStrength // Strength
    }

    public sealed class FfbCommand
    {
        public FfbKind Kind;
        public int SlotMask;     // bit n = slot n (4 slots)
        public bool StartNow;    // download-and-play vs download only
        public int Force;        // -10000..10000
        public int CoeffLeft;    // -10000..10000
        public int CoeffRight;   // -10000..10000
        public int DeadbandLow;  // -10000..10000 (spring)
        public int DeadbandHigh; // -10000..10000 (spring)
        public int Strength;     // 0..10000 (autocenter)

        public override string ToString()
        {
            return string.Format("{0} slots=0x{1:X} start={2} force={3} k=({4},{5}) db=({6},{7}) strength={8}",
                Kind, SlotMask, StartNow, Force, CoeffLeft, CoeffRight, DeadbandLow, DeadbandHigh, Strength);
        }
    }

    public static class LogitechFfb
    {
        const int Max = 10000;

        public static FfbCommand Parse(byte[] r)
        {
            var c = new FfbCommand { Kind = FfbKind.Unknown };
            if (r == null || r.Length < 7) return c;

            byte b0 = r[0];
            if (b0 == 0xF8) { c.Kind = FfbKind.Ignore; return c; } // extended: range, LEDs, mode
            if (b0 == 0xFE)
            {
                if (r[1] != 0x0D) return c;
                // shortcut: byte 4 is lg4ff's expand_b>>8, treated as a linear 0..255 strength;
                // GeForce NOW only sent zeros in the reference capture. Revisit if autocentre feels wrong.
                c.Kind = FfbKind.AutocenterStrength;
                c.Strength = r[4] * Max / 255;
                return c;
            }

            c.SlotMask = b0 >> 4;
            switch (b0 & 0x0F)
            {
                case 0x00: // download
                case 0x01: // download and play
                case 0x0C: // refresh (update a playing slot)
                    c.StartNow = (b0 & 0x0F) != 0x00;
                    return ParseEffect(r, c);
                case 0x02: c.Kind = FfbKind.Play; return c;
                case 0x03: c.Kind = FfbKind.Stop; return c;
                case 0x04: c.Kind = FfbKind.AutocenterOn; return c;
                case 0x05: c.Kind = FfbKind.AutocenterOff; return c;
                default: return c;
            }
        }

        static FfbCommand ParseEffect(byte[] r, FfbCommand c)
        {
            switch (r[1])
            {
                case 0x00: // constant: level of slot n sits at byte 2 + n
                    c.Kind = FfbKind.ConstantForce;
                    c.Force = Level(r[Math.Min(2 + LowestSlot(c.SlotMask), 6)]);
                    return c;
                case 0x08: // variable force; GeForce NOW sends "11 08 LL 80 00 00 00"
                    // shortcut: the L1->L2 step/time ramp (bytes 3-5) is ignored, only L1 is used;
                    // fine for the captured traffic where byte 4 is always 0.
                    c.Kind = FfbKind.ConstantForce;
                    c.Force = Level(r[2]);
                    return c;
                case 0x0C: // high-res damper: k1, s1, k2, s2, clip
                    // shortcut: clip (byte 6) is ignored; GeForce NOW sends 0x01 there, which as a
                    // literal clip would mute the damper entirely.
                    c.Kind = FfbKind.Damper;
                    c.CoeffLeft = Coeff(r[2], r[3] & 1);
                    c.CoeffRight = Coeff(r[4], r[5] & 1);
                    return c;
                case 0x0B: // high-res spring: d1>>3, d2>>3, k2<<4|k1, d2&7<<5 | s2<<4 | d1&7<<1 | s1, clip
                    c.Kind = FfbKind.Spring;
                    int d1 = (r[2] << 3) | ((r[5] >> 1) & 7);
                    int d2 = (r[3] << 3) | ((r[5] >> 5) & 7);
                    c.DeadbandLow = d1 * 2 * Max / 2047 - Max;
                    c.DeadbandHigh = d2 * 2 * Max / 2047 - Max;
                    c.CoeffLeft = Coeff(r[4] & 0x0F, r[5] & 1);
                    c.CoeffRight = Coeff(r[4] >> 4, (r[5] >> 4) & 1);
                    return c;
                default:
                    return c; // Unknown
            }
        }

        // 0x80 = no force, 0x00 / 0xFF = full force either way.
        static int Level(byte b)
        {
            int f = (b - 0x80) * Max / 127;
            return Math.Max(-Max, Math.Min(Max, f));
        }

        // 4-bit coefficient plus a sign bit.
        static int Coeff(int k, int negative)
        {
            int v = (k & 0x0F) * Max / 15;
            return negative != 0 ? -v : v;
        }

        public static int LowestSlot(int mask)
        {
            for (int i = 0; i < 4; i++) if ((mask & (1 << i)) != 0) return i;
            return 0;
        }
    }
}
