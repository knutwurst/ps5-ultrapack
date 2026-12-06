using System;
using System.Collections.Generic;
using System.Linq;
using PkgTool;

// constant-spans <pkg>: the Kraken spans stored as 8-byte single-symbol halves, counted by their byte value.
// Up to 2.7.4 the reader took every such span for zeros: a .pkg -> .pkg rebuild then wrote zeros for
// constant runs, and could hand a remembered non-zero block to real zero data. A package rebuilt by
// such a version that holds whole non-zero constant spans got them that way.
static class ConstantSpans
{
    public static int Cmd(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("constant-spans needs <pkg>"); return 2; }
        string passcode = new string('0', 32);
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--passcode" && i + 1 < args.Length) passcode = args[++i];
            else { Console.Error.WriteLine("unknown constant-spans flag: " + args[i]); return 2; }
        }
        using var img = new InnerImage(args[1], passcode);
        var spans = img.Plan.Spans;
        long zero = 0, zeroBytes = 0, other = 0, otherBytes = 0;
        var byValue = new SortedDictionary<int, long>();
        var byLength = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var s in spans)
        {
            bool odd = s.Odd == 1 && s.CompressedLength == 16 && s.UncompressedLength > 16;
            bool even = s.Odd == 0 && s.CompressedLength == 8 && s.UncompressedLength > 8 && s.UncompressedLength <= 131072;
            if (!(odd || even) || s.FirstChunkCompressedLength != 8 || s.Even != 1 || s.KdePredictor != 0 || s.ShuffleIndex != 0) continue;
            var b = img.ReadStored(s);
            int value = -1;
            for (int h = 0; h + 8 <= b.Length; h += 8)
            {
                if (b[h + 5] != 0 || (b[h + 6] & 0xC0) != 0x40) { value = -2; break; }
                int v = ((b[h + 6] & 0x3F) << 2) | (b[h + 7] >> 6);
                if (value == -1) value = v; else if (value != v) { value = -2; break; }
            }
            if (value >= 0) { var k = $"{s.UncompressedLength}:{value:X2}"; byLength[k] = byLength.GetValueOrDefault(k) + 1; }
            if (value == 0) { zero++; zeroBytes += s.UncompressedLength; }
            else if (value > 0) { other++; otherBytes += s.UncompressedLength; byValue[value] = byValue.GetValueOrDefault(value) + 1; }
        }
        var doc = new Dictionary<string, object>
        {
            ["spans"] = spans.Count,
            ["zero_spans"] = zero,
            ["zero_bytes"] = zeroBytes,
            ["constant_spans"] = other,
            ["constant_bytes"] = otherBytes,
            ["by_value"] = byValue.ToDictionary(k => k.Key.ToString("X2"), k => k.Value),
            ["by_length"] = byLength,
        };
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(doc));
        return 0;
    }
}
