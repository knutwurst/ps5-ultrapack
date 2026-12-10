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

public sealed class ProsperoCompressedPfsFile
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

	private const int SectionExtendedShuffleTable = 258;

	private const int SectionBlockBoundaries = 3;

	private const int SectionBlockHashes = 4;

	private const int SectionBlockData = 7;

	private readonly ReadOnlyMemory<byte> _buffer;

	private (int Offset, int Size) _shuffleRange;

	private (int Offset, int Size) _boundaryRange;

	private (int Offset, int Size) _blockHashRange;

	public ProsperoPfsCompressionFormat Version { get; private init; }

	public ProsperoCompressionAlgorithm Algorithm { get; private init; }

	public int CompressionLevel { get; private init; }

	public int WindowBits { get; private init; }

	public int BlockSize { get; private init; }

	public long UncompressedSize { get; private init; }

	public long TotalCompressedSize { get; private init; }

	public ReadOnlyMemory<byte> FileDigest { get; private init; }

	public ReadOnlyMemory<byte> GitHash { get; private init; }

	public long DataOffset { get; private init; }

	public IReadOnlyList<ProsperoPfsBlock> Blocks { get; private init; } = Array.Empty<ProsperoPfsBlock>();

	private ProsperoCompressedPfsFile(ReadOnlyMemory<byte> buffer)
	{
		_buffer = buffer;
	}

	public bool VerifyFileDigest()
	{
		if (Version == ProsperoPfsCompressionFormat.Version2)
		{
			return true;
		}
		ReadOnlySpan<byte> span = _buffer.Span;
		return ProsperoPfsDigest.VerifyFileDigest(span.Slice(8, 24), span.Slice(_shuffleRange.Offset, _shuffleRange.Size), span.Slice(_boundaryRange.Offset, _boundaryRange.Size), span.Slice(_blockHashRange.Offset, _blockHashRange.Size), FileDigest.Span);
	}

	public byte[] Decompress()
	{
		if (UncompressedSize > Array.MaxLength)
		{
			throw new NotSupportedException($"The container expands to {UncompressedSize:N0} bytes, which no single array can hold. " + "Decompress it block by block instead.");
		}
		byte[] array = new byte[UncompressedSize];
		foreach (ProsperoPfsBlock block in Blocks)
		{
			int num = ((Version == ProsperoPfsCompressionFormat.Version2) ? checked(((block.Chunk1UncompressedSize <= 0) ? 1 : 2) * 131072) : block.UncompressedSize);
			byte[] array2 = ((num == block.UncompressedSize) ? null : new byte[num]);
			Span<byte> span = ((array2 == null) ? array.AsSpan((int)block.UncompressedOffset, block.UncompressedSize) : ((Span<byte>)array2));
			ReadOnlyMemory<byte> compressedData;
			if (block.IsStored)
			{
				compressedData = block.CompressedData;
				compressedData.Span.CopyTo(span);
			}
			else
			{
				compressedData = block.CompressedData;
				KrakenDecodeStatus krakenDecodeStatus = KrakenDecoder.DecodeBlock(compressedData.Span, block.Flags, block.FirstChunkCompressedSize, span);
				if (krakenDecodeStatus != KrakenDecodeStatus.Success)
				{
					throw new InvalidDataException($"Block {block.Index} could not be decoded ({krakenDecodeStatus}).");
				}
			}
			if (block.ShufflePattern != ProsperoPfsShufflePattern.None)
			{
				ProsperoPfsShuffle.DeshufflePfsBlock(span, block.ShufflePattern).CopyTo(span);
			}
			if (array2 != null)
			{
				array2.AsSpan(0, block.UncompressedSize).CopyTo(array.AsSpan((int)block.UncompressedOffset, block.UncompressedSize));
			}
		}
		return array;
	}

	public static bool IsPfsCompressed(ReadOnlySpan<byte> data)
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

	public static ProsperoCompressedPfsFile Parse(byte[] buffer)
	{
		ArgumentNullException.ThrowIfNull(buffer, "buffer");
		return Parse(buffer.AsMemory());
	}

	public static ProsperoCompressedPfsFile Parse(ReadOnlyMemory<byte> buffer)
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
		if (num == 2)
		{
			return ParseVersion2(buffer);
		}
		long uncompressedSize;
		long totalCompressedSize;
		Dictionary<int, (long Offset, long Size)> sections;
		long dataOffset;
		List<ProsperoPfsBlock> blocks;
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
			(long, long) shuffleSection;
			if (sections.TryGetValue(258, out (long, long) value2))
			{
				shuffleSection = value2;
			}
			else
			{
				shuffleSection = (sections.TryGetValue(2, out (long, long) value3) ? value3 : default((long, long)));
			}
			blocks = ReadBlocks(buffer, span, sections, dataOffset, shuffleSection);
			gitHash = ReadOnlyMemory<byte>.Empty;
		}
		if (sections.TryGetValue(1, out (long, long) value4) && InRange(span.Length, value4.Item1, value4.Item2))
		{
			gitHash = buffer.Slice((int)value4.Item1, (int)value4.Item2);
		}
		int len = span.Length;
		ProsperoCompressedPfsFile prosperoCompressedPfsFile = new ProsperoCompressedPfsFile(buffer)
		{
			Version = ((num == 3) ? ProsperoPfsCompressionFormat.Version3 : ProsperoPfsCompressionFormat.Version2),
			Algorithm = (ProsperoCompressionAlgorithm)span[16],
			CompressionLevel = (sbyte)span[17],
			WindowBits = span[18],
			BlockSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(span[8..])),
			UncompressedSize = uncompressedSize,
			TotalCompressedSize = totalCompressedSize,
			FileDigest = buffer.Slice(40, 32),
			GitHash = gitHash,
			DataOffset = dataOffset,
			Blocks = blocks,
			_shuffleRange = (sections.ContainsKey(258) ? RangeOf(258) : RangeOf(2)),
			_boundaryRange = RangeOf(3),
			_blockHashRange = RangeOf(4)
		};
		return prosperoCompressedPfsFile;
		(int, int) RangeOf(int id)
		{
			if (!sections.TryGetValue(id, out (long, long) value5) || !InRange(len, value5.Item1, value5.Item2))
			{
				return (0, 0);
			}
			return ((int)value5.Item1, (int)value5.Item2);
		}
	}

	private static ProsperoCompressedPfsFile ParseVersion2(ReadOnlyMemory<byte> buffer)
	{
		ReadOnlySpan<byte> span = buffer.Span;
		if (span.Length < 1032)
		{
			throw new InvalidDataException("PFSv2 container is smaller than its fixed header and boundary table.");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(span[8..]);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(span[20..]);
		ulong num4 = BinaryPrimitives.ReadUInt64LittleEndian(span[24..]);
		ulong num5 = BinaryPrimitives.ReadUInt64LittleEndian(span[32..]);
		ulong num6 = BinaryPrimitives.ReadUInt64LittleEndian(span[48..]);
		ulong num7 = BinaryPrimitives.ReadUInt64LittleEndian(span[64..]);
		if (num != 2)
		{
			throw new InvalidDataException($"PFSv2 uses unsupported compression algorithm {num}.");
		}
		if (num2 != 131072)
		{
			throw new InvalidDataException($"PFSv2 chunk size is 0x{num2:X}; expected 0x{131072:X}.");
		}
		if (num3 > int.MaxValue || num4 > long.MaxValue || num5 > (ulong)span.Length || num7 > num5)
		{
			throw new InvalidDataException("PFSv2 header contains an out-of-range size or count.");
		}
		int num8;
		long num9;
		checked
		{
			num8 = (int)num3;
			num9 = (long)num4;
		}
		long num10 = ((num9 == 0L) ? 0 : (checked(num9 + 131072 - 1) / 131072));
		if (num8 != num10)
		{
			throw new InvalidDataException($"PFSv2 chunk count {num8} does not cover {num9} bytes.");
		}
		if (num6 != 1024 || num6 + checked((ulong)(num8 + 1) * 8) > num7)
		{
			throw new InvalidDataException("PFSv2 boundary table or data offset is invalid.");
		}
		int num11;
		long num12;
		long num13;
		checked
		{
			num11 = (int)num6;
			num12 = (long)num5;
			num13 = (long)num7;
		}
		ulong[] array = new ulong[num8 + 1];
		for (int i = 0; i < array.Length; i++)
		{
			int num14 = i;
			int num15 = num11 + i * 8;
			array[num14] = BinaryPrimitives.ReadUInt64LittleEndian(span[num15..]);
			ulong num16 = array[i] & 0xFFFFFFFFFFFFFFL;
			if (num16 < (ulong)num13 || num16 > (ulong)num12 || (i > 0 && num16 < (array[i - 1] & 0xFFFFFFFFFFFFFFL)))
			{
				throw new InvalidDataException($"PFSv2 boundary {i} is out of range or unordered.");
			}
		}
		List<ProsperoPfsBlock> list = new List<ProsperoPfsBlock>((num8 + 1) / 2);
		int num17 = 0;
		int num18 = 0;
		while (num17 < num8)
		{
			int num19 = Math.Min(2, num8 - num17);
			long num20;
			long num23;
			int num24;
			int num25;
			int num26;
			int num27;
			checked
			{
				num20 = (long)(array[num17] & 0xFFFFFFFFFFFFFFL);
				long num21 = (long)(array[num17 + 1] & 0xFFFFFFFFFFFFFFL);
				long num22 = (long)(array[num17 + num19] & 0xFFFFFFFFFFFFFFL);
				num23 = unchecked((long)num17) * 131072L;
				num24 = (int)Math.Min(262144L, num9 - num23);
				num25 = (int)(num22 - num20);
				num26 = (int)(num21 - num20);
				num27 = Math.Min(131072, num24);
			}
			int chunk1UncompressedSize = num24 - num27;
			int num28 = (int)(array[num17] >> 56) >> 5;
			int num29 = ((num19 == 2) ? ((int)(array[num17 + 1] >> 56) >> 5 << 4) : 0);
			int num30 = num28 | num29;
			list.Add(new ProsperoPfsBlock
			{
				Index = num18,
				CompressedOffset = num20,
				CompressedSize = num25,
				UncompressedOffset = num23,
				UncompressedSize = num24,
				Hash = ReadOnlyMemory<byte>.Empty,
				CompressedData = buffer.Slice(checked((int)num20), num25),
				IsMultiChunk = (num19 == 2),
				IsBareEntropy = (num26 != num27 && ((ulong)num30 & 2uL) == 0),
				FirstChunkCompressedSize = num26,
				Chunk0UncompressedSize = num27,
				Chunk1UncompressedSize = chunk1UncompressedSize,
				LiteralMode = (((num30 & 1) == 0) ? 1 : 0),
				Flags = num30
			});
			num17 += 2;
			num18++;
		}
		return new ProsperoCompressedPfsFile(buffer)
		{
			Version = ProsperoPfsCompressionFormat.Version2,
			Algorithm = ProsperoCompressionAlgorithm.Kraken,
			CompressionLevel = (sbyte)span[41],
			WindowBits = span[42],
			BlockSize = 262144,
			UncompressedSize = num9,
			TotalCompressedSize = num12,
			FileDigest = ReadOnlyMemory<byte>.Empty,
			GitHash = ReadOnlyMemory<byte>.Empty,
			DataOffset = num13,
			Blocks = list
		};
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

	private static List<ProsperoPfsBlock> ReadBlocks(ReadOnlyMemory<byte> buffer, ReadOnlySpan<byte> span, Dictionary<int, (long Offset, long Size)> sections, long dataOffset, (long Offset, long Size) shuffleSection)
	{
		List<ProsperoPfsBlock> list = new List<ProsperoPfsBlock>();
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
			int shuffleIndex = (int)((num4 >> 44) & 0xF);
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
			list.Add(new ProsperoPfsBlock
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
				Flags = (int)num7,
				ShufflePattern = ResolveShufflePattern(span, shuffleSection, shuffleIndex)
			});
		}
		return list;
	}

	private static ProsperoPfsShufflePattern ResolveShufflePattern(ReadOnlySpan<byte> container, (long Offset, long Size) shuffleSection, int shuffleIndex)
	{
		if (shuffleIndex == 0)
		{
			return ProsperoPfsShufflePattern.None;
		}
		long num = shuffleSection.Offset + (long)(shuffleIndex - 1) * 8L;
		if (shuffleSection.Size < (long)shuffleIndex * 8L || !InRange(container.Length, num, 8L))
		{
			throw new InvalidDataException($"PFSv3 block references missing shuffle pattern {shuffleIndex}.");
		}
		ReadOnlySpan<byte> bytes = container.Slice(checked((int)num), 8);
		for (ProsperoPfsShufflePattern prosperoPfsShufflePattern = ProsperoPfsShufflePattern.Shuffle44; prosperoPfsShufflePattern <= ProsperoPfsShufflePattern.Shuffle2626; prosperoPfsShufflePattern++)
		{
			int[] item = ProsperoPfsShuffle.Describe(prosperoPfsShufflePattern).Fields;
			bool flag = item.Length <= bytes.Length;
			int num2 = 0;
			while (flag && num2 < bytes.Length)
			{
				flag = bytes[num2] == ((num2 < item.Length) ? item[num2] : 0);
				num2++;
			}
			if (flag)
			{
				return prosperoPfsShufflePattern;
			}
		}
		throw new InvalidDataException($"PFSv3 shuffle pattern {shuffleIndex} has unknown descriptor {Convert.ToHexString(bytes)}.");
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
