// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;
using System.Text;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public class PfsDirent
{
	public static int MaxSize = 280;

	public uint InodeNumber;

	public DirentType Type;

	public int NameLength;

	public int EntSize;

	private string name;

	public string Name
	{
		get
		{
			return name;
		}
		set
		{
			name = value;
			NameLength = Encoding.UTF8.GetByteCount(name);
			EntSize = CalculateEntSize();
		}
	}

	public int CalculateEntSize()
	{
		int num = NameLength + 17;
		if (num % 8 != 0)
		{
			num += 8 - num % 8;
		}
		return num;
	}

	public void WriteToStream(Stream s)
	{
		long position = s.Position;
		s.WriteLE(InodeNumber);
		s.WriteLE((int)Type);
		s.WriteLE(NameLength);
		s.WriteLE(EntSize);
		s.Write(Encoding.UTF8.GetBytes(Name), 0, NameLength);
		int num = (int)(EntSize - (s.Position - position));
		s.Write(new byte[num], 0, num);
	}

	public static PfsDirent ReadFromStream(Stream s)
	{
		long position = s.Position;
		PfsDirent pfsDirent = new PfsDirent
		{
			InodeNumber = s.ReadUInt32LE(),
			Type = (DirentType)s.ReadInt32LE(),
			NameLength = s.ReadInt32LE(),
			EntSize = s.ReadInt32LE()
		};
		if (pfsDirent.EntSize == 0)
		{
			pfsDirent.name = "";
			return pfsDirent;
		}
		if (pfsDirent.NameLength < 0 || pfsDirent.NameLength > pfsDirent.EntSize - 16)
		{
			throw new InvalidDataException($"Directory entry name length {pfsDirent.NameLength} does not fit its entry size {pfsDirent.EntSize}.");
		}
		byte[] array = new byte[pfsDirent.NameLength];
		s.ReadExactly(array);
		int num = Array.IndexOf(array, (byte)0);
		pfsDirent.name = Encoding.UTF8.GetString(array, 0, (num < 0) ? array.Length : num);
		s.Position = position + pfsDirent.EntSize;
		return pfsDirent;
	}
}
