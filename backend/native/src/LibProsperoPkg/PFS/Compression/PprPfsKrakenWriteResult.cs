// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
namespace LibProsperoPkg.PFS.Compression;

public sealed class PprPfsKrakenWriteResult
{
	public required long UncompressedSize { get; init; }

	public required long StoredSize { get; init; }

	public required int BlockCount { get; init; }

	public required int CompressedBlockCount { get; init; }

	public int StoredBlockCount => BlockCount - CompressedBlockCount;

	public int ForcedRawBlockCount { get; init; }

	public int LowGainRawBlockCount { get; init; }
}
