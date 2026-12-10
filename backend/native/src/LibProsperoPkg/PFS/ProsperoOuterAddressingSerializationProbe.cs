using System.Collections.Generic;

namespace LibProsperoPkg.PFS;

internal sealed class ProsperoOuterAddressingSerializationProbe
{
	public required int InodeLevel { get; init; }

	public required int RootBlockIndex { get; init; }

	public required int FirstDataOffset { get; init; }

	public required int DataBlockCount { get; init; }

	public required byte[] RootHash { get; init; }

	public required IReadOnlyDictionary<int, byte[]> MetadataBlocks { get; init; }
}
