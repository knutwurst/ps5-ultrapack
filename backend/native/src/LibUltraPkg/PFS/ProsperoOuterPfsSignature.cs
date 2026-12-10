// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable enable
using System;
using System.Security.Cryptography;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public static class ProsperoOuterPfsSignature
{
    public const int HashLength = 32;

    public const ulong SignedBlockTweakFlag = 0x800000000000UL;

    public const int SuperblockIcvCoverage = 0x5a0;

    public const int SuperblockIcvOffset = 0x380;

    public const int SuperblockRootHashOffset = 0xb8;

    public const int SuperblockRootBlockIndexOffset = 0xd8;

    public static byte[] ComputeBlockHash(ReadOnlySpan<byte> plaintextBlock)
    {
        return ProsperoSha3.HashData(plaintextBlock);
    }

    public static ulong BlockSector(int blockIndex, bool signed)
    {
        if (blockIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        ulong sector = (ulong)(uint)blockIndex;
        if (signed)
            sector |= SignedBlockTweakFlag;
        return sector;
    }

    public static byte[] ComputeSuperblockIcv(ReadOnlySpan<byte> superblock)
    {
        if (superblock.Length < SuperblockIcvCoverage)
            throw new ArgumentException(
                $"Superblock must be at least 0x{SuperblockIcvCoverage:x} bytes to compute the ICV.", nameof(superblock));
        Span<byte> region = stackalloc byte[SuperblockIcvCoverage];
        superblock[..SuperblockIcvCoverage].CopyTo(region);
        region.Slice(SuperblockIcvOffset, HashLength).Clear();
        return ProsperoSha3.HashData(region);
    }

    public static void WriteSuperblockIcv(Span<byte> superblock)
    {
        byte[] icv = ComputeSuperblockIcv(superblock);
        icv.CopyTo(superblock.Slice(SuperblockIcvOffset, HashLength));
    }

}
