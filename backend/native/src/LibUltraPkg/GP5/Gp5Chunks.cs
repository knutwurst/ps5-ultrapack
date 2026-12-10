// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;
using System.Xml;
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

public sealed class Gp5Chunks
{
	[XmlAttribute("supported_languages")]
	public string? SupportedLanguages { get; set; }

	[XmlAttribute("default_language")]
	public string? DefaultLanguage { get; set; }

	[XmlElement(ElementName = "chunk", Type = typeof(Gp5Chunk))]
	public List<Gp5Chunk> Items { get; set; } = new List<Gp5Chunk>();

	[XmlAnyAttribute]
	public XmlAttribute[]? AdditionalAttributes { get; set; }

	public bool ShouldSerializeSupportedLanguages()
	{
		return !string.IsNullOrEmpty(SupportedLanguages);
	}

	public bool ShouldSerializeDefaultLanguage()
	{
		return !string.IsNullOrEmpty(DefaultLanguage);
	}
}
