// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;
using System.Xml.Serialization;

namespace LibProsperoPkg.GP5;

public sealed class Gp5RootDir
{
	[XmlAttribute("dir_exclude")]
	public string? DirExclude { get; set; }

	[XmlAttribute("file_exclude")]
	public string? FileExclude { get; set; }

	[XmlAttribute("src_path")]
	public string? SourcePath { get; set; }

	[XmlElement(ElementName = "dir", Type = typeof(Gp5Dir))]
	public List<Gp5Dir> Directories { get; set; } = new List<Gp5Dir>();

	[XmlElement(ElementName = "file", Type = typeof(Gp5File))]
	public List<Gp5File> Files { get; set; } = new List<Gp5File>();

	public bool ShouldSerializeSourcePath()
	{
		return !string.IsNullOrEmpty(SourcePath);
	}

	public bool ShouldSerializeDirExclude()
	{
		return !string.IsNullOrEmpty(DirExclude);
	}

	public bool ShouldSerializeFileExclude()
	{
		return !string.IsNullOrEmpty(FileExclude);
	}
}
