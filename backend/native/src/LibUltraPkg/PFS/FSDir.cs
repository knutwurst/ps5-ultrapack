// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System.Collections.Generic;
using System.Linq;

namespace LibUltraPkg.PFS;

public class FSDir : FSNode
{
	public List<FSDir> Dirs = new List<FSDir>();

	public List<FSFile> Files = new List<FSFile>();

	public List<PfsDirent> Dirents = new List<PfsDirent>();

	public override long Size => Dirents.Sum((PfsDirent d) => d.EntSize);

	public List<FSNode> GetAllChildren()
	{
		List<FSNode> list = new List<FSNode>(GetAllChildrenDirs());
		list.AddRange(GetAllChildrenFiles());
		return list;
	}

	public List<FSDir> GetAllChildrenDirs()
	{
		List<FSDir> result = new List<FSDir>(Dirs);
		foreach (FSDir dir in Dirs)
		{
			AddDescendants(dir, result);
		}
		return result;
		static void AddDescendants(FSDir directory, List<FSDir> list)
		{
			list.AddRange(directory.Dirs);
			foreach (FSDir dir2 in directory.Dirs)
			{
				AddDescendants(dir2, list);
			}
		}
	}

	public List<FSFile> GetAllChildrenFiles()
	{
		List<FSFile> list = new List<FSFile>(Files);
		foreach (FSDir allChildrenDir in GetAllChildrenDirs())
		{
			foreach (FSFile file in allChildrenDir.Files)
			{
				list.Add(file);
			}
		}
		return list;
	}

	public FSFile GetFile(string path)
	{
		string[] breadcrumbs = path.Split('/');
		if (breadcrumbs.Length == 1)
		{
			return Files.Find((FSFile f) => f.name == path);
		}
		return Dirs.Find((FSDir d) => d.name == breadcrumbs[0])?.GetFile(path.Substring(path.IndexOf('/') + 1));
	}
}
