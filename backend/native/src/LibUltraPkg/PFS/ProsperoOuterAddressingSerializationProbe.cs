// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;

namespace LibUltraPkg.PFS;

internal sealed class ProsperoOuterAddressingSerializationProbe
{
	public required int InodeLevel { get; init; }

	public required int RootBlockIndex { get; init; }

	public required int FirstDataOffset { get; init; }

	public required int DataBlockCount { get; init; }

	public required byte[] RootHash { get; init; }

	public required IReadOnlyDictionary<int, byte[]> MetadataBlocks { get; init; }
}
