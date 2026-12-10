// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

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
