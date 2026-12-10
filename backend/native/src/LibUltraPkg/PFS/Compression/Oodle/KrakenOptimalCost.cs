// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable enable
using System;
using System.Numerics;

namespace LibUltraPkg.PFS.Compression.Oodle;

internal static class KrakenOptimalCost
{
    internal const int Alphabet = 256;

    private static readonly ushort[] Log2Mantissa =
    {
        0x0000, 0x00B7, 0x016C, 0x021D, 0x02CC, 0x0379, 0x0423, 0x04CB,
        0x0570, 0x0613, 0x06B4, 0x0752, 0x07EF, 0x088A, 0x0922, 0x09B9,
        0x0A4D, 0x0AE0, 0x0B71, 0x0C00, 0x0C8E, 0x0D1A, 0x0DA4, 0x0E2D,
        0x0EB4, 0x0F39, 0x0FBD, 0x1040, 0x10C1, 0x1141, 0x11BF, 0x123C,
        0x12B8, 0x1332, 0x13AC, 0x1424, 0x149A, 0x1510, 0x1585, 0x15F8,
        0x166A, 0x16DB, 0x174B, 0x17BA, 0x1828, 0x1895, 0x1901, 0x196C,
        0x19D6, 0x1A3F, 0x1AA7, 0x1B0E, 0x1B75, 0x1BDA, 0x1C3F, 0x1CA2,
        0x1D05, 0x1D67, 0x1DC9, 0x1E29, 0x1E89, 0x1EE8, 0x1F46, 0x1FA3,
        0x2000,
    };

    internal static int BitLen(uint x) => 32 - BitOperations.LeadingZeroCount(x);

    internal static int Log2Fix(uint x)
    {
        int e = BitLen(x) - 1;
        uint norm = x << ((32 - e) & 31);
        int idx = (int)(norm >> 26);
        int t0 = Log2Mantissa[idx];
        int t1 = Log2Mantissa[idx + 1];
        int frac = (int)((norm & 0x3FFFFFFu) >> 10);
        int interp = (((t1 - t0) * frac) + 0x8000) >> 16;
        return ((32 - e) * 0x2000) - t0 - interp;
    }

    internal static void HistoToCodeCost(ReadOnlySpan<int> histo, Span<int> cost, int bias, int threshold)
    {
        if (histo.Length < Alphabet || cost.Length < Alphabet)
            throw new ArgumentException("histo/cost must have length >= 256.");

        int total = 0;
        for (int i = 0; i < Alphabet; i++) total += histo[i];

        int dEnt = total * 4 + Alphabet;
        int log2D = Log2Fix((uint)dEnt);
        long sumCost = 0;

        for (int s = 0; s < Alphabet; s++)
        {
            int n = histo[s] * 4 + 1;
            int raw = (Log2Fix((uint)n) - log2D) * 0x20 >> 0xd;
            sumCost += (long)raw * n;
            cost[s] = raw + bias;
        }

        if ((long)threshold * dEnt < sumCost)
        {
            int flat = bias + 0x100;
            for (int s = 0; s < Alphabet; s++) cost[s] = flat;
        }
    }


    internal sealed class CodeCosts
    {
        internal int LitMode;
        internal int LitSubMask;
        internal readonly int[] Lit = new int[Alphabet];
        internal readonly int[] Packet = new int[Alphabet];
        internal int OffsetAltModulo;
        internal readonly int[] OffsetBucket = new int[Alphabet];
        internal readonly int[] OffsetAlt = new int[Alphabet];
        internal readonly int[] Length = new int[Alphabet];
    }

    internal static CodeCosts BuildFromPassinfo(ReadOnlySpan<int> passinfo, int litMode)
    {
        if (passinfo.Length < 0x601)
            throw new ArgumentException("passinfo must have length >= 0x601.");

        var cc = new CodeCosts
        {
            LitMode = litMode,
            LitSubMask = litMode == 1 ? 0 : 0xff,
            OffsetAltModulo = passinfo[0x400],
        };

        HistoToCodeCost(passinfo.Slice(0x401, Alphabet), cc.OffsetBucket, 0x24, 0xff);
        if (passinfo[0x400] > 1)
            HistoToCodeCost(passinfo.Slice(0x501, Alphabet), cc.OffsetAlt, 0, 0xff);
        HistoToCodeCost(passinfo.Slice(0x200, Alphabet), cc.Packet, 0x12, 0xff);
        HistoToCodeCost(passinfo.Slice(0x300, Alphabet), cc.Length, 0xc, 0xff);
        HistoToCodeCost(litMode == 1 ? passinfo.Slice(0, Alphabet) : passinfo.Slice(0x100, Alphabet),
                        cc.Lit, 0, 0xff);
        return cc;
    }

