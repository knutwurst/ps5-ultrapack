// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

public readonly record struct NapsU2cEntry(uint InfoOffset9BBase, byte[] DeltaFromBase)
{
	public IReadOnlyList<uint> StartCblockInfoIndex
	{
		get
		{
			uint[] array = new uint[8] { InfoOffset9BBase, 0u, 0u, 0u, 0u, 0u, 0u, 0u };
			for (int i = 0; i < 7 && i < DeltaFromBase.Length; i++)
			{
				array[i + 1] = InfoOffset9BBase + DeltaFromBase[i];
			}
			return array;
		}
	}
}
