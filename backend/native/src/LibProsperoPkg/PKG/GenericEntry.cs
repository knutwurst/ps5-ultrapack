// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System.IO;

namespace LibProsperoPkg.PKG;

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
