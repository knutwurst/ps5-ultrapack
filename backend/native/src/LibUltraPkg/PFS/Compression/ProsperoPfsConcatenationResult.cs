// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PFS.Compression;

public sealed class ProsperoPfsConcatenationResult
{
	public required int PieceCount { get; init; }

	public required long BlockCount { get; init; }

	public required long MetadataSize { get; init; }

	public required long TotalSize { get; init; }

	public required string NativeLibraryPath { get; init; }
}
