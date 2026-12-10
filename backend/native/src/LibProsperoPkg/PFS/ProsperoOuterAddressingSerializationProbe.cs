// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PFS;

internal sealed class ProsperoOuterAddressingSerializationProbe
{
	public required int InodeLevel { get; init; }

	public required int RootBlockIndex { get; init; }

	public required int FirstDataOffset { get; init; }

	public required int DataBlockCount { get; init; }

	public required byte[] RootHash { get; init; }

	public required IReadOnlyDictionary<int, byte[]> MetadataBlocks { get; init; }
}
