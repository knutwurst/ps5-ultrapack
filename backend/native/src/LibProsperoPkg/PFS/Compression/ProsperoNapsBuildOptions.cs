// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PFS.Compression;

public sealed class ProsperoNapsBuildOptions
{
	public int CompressionLevel { get; init; } = 7;

	public bool Compress { get; init; } = true;

	public bool VerifyRoundTrip { get; init; } = true;

	public byte[]? OuterBlockCmacKey { get; init; }

	public IReadOnlyList<long>? FileBoundaries { get; init; }
}
