// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PKG;

public sealed class NapsCblockPlanEntry
{
	public bool StartRun { get; init; }

	public long OnDiskOffset { get; init; }

	public long LogicalOffset { get; init; }

	public long EvenChunkCompressedLength { get; init; }

	public long StreamLength { get; init; }

	public byte Even { get; init; }

	public byte Odd { get; init; }

	public byte KdePredictor { get; init; }

	public byte ShuffleIndex { get; init; }

	public bool Terminator { get; init; }
}
