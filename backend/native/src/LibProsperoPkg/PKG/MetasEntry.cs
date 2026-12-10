// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System.Collections.Generic;
using System.IO;

namespace LibProsperoPkg.PKG;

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
