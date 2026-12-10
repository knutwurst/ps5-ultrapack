namespace LibProsperoPkg.PFS;

public sealed class ProsperoOuterPackageImage
{
	public required byte[] Ciphertext { get; init; }

	public required long PfsSize { get; init; }

	public required byte[] ImageDigests { get; init; }

	public required byte[] SuperblockIcv { get; init; }

	public required int SuperblockIndex { get; init; }

	public required ProsperoPfsImageTreeInfo Tree { get; init; }
}
