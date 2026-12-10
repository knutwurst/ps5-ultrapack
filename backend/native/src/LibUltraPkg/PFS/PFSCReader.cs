// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public class PFSCReader : IMemoryReader, IDisposable
{
	[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 48)]
	private struct PFSCHdr
	{
		public int Magic;

		public int Unk4;

		public int Unk8;

		public int BlockSz;

		public long BlockSz2;

		public long BlockOffsets;

		public ulong DataStart;

		public long DataLength;
	}

	public const int Magic = 1129530960;

	private IMemoryAccessor _accessor;

	private PFSCHdr hdr;

	private long[] sectorMap;

	public int SectorSize => hdr.BlockSz;

	public long DataLength => hdr.DataLength;

	public PFSCReader(IMemoryAccessor va)
	{
		ArgumentNullException.ThrowIfNull(va, "va");
		_accessor = va;
		_accessor.Read<PFSCHdr>(0L, out hdr);
		if (hdr.Magic != 1129530960)
		{
			throw new ArgumentException("Not a PFSC file: missing PFSC magic");
		}
		if (hdr.Unk4 != 0)
		{
			throw new ArgumentException($"Not a PFSC file: unknown data at 0x4 (expected 0, got {hdr.Unk4})");
		}
		if (hdr.BlockSz != hdr.BlockSz2)
		{
			throw new ArgumentException("Not a PFSC file: block size mismatch");
		}
		if (hdr.BlockSz < 4096 || hdr.BlockSz > 2097152 || (hdr.BlockSz & (hdr.BlockSz - 1)) != 0 || hdr.DataLength < 0)
		{
			throw new InvalidDataException("Invalid PFSC block geometry.");
		}
		long num = hdr.DataLength / hdr.BlockSz + ((hdr.DataLength % hdr.BlockSz != 0) ? 1 : 0);
		if (num >= Array.MaxLength || hdr.BlockOffsets < 48 || hdr.DataStart > long.MaxValue || (ulong)hdr.BlockOffsets > hdr.DataStart || (ulong)((num + 1) * 8) > (ulong)((long)hdr.DataStart - hdr.BlockOffsets))
		{
			throw new InvalidDataException("Invalid PFSC sector table geometry.");
		}
		int num2 = (int)num;
		sectorMap = new long[num2 + 1];
		_accessor.ReadArray(hdr.BlockOffsets, sectorMap, 0, num2 + 1);
		if (sectorMap[0] < (long)hdr.DataStart)
		{
			throw new InvalidDataException("PFSC sector data overlaps its header.");
		}
		for (int i = 0; i < num2; i++)
		{
			if (sectorMap[i + 1] < sectorMap[i] || sectorMap[i + 1] - sectorMap[i] < 6 || sectorMap[i + 1] - sectorMap[i] > hdr.BlockSz)
			{
				throw new InvalidDataException("Invalid PFSC sector extent.");
			}
		}
	}

	public PFSCReader(MemoryMappedViewAccessor va)
		: this(new MemoryMappedViewAccessor_(va))
	{
	}

	public PFSCReader(IMemoryReader r)
		: this(new MemoryAccessor(r, 0L))
	{
	}

	public void ReadSector(int idx, byte[] output)
	{
		if (idx < 0 || idx >= sectorMap.Length - 1)
		{
			throw new ArgumentOutOfRangeException("idx");
		}
		ArgumentNullException.ThrowIfNull(output, "output");
		if (output.Length < hdr.BlockSz)
		{
			throw new ArgumentException("Output buffer is smaller than a PFSC sector.", "output");
		}
		long num = sectorMap[idx];
		long num2 = sectorMap[idx + 1] - num;
		if (num2 == hdr.BlockSz2)
		{
			_accessor.Read(num, output, 0, hdr.BlockSz);
			return;
		}
		byte[] array = ArrayPool<byte>.Shared.Rent((int)num2);
		try
		{
			_accessor.Read(num, array, 0, (int)num2);
			using MemoryStream stream = new MemoryStream(array, 0, (int)num2, writable: false);
			using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
			zLibStream.ReadExactly(output, 0, hdr.BlockSz);
			if (zLibStream.ReadByte() != -1)
			{
				throw new InvalidDataException("PFSC sector expands beyond its declared size.");
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(array);
		}
	}

	private void Read(long src, long count, Action<byte[], int, int> Write)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(src, "src");
		ArgumentOutOfRangeException.ThrowIfNegative(count, "count");
		if (src > hdr.DataLength || count > hdr.DataLength - src)
		{
			throw new ArgumentException("Attempt to read beyond end of file");
		}
		if (count <= 0)
		{
			return;
		}
		int blockSz = hdr.BlockSz;
		byte[] array = ArrayPool<byte>.Shared.Rent(blockSz);
		try
		{
			int num = (int)(src / blockSz);
			int num2 = (int)(src % blockSz);
			ReadSector(num, array);
			while (count > 0 && src < hdr.DataLength)
			{
				if (num2 >= blockSz)
				{
					num++;
					ReadSector(num, array);
					num2 = 0;
				}
				int num3 = (int)Math.Min(blockSz - num2, count);
				Write(array, num2, num3);
				count -= num3;
				num2 += num3;
				src += num3;
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(array);
		}
	}

	public void Read(long src, long count, Stream dest)
	{
		ArgumentNullException.ThrowIfNull(dest, "dest");
		Read(src, count, dest.Write);
	}

	public void Read(long src, byte[] buffer, int offset, int count)
	{
		ArgumentNullException.ThrowIfNull(buffer, "buffer");
		ArgumentOutOfRangeException.ThrowIfNegative(offset, "offset");
		ArgumentOutOfRangeException.ThrowIfNegative(count, "count");
		if (offset > buffer.Length - count)
		{
			throw new ArgumentException("The destination range is outside the buffer.", "offset");
		}
		Read(src, count, (byte[] sectorBuffer, int offsetIntoSector, int bufferedRead) =>
		{
			Buffer.BlockCopy(sectorBuffer, offsetIntoSector, buffer, offset, bufferedRead);
			offset += bufferedRead;
		});
	}

	public void Dispose()
	{
		_accessor.Dispose();
	}
}
