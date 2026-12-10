// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;
using System.IO.Compression;

namespace LibProsperoPkg.PFS;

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
