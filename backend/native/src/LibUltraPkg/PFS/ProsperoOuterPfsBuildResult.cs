// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;

namespace LibUltraPkg.PFS;

public sealed class ProsperoOuterPfsBuildResult
{
	public required byte[] Plaintext { get; init; }

	public required ProsperoOuterBlockKind[] BlockKinds { get; init; }

	public required ulong[] BlockSectors { get; init; }

	public required int SuperblockIndex { get; init; }

	public int[] FileFirstBlock { get; init; } = Array.Empty<int>();

	public int[] FileBlockCount { get; init; } = Array.Empty<int>();

	public int InodeTableIndex { get; init; }

	public int SuperRootDirentIndex { get; init; }

	public int FltIndex { get; init; }

	public int UrootDirentIndex { get; init; }

	public int BlockCount => BlockKinds.Length;
}
