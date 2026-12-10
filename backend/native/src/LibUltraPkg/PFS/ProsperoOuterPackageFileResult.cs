// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;

namespace LibUltraPkg.PFS;

public sealed class ProsperoOuterPackageFileResult
{
	public required long PfsSize { get; init; }

	public required byte[] ImageDigests { get; init; }

	public required byte[] SuperblockIcv { get; init; }

	public required int SuperblockIndex { get; init; }

	public required int InodeTableIndex { get; init; }

	public required int SuperRootDirentIndex { get; init; }

	public required int FltIndex { get; init; }

	public required int UrootDirentIndex { get; init; }

	public required int[] FileFirstBlock { get; init; }

	public required int[] FileBlockCount { get; init; }

	public required ProsperoOuterBlockKind[] BlockKinds { get; init; }

	public required ulong[] BlockSectors { get; init; }

	public required ProsperoPfsImageTreeInfo Tree { get; init; }

	public byte[] BlockCrc32C { get; init; } = Array.Empty<byte>();
}
