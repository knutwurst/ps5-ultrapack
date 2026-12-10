using System.Collections.Generic;

namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsImageNode
{
	public string Name { get; init; } = "";

	public bool IsDirectory { get; init; }

	public uint InodeNumber { get; init; }

	public long StoredSize { get; init; }

	public long PlainSize { get; init; }

	public uint Flags { get; init; }

	public ushort Mode { get; init; }

	public ushort Nlink { get; init; }

	public int StartBlock { get; init; }

	public uint Blocks { get; init; }

	public bool Compressed { get; init; }

	public bool Internal { get; init; }

	public List<ProsperoPfsImageNode> Children { get; } = new List<ProsperoPfsImageNode>();
}
