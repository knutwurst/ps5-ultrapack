// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System.IO;

namespace LibUltraPkg.PKG;

public class GenericEntry : Entry
{
	public byte[] FileData;

	public override EntryId Id { get; }

	public override string Name { get; }

	public override uint Length => (uint)(FileData?.Length ?? 0);

	public GenericEntry(EntryId id, string name = null)
	{
		Id = id;
		Name = name;
	}

	public override void Write(Stream s)
	{
		s.Write(FileData, 0, FileData.Length);
	}
}
