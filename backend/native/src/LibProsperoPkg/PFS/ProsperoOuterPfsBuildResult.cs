// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;

namespace LibProsperoPkg.PFS;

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
