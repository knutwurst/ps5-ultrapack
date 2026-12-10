// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using LibUltraPkg.PFS.Compression.Oodle;

namespace LibUltraPkg.PFS.Compression;

public static class ProsperoCompressedPfsFileWriter
{
	private readonly record struct Version2Chunk(byte[] Payload, int UncompressedSize, byte Flags);

	private readonly record struct Layout(long BlockCount, long Sec1Size, long Sec2Size, long Sec3Size, long Sec4Size, long Sec5Size, long Off1, long Off2, long Off3, long Off4, long Off5, long Off6, long Off7);

	private readonly record struct ContainerBlock(byte[] Payload, int UncompressedSize, ulong Flags, ulong SizeHint);

	public const int DefaultBlockSize = 262144;

	private const int HeaderSize = 72;

	private const int DirectoryEntrySize = 16;

	private const int SectionCount = 7;

	private const int SectionAlignment = 8;

	private const int DataAlignment = 1024;

	private const uint Magic = 1129530960u;

	private const uint EncodeParam0C = 2050u;

	private const ulong StoredFlagBase = 12uL;

	private const ulong StoredFlagLargeHalf = 192uL;

	private const ulong CompressedFlag = 6uL;

	private const ulong MultiChunkFlag = 32uL;

	private const ulong BoundaryShuffleShift = 44uL;

	private const ulong BoundaryFlagShift = 48uL;

	private const ulong SizeHintShift = 44uL;

	private const ulong SizeHintMax = 131071uL;

	private const int SubChunkSize = 131072;

	private const int MinCompressibleBlock = 256;

	private const int SignatureWindow = 65536;

	private const int SignatureLengthCap = 16777216;

	private const int Version2HeaderSize = 1024;

	private const int Version2ChunkSize = 131072;

	private const int Version2TableAlignment = 32;

	private static readonly byte[] Version2HeaderId = Convert.FromHexString("D57550FB292276BF57AEAEEA263193A2");

	private static readonly byte[] GitHash = new byte[20]
	{
		35, 152, 125, 22, 201, 32, 154, 199, 40, 55,
		25, 50, 126, 15, 80, 107, 188, 244, 89, 244
	};

	private static readonly byte[] ShuffleTable = new byte[64]
	{
		4, 4, 0, 0, 0, 0, 0, 0, 2, 2,
		4, 0, 0, 0, 0, 0, 1, 1, 6, 0,
		0, 0, 0, 0, 1, 1, 1, 1, 1, 1,
		1, 1, 8, 2, 2, 4, 0, 0, 0, 0,
		1, 1, 6, 2, 2, 4, 0, 0, 1, 1,
		6, 1, 1, 6, 0, 0, 4, 4, 4, 4,
		0, 0, 0, 0
	};

	private const long MaxContainerExtent = 17592186044415L;

	internal static bool KeepSdkCompressedPayload(int compressedSize, int uncompressedSize)
	{
		if (uncompressedSize <= 256)
		{
			return false;
		}
		int num = ((uncompressedSize <= 131072) ? 1 : 2);
		return (long)compressedSize + 5L + 3 * num <= (long)uncompressedSize * 15L >> 4;
	}

