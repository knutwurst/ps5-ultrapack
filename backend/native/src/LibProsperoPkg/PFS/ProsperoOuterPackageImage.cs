// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PFS;

public sealed class ProsperoOuterPackageImage
{
	public required byte[] Ciphertext { get; init; }

	public required long PfsSize { get; init; }

	public required byte[] ImageDigests { get; init; }

	public required byte[] SuperblockIcv { get; init; }

	public required int SuperblockIndex { get; init; }

	public required ProsperoPfsImageTreeInfo Tree { get; init; }
}
