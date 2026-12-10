// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using LibUltraPkg.PFS.Compression.Oodle;

namespace LibUltraPkg.PFS.Compression;

public sealed class CompressedPfsFile
{
	public const uint Magic = 1129530960u;

	private const ulong NewLzFlagBit = 2uL;

	private const int ChunkMaxUncompressed = 131072;

	private const int OffMagic = 0;

	private const int OffVersion = 4;

	private const int OffSectionCount = 6;

	private const int OffBlockSize = 8;

	private const int OffEncodeParams = 16;

	private const int OffUncompressedSize = 24;

	private const int OffTotalCompressedSize = 32;

	private const int OffFileDigest = 40;

	private const int OffSectionDirectory = 72;

	private const int SectionEntrySize = 16;

	private const int MinHeaderSize = 88;

	private const int SectionGitHash = 1;

	private const int SectionShuffleTable = 2;

	private const int SectionBlockBoundaries = 3;

	private const int SectionBlockHashes = 4;

	private const int SectionBlockData = 7;

	private readonly ReadOnlyMemory<byte> _buffer;

	private (int Offset, int Size) _shuffleRange;

	private (int Offset, int Size) _boundaryRange;

	private (int Offset, int Size) _blockHashRange;

	public PfsCompressionFormat Version { get; private init; }

	public CompressionAlgorithm Algorithm { get; private init; }

	public int CompressionLevel { get; private init; }

	public int WindowBits { get; private init; }

	public int BlockSize { get; private init; }

	public long UncompressedSize { get; private init; }

	public long TotalCompressedSize { get; private init; }

	public ReadOnlyMemory<byte> FileDigest { get; private init; }

	public ReadOnlyMemory<byte> GitHash { get; private init; }

	public long DataOffset { get; private init; }

	public IReadOnlyList<PfsBlock> Blocks { get; private init; } = Array.Empty<PfsBlock>();

	private CompressedPfsFile(ReadOnlyMemory<byte> buffer)
	{
		_buffer = buffer;
	}

	public bool VerifyFileDigest()
	{
		ReadOnlySpan<byte> span = _buffer.Span;
		return PfsDigest.VerifyFileDigest(span.Slice(8, 24), span.Slice(_shuffleRange.Offset, _shuffleRange.Size), span.Slice(_boundaryRange.Offset, _boundaryRange.Size), span.Slice(_blockHashRange.Offset, _blockHashRange.Size), FileDigest.Span);
	}

	public byte[] Decompress()
	{
		if (UncompressedSize > Array.MaxLength)
		{
			throw new NotSupportedException($"The container expands to {UncompressedSize:N0} bytes, which no single array can hold. " + "Decompress it block by block instead.");
		}
		byte[] array = new byte[UncompressedSize];
		foreach (PfsBlock block in Blocks)
		{
			Span<byte> span = array.AsSpan((int)block.UncompressedOffset, block.UncompressedSize);
			ReadOnlyMemory<byte> compressedData;
			if (block.IsStored)
			{
				compressedData = block.CompressedData;
				compressedData.Span.CopyTo(span);
				continue;
			}
			compressedData = block.CompressedData;
			KrakenDecodeStatus krakenDecodeStatus = KrakenDecoder.DecodeBlock(compressedData.Span, block.Flags, block.FirstChunkCompressedSize, span);
			if (krakenDecodeStatus == KrakenDecodeStatus.Success)
			{
				continue;
			}
			throw new InvalidDataException($"Block {block.Index} could not be decoded ({krakenDecodeStatus}).");
		}
		return array;
	}

	public static bool IsScePfsCompressed(ReadOnlySpan<byte> data)
	{
		if (data.Length < 88)
		{
			return false;
		}
		if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 1129530960)
		{
			return false;
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
		if ((uint)(num - 2) <= 1u)
		{
			return true;
		}
		return false;
	}

	public static CompressedPfsFile Parse(byte[] buffer)
	{
		ArgumentNullException.ThrowIfNull(buffer, "buffer");
		return Parse(buffer.AsMemory());
	}

