// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
namespace LibProsperoPkg.PFS;

public sealed class PfscEncodeStats
{
	public long RawSize { get; init; }

	public long EncodedSize { get; init; }

	public long BlockCount { get; init; }

	public long CompressedBlocks { get; init; }

	public bool StoredRaw { get; init; }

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
