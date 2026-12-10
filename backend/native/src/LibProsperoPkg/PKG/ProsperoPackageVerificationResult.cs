// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;
using System.Collections.Generic;

namespace LibProsperoPkg.PKG;

public sealed class ProsperoPackageVerificationResult
{
	public required bool IsFull { get; init; }

	public bool IsValid => Issues.Count == 0;

	public required TimeSpan Elapsed { get; init; }

	public required IReadOnlyList<string> Checks { get; init; }

	public required IReadOnlyList<ProsperoPackageVerificationIssue> Issues { get; init; }

	public int CntEntriesChecked { get; init; }

	public int OuterBlockCount { get; init; }

	public int OuterBlocksVerified { get; init; }

	public int NapsChunkCount { get; init; }

	public int NapsChunksDecoded { get; init; }

	public int FileCount { get; init; }

	public int FilesDecoded { get; init; }

	public int CompressedFileCount { get; init; }

	public long StoredBytes { get; init; }

	public long UnpackedBytes { get; init; }
}
