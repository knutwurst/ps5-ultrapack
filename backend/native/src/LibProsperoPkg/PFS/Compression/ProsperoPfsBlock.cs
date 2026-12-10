// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;

namespace LibProsperoPkg.PFS.Compression;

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
