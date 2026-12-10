namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsLayoutResult
{
	public required string OutputPath { get; init; }

	public required long ImageSize { get; init; }

	public required uint BlockSize { get; init; }

	public required long Version { get; init; }

	public required int FileCount { get; init; }

	public required int DirectoryCount { get; init; }
}
