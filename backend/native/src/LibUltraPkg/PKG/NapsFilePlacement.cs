// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using LibUltraPkg.PFS;

namespace LibUltraPkg.PKG;

public sealed class NapsFilePlacement
{
	public required long OnDiskOffset { get; init; }

	public required long LogicalOffset { get; init; }

	public required long OnDiskSize { get; init; }

	public required long UncompressedSize { get; init; }

	public required bool StoreRaw { get; init; }

	public byte CompressedKde { get; init; }

	public IReadOnlyList<ProsperoInnerDataBlockChunk> CompressionBlocks { get; init; } = Array.Empty<ProsperoInnerDataBlockChunk>();
}
