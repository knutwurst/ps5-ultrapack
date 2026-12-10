// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;

namespace LibUltraPkg.PFS.Compression;

public sealed class PprPfsReadOptimizationOptions
{
	public bool KeepMetadataRaw { get; set; } = true;

	public long SmallFileRawThreshold { get; set; } = 1048576L;

	public IReadOnlyCollection<string> RawFilePatterns { get; set; } = DefaultLatencySensitivePatterns;

	public bool ForceAllRaw { get; set; }

	public static IReadOnlyCollection<string> DefaultLatencySensitivePatterns { get; } = new string[3] { "eboot.bin", "sce_module/**", "sce_sys/**" };
}
