// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPs5InnerMetadata
{
	public const int BlockSize = 65536;

	public const int InodeSize = 168;

	public const int InodesPerBlock = 390;

	private readonly long _timeSec;

	private readonly uint _timeNsec;

	public ProsperoPs5InnerMetadata(long buildTimeSec, uint buildTimeNsec)
	{
		_timeSec = buildTimeSec;
		_timeNsec = buildTimeNsec;
	}

	private void WriteInode(Span<byte> dst, ProsperoPs5MetaNode n)
	{
		dst.Clear();
		BinaryPrimitives.WriteUInt16LittleEndian(dst, n.Mode);
		BinaryPrimitives.WriteUInt16LittleEndian(dst[2..], n.Nlink);
		BinaryPrimitives.WriteUInt32LittleEndian(dst[4..], n.Flags);
		BinaryPrimitives.WriteInt64LittleEndian(dst[8..], n.Size);
		BinaryPrimitives.WriteInt64LittleEndian(dst[16..], n.Size);
		for (int i = 0; i < 4; i++)
		{
			int num = 24 + i * 8;
			BinaryPrimitives.WriteInt64LittleEndian(dst[num..], _timeSec);
		}
		for (int j = 0; j < 4; j++)
		{
			int num = 56 + j * 4;
			BinaryPrimitives.WriteUInt32LittleEndian(dst[num..], _timeNsec);
		}
		BinaryPrimitives.WriteUInt64LittleEndian(dst[96..], n.LogicalOffset);
		bool flag = n.ParentInode >= 0;
		int value;
		if (flag)
		{
			value = (n.IsDirectory ? (-1) : ((int)n.Afid));
		}
		else
		{
			value = -1;
		}
		int value2 = (flag ? n.ParentInode : (-1));
		int value3 = (flag ? n.DirentOffset : (-1));
		BinaryPrimitives.WriteInt32LittleEndian(dst[104..], value);
		BinaryPrimitives.WriteInt32LittleEndian(dst[108..], value2);
		BinaryPrimitives.WriteInt32LittleEndian(dst[112..], value3);
	}

	private byte[] BuildSuperblock(int inodeCount, int inodeBlockCount, long ndblock, long metadataStartBlock)
	{
		byte[] array = new byte[873];
		BinaryPrimitives.WriteInt64LittleEndian(array, 2L);
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(8), 20130315L);
		array[26] = 1;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(28), 24);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(32), 65536u);
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(40), 1L);
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(48), inodeCount);
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(56), ndblock);
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(64), inodeBlockCount);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(80), 0);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(82), 1);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(84), 16u);
		checked
		{
			long value = unchecked((long)inodeBlockCount) * 65536L;
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(88), value);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(96), value);
		}
		for (int i = 0; i < 4; i++)
		{
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(104 + i * 8), _timeSec);
		}
		for (int j = 0; j < 4; j++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(136 + j * 4), _timeNsec);
		}
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(176), inodeBlockCount);
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(216), checked(metadataStartBlock + 1));
		if (LibUltraPkg.Util.SourceHooks.StrictOfficial && inodeBlockCount > 1)
		{
			array.AsSpan(224, 88).Fill(byte.MaxValue);
		}
		array[872] = 1;
		return array;
	}

	private static byte[] Dirents(IEnumerable<PfsDirent> dirents)
	{
		using MemoryStream memoryStream = new MemoryStream();
		foreach (PfsDirent dirent in dirents)
		{
			dirent.WriteToStream(memoryStream);
		}
		return memoryStream.ToArray();
	}

	public byte[] Build(IReadOnlyList<ProsperoPs5MetaNode> inodes, long ndblock, IReadOnlyList<byte[]> blocks)
	{
		int num = checked(inodes.Count + 390 - 1) / 390;
		int num2 = 0;
		byte[] array;
		checked
		{
			foreach (byte[] block in blocks)
			{
				num2 += AllocatedBlocks(block.Length);
			}
			int num3 = 1 + num + num2;
			array = new byte[unchecked(num3 * 65536)];
			long num4 = ndblock - num3;
			if (num4 < 0)
			{
				throw new ArgumentException("Metadata region exceeds the declared inner mount.", "ndblock");
			}
			BuildSuperblock(inodes.Count, num, ndblock, num4).CopyTo(array, 0);
		}
		for (int i = 0; i < inodes.Count; i++)
		{
			int num5 = i / 390;
			int num6 = i % 390;
			int start = checked((1 + num5) * 65536 + num6 * 168);
			WriteInode(array.AsSpan(start, 168), inodes[i]);
		}
		int num7 = checked((1 + num) * 65536);
		for (int j = 0; j < blocks.Count; j++)
		{
			blocks[j].CopyTo(array, num7);
			num7 = checked(num7 + AllocatedBlocks(blocks[j].Length) * 65536);
		}
		return array;
	}

	private static int AllocatedBlocks(int length)
	{
		return Math.Max(1, checked(length + 65536 - 1) / 65536);
	}
}
