// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
namespace LibProsperoPkg.PKG;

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
