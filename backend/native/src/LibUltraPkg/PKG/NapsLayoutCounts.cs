// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PKG;

public readonly record struct NapsLayoutCounts(int NumFiles, byte CompressionType, int NumKeys, int NumShufflePatterns, int NumUBlocks, int NumOuterBlocks, int NumCblockInfo)
{
	public int LogicalFileCount => checked(NumFiles - 1);

	public int UBlockCount => checked(NumUBlocks + 1);

	public int NumU2cEntries => checked(NumUBlocks + 8) >> 3;
}
