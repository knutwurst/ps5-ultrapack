// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using LibUltraPkg.PFS.Compression;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPublisherPprFileBuildResult
{
	public required string InnerPfsPath { get; init; }

	public required string LogicalImagePath { get; init; }

	public required string PackedImagePath { get; init; }

	public required string NapsLayoutPath { get; init; }

	public required string OuterPfsPath { get; init; }

	public required byte[] OuterSeed { get; init; }

	public required int OuterSuperblockIndex { get; init; }

	public required int InnerFileCount { get; init; }

	public required int InnerInodeCount { get; init; }

	public required byte[] ImageDigests { get; init; }

	public required byte[] LogicalImageDigest { get; init; }

	public required ProsperoNapsFileBuildResult Naps { get; init; }

	public required ProsperoPfsImageTreeInfo OuterTree { get; init; }

	public required bool OuterPfsEncrypted { get; init; }
}
