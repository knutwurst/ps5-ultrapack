// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;
using System.Xml.Serialization;

namespace LibProsperoPkg.GP5;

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
