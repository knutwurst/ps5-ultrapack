// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Xml;
using System.Xml.Serialization;

namespace LibProsperoPkg.GP5;

public sealed class Gp5Package
{
	[XmlAttribute("content_id")]
	public string? ContentId { get; set; }

	[XmlAttribute("passcode")]
	public string Passcode { get; set; } = "00000000000000000000000000000000";

	[XmlAttribute("c_date")]
	public string? CreationDate { get; set; }

	[XmlAttribute("entitlement_key")]
	public string? EntitlementKey { get; set; }

	[XmlAttribute("storage_type")]
	public string? StorageType { get; set; }

	[XmlAttribute("app_path")]
	public string? AppPath { get; set; }

	[XmlAnyAttribute]
	public XmlAttribute[]? AdditionalAttributes { get; set; }

	public bool ShouldSerializeContentId()
	{
		return !string.IsNullOrEmpty(ContentId);
	}

	public bool ShouldSerializeCreationDate()
	{
		return !string.IsNullOrEmpty(CreationDate);
	}

	public bool ShouldSerializeEntitlementKey()
	{
		return !string.IsNullOrEmpty(EntitlementKey);
	}

	public bool ShouldSerializeStorageType()
	{
		return !string.IsNullOrEmpty(StorageType);
	}

	public bool ShouldSerializeAppPath()
	{
		return !string.IsNullOrEmpty(AppPath);
	}
}
