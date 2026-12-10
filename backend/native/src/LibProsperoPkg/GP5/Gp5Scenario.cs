// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Xml.Serialization;

namespace LibProsperoPkg.GP5;

public sealed class Gp5Scenario
{
	[XmlAttribute("id")]
	public int Id { get; set; }

	[XmlAttribute("type")]
	public string Type { get; set; } = "playmode";

	[XmlAttribute("initial_chunk_count")]
	public int InitialChunkCount { get; set; }

	[XmlAttribute("label")]
	public string Label { get; set; } = "";

	[XmlText]
	public string Chunks { get; set; } = "0";

	public bool ShouldSerializeLabel()
	{
		return !string.IsNullOrEmpty(Label);
	}
}
