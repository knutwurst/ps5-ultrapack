// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System.Collections.Generic;
using System.IO;

namespace LibUltraPkg.PKG;

public class MetasEntry : Entry
{
	public List<MetaEntry> Metas = new List<MetaEntry>();

	public override EntryId Id => EntryId.METAS;

	public override uint Length => (uint)(Metas.Count * 32);

	public override string Name => null;

	public override void Write(Stream s)
	{
		foreach (MetaEntry meta in Metas)
		{
			meta.Write(s);
		}
	}
}
