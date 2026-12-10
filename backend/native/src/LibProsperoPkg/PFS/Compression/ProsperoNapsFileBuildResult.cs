// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using LibProsperoPkg.PKG;

namespace LibProsperoPkg.PFS.Compression;

public sealed class ProsperoNapsFileBuildResult
{
	public required byte[] LayoutBytes { get; init; }

	public required NapsLayoutDocument Layout { get; init; }

	public required int CompressedSpanCount { get; init; }

	public required int StoredSpanCount { get; init; }

	public required long LogicalSize { get; init; }

	public required long PackedSize { get; init; }
}
