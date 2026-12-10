// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
namespace LibProsperoPkg.PKG;

public readonly record struct NapsLayoutCounts(int NumFiles, byte CompressionType, int NumKeys, int NumShufflePatterns, int NumUBlocks, int NumOuterBlocks, int NumCblockInfo)
{
	public int LogicalFileCount => checked(NumFiles - 1);

	public int UBlockCount => checked(NumUBlocks + 1);

	public int NumU2cEntries => checked(NumUBlocks + 8) >> 3;
}
