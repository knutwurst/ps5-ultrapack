// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

public sealed class Gp5ChunkInfo
{
	[XmlAttribute("chunk_count")]
	public int ChunkCount { get; set; }

	[XmlAttribute("scenario_count")]
	public int ScenarioCount { get; set; }

	[XmlElement(ElementName = "chunks")]
	public Gp5Chunks ChunkSet { get; set; } = new Gp5Chunks();

	[XmlIgnore]
	public List<Gp5Chunk> Chunks
	{
		get
		{
			return ChunkSet.Items;
		}
		set
		{
			ChunkSet.Items = value ?? new List<Gp5Chunk>();
		}
	}

	[XmlElement(ElementName = "scenarios")]
	public Gp5Scenarios Scenarios { get; set; } = new Gp5Scenarios();
}
