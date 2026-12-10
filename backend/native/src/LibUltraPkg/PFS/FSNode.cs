// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
namespace LibUltraPkg.PFS;

public abstract class FSNode
{
	public FSDir Parent;

	public string name;

	public Inode ino;

	public virtual long Size { get; protected set; }

	public virtual long CompressedSize => Size;

	public string FullPath(string suffix = "")
	{
		if (Parent == null)
		{
			return suffix;
		}
		return Parent.FullPath("/" + name + suffix);
	}
}
