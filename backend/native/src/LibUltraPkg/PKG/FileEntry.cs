// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;

namespace LibUltraPkg.PKG;

public class FileEntry : Entry
{
	private Action<Stream> Writer;

	public override EntryId Id { get; }

	public override string Name { get; }

	public override uint Length { get; }

	public FileEntry(EntryId id, Action<Stream> writer, uint length)
	{
		Id = id;
		Name = EntryNames.IdToName[id];
		Length = length;
		Writer = writer;
	}

	public FileEntry(EntryId id, string path)
		: this(id, (Stream s) =>
		{
			using FileStream fileStream = File.OpenRead(path);
			fileStream.CopyTo(s);
		}, (uint)new FileInfo(path).Length)
	{
	}

	public override void Write(Stream s)
	{
		Writer(s);
	}
}
