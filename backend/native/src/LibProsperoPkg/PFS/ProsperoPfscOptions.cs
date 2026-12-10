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
