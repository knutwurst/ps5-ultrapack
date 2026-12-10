using System.Collections.Generic;

namespace LibProsperoPkg.PFS;

public sealed class ProsperoPs5MetaNode
{
	public string Name = "";

	public string FullPath = "";

	public uint Inode;

	public bool IsDirectory;

	public bool IsApr;

	public uint Afid;

	public ulong LogicalOffset;

	public long Size;

	public ushort Mode;

	public ushort Nlink = 1;

	public uint Flags;

	public int ParentInode = -1;

	public int DirentOffset = -1;

	public List<PfsDirent> Dirents = new List<PfsDirent>();
}
