// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

public sealed class ProsperoCntIntegrityResult
{
	public required bool HeaderWrapValid { get; init; }

	public required int CheckedEntryCount { get; init; }

	public required IReadOnlyList<ProsperoCntIntegrityMismatch> Mismatches { get; init; }
}