	public static CompressedPfsFile Parse(ReadOnlyMemory<byte> buffer)
	{
		ReadOnlySpan<byte> span = buffer.Span;
		if (span.Length < 88)
		{
			throw new InvalidDataException("Buffer is too small to be a PFS compression container.");
		}
		if (BinaryPrimitives.ReadUInt32LittleEndian(span) != 1129530960)
		{
			throw new InvalidDataException("Missing 'PFSC' magic.");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(span[4..]);
		if ((uint)(num - 2) > 1u)
		{
			throw new InvalidDataException($"Unsupported PFS compression version {num}; expected 2 or 3 (a zlib 'PFSC' image stores 0 here).");
		}
		long uncompressedSize;
		long totalCompressedSize;
		Dictionary<int, (long Offset, long Size)> sections;
		long dataOffset;
		List<PfsBlock> blocks;
		ReadOnlyMemory<byte> gitHash;
		checked
		{
			uncompressedSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(span[24..]);
			totalCompressedSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(span[32..]);
			sections = ReadSectionDirectory(span);
			long num2;
			if (sections.TryGetValue(7, out (long, long) value))
			{
				(num2, _) = value;
			}
			else
			{
				num2 = 0L;
			}
			dataOffset = num2;
			blocks = ReadBlocks(buffer, span, sections, dataOffset);
			gitHash = ReadOnlyMemory<byte>.Empty;
		}
		if (sections.TryGetValue(1, out (long, long) value2) && InRange(span.Length, value2.Item1, value2.Item2))
		{
			gitHash = buffer.Slice((int)value2.Item1, (int)value2.Item2);
		}
		int len = span.Length;
		CompressedPfsFile compressedPfsFile = new CompressedPfsFile(buffer)
		{
			Version = ((num == 3) ? PfsCompressionFormat.Version3 : PfsCompressionFormat.Version2),
			Algorithm = (CompressionAlgorithm)span[16],
			CompressionLevel = (sbyte)span[17],
			WindowBits = span[18],
			BlockSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(span[8..])),
			UncompressedSize = uncompressedSize,
			TotalCompressedSize = totalCompressedSize,
			FileDigest = buffer.Slice(40, 32),
			GitHash = gitHash,
			DataOffset = dataOffset,
			Blocks = blocks,
			_shuffleRange = RangeOf(2),
			_boundaryRange = RangeOf(3),
			_blockHashRange = RangeOf(4)
		};
		return compressedPfsFile;
		(int, int) RangeOf(int id)
		{
			if (!sections.TryGetValue(id, out (long, long) value3) || !InRange(len, value3.Item1, value3.Item2))
			{
				return (0, 0);
			}
			return ((int)value3.Item1, (int)value3.Item2);
		}
	}

	private static Dictionary<int, (long Offset, long Size)> ReadSectionDirectory(ReadOnlySpan<byte> span)
	{
		Dictionary<int, (long, long)> dictionary = new Dictionary<int, (long, long)>();
		int num = BinaryPrimitives.ReadUInt16LittleEndian(span[6..]);
		long num2 = ReadUInt48(span, 74);
		long num3 = ((num2 >= 88 && num2 <= span.Length) ? num2 : span.Length);
		int num4 = 0;
		long num5 = 72L;
		while (num5 + 16 <= num3 && (num == 0 || num4 < num))
		{
			int num6 = (int)num5;
			int num7 = num6;
			ushort num8 = BinaryPrimitives.ReadUInt16LittleEndian(span[num7..]);
			if (num8 == 0)
			{
				break;
			}
			long item = ReadUInt48(span, num6 + 2);
			long item2 = ReadUInt48(span, num6 + 10);
			dictionary[num8] = (item, item2);
			num5 += 16;
			num4++;
		}
		return dictionary;
	}

