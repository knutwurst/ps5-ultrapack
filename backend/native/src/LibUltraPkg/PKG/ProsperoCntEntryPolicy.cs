// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;

namespace LibUltraPkg.PKG;

public static class ProsperoCntEntryPolicy
{
	private const uint Encrypted = 2147483648u;

	private const uint Data = 134217728u;

	public static ProsperoCntEntryProfile Resolve(uint id, ProsperoVolumeType volumeType, string? relativeName = null, string? applicationDrmType = null)
	{
		switch (id)
		{
		case 1u:
			return new ProsperoCntEntryProfile(1073741824u, 0u, IncludeName: false);
		case 16u:
		case 32u:
		case 128u:
		case 256u:
			return new ProsperoCntEntryProfile(1610612736u, 0u, IncludeName: false);
		case 512u:
			return new ProsperoCntEntryProfile(1073741824u, 0u, IncludeName: false);
		case 1024u:
			return Protected(3, includeName: false);
		case 1025u:
			return Protected(4, includeName: false);
		case 1026u:
		case 1027u:
		case 1028u:
		case 1030u:
		case 1031u:
		case 1032u:
		case 1033u:
			return Protected(3, includeName: false);
		case 8192u:
			return new ProsperoCntEntryProfile(0u, 0u, IncludeName: true);
		default:
			if (IsNestedNpbind(relativeName))
			{
				return Protected(3, includeName: true);
			}
			return new ProsperoCntEntryProfile(134217728u, 0u, IncludeName: true);
		}
	}

	private static ProsperoCntEntryProfile Protected(int keyIndex, bool includeName)
	{
		return new ProsperoCntEntryProfile(2147483648u, checked((uint)keyIndex) << 12, includeName);
	}

	private static bool IsNestedNpbind(string? relativeName)
	{
		if (relativeName != null)
		{
			if (!relativeName.Equals("npbind.dat", StringComparison.OrdinalIgnoreCase))
			{
				return relativeName.EndsWith("/npbind.dat", StringComparison.OrdinalIgnoreCase);
			}
			return true;
		}
		return false;
	}
}
