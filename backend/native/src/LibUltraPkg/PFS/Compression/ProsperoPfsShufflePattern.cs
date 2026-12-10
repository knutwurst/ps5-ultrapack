// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PFS.Compression;

public enum ProsperoPfsShufflePattern
{
	Invalid = -1,
	None = 0,
	Shuffle44 = 1,
	Shuffle224 = 2,
	Shuffle116 = 3,
	Shuffle11111111 = 4,
	Shuffle8224 = 5,
	Shuffle116224 = 6,
	Shuffle116116 = 7,
	Shuffle4444 = 8,
	Shuffle88 = 9,
	Shuffle844 = 10,
	Shuffle26 = 11,
	Shuffle2626 = 12,
	PredictForStructs = 100,
	PredictForBc1 = 101,
	PredictForBc2 = 102,
	PredictForBc3 = 103,
	PredictForBc4 = 104,
	PredictForBc5 = 105
}
