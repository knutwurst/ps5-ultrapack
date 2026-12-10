// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PFS.Compression;

public sealed class ProsperoCompressedPfsImageResult
{
	public string? OutputPath { get; init; }

	public required long RawSize { get; init; }

	public required long EncodedSize { get; init; }

	public required int BlockSize { get; init; }

	public required int BlockCount { get; init; }

	public required int CompressedBlocks { get; init; }

	public bool StoredRaw => CompressedBlocks == 0;

	public double GainPercent
	{
		get
		{
			if (RawSize != 0L)
			{
				return (double)(RawSize - EncodedSize) / (double)RawSize * 100.0;
			}
			return 0.0;
		}
	}
}
