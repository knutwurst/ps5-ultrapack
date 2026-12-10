// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;

namespace LibUltraPkg.PFS.Compression;

public sealed class ProsperoNapsPlan
{
	public required IReadOnlyList<ProsperoNapsSpan> Spans { get; init; }

	public required IReadOnlyList<ProsperoNapsLogicalFile> Files { get; init; }

	public required long UncompressedSize { get; init; }
}
