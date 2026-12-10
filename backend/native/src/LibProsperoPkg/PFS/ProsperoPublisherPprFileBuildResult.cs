// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using LibProsperoPkg.PFS.Compression;

namespace LibProsperoPkg.PFS;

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
