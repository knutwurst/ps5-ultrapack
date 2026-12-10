// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Xml.Serialization;

namespace LibUltraPkg.GP5;

public sealed class Gp5Volume
{
	[XmlElement(ElementName = "volume_type")]
	public string VolumeTypeName { get; set; } = "prospero_app";

	[XmlIgnore]
	public Gp5VolumeType Type
	{
		get
		{
			if (!Enum.TryParse<Gp5VolumeType>(VolumeTypeName, out var result))
			{
				return Gp5VolumeType.prospero_app;
			}
			return result;
		}
		set
		{
			VolumeTypeName = value.ToString();
		}
	}

	[XmlElement(ElementName = "volume_id")]
	public string? VolumeId { get; set; }

	[XmlElement(ElementName = "volume_ts")]
	public string? VolumeTimestamp { get; set; }

	[XmlElement(ElementName = "package")]
	public Gp5Package Package { get; set; } = new Gp5Package();

	[XmlElement(ElementName = "chunk_info")]
	public Gp5ChunkInfo? ChunkInfo { get; set; }
}
