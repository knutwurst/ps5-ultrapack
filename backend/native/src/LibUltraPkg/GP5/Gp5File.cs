// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;
using System.Xml;
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

public sealed class Gp5File
{
	[XmlAttribute("dst_path")]
	public string DestinationPath { get; set; } = "";

	[XmlAttribute("src_path")]
	public string? SourcePath { get; set; }

	[XmlAttribute("chunk")]
	public int Chunk { get; set; }

	[XmlIgnore]
	public bool ChunkSpecified { get; set; }

	[XmlAttribute("content_config_label")]
	public string? ContentConfigLabel { get; set; }

	[XmlAttribute("pfs_compression")]
	public string? PfsCompression { get; set; }

	[XmlArray("cmp_hints")]
	[XmlArrayItem("hint", Type = typeof(Gp5CompressionHint))]
	public List<Gp5CompressionHint> CompressionHints { get; set; } = new List<Gp5CompressionHint>();

	[XmlAnyAttribute]
	public XmlAttribute[]? AdditionalAttributes { get; set; }

	public bool ShouldSerializeSourcePath()
	{
		return !string.IsNullOrEmpty(SourcePath);
	}

	public bool ShouldSerializeContentConfigLabel()
	{
		return !string.IsNullOrEmpty(ContentConfigLabel);
	}

	public bool ShouldSerializePfsCompression()
	{
		return !string.IsNullOrEmpty(PfsCompression);
	}

	public bool ShouldSerializeCompressionHints()
	{
		return CompressionHints.Count != 0;
	}
}
