// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.Linq;

namespace LibUltraPkg.Content;

public static class ProsperoSdkVersions
{
	private static readonly ProsperoSdkRelease[] KnownReleases = new ProsperoSdkRelease[11]
	{
		new ProsperoSdkRelease(1, "1.00.00.50", 72057937635311617uL),
		new ProsperoSdkRelease(2, "2.00.00.26", 144115351284613121uL),
		new ProsperoSdkRelease(3, "3.00.00.27", 216172949617508881uL),
		new ProsperoSdkRelease(4, "4.00.00.31", 288230586605109777uL),
		new ProsperoSdkRelease(5, "5.00.00.33", 360288189232971777uL),
		new ProsperoSdkRelease(6, "6.00.00.38", 432345804745736193uL),
		new ProsperoSdkRelease(7, "7.00.00.38", 504403398783664913uL),
		new ProsperoSdkRelease(8, "8.00.00.41", 576461031476297729uL),
		new ProsperoSdkRelease(9, "9.00.00.40", 648518621219259409uL),
		new ProsperoSdkRelease(10, "10.00.00.40", 1152921779484753921uL),
		new ProsperoSdkRelease(11, "11.00.00.40", 1224979373522681857uL)
	};

	public static IReadOnlyList<ProsperoSdkRelease> Releases { get; } = Array.AsReadOnly(KnownReleases);

	public static ProsperoSdkRelease GetByMajor(int major)
	{
		ProsperoSdkRelease result = KnownReleases.FirstOrDefault((ProsperoSdkRelease release) => release.Major == major);
		if (result.Major == 0)
		{
			throw new ArgumentOutOfRangeException("major", "Unknown Prospero SDK major version.");
		}
		return result;
	}

	public static ulong ToPackageVersion(ulong executableVersion)
	{
		return executableVersion & 0xFFFF000000000000uL;
	}
}
