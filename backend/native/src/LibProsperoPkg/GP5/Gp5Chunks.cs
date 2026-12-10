// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;
using System.Xml;
using System.Xml.Serialization;

namespace LibProsperoPkg.GP5;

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
