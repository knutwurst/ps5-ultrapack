// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PFS.Compression;

public static class PfsCompressionConstants
{
	public const uint KrakenWindowBits = 18u;

	public const uint DefaultKrakenLevel = 7u;

	public const uint KrakenLevelFastest = 4294967292u;

	public const uint KrakenLevelMax = 9u;

	public static bool IsValidKrakenLevel(uint level)
	{
		bool flag = level <= 9;
		if (!flag)
		{
			bool flag2 = (uint)((int)level - -4) <= 3u;
			flag = flag2;
		}
		return flag;
	}
}
