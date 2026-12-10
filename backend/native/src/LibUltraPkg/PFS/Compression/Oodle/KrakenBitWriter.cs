// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// The Kraken decoding follows ooz by Powzix, https://github.com/powzix/ooz.
#nullable enable
using System.Collections.Generic;
using System.Numerics;

namespace LibUltraPkg.PFS.Compression.Oodle;

internal sealed class KrakenBitWriter
{
    private readonly List<byte> _bytes = new();
    private uint _cur;
    private int _curBits;

    public int ByteLength => _bytes.Count + (_curBits > 0 ? 1 : 0);

    public void WriteBits(uint value, int n)
    {
        for (int i = n - 1; i >= 0; i--)
            WriteBit((value >> i) & 1);
    }

    public void WriteZeros(int count)
    {
        for (int i = 0; i < count; i++)
            WriteBit(0);
    }

    private void WriteBit(uint bit)
    {
        _cur = (_cur << 1) | (bit & 1);
        _curBits++;
        if (_curBits == 8)
        {
            _bytes.Add((byte)_cur);
            _cur = 0;
            _curBits = 0;
        }
    }

    public void WriteLenStreamSizePrefix(int size)
    {
        uint field = (uint)size + 1;
        int fieldBits = 32 - BitOperations.LeadingZeroCount(field);
        WriteZeros(fieldBits - 1);
        WriteBits(field, fieldBits);
    }

    public void WriteLength(uint value)
    {
        uint field = value + 64;
        int fieldBits = 32 - BitOperations.LeadingZeroCount(field);
        WriteZeros(fieldBits - 7);
        WriteBits(field, fieldBits);
    }

    public byte WriteDistance(int distance)
    {
        uint t = (uint)distance + 248;
        int top = 31 - BitOperations.LeadingZeroCount(t);
        int vhi = top - 8;
        uint rem = t - (1u << (vhi + 8));
        uint vlo = rem & 0xF;
        uint e = rem >> 4;
        int n = vhi + 4;
        WriteBits(e, n);
        return (byte)((vhi << 4) | (int)vlo);
    }

    public byte[] ToBytes()
    {
        if (_curBits > 0)
        {
            _bytes.Add((byte)(_cur << (8 - _curBits)));
            _cur = 0;
            _curBits = 0;
        }
        return _bytes.ToArray();
    }
}
