using System;
using System.IO;
using System.Linq;

namespace LibProsperoPkg.GP5;

public static class Gp5Creator
{
	public const string DefaultDirExclude = "about";

	public const string DefaultFileExclude = "*.gp5;*.esbak;keystone;*.dds;disc_info.dat;pfs-version.dat;ext_info.dat";

	public static Gp5Project FromFolder(string sourceFolder, Gp5VolumeType type = Gp5VolumeType.prospero_app, string passcode = "00000000000000000000000000000000", string? rootDirPathOverride = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder, "sourceFolder");
		if (!Directory.Exists(sourceFolder))
		{
			throw new DirectoryNotFoundException("Source folder does not exist: " + sourceFolder);
		}
		Gp5Project gp5Project = Gp5Project.Create(type, passcode);
		gp5Project.FilesSpecified = false;
		gp5Project.RootDir = new Gp5RootDir
		{
			SourcePath = (rootDirPathOverride ?? sourceFolder),
			DirExclude = "about",
			FileExclude = "*.gp5;*.esbak;keystone;*.dds;disc_info.dat;pfs-version.dat;ext_info.dat"
		};
		return gp5Project;
	}

	public static Gp5Project FromFolderExplicit(string sourceFolder, Gp5VolumeType type = Gp5VolumeType.prospero_app, string passcode = "00000000000000000000000000000000")
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder, "sourceFolder");
		if (!Directory.Exists(sourceFolder))
		{
			throw new DirectoryNotFoundException("Source folder does not exist: " + sourceFolder);
		}
		string root = Path.GetFullPath(sourceFolder);
		Gp5Project gp5Project = Gp5Project.Create(type, passcode);
		gp5Project.FilesSpecified = true;
		foreach (string item in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy((string path) => Path.GetRelativePath(root, path), StringComparer.Ordinal))
		{
			string destinationPath = Path.GetRelativePath(root, item).Replace(Path.DirectorySeparatorChar, '\\').Replace(Path.AltDirectorySeparatorChar, '\\');
			gp5Project.Files.Add(new Gp5File
			{
				SourcePath = item,
				DestinationPath = destinationPath
			});
		}
		return gp5Project;
	}
}
