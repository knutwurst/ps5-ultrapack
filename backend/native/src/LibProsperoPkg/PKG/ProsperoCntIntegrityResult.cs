// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PKG;

public sealed class ProsperoCntIntegrityResult
{
	public required bool HeaderWrapValid { get; init; }

	public required int CheckedEntryCount { get; init; }

	public required IReadOnlyList<ProsperoCntIntegrityMismatch> Mismatches { get; init; }
}
