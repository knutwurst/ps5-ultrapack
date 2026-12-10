using LibProsperoPkg.PFS.Compression;

namespace LibProsperoPkg.PFS;

public sealed record ProsperoPfsRegionHint
{
	public required string Path { get; init; }

	public required long Offset { get; init; }

	public required long Length { get; init; }

	public required ProsperoPfsShufflePattern ShufflePattern { get; init; }
}
