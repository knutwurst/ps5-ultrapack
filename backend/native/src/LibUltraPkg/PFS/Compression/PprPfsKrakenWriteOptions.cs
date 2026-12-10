// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;

namespace LibUltraPkg.PFS.Compression;

public sealed class PprPfsKrakenWriteOptions
{
	public int Level { get; set; } = 8;

	public bool VerifyBlocks { get; set; }

	public int MinimumSavingsPercent { get; set; }

	public IReadOnlyCollection<PprPfsRawRange> RawRanges { get; set; } = Array.Empty<PprPfsRawRange>();

	public int MaxDegreeOfParallelism { get; set; } = 1;
}
