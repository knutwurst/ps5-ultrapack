// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PFS.Compression;

public sealed class ProsperoPfsConcatenationResult
{
	public required int PieceCount { get; init; }

	public required long BlockCount { get; init; }

	public required long MetadataSize { get; init; }

	public required long TotalSize { get; init; }

	public required string NativeLibraryPath { get; init; }
}
