// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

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
