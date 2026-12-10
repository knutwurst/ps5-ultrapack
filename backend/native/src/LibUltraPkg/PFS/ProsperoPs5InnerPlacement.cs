// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;

namespace LibUltraPkg.PFS;

public readonly struct ProsperoPs5InnerPlacement
{
	public uint Afid { get; init; } = 0u;

	public long OnDiskOffset { get; init; } = 0L;

	public long LogicalOffset { get; init; } = 0L;

	public long OnDiskSize { get; init; } = 0L;

	public long UncompressedSize { get; init; } = 0L;

	public ReadOnlyMemory<byte> PlainData { get; init; } = default;

	public string? PlainDataPath { get; init; } = null;

	public bool StoreRaw { get; init; } = false;

	public IReadOnlyList<ProsperoInnerDataBlockChunk>? CompressionBlocks { get; init; } = null;

	public IReadOnlyList<ProsperoInnerPlaintextIntegrityBlock> PlaintextIntegrityBlocks { get; init; } = Array.Empty<ProsperoInnerPlaintextIntegrityBlock>();

	public ProsperoPs5InnerPlacement()
	{
	}
}
