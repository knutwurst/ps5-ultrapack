// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Xml.Serialization;

namespace LibProsperoPkg.GP5;

public sealed class Gp5CompressionHint
{
	[XmlAttribute("offset")]
	public string Offset { get; set; } = "0";

	[XmlAttribute("length")]
	public string Length { get; set; } = "0";

	[XmlAttribute("shuffle")]
	public string Shuffle { get; set; } = "SCE_PFS_SHUFFLE_PATTERN_NONE";
}
