// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
namespace LibUltraPkg.Tests;

static partial class Program
{
    static void KrakenDecoderTests()
    {
        var dec = Lib("LibUltraPkg.PFS.Compression.Oodle.KrakenDecoder");

        All.Add(("kraken: scaled offsets point backwards (ooz CombineScaledOffsetArrays)", () =>
        {
            int[] baseOffs = { 0, -8, -100, 8 - (8 << 4) };
            byte[] low = { 8, 0, 3, 200 };
            foreach (int scale in new[] { 2, 9, 128 })
            {
                var offs = (int[])baseOffs.Clone();
                Call(dec, "CombineScaledOffsets", offs, offs.Length, scale, low);
                for (int i = 0; i < offs.Length; i++)
                    Check(offs[i] == scale * baseOffs[i] - low[i], $"scale {scale}, entry {i}: {offs[i]} != {scale * baseOffs[i] - low[i]}");
                Check(offs.All(o => o < 0), $"scale {scale}: a forward offset {string.Join(",", offs)}");
            }
        }));

        All.Add(("kraken: a single-symbol array whose descriptor runs past its input is malformed", () =>
        {
            byte[] src = { 0x20, 0x0F, 0xFC, 0x00, 0x02, 0x00, 0x40 };
            var args = new object?[] { src, 0, src.Length, 1 << 17, null, null };
            int r = (int)DecodeBytes(dec, args);
            Check(r < 0, $"decoded {args[5]} bytes from a truncated descriptor (return {r})");
        }));

        All.Add(("kraken: a whole single-symbol array still decodes", () =>
        {
            foreach (byte v in new byte[] { 0x00, 0x5A, 0xFF })
            {
                var data = Enumerable.Repeat(v, 1 << 17).ToArray();
                var enc = LibUltraPkg.PFS.Compression.Oodle.OodleKrakenEncoder.EncodeBlock(data, true, 4, true, true);
                Check(enc != null, "encoder refused a constant block");
                var b = enc!.Value;
                var dst = new byte[data.Length];
                var st = LibUltraPkg.PFS.Compression.Oodle.KrakenDecoder.DecodeBlock(b.Payload, b.BoundaryFlags, b.FirstChunkCompSize, dst);
                Check(st == LibUltraPkg.PFS.Compression.Oodle.KrakenDecodeStatus.Success && dst.All(x => x == v), $"value {v:X2}: {st}");
            }
        }));
    }

    static object DecodeBytes(Type dec, object?[] args)
    {
        var m = dec.GetMethod("DecodeBytes", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        return m.Invoke(null, args)!;
    }
}
