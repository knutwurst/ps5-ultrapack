// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PKG;

public sealed class ProsperoFlexibleContentFinalizationResult
{
	public required byte[] SuperblockDigest { get; init; }

	public required byte[] FixedInfoDigest { get; init; }

	public long SuperblockOffsetInPfsMetadata { get; init; }

	public int TokenFormatVersion { get; init; }
}
