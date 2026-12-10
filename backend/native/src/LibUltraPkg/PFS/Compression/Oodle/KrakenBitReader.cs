// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// The Kraken decoding follows ooz by Powzix, https://github.com/powzix/ooz.
#nullable enable
using System;
using System.Numerics;

namespace LibUltraPkg.PFS.Compression.Oodle;

internal ref struct KrakenBitReader
{
    private readonly ReadOnlySpan<byte> _region;
    private readonly bool _backward;

    public int BitPos;

    public uint Bits;

    public int P;

    private KrakenBitReader(ReadOnlySpan<byte> region, bool backward, int start)
    {
        _region = region;
        _backward = backward;
        BitPos = 24;
        Bits = 0;
        P = start;
    }

    public static KrakenBitReader CreateForward(ReadOnlySpan<byte> region)
    {
        var r = new KrakenBitReader(region, backward: false, start: 0);
        r.Refill();
        return r;
    }

    public static KrakenBitReader CreateBackward(ReadOnlySpan<byte> region)
    {
        var r = new KrakenBitReader(region, backward: true, start: region.Length);
        r.Refill();
        return r;
    }

    private byte At(int i) => (uint)i < (uint)_region.Length ? _region[i] : (byte)0;

    public void Refill()
    {
        if (_backward)
        {
            while (BitPos > 0)
            {
                P--;
                Bits |= (uint)At(P) << BitPos;
                BitPos -= 8;
            }
        }
        else
        {
            while (BitPos > 0)
            {
                Bits |= (uint)At(P) << BitPos;
                BitPos -= 8;
                P++;
            }
        }
    }

    private uint ReadBitsNoRefill(int n)
    {
        uint r = Bits >> (32 - n);
        Bits <<= n;
        BitPos += n;
        return r;
    }

    private uint ReadBitsNoRefillZero(int n)
    {
        uint r = Bits >> 1 >> (31 - n);
        Bits <<= n;
        BitPos += n;
        return r;
    }

    public uint ReadMoreThan24Bits(int n)
    {
        uint rv;
        if (n <= 24)
        {
            rv = ReadBitsNoRefillZero(n);
        }
        else
        {
            rv = ReadBitsNoRefill(24) << (n - 24);
            Refill();
            rv += ReadBitsNoRefill(n - 24);
        }
        Refill();
        return rv;
    }

    public uint ReadDistance(uint v)
    {
        uint w, m, rv;
        int n;
        if (v < 0xF0)
        {
            n = (int)(v >> 4) + 4;
            w = BitOperations.RotateLeft(Bits | 1, n);
            BitPos += n;
            m = (2u << n) - 1;
            Bits = w & ~m;
            rv = ((w & m) << 4) + (v & 0xF) - 248;
        }
        else
        {
            n = (int)(v - 0xF0) + 4;
            w = BitOperations.RotateLeft(Bits | 1, n);
            BitPos += n;
            m = (2u << n) - 1;
            Bits = w & ~m;
            rv = 8322816 + ((w & m) << 12);
            Refill();
            rv += Bits >> 20;
            BitPos += 12;
            Bits <<= 12;
        }
        Refill();
        return rv;
    }

    public bool ReadLength(out uint value)
    {
        value = 0;
        int n = BitOperations.LeadingZeroCount(Bits);
        if (n > 12)
            return false;
        BitPos += n;
        Bits <<= n;
        Refill();
        n += 7;
        BitPos += n;
        value = (Bits >> (32 - n)) - 64;
        Bits <<= n;
        Refill();
        return true;
    }

    public bool TryReadLenStreamSizePrefix(out int size)
    {
        size = 0;
        if (Bits < 0x2000)
            return false;
        int n = BitOperations.LeadingZeroCount(Bits);
        BitPos += n;
        Bits <<= n;
        Refill();
        n++;
        size = (int)((Bits >> (32 - n)) - 1);
        BitPos += n;
        Bits <<= n;
        Refill();
        return true;
    }

    public int SeamIndex => _backward ? P + ((24 - BitPos) >> 3) : P - ((24 - BitPos) >> 3);
}
