// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using LibUltraPkg.PFS.Compression;

namespace LibUltraPkg.PFS;

public sealed record ProsperoPfsRegionHint
{
	public required string Path { get; init; }

	public required long Offset { get; init; }

	public required long Length { get; init; }

	public required ProsperoPfsShufflePattern ShufflePattern { get; init; }
}
