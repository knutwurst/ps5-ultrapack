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
