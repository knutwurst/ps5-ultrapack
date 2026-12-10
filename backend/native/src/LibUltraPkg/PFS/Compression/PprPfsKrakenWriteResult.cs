// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PFS.Compression;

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
