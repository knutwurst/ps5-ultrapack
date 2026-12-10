// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;

namespace LibUltraPkg.PFS.Compression;

public static class CompressedPfsFileWriter
{
	public const int DefaultBlockSize = 262144;

	public static byte[] WriteStored(ReadOnlySpan<byte> payload, int level = 7, int blockSize = 262144, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		return ProsperoCompressedPfsFileWriter.WriteStored(payload, level, blockSize, format);
	}

	public static void WriteStored(Stream destination, ReadOnlySpan<byte> payload, int level = 7, int blockSize = 262144, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		ProsperoCompressedPfsFileWriter.WriteStored(destination, payload, level, blockSize, format);
	}

	public static byte[] WriteCompressed(ReadOnlySpan<byte> payload, int level = 7, int blockSize = 262144, bool useHuffmanArrays = true, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		return ProsperoCompressedPfsFileWriter.WriteCompressed(payload, level, blockSize, useHuffmanArrays, allowSubLiterals: true, allowStoredHalves: true, useHardwareReducedProfile: false, null, forceStoredBlocks: false, format);
	}
}
