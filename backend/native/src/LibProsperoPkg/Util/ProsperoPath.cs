// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;
using System.IO;

namespace LibProsperoPkg.Util;

internal static class ProsperoPath
{
	public static bool IsSameOrDescendant(string path, string directory)
	{
		string relativePath = Path.GetRelativePath(directory, path);
		if (!Path.IsPathRooted(relativePath) && relativePath != "..")
		{
			return !relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
		}
		return false;
	}
}
