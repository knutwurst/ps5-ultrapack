namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsImageResult
{
	public required string OutputPath { get; init; }

	public required long ImageSize { get; init; }

	public required uint BlockSize { get; init; }

	public required long SectorsTransformed { get; init; }

	public required byte[] Seed { get; init; }
}
