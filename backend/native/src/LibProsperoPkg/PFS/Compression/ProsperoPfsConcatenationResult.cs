namespace LibProsperoPkg.PFS.Compression;

public sealed class ProsperoPfsConcatenationResult
{
	public required int PieceCount { get; init; }

	public required long BlockCount { get; init; }

	public required long MetadataSize { get; init; }

	public required long TotalSize { get; init; }

	public required string NativeLibraryPath { get; init; }
}
