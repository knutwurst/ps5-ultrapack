// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
namespace LibProsperoPkg.PFS;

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
