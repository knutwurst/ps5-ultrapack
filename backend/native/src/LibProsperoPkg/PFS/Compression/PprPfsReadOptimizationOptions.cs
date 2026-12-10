// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PFS.Compression;

public sealed class PprPfsReadOptimizationOptions
{
	public bool KeepMetadataRaw { get; set; } = true;

	public long SmallFileRawThreshold { get; set; } = 1048576L;

	public IReadOnlyCollection<string> RawFilePatterns { get; set; } = DefaultLatencySensitivePatterns;

	public bool ForceAllRaw { get; set; }

	public static IReadOnlyCollection<string> DefaultLatencySensitivePatterns { get; } = new string[3] { "eboot.bin", "sce_module/**", "sce_sys/**" };
}
