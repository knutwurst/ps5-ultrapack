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
