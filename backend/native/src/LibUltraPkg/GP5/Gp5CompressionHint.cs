// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

public sealed class Gp5CompressionHint
{
	[XmlAttribute("offset")]
	public string Offset { get; set; } = "0";

	[XmlAttribute("length")]
	public string Length { get; set; } = "0";

	[XmlAttribute("shuffle")]
	public string Shuffle { get; set; } = "SCE_PFS_SHUFFLE_PATTERN_NONE";
}
