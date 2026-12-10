// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;
using System.Collections.Generic;

namespace LibProsperoPkg.PFS;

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
