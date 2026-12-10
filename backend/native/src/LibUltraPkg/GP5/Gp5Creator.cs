// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;
using System.Linq;

namespace LibUltraPkg.GP5;

public static class Gp5Creator
{
    public const string DefaultDirExclude = "about";

    public const string DefaultFileExclude =
        "*.gp5;*.esbak;keystone;*.dds;disc_info.dat;pfs-version.dat;ext_info.dat";

    public static Gp5Project FromFolder(
        string sourceFolder,
        Gp5VolumeType type = Gp5VolumeType.prospero_app,
        string passcode = "00000000000000000000000000000000",
        string? rootDirPathOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder);
        if (!Directory.Exists(sourceFolder))
            throw new DirectoryNotFoundException($"Source folder does not exist: {sourceFolder}");

        var project = Gp5Project.Create(type, passcode);
        project.FilesSpecified = false;
        project.RootDir = new Gp5RootDir
        {
            SourcePath = rootDirPathOverride ?? sourceFolder,
            DirExclude = DefaultDirExclude,
            FileExclude = DefaultFileExclude,
        };
        return project;
    }

    public static Gp5Project FromFolderExplicit(
        string sourceFolder,
        Gp5VolumeType type = Gp5VolumeType.prospero_app,
        string passcode = "00000000000000000000000000000000")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder);
        if (!Directory.Exists(sourceFolder))
            throw new DirectoryNotFoundException($"Source folder does not exist: {sourceFolder}");

        var root = Path.GetFullPath(sourceFolder);
        var project = Gp5Project.Create(type, passcode);
        project.FilesSpecified = true;

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                     .OrderBy(path => Path.GetRelativePath(root, path), StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, file);
            var dst = relative
                .Replace(Path.DirectorySeparatorChar, '\\')
                .Replace(Path.AltDirectorySeparatorChar, '\\');

            project.Files.Add(new Gp5File
            {
                SourcePath = file,
                DestinationPath = dst,
            });
        }

        return project;
    }
}