	private static long ReadUInt48(ReadOnlySpan<byte> span, int offset)
	{
		int num = offset;
		ulong num2 = BinaryPrimitives.ReadUInt32LittleEndian(span[num..]);
		num = offset + 4;
		return (long)(num2 | ((ulong)BinaryPrimitives.ReadUInt16LittleEndian(span[num..]) << 32));
	}

	private static List<PfsBlock> ReadBlocks(ReadOnlyMemory<byte> buffer, ReadOnlySpan<byte> span, Dictionary<int, (long Offset, long Size)> sections, long dataOffset)
	{
		List<PfsBlock> list = new List<PfsBlock>();
		if (!sections.TryGetValue(3, out (long, long) value))
		{
			throw new InvalidDataException("Compression container is missing the block-boundary section.");
		}
		if (value.Item2 < 32)
		{
			return list;
		}
		if (!InRange(span.Length, value.Item1, value.Item2))
		{
			throw new InvalidDataException("Block boundary table is out of range.");
		}
		int num = (int)(value.Item2 / 16) - 1;
		sections.TryGetValue(4, out (long, long) value2);
		bool flag = value2.Item2 >= (long)num * 32L && InRange(span.Length, value2.Item1, value2.Item2);
		for (int i = 0; i < num; i++)
		{
			int num2 = (int)value.Item1 + i * 16;
			int num3 = num2;
			ulong num4 = BinaryPrimitives.ReadUInt64LittleEndian(span[num3..]);
			num3 = num2 + 8;
			ulong num5 = BinaryPrimitives.ReadUInt64LittleEndian(span[num3..]);
			long num6 = (long)(num4 & 0xFFFFFFFFFFFL);
			ulong num7 = (num4 >> 48) & 0xFF;
			long num8 = (long)(num5 & 0xFFFFFFFFFFFL);
			int num9 = (int)((num5 >> 44) & 0x1FFFF);
			num3 = num2 + 16;
			ulong num10 = BinaryPrimitives.ReadUInt64LittleEndian(span[num3..]) & 0xFFFFFFFFFFFL;
			num3 = num2 + 16 + 8;
			ulong num11 = BinaryPrimitives.ReadUInt64LittleEndian(span[num3..]) & 0xFFFFFFFFFFFL;
			long num12 = (long)num10 - num6;
			long num13 = (long)num11 - num8;
			if (num12 < 0 || num13 < 0 || num12 > int.MaxValue || num13 > int.MaxValue)
			{
				throw new InvalidDataException($"Block {i} has an invalid size in the boundary table.");
			}
			int num14 = (int)num12;
			int num15 = (int)num13;
			long num16 = dataOffset + num6;
			if (!InRange(span.Length, num16, num14))
			{
				throw new InvalidDataException($"Block {i} compressed data is out of range.");
			}
			bool isMultiChunk = num14 != num15 && num15 > 131072;
			int num17 = num9 + 1;
			int num18 = Math.Min(num15, 131072);
			int chunk1UncompressedSize = num15 - num18;
			bool isBareEntropy = num17 != num18 && (num7 & 2) == 0;
			int literalMode = (((num7 & 1) == 0) ? 1 : 0);
			ReadOnlyMemory<byte> hash = ReadOnlyMemory<byte>.Empty;
			if (flag)
			{
				hash = buffer.Slice((int)value2.Item1 + i * 32, 32);
			}
			list.Add(new PfsBlock
			{
				Index = i,
				CompressedOffset = num16,
				CompressedSize = num14,
				UncompressedOffset = num8,
				UncompressedSize = num15,
				Hash = hash,
				CompressedData = buffer.Slice((int)num16, num14),
				IsMultiChunk = isMultiChunk,
				IsBareEntropy = isBareEntropy,
				FirstChunkCompressedSize = num17,
				Chunk0UncompressedSize = num18,
				Chunk1UncompressedSize = chunk1UncompressedSize,
				LiteralMode = literalMode,
				Flags = (int)num7
			});
		}
		return list;
	}

	private static bool InRange(int length, long offset, long size)
	{
		if (offset >= 0 && size >= 0)
		{
			return offset + size <= length;
		}
		return false;
	}
}
