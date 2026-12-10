// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Xml;
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

public sealed class Gp5Chunk
{
	[XmlAttribute("id")]
	public int Id { get; set; }

	[XmlAttribute("label")]
	public string Label { get; set; } = "";

	[XmlAttribute("layer_no")]
	public int LayerNumber { get; set; }

	[XmlIgnore]
	public bool LayerNumberSpecified { get; set; }

	[XmlAttribute("languages")]
	public string? Languages { get; set; }

	[XmlAttribute("use")]
	public bool Use { get; set; }

	[XmlIgnore]
	public bool UseSpecified { get; set; }

	[XmlAnyAttribute]
	public XmlAttribute[]? AdditionalAttributes { get; set; }

	public bool ShouldSerializeLabel()
	{
		return !string.IsNullOrEmpty(Label);
	}

	public bool ShouldSerializeLanguages()
	{
		return !string.IsNullOrEmpty(Languages);
	}
}
