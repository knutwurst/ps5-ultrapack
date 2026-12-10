// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;

namespace LibUltraPkg.PFS;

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
