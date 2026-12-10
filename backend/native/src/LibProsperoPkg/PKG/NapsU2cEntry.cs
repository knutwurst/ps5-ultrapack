// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Collections.Generic;

namespace LibProsperoPkg.PKG;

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
