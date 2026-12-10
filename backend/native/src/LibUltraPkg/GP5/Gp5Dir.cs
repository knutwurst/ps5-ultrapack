// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;
using System.Xml;
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

public sealed class Gp5Dir
{
	[XmlAttribute("dst_path")]
	public string DestinationPath { get; set; } = "";

	[XmlAttribute("src_path")]
	public string? SourcePath { get; set; }

	[XmlAttribute("dir_exclude")]
	public string? DirExclude { get; set; }

	[XmlAttribute("file_exclude")]
	public string? FileExclude { get; set; }

	[XmlAttribute("file_include")]
	public string? FileInclude { get; set; }

	[XmlAttribute("virtual")]
	public bool Virtual { get; set; }

	[XmlIgnore]
	public bool VirtualSpecified { get; set; }

	[XmlAttribute("chunk")]
	public int Chunk { get; set; }

	[XmlIgnore]
	public bool ChunkSpecified { get; set; }

	[XmlAttribute("content_config_label")]
	public string? ContentConfigLabel { get; set; }

	[XmlElement(ElementName = "dir", Type = typeof(Gp5Dir))]
	public List<Gp5Dir> Directories { get; set; } = new List<Gp5Dir>();

	[XmlElement(ElementName = "file", Type = typeof(Gp5File))]
	public List<Gp5File> Files { get; set; } = new List<Gp5File>();

	[XmlAnyAttribute]
	public XmlAttribute[]? AdditionalAttributes { get; set; }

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

	public bool ShouldSerializeFileInclude()
	{
		return !string.IsNullOrEmpty(FileInclude);
	}

	public bool ShouldSerializeContentConfigLabel()
	{
		return !string.IsNullOrEmpty(ContentConfigLabel);
	}
}