    internal static CodeCosts FromRawBlob(ReadOnlySpan<byte> blob)
    {
        if (blob.Length < 0x1808)
            throw new ArgumentException("codecost blob must be >= 0x1808 bytes.");
        int mask = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(0x04, 4));
        var cc = new CodeCosts
        {
            LitMode = mask == 0 ? 1 : 0,
            LitSubMask = mask == 0 ? 0 : 0xff,
            OffsetAltModulo = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(0x808, 4)),
        };
        for (int i = 0; i < Alphabet; i++)
        {
            cc.Lit[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(0x008 + i * 4, 4));
            cc.Packet[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(0x408 + i * 4, 4));
            cc.OffsetBucket[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(0x80c + i * 4, 4));
            cc.OffsetAlt[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(0xc0c + i * 4, 4));
            cc.Length[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(0x100c + i * 4, 4));
        }
        return cc;
    }

    internal static int CostLiterals(ReadOnlySpan<byte> buf, int start, int lrl, int lo, CodeCosts cc)
    {
        if (lrl == 0) return 0;
        int submask = cc.LitSubMask;
        int sum = 0;
        for (int i = 0; i < lrl; i++)
        {
            int p = start + i;
            int refByte = submask == 0 ? 0 : (buf[p - lo] & submask);
            int delta = (buf[p] - refByte) & 0xff;
            sum += cc.Lit[delta];
        }
        return sum;
    }

    internal static int CostAddLiteral(ReadOnlySpan<byte> buf, int pos, int lo, CodeCosts cc)
    {
        int refByte = cc.LitSubMask == 0 ? 0 : (buf[pos - lo] & cc.LitSubMask);
        int delta = (buf[pos] - refByte) & 0xff;
        return cc.Lit[delta];
    }

    internal static int OffsetBucketByte(int dist, out int extraBits)
    {
        uint t = (uint)dist + 248;
        int top = 31 - BitOperations.LeadingZeroCount(t);
        int vhi = top - 8;
        uint rem = t - (1u << (vhi + 8));
        uint vlo = rem & 0xF;
        extraBits = vhi + 4;
        return (vhi << 4) | (int)vlo;
    }

    internal static int CostOffset(int dist, CodeCosts cc)
    {
        int v = OffsetBucketByte(dist, out int extraBits);
        int cost = cc.OffsetBucket[v] + extraBits * 0x20;
        if (dist > 0x7fff07) cost += 0xc;
        return cost;
    }

    internal static int VarBitsEliasGamma(int val) => (BitLen((uint)(val + 1)) - 1) * 2 + 1;

    internal static int CountBits(uint val, int nbits) => VarBitsEliasGamma((int)(val >> nbits)) + nbits;

    internal static int CostLen(CodeCosts cc, int v)
    {
        if (v < 0xFF) return cc.Length[v];
        return cc.Length[0xFF] + CountBits((uint)(v - 0xFF), 6) * 0x20;
    }

    internal static int CostLoMatch(CodeCosts cc, int litField, int ml, int loi)
    {
        int lenEsc = ml - 0x11;
        if (lenEsc < 0)
            return cc.Packet[litField + (ml - 2) * 4 + loi * 0x40];
        return CostLen(cc, lenEsc) + cc.Packet[litField + 0x3c + loi * 0x40];
    }

    internal static int CostNormalMatch(CodeCosts cc, int litField, int ml)
    {
        int lenEsc = ml - 0x11;
        if (lenEsc < 0)
            return cc.Packet[litField + (ml - 2) * 4 + 0xc0];
        return CostLen(cc, lenEsc) + cc.Packet[litField + 0xfc];
    }

}
