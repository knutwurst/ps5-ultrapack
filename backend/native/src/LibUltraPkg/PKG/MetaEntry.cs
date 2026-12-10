// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System.IO;
using LibUltraPkg.Util;

namespace LibUltraPkg.PKG;

public class MetaEntry
{
	public EntryId id;

	public uint NameTableOffset;

	public uint Flags1;

	public uint Flags2;

	public uint DataOffset;

	public uint DataSize;

	public uint KeyIndex => (Flags2 & 0xF000) >> 12;

	public bool Encrypted => (Flags1 & 0x80000000u) != 0;

	public void Write(Stream s)
	{
		s.WriteUInt32BE((uint)id);
		s.WriteUInt32BE(NameTableOffset);
		s.WriteUInt32BE(Flags1);
		s.WriteUInt32BE(Flags2);
		s.WriteUInt32BE(DataOffset);
		s.WriteUInt32BE(DataSize);
		s.Position += 8L;
	}

	public static MetaEntry Read(Stream s)
	{
		MetaEntry result = new MetaEntry
		{
			id = (EntryId)s.ReadUInt32BE(),
			NameTableOffset = s.ReadUInt32BE(),
			Flags1 = s.ReadUInt32BE(),
			Flags2 = s.ReadUInt32BE(),
			DataOffset = s.ReadUInt32BE(),
			DataSize = s.ReadUInt32BE()
		};
		s.Position += 8L;
		return result;
	}

	public byte[] GetBytes()
	{
		byte[] array = new byte[32];
		using MemoryStream s = new MemoryStream(array);
		Write(s);
		return array;
	}
}
