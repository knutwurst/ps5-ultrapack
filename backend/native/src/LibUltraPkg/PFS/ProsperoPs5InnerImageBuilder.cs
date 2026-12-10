// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibUltraPkg.PFS.Compression;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPs5InnerImageBuilder
{
	public const int BlockSize = 65536;

	public const int CompressBlockSize = 262144;

	private static long AlignUp(long v, long a)
	{
		return (v + a - 1) & ~(a - 1);
	}

	public static byte[] CompressPayload(byte[] raw, bool storeRaw)
	{
		ProsperoCompressedPfsFile compressedFile;
		return CompressPayload(raw, storeRaw, out compressedFile);
	}

	public static byte[] CompressPayload(byte[] raw, bool storeRaw, out ProsperoCompressedPfsFile? compressedFile, int compressionLevel = 7, bool useReducedOodle = true, bool useBuiltInKraken = false, string? publishingToolsLibraryPath = null, int blockSize = 262144, ProsperoPfsShufflePattern shufflePattern = ProsperoPfsShufflePattern.None)
	{
		if ((blockSize < 131072 || blockSize > 262144) ? true : false)
		{
			throw new ArgumentOutOfRangeException("blockSize", "Compression block size must be from 128 through 256 KiB.");
		}
		if (!Enum.IsDefined(shufflePattern) || shufflePattern == ProsperoPfsShufflePattern.Invalid)
		{
			throw new ArgumentOutOfRangeException("shufflePattern");
		}
		if (ProsperoPfsShuffle.IsPredictive(shufflePattern))
		{
			throw new ArgumentException("Predictive shuffle aliases must be resolved per block by ProsperoPs5InnerImageAssembler.", "shufflePattern");
		}
		compressedFile = null;
		if (storeRaw)
		{
			return raw;
		}
		ProsperoCompressedPfsFile prosperoCompressedPfsFile = ProsperoCompressedPfsFile.Parse(ProsperoCompressedPfsFileWriter.WriteCompressed(ApplyBlockShuffle(raw, blockSize, shufflePattern), compressionLevel, blockSize, useHuffmanArrays: true, useBuiltInKraken, useBuiltInKraken, !useBuiltInKraken, publishingToolsLibraryPath, !useReducedOodle && !useBuiltInKraken));
		using MemoryStream memoryStream = new MemoryStream();
		foreach (ProsperoPfsBlock block in prosperoCompressedPfsFile.Blocks)
		{
			byte[] array = block.CompressedData.ToArray();
			memoryStream.Write(array, 0, array.Length);
		}
		byte[] result = memoryStream.ToArray();
		if (prosperoCompressedPfsFile.Blocks.All((ProsperoPfsBlock block) => block.IsStored) && shufflePattern == ProsperoPfsShufflePattern.None)
		{
			return raw;
		}
		compressedFile = prosperoCompressedPfsFile;
		return result;
	}

	private static byte[] ApplyBlockShuffle(byte[] raw, int blockSize, ProsperoPfsShufflePattern shufflePattern)
	{
		if (shufflePattern == ProsperoPfsShufflePattern.None)
		{
			return raw;
		}
		byte[] array = new byte[raw.Length];
		for (int i = 0; i < raw.Length; i += blockSize)
		{
			int length = Math.Min(blockSize, raw.Length - i);
			ProsperoPfsShuffle.ShufflePfsBlock(raw.AsSpan(i, length), shufflePattern).CopyTo(array, i);
		}
		return array;
	}

	public byte[] Build(IReadOnlyList<ProsperoPs5InnerPayload> payloads)
	{
		using MemoryStream memoryStream = new MemoryStream();
		Write(memoryStream, payloads);
		return memoryStream.ToArray();
	}

	public long Write(Stream output, IReadOnlyList<ProsperoPs5InnerPayload> payloads)
	{
		ArgumentNullException.ThrowIfNull(output, "output");
		ArgumentNullException.ThrowIfNull(payloads, "payloads");
		if (!output.CanWrite || !output.CanSeek)
		{
			throw new ArgumentException("Inner-image output must be writable and seekable.", "output");
		}
		output.Position = 0L;
		output.SetLength(0L);
		long num = 0L;
		foreach (ProsperoPs5InnerPayload payload in payloads)
		{
			ArgumentNullException.ThrowIfNull(payload, "payload");
			byte[] array = CompressPayload(payload.Data, payload.StoreRaw);
			if (payload.BlockAligned)
			{
				num = AlignUp(num, 65536L);
			}
			output.Position = num;
			output.Write(array);
			num = checked(num + array.LongLength);
			if (payload.BlockAlignedAfter)
			{
				num = AlignUp(num, 65536L);
			}
		}
		output.SetLength(num);
		output.Position = 0L;
		return num;
	}
}
