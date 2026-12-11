namespace MozaG29Bridge;

/// <summary>
/// Just enough of a HID report-descriptor parser to build input reports for the virtual G29:
/// finds each input field's bit position, size and logical range by usage, and the size of
/// the input and output reports.
/// </summary>
sealed class HidDescriptor
{
    public sealed record Field(int UsagePage, int Usage, int BitOffset, int BitSize, int LogicalMin, int LogicalMax, bool NullState);

    public byte[] Bytes { get; }
    public List<Field> Inputs { get; } = new();
    public int InputReportBytes { get; }
    public int OutputReportBytes { get; }
    public int ReportId { get; } // 0 = the device uses no report ids

    public HidDescriptor(byte[] d)
    {
        Bytes = d;
        int usagePage = 0, logMin = 0, logMax = 0, size = 0, count = 0, reportId = 0;
        var stack = new Stack<(int, int, int, int, int, int)>();
        var usages = new List<int>();
        int usageMin = -1, usageMax = -1;
        var inBits = new Dictionary<int, int>();
        var outBits = new Dictionary<int, int>();

        for (var i = 0; i < d.Length;)
        {
            var prefix = d[i];
            if (prefix == 0xFE) { i += 3 + (i + 1 < d.Length ? d[i + 1] : 0); continue; } // long item
            var len = (prefix & 3) == 3 ? 4 : prefix & 3;
            if (i + 1 + len > d.Length) throw new FormatException($"HID descriptor ends inside an item at byte {i}");
            uint u = 0;
            for (var k = 0; k < len; k++) u |= (uint)d[i + 1 + k] << (8 * k);
            int s = len switch { 1 => (sbyte)u, 2 => (short)u, 4 => (int)u, _ => 0 };
            var tag = prefix & 0xFC;
            i += 1 + len;

            switch (tag)
            {
                // main items
                case 0x80: // Input
                case 0x90: // Output
                case 0xB0: // Feature
                {
                    var bits = tag == 0x80 ? inBits : tag == 0x90 ? outBits : null;
                    if (bits != null)
                    {
                        var offset = bits.GetValueOrDefault(reportId);
                        var constant = (u & 1) != 0;
                        var variable = (u & 2) != 0;
                        if (tag == 0x80 && !constant)
                        {
                            for (var n = 0; n < count; n++)
                            {
                                int usage;
                                if (usages.Count > 0) usage = usages[Math.Min(n, usages.Count - 1)];
                                else if (usageMin >= 0) usage = Math.Min(usageMin + n, usageMax);
                                else usage = 0;
                                var full = usage > 0xFFFF ? usage : usagePage << 16 | usage;
                                // An array field (variable bit clear) is recorded as one field per slot with usage 0.
                                Inputs.Add(new Field(full >> 16, variable ? full & 0xFFFF : 0, offset + n * size, size,
                                    logMin, logMax, (u & 0x40) != 0));
                            }
                        }
                        bits[reportId] = offset + size * count;
                    }
                    usages.Clear(); usageMin = usageMax = -1;
                    break;
                }
                case 0xA0: usages.Clear(); usageMin = usageMax = -1; break; // Collection
                case 0xC0: break;                                            // End Collection
                // global items
                case 0x04: usagePage = (int)u; break;
                case 0x14: logMin = s; break;
                case 0x24: logMax = len == 4 ? (int)u : (logMin < 0 ? s : (int)u); break;
                case 0x74: size = (int)u; break;
                case 0x84: reportId = (int)u; if (ReportId == 0) ReportId = reportId; break;
                case 0x94: count = (int)u; break;
                case 0xA4: stack.Push((usagePage, logMin, logMax, size, count, reportId)); break;
                case 0xB4: if (stack.Count > 0) (usagePage, logMin, logMax, size, count, reportId) = stack.Pop(); break;
                // local items
                case 0x08: usages.Add(len == 4 ? (int)u : (int)u); break;
                case 0x18: usageMin = (int)u; break;
                case 0x28: usageMax = (int)u; break;
            }
        }

        // The G29 has one input and one output report; use the first id's sizes.
        var id = ReportId;
        InputReportBytes = (inBits.GetValueOrDefault(id) + 7) / 8 + (id != 0 ? 1 : 0);
        OutputReportBytes = (outBits.GetValueOrDefault(id) + 7) / 8;
    }

    public Field? Find(int page, int usage) => Inputs.FirstOrDefault(f => f.UsagePage == page && f.Usage == usage);

    /// <summary>Writes <paramref name="value"/> (already in logical units) into the report at the field's bits.</summary>
    public void Put(byte[] report, Field f, long value)
    {
        var start = f.BitOffset + (ReportId != 0 ? 8 : 0);
        for (var b = 0; b < f.BitSize; b++)
        {
            var bit = start + b;
            if (((value >> b) & 1) != 0) report[bit / 8] |= (byte)(1 << (bit % 8));
            else report[bit / 8] &= (byte)~(1 << (bit % 8));
        }
    }

    /// <summary>0..1 -> the field's logical range.</summary>
    public void PutScaled(byte[] report, Field f, float v)
    {
        v = Math.Clamp(v, 0f, 1f);
        Put(report, f, f.LogicalMin + (long)Math.Round(v * ((long)f.LogicalMax - f.LogicalMin)));
    }
}
