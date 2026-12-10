#nullable disable
namespace LibProsperoPkg.PFS.Compression;

public sealed class PprPfsKrakenWriteResult
{
	public required long UncompressedSize { get; init; }

	public required long StoredSize { get; init; }

	public required int BlockCount { get; init; }

	public required int CompressedBlockCount { get; init; }

	public int StoredBlockCount => BlockCount - CompressedBlockCount;

	public int ForcedRawBlockCount { get; init; }

	public int LowGainRawBlockCount { get; init; }
}
