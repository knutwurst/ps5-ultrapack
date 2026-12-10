// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

public sealed class Gp5Scenarios
{
	[XmlAttribute("default_id")]
	public int DefaultId { get; set; }

	[XmlElement(ElementName = "scenario", Type = typeof(Gp5Scenario))]
	public List<Gp5Scenario> Items { get; set; } = new List<Gp5Scenario>();
}
