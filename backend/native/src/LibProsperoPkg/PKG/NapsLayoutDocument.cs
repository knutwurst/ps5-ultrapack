// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PKG;

public sealed class NapsLayoutDocument
{
	public required NapsLayoutCounts Counts { get; init; }

	public required NapsSectionMap Map { get; init; }

	public required IReadOnlyList<byte[]> OuterBlockDigests { get; init; }

	public required IReadOnlyList<byte[]> ShufflePatterns { get; init; }

	public required IReadOnlyList<NapsFileOffsetEntry> FileOffsets { get; init; }

	public required IReadOnlyList<NapsU2cEntry> CblockInfoOffsetByUblock { get; init; }

	public required IReadOnlyList<NapsCblockInfoEntry> CblockInfos { get; init; }

	public int TrailingZeroBytes { get; init; }
}
