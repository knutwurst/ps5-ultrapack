// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsLayoutResult
{
	public required string OutputPath { get; init; }

	public required long ImageSize { get; init; }

	public required uint BlockSize { get; init; }

	public required long Version { get; init; }

	public required int FileCount { get; init; }

	public required int DirectoryCount { get; init; }
}
