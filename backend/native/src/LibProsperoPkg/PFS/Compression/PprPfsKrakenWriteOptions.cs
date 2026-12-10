using System;
using System.Collections.Generic;

namespace LibProsperoPkg.PFS.Compression;

public sealed class PprPfsKrakenWriteOptions
{
	public int Level { get; set; } = 8;

	public bool VerifyBlocks { get; set; }

	public int MinimumSavingsPercent { get; set; }

	public IReadOnlyCollection<PprPfsRawRange> RawRanges { get; set; } = Array.Empty<PprPfsRawRange>();

	public int MaxDegreeOfParallelism { get; set; } = 1;
}
