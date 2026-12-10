// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PFS.Compression;

public sealed class PprPfsReadOptimizationPlan
{
	public required IReadOnlyList<PprPfsRawRange> RawRanges { get; init; }

	public required long RawLogicalBytes { get; init; }

	public required int RawGroupCount { get; init; }

	public required int RawFileCount { get; init; }

	public required long MetadataPrefixBytes { get; init; }
}
