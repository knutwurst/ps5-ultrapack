// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PFS.Compression;

public sealed class ProsperoNapsPlan
{
	public required IReadOnlyList<ProsperoNapsSpan> Spans { get; init; }

	public required IReadOnlyList<ProsperoNapsLogicalFile> Files { get; init; }

	public required long UncompressedSize { get; init; }
}
