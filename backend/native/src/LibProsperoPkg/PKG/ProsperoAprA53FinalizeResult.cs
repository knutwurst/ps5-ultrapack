// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PKG;

public sealed class ProsperoAprA53FinalizeResult
{
	public required string NapsLayoutPath { get; init; }

	public required string OuterPfsPath { get; init; }

	public required string EncryptionManifestPath { get; init; }

	public required int OuterBlockDigestCount { get; init; }

	public required int OuterSuperblockIndex { get; init; }

	public required long OuterPfsSize { get; init; }
}
