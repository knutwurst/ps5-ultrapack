// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
using System;

namespace LibUltraPkg.PFS.Compression;

public readonly struct ProsperoPfsBlock
{
	public int Index { get; init; }

	public long CompressedOffset { get; init; }

	public int CompressedSize { get; init; }

	public long UncompressedOffset { get; init; }

	public int UncompressedSize { get; init; }

	public ReadOnlyMemory<byte> Hash { get; init; }

	public ReadOnlyMemory<byte> CompressedData { get; init; }

	public bool IsStored => CompressedSize == UncompressedSize;

	public bool IsMultiChunk { get; init; }

	public bool IsBareEntropy { get; init; }

	public int FirstChunkCompressedSize { get; init; }

	public int Chunk0UncompressedSize { get; init; }

	public int Chunk1UncompressedSize { get; init; }

	public int LiteralMode { get; init; }

	public int Flags { get; init; }

	public ProsperoPfsShufflePattern ShufflePattern { get; init; }
}
