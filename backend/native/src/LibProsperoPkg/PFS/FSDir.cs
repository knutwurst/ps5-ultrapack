// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System.Collections.Generic;
using System.Linq;

namespace LibProsperoPkg.PFS;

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