	private static void WriteBlockSignature(Span<byte> destination, ReadOnlySpan<byte> block)
	{
		int num = Math.Min(block.Length, 16777216);
		ulong num2 = 0uL;
		ulong num3 = (ulong)num;
		for (int i = 0; i < num; i++)
		{
			num2 += block[i];
			num3 += num2;
		}
		int num4 = Math.Min(block.Length, 65536);
		ulong num5 = 0uL;
		ulong num6 = 0uL;
		for (int j = 0; j < num4; j++)
		{
			num5 += block[j];
			num6 += num5;
		}
		if (block.Length < 65536)
		{
			num6 += (ulong)((long)num5 * (long)(65536 - block.Length));
		}
		BinaryPrimitives.WriteUInt64LittleEndian(destination, (num6 << 25) ^ num5);
		BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(8, destination.Length - 8), ((num3 & 0xFFFFFFFFu) << 32) | (num2 & 0xFFFFFFFFu));
	}

	public static byte[] WriteStored(ReadOnlySpan<byte> payload, int level = 7, int blockSize = 262144, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		using MemoryStream source = new MemoryStream(payload.ToArray(), writable: false);
		using MemoryStream memoryStream = new MemoryStream();
		WriteCompressed(memoryStream, source, payload.Length, level, blockSize, useHuffmanArrays: false, allowSubLiterals: false, allowStoredHalves: true, useHardwareReducedProfile: false, null, forceStoredBlocks: true, 1, format);
		return memoryStream.ToArray();
	}

	public static void WriteCompressed(Stream destination, Stream source, long sourceLength, int level = 7, int blockSize = 262144, bool useHuffmanArrays = true, bool allowSubLiterals = true, bool allowStoredHalves = true, bool useHardwareReducedProfile = false, string? hardwareReducedLibraryPath = null, bool forceStoredBlocks = false, int maxDegreeOfParallelism = -1, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		ArgumentNullException.ThrowIfNull(destination, "destination");
		ArgumentNullException.ThrowIfNull(source, "source");
		ArgumentOutOfRangeException.ThrowIfNegative(sourceLength, "sourceLength");
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSize, "blockSize");
		if (!destination.CanSeek || !destination.CanWrite)
		{
			throw new ArgumentException("Destination must be seekable and writable.", "destination");
		}
		if (!source.CanRead)
		{
			throw new ArgumentException("Source must be readable.", "source");
		}
		using ((useHardwareReducedProfile && !forceStoredBlocks) ? ProsperoReducedKrakenEncoder.BeginCompressionSession() : null)
		{
			if (format != ProsperoPfsCompressionFormat.Version2 && format != ProsperoPfsCompressionFormat.Version3)
			{
				throw new ArgumentOutOfRangeException("format", format, "PFS compression format must be Version2 or Version3.");
			}
			if (format == ProsperoPfsCompressionFormat.Version2)
			{
				WriteVersion2(destination, source, sourceLength, level, useHuffmanArrays, allowSubLiterals, allowStoredHalves, useHardwareReducedProfile, hardwareReducedLibraryPath, forceStoredBlocks, maxDegreeOfParallelism);
				return;
			}
			if (!ProsperoPfsDigest.IsSupported)
			{
				throw new PlatformNotSupportedException("SHA3-256 is required for the PS5 PFSv3 compression format but is not available on this host.");
			}
			Layout layout = ComputeLayout(sourceLength, blockSize);
			if (sourceLength > 17592186044415L || layout.Off7 + sourceLength > 17592186044415L)
			{
				throw new ArgumentOutOfRangeException("sourceLength", sourceLength, "The container would exceed the largest extent the block table can address.");
			}
			int num;
			byte[] array;
			byte[] digests;
			byte[] signatures;
			long position;
			checked
			{
				num = (int)layout.BlockCount;
				array = new byte[(int)layout.Sec3Size];
				digests = new byte[(int)layout.Sec4Size];
				signatures = new byte[(int)layout.Sec5Size];
				position = destination.Position;
			}
			destination.Seek(position + layout.Off7, SeekOrigin.Begin);
			long num2 = 0L;
			long num3 = 0L;
			int val = ((maxDegreeOfParallelism > 0) ? maxDegreeOfParallelism : Environment.ProcessorCount);
			if (forceStoredBlocks)
			{
				val = 1;
			}
			val = Math.Max(1, Math.Min(val, num));
			byte[][] batch = new byte[val][];
			ContainerBlock[] results = new ContainerBlock[val];
			int num4;
			for (int i = 0; i < num; i += num4)
			{
				num4 = 0;
				while (num4 < val && i + num4 < num)
				{
					byte[] array2;
					checked
					{
						int num5 = (int)Math.Min(blockSize, sourceLength - unchecked((long)checked(i + num4)) * unchecked((long)blockSize));
						if (num5 < 0)
						{
							num5 = 0;
						}
						array2 = new byte[num5];
						source.ReadExactly(array2, 0, num5);
					}
					batch[num4++] = array2;
				}
				int batchStart = i;
				if (num4 == 1)
				{
					results[0] = EncodeContainerBlock(batch[0], level, useHuffmanArrays, allowSubLiterals, allowStoredHalves, useHardwareReducedProfile, hardwareReducedLibraryPath, forceStoredBlocks, digests.AsSpan(batchStart * 32, 32), signatures.AsSpan(batchStart * 16, 16));
				}
				else
				{
					Parallel.For(0, num4, new ParallelOptions
					{
						MaxDegreeOfParallelism = val
					}, (int k) =>
					{
						results[k] = EncodeContainerBlock(batch[k], level, useHuffmanArrays, allowSubLiterals, allowStoredHalves, useHardwareReducedProfile, hardwareReducedLibraryPath, forceStoredBlocks, digests.AsSpan((batchStart + k) * 32, 32), signatures.AsSpan((batchStart + k) * 16, 16));
					});
				}
				for (int num6 = 0; num6 < num4; num6++)
				{
					ContainerBlock containerBlock = results[num6];
					int num7 = (batchStart + num6) * 16;
					BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(num7), (ulong)num2 | (containerBlock.Flags << 48));
					BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(num7 + 8), (ulong)num3 | (containerBlock.SizeHint << 44));
					if (containerBlock.Payload.Length != 0)
					{
						destination.Write(containerBlock.Payload);
					}
					num2 += containerBlock.Payload.Length;
					num3 += containerBlock.UncompressedSize;
					batch[num6] = Array.Empty<byte>();
				}
			}
			int num8 = num * 16;
			BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(num8), (ulong)num2);
			BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(num8 + 8), (ulong)sourceLength);
			long value = layout.Off7 + num2;
			byte[] array3 = new byte[checked((int)layout.Off7)];
			Span<byte> span = array3;
			BinaryPrimitives.WriteUInt32LittleEndian(span, 1129530960u);
			BinaryPrimitives.WriteUInt16LittleEndian(span[4..], 3);
			BinaryPrimitives.WriteUInt16LittleEndian(span[6..], 7);
			BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)blockSize);
			BinaryPrimitives.WriteUInt32LittleEndian(span[12..], 2050u);
			ulong value2 = 2 | ((ulong)(byte)(sbyte)level << 8) | 0x120000;
			BinaryPrimitives.WriteUInt64LittleEndian(span[16..], value2);
			BinaryPrimitives.WriteUInt64LittleEndian(span[24..], (ulong)sourceLength);
			BinaryPrimitives.WriteUInt64LittleEndian(span[32..], (ulong)value);
			WriteDirectoryEntry(span, 0, 1, layout.Off1, layout.Sec1Size);
			WriteDirectoryEntry(span, 1, 2, layout.Off2, layout.Sec2Size);
			WriteDirectoryEntry(span, 2, 3, layout.Off3, layout.Sec3Size);
			WriteDirectoryEntry(span, 3, 4, layout.Off4, layout.Sec4Size);
			WriteDirectoryEntry(span, 4, 5, layout.Off5, layout.Sec5Size);
			WriteDirectoryEntry(span, 5, 6, layout.Off6, 0L);
			WriteDirectoryEntry(span, 6, 7, layout.Off7, num2);
			byte[] gitHash = GitHash;
			int num9 = (int)layout.Off1;
			gitHash.CopyTo(span[num9..]);
			byte[] shuffleTable = ShuffleTable;
			num9 = (int)layout.Off2;
			shuffleTable.CopyTo(span[num9..]);
			num9 = (int)layout.Off3;
			array.CopyTo(span[num9..]);
			byte[] source2 = digests;
			num9 = (int)layout.Off4;
			source2.CopyTo(span[num9..]);
			byte[] source3 = signatures;
			num9 = (int)layout.Off5;
			source3.CopyTo(span[num9..]);
			byte[] source4 = ProsperoPfsDigest.ComputeFileDigest(span.Slice(8, 24), span.Slice((int)layout.Off2, (int)layout.Sec2Size), span.Slice((int)layout.Off3, (int)layout.Sec3Size), span.Slice((int)layout.Off4, (int)layout.Sec4Size));
			source4.CopyTo(span[40..]);
			long position2 = destination.Position;
			destination.Seek(position, SeekOrigin.Begin);
			destination.Write(array3);
			destination.Seek(position2, SeekOrigin.Begin);
		}
	}

	private static void WriteVersion2(Stream destination, Stream source, long sourceLength, int level, bool useHuffmanArrays, bool allowSubLiterals, bool allowStoredHalves, bool useHardwareReducedProfile, string? hardwareReducedLibraryPath, bool forceStoredBlocks, int maxDegreeOfParallelism)
	{
		long num = ((sourceLength == 0L) ? 0 : (checked(sourceLength + 131072 - 1) / 131072));
		if (num > uint.MaxValue)
		{
			throw new ArgumentOutOfRangeException("sourceLength");
		}
		int num2;
		int num4;
		long position;
		checked
		{
			num2 = (int)num;
			int num3 = (num2 + 1) * 8;
			num4 = Align(1024 + num3, 32);
			position = destination.Position;
		}
		destination.Seek(position + num4, SeekOrigin.Begin);
		int num5 = (num2 + 1) / 2;
		Version2Chunk[][] encodedBlocks = new Version2Chunk[Math.Max(1, num5)][];
		int val = ((maxDegreeOfParallelism > 0) ? maxDegreeOfParallelism : Environment.ProcessorCount);
		if (forceStoredBlocks)
		{
			val = 1;
		}
		val = Math.Max(1, Math.Min(val, Math.Max(1, num5)));
		byte[][] batch = new byte[val][];
		int num6;
		for (int i = 0; i < num5; i += num6)
		{
			num6 = 0;
			while (num6 < val && i + num6 < num5)
			{
				byte[] array;
				checked
				{
					int num7 = (int)Math.Min(262144L, sourceLength - unchecked((long)checked(i + num6)) * 262144L);
					array = new byte[num7];
					source.ReadExactly(array, 0, num7);
				}
				batch[num6++] = array;
			}
			int batchStart = i;
			if (num6 == 1)
			{
				Encode(0);
				continue;
			}
			Parallel.For(0, num6, new ParallelOptions
			{
				MaxDegreeOfParallelism = val
			}, Encode);
			void Encode(int item)
			{
				ReadOnlySpan<byte> readOnlySpan = batch[item];
				int length = readOnlySpan.Length;
				int num10 = Align(length, 131072);
				byte[] array5 = null;
				ReadOnlySpan<byte> data = readOnlySpan;
				if (length != num10)
				{
					array5 = new byte[num10];
					readOnlySpan.CopyTo(array5);
					data = array5;
				}
				EncodedBlock? encodedBlock;
				if ((data.Length == 0) | forceStoredBlocks)
				{
					encodedBlock = null;
				}
				else
				{
					encodedBlock = (useHardwareReducedProfile ? ProsperoReducedKrakenEncoder.EncodeBlock(data, level, hardwareReducedLibraryPath) : OodleKrakenEncoder.EncodeBlock(data, useHuffmanArrays, level, allowSubLiterals, allowStoredHalves));
				}
				if (encodedBlock.HasValue)
				{
					EncodedBlock valueOrDefault = encodedBlock.GetValueOrDefault();
					if (KeepSdkCompressedPayload(valueOrDefault.Payload.Length, data.Length))
					{
						int num11 = (valueOrDefault.MultiChunk ? valueOrDefault.FirstChunkCompSize : valueOrDefault.Payload.Length);
						int num12 = valueOrDefault.Payload.Length - num11;
						encodedBlocks[batchStart + item] = ((num12 != 0) ? new Version2Chunk[2]
						{
							new Version2Chunk(valueOrDefault.Payload[..num11], Math.Min(131072, length), checked((byte)((valueOrDefault.BoundaryFlags & 7) << 5))),
							new Version2Chunk(valueOrDefault.Payload[num11..], length - 131072, checked((byte)(((valueOrDefault.BoundaryFlags >> 4) & 7) << 5)))
						} : new Version2Chunk[1]
						{
							new Version2Chunk(valueOrDefault.Payload, length, checked((byte)((valueOrDefault.BoundaryFlags & 7) << 5)))
						});
						return;
					}
				}
				int num13 = ((data.Length <= 131072) ? 1 : 2);
				Version2Chunk[] array6 = new Version2Chunk[num13];
				for (int m = 0; m < num13; m++)
				{
					int num14 = m * 131072;
					int num15 = Math.Min(131072, data.Length - num14);
					int uncompressedSize = Math.Max(0, Math.Min(131072, length - num14));
					array6[m] = new Version2Chunk(data.Slice(num14, num15).ToArray(), uncompressedSize, (byte)((num15 < 131072) ? 192 : 128));
				}
				encodedBlocks[batchStart + item] = array6;
			}
		}
		ulong[] array2 = new ulong[num2 + 1];
		long num8 = num4;
		int num9 = 0;
		for (int j = 0; j < num5; j++)
		{
			Version2Chunk[] array3 = encodedBlocks[j];
			for (int k = 0; k < array3.Length; k++)
			{
				Version2Chunk version2Chunk = array3[k];
				array2[num9++] = checked((ulong)num8) | ((ulong)version2Chunk.Flags << 56);
				destination.Write(version2Chunk.Payload);
				num8 += version2Chunk.Payload.Length;
			}
		}
		array2[num2] = checked((ulong)num8) | 0x8000000000000000uL;
		byte[] array4 = new byte[num4];
		Span<byte> destination2 = array4;
		BinaryPrimitives.WriteUInt32LittleEndian(destination2, 1129530960u);
		BinaryPrimitives.WriteUInt32LittleEndian(destination2[4..], 2u);
		BinaryPrimitives.WriteUInt32LittleEndian(destination2[8..], 2u);
		BinaryPrimitives.WriteUInt32LittleEndian(destination2[12..], 131072u);
		BinaryPrimitives.WriteUInt32LittleEndian(destination2[16..], 32u);
		BinaryPrimitives.WriteUInt32LittleEndian(destination2[20..], checked((uint)num2));
		BinaryPrimitives.WriteUInt64LittleEndian(destination2[24..], checked((ulong)sourceLength));
		BinaryPrimitives.WriteUInt64LittleEndian(destination2[32..], checked((ulong)num8));
		destination2[40] = 2;
		destination2[41] = (byte)(sbyte)level;
		destination2[42] = 18;
		BinaryPrimitives.WriteUInt64LittleEndian(destination2[48..], 1024uL);
		BinaryPrimitives.WriteUInt64LittleEndian(destination2[64..], checked((ulong)num4));
		byte[] version2HeaderId = Version2HeaderId;
		version2HeaderId.CopyTo(destination2[120..]);
		for (int l = 0; l < array2.Length; l++)
		{
			int k = 1024 + l * 8;
			BinaryPrimitives.WriteUInt64LittleEndian(destination2[k..], array2[l]);
		}
		long position2 = destination.Position;
		destination.Seek(position, SeekOrigin.Begin);
		destination.Write(array4);
		destination.Seek(position2, SeekOrigin.Begin);
	}

	private static Layout ComputeLayout(long uncompressedSize, int blockSize)
	{
		long num = ((uncompressedSize == 0L) ? 1 : (checked(uncompressedSize + blockSize - 1) / blockSize));
		long num2 = GitHash.Length;
		long num3 = ShuffleTable.Length;
		long num4;
		long num5;
		long num6;
		long num7;
		checked
		{
			num4 = (num + 1) * 16;
			num5 = num * 32;
			num6 = num * 16;
			num7 = 184L;
		}
		long num8 = Align(num7 + num2, 8L);
		long num9 = Align(num8 + num3, 8L);
		long num10 = Align(num9 + num4, 8L);
		long num11 = Align(num10 + num5, 8L);
		long num12 = Align(num11 + num6, 8L);
		long off = Align(num12, 1024L);
		return new Layout(num, num2, num3, num4, num5, num6, num7, num8, num9, num10, num11, num12, off);
	}

	private static ContainerBlock EncodeContainerBlock(ReadOnlySpan<byte> block, int level, bool useHuffmanArrays, bool allowSubLiterals, bool allowStoredHalves, bool useHardwareReducedProfile, string? hardwareReducedLibraryPath, bool forceStoredBlocks, Span<byte> digest, Span<byte> signature)
	{
		ProsperoPfsDigest.ComputeBlockDigest(block, digest);
		WriteBlockSignature(signature, block);
		int length = block.Length;
		EncodedBlock? encodedBlock;
		if ((length == 0) | forceStoredBlocks)
		{
			encodedBlock = null;
		}
		else
		{
			encodedBlock = (useHardwareReducedProfile ? ProsperoReducedKrakenEncoder.EncodeBlock(block, level, hardwareReducedLibraryPath) : OodleKrakenEncoder.EncodeBlock(block, useHuffmanArrays, level, allowSubLiterals, allowStoredHalves));
		}
		if (encodedBlock.HasValue)
		{
			EncodedBlock valueOrDefault = encodedBlock.GetValueOrDefault();
			if (KeepSdkCompressedPayload(valueOrDefault.Payload.Length, length))
			{
				int num = (valueOrDefault.MultiChunk ? valueOrDefault.FirstChunkCompSize : valueOrDefault.Payload.Length);
				return new ContainerBlock(valueOrDefault.Payload, length, (ulong)valueOrDefault.BoundaryFlags, (ulong)Math.Min(Math.Max(num - 1, 0), 131071L));
			}
		}
		ulong flags = 0xCuL | (ulong)((length > 131072) ? 192 : 0);
		int num2 = Math.Min(length, 131072);
		return new ContainerBlock(block.ToArray(), length, flags, (ulong)Math.Min(Math.Max(num2 - 1, 0), 131071L));
	}

	public static void WriteStored(Stream destination, ReadOnlySpan<byte> payload, int level = 7, int blockSize = 262144, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		using MemoryStream source = new MemoryStream(payload.ToArray(), writable: false);
		WriteStored(destination, source, payload.Length, level, blockSize, format);
	}

	public static void WriteStored(Stream destination, Stream source, long sourceLength, int level = 7, int blockSize = 262144, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		WriteCompressed(destination, source, sourceLength, level, blockSize, useHuffmanArrays: false, allowSubLiterals: false, allowStoredHalves: true, useHardwareReducedProfile: false, null, forceStoredBlocks: true, 1, format);
	}

	public static byte[] WriteCompressed(ReadOnlySpan<byte> payload, int level = 7, int blockSize = 262144, bool useHuffmanArrays = true, bool allowSubLiterals = true, bool allowStoredHalves = true, bool useHardwareReducedProfile = false, string? hardwareReducedLibraryPath = null, bool forceStoredBlocks = false, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		using MemoryStream source = new MemoryStream(payload.ToArray(), writable: false);
		using MemoryStream memoryStream = new MemoryStream();
		WriteCompressed(memoryStream, source, payload.Length, level, blockSize, useHuffmanArrays, allowSubLiterals, allowStoredHalves, useHardwareReducedProfile, hardwareReducedLibraryPath, forceStoredBlocks, -1, format);
		return memoryStream.ToArray();
	}

	internal static void WriteDirectoryEntry(Span<byte> span, int index, ushort id, long offset, long size)
	{
		int num = 72 + index * 16;
		int num2 = num;
		BinaryPrimitives.WriteUInt16LittleEndian(span[num2..], id);
		num2 = num + 2;
		BinaryPrimitives.WriteUInt32LittleEndian(span[num2..], (uint)offset);
		num2 = num + 6;
		BinaryPrimitives.WriteUInt16LittleEndian(span[num2..], (ushort)(offset >> 32));
		num2 = num + 10;
		BinaryPrimitives.WriteUInt32LittleEndian(span[num2..], (uint)size);
		num2 = num + 14;
		BinaryPrimitives.WriteUInt16LittleEndian(span[num2..], (ushort)(size >> 32));
	}

	private static int Align(int value, int alignment)
	{
		return (value + alignment - 1) & ~(alignment - 1);
	}

	private static long Align(long value, long alignment)
	{
		return (value + alignment - 1) & ~(alignment - 1);
	}
}
