// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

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
