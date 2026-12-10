// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LibUltraPkg.PFS;

public static class ProsperoPs5FlatPathTable
{
	public readonly struct Entry(ulong hash, ulong packed)
	{
		public readonly ulong Hash = hash;

		public readonly ulong Packed = packed;
	}

	private const ulong Seed0 = 10577419142525243217uL;

	private const ulong Seed1 = 701355796979237965uL;

	private const ulong RoundConst = 9223372039002292353uL;

	public const int HeaderSize = 64;

	public static readonly byte[] HeaderSeed = new byte[16]
	{
		81, 79, 162, 38, 171, 138, 202, 146, 77, 196,
		27, 164, 97, 183, 187, 9
	};

	private const ulong FlagEmpty = 536870912uL;

	private const ulong FlagDirectory = 1073741824uL;

	private const ulong FlagSubtree = 2147483648uL;

	private const ulong DirValue = 16777215uL;

	private static ulong Rotl(ulong x, int n)
	{
		return (x << n) | (x >> 64 - n);
	}

	private static ulong Rotr(ulong x, int n)
	{
		return (x >> n) | (x << 64 - n);
	}

	public static ulong HashPath(string path)
	{
		return HashPath(path, 10577419142525243217uL, 701355796979237965uL);
	}

	public static ulong HashPath(string path, ulong seed, ulong key)
	{
		ArgumentNullException.ThrowIfNull(path, "path");
		ReadOnlySpan<char> chars = path;
		while (true)
		{
			bool flag = !chars.IsEmpty;
			if (flag)
			{
				char c = chars[0];
				bool flag2 = ((c == '/' || c == '\\') ? true : false);
				flag = flag2;
			}
			if (!flag)
			{
				break;
			}
			chars = chars.Slice(1, chars.Length - 1);
		}
		int byteCount = Encoding.UTF8.GetByteCount(chars);
		byte[] array = null;
		Span<byte> span = ((byteCount > 512) ? (array = ArrayPool<byte>.Shared.Rent(byteCount)).AsSpan(0, byteCount) : stackalloc byte[byteCount]);
		Span<byte> span2 = span;
		try
		{
			Encoding.UTF8.GetBytes(chars, span2);
			for (int i = 0; i < span2.Length; i++)
			{
				byte b = span2[i];
				if (b >= 97 && b <= 122)
				{
					span2[i] -= 32;
				}
				else if (span2[i] == 92)
				{
					span2[i] = 47;
				}
			}
			return HashBytes(span2, seed, key);
		}
		finally
		{
			if (array != null)
			{
				ArrayPool<byte>.Shared.Return(array);
			}
		}
	}

	public static ulong HashBytes(ReadOnlySpan<byte> str)
	{
		return HashBytes(str, 10577419142525243217uL, 701355796979237965uL);
	}

	public static ulong HashBytes(ReadOnlySpan<byte> str, ulong seed, ulong key)
	{
		int length = str.Length;
		ulong num = seed;
		ulong num2 = Rotl(seed, 11);
		ulong num3 = Rotl(seed, 23);
		ulong num4 = 0uL;
		if (length != 0)
		{
			int num5 = length - 1 >> 3;
			ulong num6 = num;
			ulong num7 = num2;
			ulong num8 = num3;
			int num9 = 0;
			for (int i = 0; i < num5; i++)
			{
				ulong num10 = BinaryPrimitives.ReadUInt64LittleEndian(str.Slice(num9, 8));
				num9 += 8;
				num6 ^= num10;
				ulong num11 = Rotr(Rotl(num8 ^ num7, 5) ^ num6, 11);
				ulong num12 = Rotl(Rotl(num8 ^ num6, 17) ^ num7, 11);
				num8 = Rotr(Rotl(num7 ^ num6, 1) ^ num8, 5);
				num6 = (~num12 & num8) ^ num11 ^ 0x8000000080008081uL;
				num7 = (~num8 & num11) ^ num12;
				num8 = (~num11 & num12) ^ num8;
			}
			num = num6;
			num2 = num7;
			num3 = num8;
			int num13 = ((length - 1) & 7) + 1;
			for (int j = 0; j < num13; j++)
			{
				num4 |= (ulong)str[num9 + j] << 8 * j;
			}
		}
		ulong num14 = num2;
		ulong num15 = num3;
		ulong num16 = num4 ^ num ^ key;
		ulong x = Rotl(num15 ^ num14, 5) ^ num16;
		ulong x2 = Rotl(num15 ^ num16, 17) ^ num14;
		num15 = Rotl(num14 ^ num16, 1) ^ num15;
		return (~Rotl(x2, 11) & Rotr(num15, 5)) ^ Rotr(x, 11) ^ 0x8000000080008081uL;
	}

	public static ulong PackInodeEntry(uint inode, bool isDirectory, bool isSubtree, uint afid)
	{
		return PackInodeEntry(inode, isDirectory, isSubtree, afid, isEmpty: false);
	}

	public static ulong PackInodeEntry(uint inode, bool isDirectory, bool isSubtree, uint afid, bool isEmpty)
	{
		ulong num = (ulong)inode & 0xFFFFFFuL;
		if (isEmpty)
		{
			num |= 0x20000000;
		}
		if (isDirectory)
		{
			num |= 0x40000000;
		}
		if (isSubtree)
		{
			num |= 0x80000000u;
		}
		return num | ((ulong)(isDirectory ? 16777215 : afid) << 40);
	}

	public static ulong PackAprEntry(long uncompressedSize, uint afid)
	{
		return (ulong)(uncompressedSize & 0xFFFFFFFFFFL) | ((ulong)afid << 40);
	}

	public static void Write(Stream s, IEnumerable<Entry> entries)
	{
		List<Entry> list = new List<Entry>(entries);
		list.Sort((Entry a, Entry b) => a.Hash.CompareTo(b.Hash));
		Span<byte> span = stackalloc byte[64];
		span.Clear();
		BinaryPrimitives.WriteUInt32LittleEndian(span, 1u);
		span[4] = 16;
		BinaryPrimitives.WriteUInt32LittleEndian(span[8..], 64u);
		byte[] bytes = Encoding.ASCII.GetBytes("FLT");
		bytes.CopyTo(span[33..]);
		span[32] = 127;
		BinaryPrimitives.WriteUInt32LittleEndian(span[44..], (uint)list.Count);
		byte[] headerSeed = HeaderSeed;
		headerSeed.CopyTo(span[48..]);
		s.Write(span);
		Span<byte> span2 = stackalloc byte[16];
		foreach (Entry item in list)
		{
			BinaryPrimitives.WriteUInt64LittleEndian(span2, item.Hash);
			BinaryPrimitives.WriteUInt64LittleEndian(span2[8..], item.Packed);
			s.Write(span2);
		}
	}

	public static byte[] ToBytes(IEnumerable<Entry> entries)
	{
		using MemoryStream memoryStream = new MemoryStream();
		Write(memoryStream, entries);
		return memoryStream.ToArray();
	}
}
