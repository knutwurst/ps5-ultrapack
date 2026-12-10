namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsImageTreeInfo
{
	public int BlockSize { get; init; }

	public long ImageBlocks { get; init; }

	public int InodeCount { get; init; }

	public int DinodeBlockCount { get; init; }

	public uint RootInodeNumber { get; init; }

	public int DinodeBlock { get; init; }

	public long DinodeSize { get; init; }

	public uint DinodeFlags { get; init; }

	public byte[]? Seed { get; init; }

	public byte[]? SuperblockIcv { get; init; }

	public bool Signed { get; init; }

	public bool Encrypted { get; init; }

	public ProsperoPfsImageNode Root { get; init; } = new ProsperoPfsImageNode();
}
