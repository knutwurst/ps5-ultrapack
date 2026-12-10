using System.Collections.Generic;

namespace LibProsperoPkg.PFS.Compression;

public sealed class ProsperoNapsPlan
{
	public required IReadOnlyList<ProsperoNapsSpan> Spans { get; init; }

	public required IReadOnlyList<ProsperoNapsLogicalFile> Files { get; init; }

	public required long UncompressedSize { get; init; }
}
