// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PKG;

public sealed class NapsGenerationRequest
{
	public byte CompressionType { get; init; } = 2;

	public required int NumUBlocks { get; init; }

	public required int NumOuterBlocks { get; init; }

	public int NumKeys { get; init; } = 1;

	public required IReadOnlyList<long> FileLogicalOffsets { get; init; }

	public IReadOnlyList<byte>? FileOffsetTypes { get; init; }

	public byte FinalFileOffsetType { get; init; } = 64;

	public required IReadOnlyList<NapsCblockPlanEntry> Blocks { get; init; }

	public IReadOnlyList<byte[]>? OuterBlockDigests { get; init; }

	public IReadOnlyList<byte[]>? ShufflePatterns { get; init; }
}
