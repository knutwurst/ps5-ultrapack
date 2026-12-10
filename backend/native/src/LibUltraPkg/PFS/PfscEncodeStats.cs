// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PFS;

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
