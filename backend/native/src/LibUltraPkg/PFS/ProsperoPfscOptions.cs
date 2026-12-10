// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO.Compression;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPfscOptions
{
	public int BlockSize { get; set; } = 65536;

	public CompressionLevel CompressionLevel { get; set; } = CompressionLevel.SmallestSize;

	public int ThresholdGain { get; set; }

	public long MinCompressSize { get; set; }

	public int MaxDegreeOfParallelism { get; set; }

	internal PfscEncoderOptions ToEncoderOptions()
	{
		return new PfscEncoderOptions
		{
			BlockSize = BlockSize,
			CompressionLevel = CompressionLevel,
			ThresholdGain = ThresholdGain,
			MinCompressSize = MinCompressSize,
			MaxDegreeOfParallelism = ((MaxDegreeOfParallelism == 0) ? Math.Max(1, Environment.ProcessorCount) : MaxDegreeOfParallelism)
		};
	}
}
