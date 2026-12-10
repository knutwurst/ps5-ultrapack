// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
using System;
using System.IO.Compression;

namespace LibUltraPkg.PFS;

public sealed class PfscEncoderOptions
{
	public int BlockSize { get; set; } = 65536;

	public CompressionLevel CompressionLevel { get; set; } = CompressionLevel.SmallestSize;

	public int? ZlibLevel { get; set; }

	public int ThresholdGain { get; set; }

	public long MinCompressSize { get; set; }

	public int MaxDegreeOfParallelism { get; set; } = 1;

	public void Validate()
	{
		if (BlockSize < 4096 || BlockSize > 2097152)
		{
			throw new ArgumentOutOfRangeException("BlockSize", BlockSize, "Block size must be between 4096 and 2097152.");
		}
		if ((BlockSize & (BlockSize - 1)) != 0)
		{
			throw new ArgumentException("Block size must be a power of two.", "BlockSize");
		}
		if (ThresholdGain < 0 || ThresholdGain > 100)
		{
			throw new ArgumentOutOfRangeException("ThresholdGain", ThresholdGain, "Threshold gain must be between 0 and 100.");
		}
		if (MinCompressSize < 0)
		{
			throw new ArgumentOutOfRangeException("MinCompressSize", MinCompressSize, "Minimum compress size must be non-negative.");
		}
		bool flag;
		switch (ZlibLevel)
		{
		default:
			flag = true;
			break;
		case null:
		case -1:
		case 0:
		case 1:
		case 2:
		case 3:
		case 4:
		case 5:
		case 6:
		case 7:
		case 8:
		case 9:
			flag = false;
			break;
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("ZlibLevel", ZlibLevel, "Zlib level must be in the range -1..9.");
		}
		if (MaxDegreeOfParallelism < 1)
		{
			throw new ArgumentOutOfRangeException("MaxDegreeOfParallelism", MaxDegreeOfParallelism, "Parallelism must be at least 1.");
		}
	}
}
