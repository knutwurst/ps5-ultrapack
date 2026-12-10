// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;
using System.Collections.Generic;

namespace LibProsperoPkg.PFS.Compression;

public sealed class PprPfsKrakenWriteOptions
{
	public int Level { get; set; } = 8;

	public bool VerifyBlocks { get; set; }

	public int MinimumSavingsPercent { get; set; }

	public IReadOnlyCollection<PprPfsRawRange> RawRanges { get; set; } = Array.Empty<PprPfsRawRange>();

	public int MaxDegreeOfParallelism { get; set; } = 1;
}
