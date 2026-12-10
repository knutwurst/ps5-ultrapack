// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.IO;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS.Compression;

public static class ProsperoCompressedPfsImage
{
	public const int DefaultBlockSize = 262144;

	public const int DefaultLevel = 7;

	private const uint PfscMagic = 1129530960u;

	public static void PackTo(Stream destination, Stream source, long sourceLength, int level = 7, int blockSize = 262144, int maxDegreeOfParallelism = -1, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		ProsperoCompressedPfsFileWriter.WriteCompressed(destination, source, sourceLength, level, blockSize, useHuffmanArrays: true, allowSubLiterals: true, allowStoredHalves: true, useHardwareReducedProfile: false, null, forceStoredBlocks: false, maxDegreeOfParallelism, format);
	}

	private static (int BlockSize, int BlockCount, int CompressedBlocks) ReadBlockStatistics(string containerPath)
	{
		using FileStream fileStream = BuildFileIO.Open(containerPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan);
		Span<byte> buffer = stackalloc byte[184];
		fileStream.ReadExactly(buffer);
		if (BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]) == 2)
		{
			int num;
			long num2;
			byte[] array;
			checked
			{
				num = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer[20..]);
				num2 = (long)BinaryPrimitives.ReadUInt64LittleEndian(buffer[24..]);
				long offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(buffer[48..]);
				array = new byte[(num + 1) * 8];
				fileStream.Seek(offset, SeekOrigin.Begin);
				fileStream.ReadExactly(array);
			}
			int num3 = (num + 1) / 2;
			int num4 = 0;
			for (int i = 0; i < num3; i++)
			{
				int num5 = i * 2;
				int num6 = Math.Min(2, num - num5);
				ulong num7 = BinaryPrimitives.ReadUInt64LittleEndian(array.AsSpan(num5 * 8)) & 0xFFFFFFFFFFFFFFL;
				ulong num8 = BinaryPrimitives.ReadUInt64LittleEndian(array.AsSpan((num5 + num6) * 8)) & 0xFFFFFFFFFFFFFFL;
				long num9 = (long)i * 262144L;
				long num10 = Math.Min(262144L, num2 - num9);
				if (num8 - num7 != (ulong)num10)
				{
					num4++;
				}
			}
			return (BlockSize: 262144, BlockCount: num3, CompressedBlocks: num4);
		}
		int item;
		checked
		{
			item = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer[8..]);
		}
		int val = BinaryPrimitives.ReadUInt16LittleEndian(buffer[6..]);
		long offset2 = 0L;
		long num11 = 0L;
		for (int j = 0; j < Math.Min(val, 7); j++)
		{
			int num12 = 72 + j * 16;
			int num13 = num12;
			if (BinaryPrimitives.ReadUInt16LittleEndian(buffer[num13..]) == 3)
			{
				num13 = num12 + 2;
				ulong num14 = BinaryPrimitives.ReadUInt32LittleEndian(buffer[num13..]);
				num13 = num12 + 6;
				offset2 = (long)(num14 | ((ulong)BinaryPrimitives.ReadUInt16LittleEndian(buffer[num13..]) << 32));
				num13 = num12 + 10;
				ulong num15 = BinaryPrimitives.ReadUInt32LittleEndian(buffer[num13..]);
				num13 = num12 + 14;
				num11 = (long)(num15 | ((ulong)BinaryPrimitives.ReadUInt16LittleEndian(buffer[num13..]) << 32));
			}
		}
		if (num11 < 32)
		{
			return (BlockSize: item, BlockCount: 0, CompressedBlocks: 0);
		}
		int num16 = checked((int)unchecked(num11 / 16)) - 1;
		byte[] array2 = new byte[checked((int)num11)];
		fileStream.Seek(offset2, SeekOrigin.Begin);
		fileStream.ReadExactly(array2);
		int num17 = 0;
		for (int k = 0; k < num16; k++)
		{
			ulong num18 = BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan(k * 16));
			ulong num19 = BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan(k * 16 + 8));
			ulong num20 = BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan((k + 1) * 16));
			ulong num21 = BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan((k + 1) * 16 + 8));
			ulong num22 = (num20 & 0xFFFFFFFFFFFL) - (num18 & 0xFFFFFFFFFFFL);
			ulong num23 = (num21 & 0xFFFFFFFFFFFL) - (num19 & 0xFFFFFFFFFFFL);
			if (num22 != num23)
			{
				num17++;
			}
		}
		return (BlockSize: item, BlockCount: num16, CompressedBlocks: num17);
	}

	public static byte[] Pack(ReadOnlySpan<byte> image, int level = 7, int blockSize = 262144, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		return ProsperoCompressedPfsFileWriter.WriteCompressed(image, level, blockSize, useHuffmanArrays: true, allowSubLiterals: true, allowStoredHalves: true, useHardwareReducedProfile: false, null, forceStoredBlocks: false, format);
	}

	public static byte[] PackStored(ReadOnlySpan<byte> image, int level = 7, int blockSize = 262144, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		return ProsperoCompressedPfsFileWriter.WriteStored(image, level, blockSize, format);
	}

	public static ProsperoCompressedPfsImageResult PackFile(string inputImagePath, string outputPath, int level = 7, int blockSize = 262144, Action<string>? logger = null, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(inputImagePath, "inputImagePath");
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSize, "blockSize");
		if (!File.Exists(inputImagePath))
		{
			throw new FileNotFoundException("Input image was not found.", inputImagePath);
		}
		Action<string> action = logger ?? ((Action<string>)((string _) =>
		{
		}));
		long length = new FileInfo(inputImagePath).Length;
		string directoryName = Path.GetDirectoryName(Path.GetFullPath(outputPath));
		if (!string.IsNullOrEmpty(directoryName))
		{
			BuildFileIO.CreateDirectory(directoryName);
		}
		action($"Packing {Path.GetFileName(inputImagePath)} ({length:N0} bytes) into a PS5 Kraken PFSv{(int)format} image...");
		using (FileStream source = BuildFileIO.Open(inputImagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan))
		{
			using FileStream destination = BuildFileIO.Open(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1048576, FileOptions.SequentialScan);
			ProsperoCompressedPfsFileWriter.WriteCompressed(destination, source, length, level, blockSize, useHuffmanArrays: true, allowSubLiterals: true, allowStoredHalves: true, useHardwareReducedProfile: false, null, forceStoredBlocks: false, -1, format);
		}
		(int, int, int) tuple = ReadBlockStatistics(outputPath);
		ProsperoCompressedPfsImageResult prosperoCompressedPfsImageResult = new ProsperoCompressedPfsImageResult
		{
			OutputPath = outputPath,
			RawSize = length,
			EncodedSize = new FileInfo(outputPath).Length,
			BlockSize = tuple.Item1,
			BlockCount = tuple.Item2,
			CompressedBlocks = tuple.Item3
		};
		if (prosperoCompressedPfsImageResult.StoredRaw)
		{
			action("Compression produced no benefit; every block was stored uncompressed.");
		}
		else
		{
			action($"Done: {prosperoCompressedPfsImageResult.EncodedSize:N0} bytes ({prosperoCompressedPfsImageResult.GainPercent:F1}% saved, {prosperoCompressedPfsImageResult.CompressedBlocks}/{prosperoCompressedPfsImageResult.BlockCount} blocks compressed).");
		}
		return prosperoCompressedPfsImageResult;
	}

	public static byte[] Unpack(byte[] container)
	{
		ArgumentNullException.ThrowIfNull(container, "container");
		return ProsperoCompressedPfsFile.Parse(container).Decompress();
	}

	public static long UnpackFile(string inputPath, string outputPath, Action<string>? logger = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(inputPath, "inputPath");
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		if (!File.Exists(inputPath))
		{
			throw new FileNotFoundException("Container was not found.", inputPath);
		}
		Action<string>? obj = logger ?? ((Action<string>)((string _) =>
		{
		}));
		byte[] array = File.ReadAllBytes(inputPath);
		if (!IsScePfsImage(array))
		{
			throw new InvalidDataException("The input file is not a PFSv2/PFSv3 compressed image (wrong magic/version).");
		}
		byte[] array2 = Unpack(array);
		string directoryName = Path.GetDirectoryName(Path.GetFullPath(outputPath));
		if (!string.IsNullOrEmpty(directoryName))
		{
			BuildFileIO.CreateDirectory(directoryName);
		}
		BuildFileIO.WriteAllBytes(outputPath, array2);
		obj($"Unpacked {array2.Length:N0} bytes to {Path.GetFileName(outputPath)}.");
		return array2.LongLength;
	}

	public static bool IsScePfsImage(ReadOnlySpan<byte> data)
	{
		if (data.Length < 8)
		{
			return false;
		}
		if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 1129530960)
		{
			return false;
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
		if (num == 2)
		{
			return true;
		}
		ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
		if (num == 3)
		{
			return num2 == 7;
		}
		return false;
	}

	public static bool IsScePfsImageFile(string path)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path, "path");
		using FileStream fileStream = File.OpenRead(path);
		Span<byte> span = stackalloc byte[8];
		return fileStream.Read(span) == span.Length && IsScePfsImage(span);
	}

	public static bool ValidateRoundTrip(ReadOnlySpan<byte> image, int level = 7, int blockSize = 262144, ProsperoPfsCompressionFormat format = ProsperoPfsCompressionFormat.Version3)
	{
		byte[] array = Pack(image, level, blockSize, format);
		if (!IsScePfsImage(array))
		{
			return false;
		}
		return ProsperoCompressedPfsFile.Parse(array).Decompress().AsSpan()
			.SequenceEqual(image);
	}
}
