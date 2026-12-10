// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public static class PfscEncoder
{
	private sealed class EncodeBatch : IDisposable
	{
		internal readonly byte[][] Blocks;

		internal readonly MemoryStream[] Compressed;

		internal readonly int[] SourceLengths;

		internal readonly EncodedBlock[] Results;

		internal long First;

		internal int Count;

		internal EncodeBatch(int workers, int blockSize)
		{
			Blocks = new byte[workers][];
			Compressed = new MemoryStream[workers];
			SourceLengths = new int[workers];
			Results = new EncodedBlock[workers];
			try
			{
				for (int i = 0; i < workers; i++)
				{
					Blocks[i] = new byte[blockSize];
					Compressed[i] = new MemoryStream(blockSize);
				}
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		public void Dispose()
		{
			MemoryStream[] compressed = Compressed;
			for (int i = 0; i < compressed.Length; i++)
			{
				compressed[i]?.Dispose();
			}
		}
	}

	private readonly record struct EncodedBlock(byte[] Data, int StoredLength, int SourceLength, bool IsCompressed);

	public const uint Magic = 1129530960u;

	private const int BlockOffsetsOffset = 1024;

	private const int InitialDataOffset = 65536;

	private const int OffsetEntrySize = 8;

	private const int Unk8 = 6;

	public static long HeaderSize(long blockCount, int blockSize)
	{
		if (blockCount < 0)
		{
			throw new ArgumentOutOfRangeException("blockCount");
		}
		if (blockSize <= 0 || (blockSize & (blockSize - 1)) != 0)
		{
			throw new ArgumentOutOfRangeException("blockSize", "PFSC block size must be a positive power of two.");
		}
		long num = checked((blockCount + 1) * 8);
		long num2 = 64512L;
		long num3 = Math.Max(0L, num - num2);
		long num4 = ((num3 > 0) ? ((num3 + blockSize - 1) / blockSize) : 0);
		return checked(65536 + num4 * blockSize);
	}

	public static byte[] Encode(byte[] raw, PfscEncoderOptions? options, out PfscEncodeStats stats)
	{
		ArgumentNullException.ThrowIfNull(raw, "raw");
		using MemoryStream input = new MemoryStream(raw, writable: false);
		using MemoryStream memoryStream = new MemoryStream();
		stats = Encode(input, raw.Length, memoryStream, options);
		return stats.StoredRaw ? raw : memoryStream.ToArray();
	}

	public static PfscEncodeStats Encode(Stream input, long length, Stream output, PfscEncoderOptions? options = null, Action<long>? progress = null)
	{
		ArgumentNullException.ThrowIfNull(input, "input");
		ArgumentNullException.ThrowIfNull(output, "output");
		if (input == output)
		{
			throw new ArgumentException("Input and output must be different streams.", "output");
		}
		if (length < 0)
		{
			throw new ArgumentOutOfRangeException("length");
		}
		if (options == null)
		{
			options = new PfscEncoderOptions();
		}
		options.Validate();
		if (!input.CanRead)
		{
			throw new ArgumentException("Input stream must be readable.", "input");
		}
		if (!input.CanSeek)
		{
			throw new ArgumentException("Input stream must be seekable so a non-beneficial PFSC encode can fall back to raw data.", "input");
		}
		if (!output.CanWrite)
		{
			throw new ArgumentException("Output stream must be writable.", "output");
		}
		if (!output.CanSeek)
		{
			throw new ArgumentException("Output stream must be seekable.", "output");
		}
		long position = input.Position;
		if (length > input.Length - position)
		{
			throw new EndOfStreamException("The requested PFSC input length exceeds the remaining stream data.");
		}
		int blockSize = options.BlockSize;
		if (length == 0L || length < options.MinCompressSize)
		{
			CopyExact(input, output, length);
			return new PfscEncodeStats
			{
				RawSize = length,
				EncodedSize = length,
				BlockCount = 0L,
				CompressedBlocks = 0L,
				StoredRaw = true
			};
		}
		long blockCount = checked(length + blockSize - 1) / blockSize;
		long num = HeaderSize(blockCount, blockSize);
		long position2 = output.Position;
		if (blockCount >= int.MaxValue)
		{
			throw new ArgumentOutOfRangeException("length", "PFSC block count exceeds the supported table size.");
		}
		long[] offsets = new long[checked((int)blockCount + 1)];
		offsets[0] = num;
		output.Position = position2 + num;
		long compressedBlocks = 0L;
		long produced = 0L;
		int requiredSavings = checked(blockSize * options.ThresholdGain + 99) / 100;
		int workers;
		ParallelOptions parallelOptions;
		long nextBlock;
		if (options.MaxDegreeOfParallelism == 1 || blockCount == 1)
		{
			byte[] array = new byte[blockSize];
			using MemoryStream memoryStream = new MemoryStream(blockSize);
			for (long num2 = 0L; num2 < blockCount; num2++)
			{
				int num3 = checked((int)Math.Min(blockSize, length - produced));
				int num4 = ReadUpTo(input, array, 0, num3);
				if (num4 != num3)
				{
					throw new EndOfStreamException("Unexpected end of input while encoding a PFSC block.");
				}
				if (num4 < blockSize)
				{
					Array.Clear(array, num4, blockSize - num4);
				}
				int num5 = Deflate(array, blockSize, options.CompressionLevel, options.ZlibLevel, memoryStream);
				int num6;
				if (num5 < blockSize && num5 <= blockSize - requiredSavings)
				{
					output.Write(memoryStream.GetBuffer(), 0, num5);
					num6 = num5;
					compressedBlocks++;
				}
				else
				{
					output.Write(array, 0, blockSize);
					num6 = blockSize;
				}
				offsets[checked((int)num2 + 1)] = offsets[checked((int)num2)] + num6;
				produced += num4;
				progress?.Invoke(produced);
			}
		}
		else
		{
			workers = (int)Math.Min(options.MaxDegreeOfParallelism, blockCount);
			bool flag = blockCount >= 3L * (long)workers;
			EncodeBatch[] array2 = new EncodeBatch[(!flag) ? 1 : 3];
			parallelOptions = new ParallelOptions
			{
				MaxDegreeOfParallelism = workers
			};
			nextBlock = 0L;
			try
			{
				for (int i = 0; i < array2.Length; i++)
				{
					array2[i] = new EncodeBatch(workers, blockSize);
				}
				if (flag)
				{
					OrderedBatchPipeline.Run(array2, ReadBatch, CompressBatch, WriteBatch);
				}
				else
				{
					while (ReadBatch(array2[0]))
					{
						CompressBatch(array2[0]);
						WriteBatch(array2[0]);
					}
				}
			}
			finally
			{
				EncodeBatch[] array3 = array2;
				for (int j = 0; j < array3.Length; j++)
				{
					array3[j]?.Dispose();
				}
			}
		}
		long num7 = offsets[checked((int)blockCount)];
		if (compressedBlocks == 0L || num7 >= length)
		{
			output.Position = position2;
			output.SetLength(position2);
			input.Position = position;
			CopyExact(input, output, length);
			return new PfscEncodeStats
			{
				RawSize = length,
				EncodedSize = length,
				BlockCount = blockCount,
				CompressedBlocks = 0L,
				StoredRaw = true
			};
		}
		output.Position = position2;
		WriteHeader(output, blockSize, num, blockCount, offsets);
		output.Position = position2 + num7;
		output.SetLength(position2 + num7);
		return new PfscEncodeStats
		{
			RawSize = length,
			EncodedSize = num7,
			BlockCount = blockCount,
			CompressedBlocks = compressedBlocks,
			StoredRaw = false
		};
		void CompressBatch(EncodeBatch batch)
		{
			Parallel.For(0, batch.Count, parallelOptions, (int k) =>
			{
				batch.Results[k] = EncodeBlock(batch.Blocks[k], batch.SourceLengths[k], blockSize, requiredSavings, options.CompressionLevel, options.ZlibLevel, batch.Compressed[k]);
			});
		}
		bool ReadBatch(EncodeBatch batch)
		{
			if (nextBlock == blockCount)
			{
				return false;
			}
			batch.First = nextBlock;
			batch.Count = (int)Math.Min(workers, blockCount - nextBlock);
			for (int k = 0; k < batch.Count; k++)
			{
				int num8 = (int)Math.Min(blockSize, length - (nextBlock + k) * blockSize);
				int num9 = ReadUpTo(input, batch.Blocks[k], 0, num8);
				if (num9 != num8)
				{
					throw new EndOfStreamException("Unexpected end of input while encoding a PFSC block.");
				}
				if (num9 < blockSize)
				{
					Array.Clear(batch.Blocks[k], num9, blockSize - num9);
				}
				batch.SourceLengths[k] = num9;
			}
			nextBlock += batch.Count;
			return true;
		}
		void WriteBatch(EncodeBatch batch)
		{
			for (int k = 0; k < batch.Count; k++)
			{
				EncodedBlock encodedBlock = batch.Results[k];
				output.Write(encodedBlock.Data, 0, encodedBlock.StoredLength);
				int num8 = checked((int)batch.First + k);
				offsets[num8 + 1] = offsets[num8] + encodedBlock.StoredLength;
				if (encodedBlock.IsCompressed)
				{
					compressedBlocks++;
				}
				produced += encodedBlock.SourceLength;
				progress?.Invoke(produced);
			}
		}
	}

	private static void WriteHeader(Stream s, int blockSize, long headerSize, long blockCount, IReadOnlyList<long> offsets)
	{
		long position = s.Position;
		s.WriteUInt32LE(1129530960u);
		s.WriteInt32LE(0);
		s.WriteInt32LE(6);
		s.WriteInt32LE(blockSize);
		s.WriteInt64LE(blockSize);
		s.WriteInt64LE(1024L);
		s.WriteInt64LE(headerSize);
		s.WriteInt64LE(blockCount * blockSize);
		s.Position = position + 1024;
		for (long num = 0L; num <= blockCount; num++)
		{
			s.WriteInt64LE(offsets[(int)num]);
		}
	}

	private static int Deflate(byte[] data, int count, CompressionLevel level, int? zlibLevel, MemoryStream destination)
	{
		destination.Position = 0L;
		destination.SetLength(0L);
		using (ZLibStream zLibStream = (zlibLevel.HasValue ? new ZLibStream(destination, new ZLibCompressionOptions
		{
			CompressionLevel = zlibLevel.Value
		}, leaveOpen: true) : new ZLibStream(destination, level, leaveOpen: true)))
		{
			zLibStream.Write(data, 0, count);
		}
		return checked((int)destination.Length);
	}

	private static EncodedBlock EncodeBlock(byte[] block, int sourceLength, int blockSize, int requiredSavings, CompressionLevel level, int? zlibLevel, MemoryStream compressed)
	{
		int num = Deflate(block, blockSize, level, zlibLevel, compressed);
		if (num >= blockSize || num > blockSize - requiredSavings)
		{
			return new EncodedBlock(block, blockSize, sourceLength, IsCompressed: false);
		}
		return new EncodedBlock(compressed.GetBuffer(), num, sourceLength, IsCompressed: true);
	}

	private static int ReadUpTo(Stream s, byte[] buffer, int offset, int count)
	{
		int i;
		int num;
		for (i = 0; i < count; i += num)
		{
			num = s.Read(buffer, offset + i, count - i);
			if (num == 0)
			{
				break;
			}
		}
		return i;
	}

	private static void CopyExact(Stream input, Stream output, long count)
	{
		if (count <= 0)
		{
			return;
		}
		byte[] array = new byte[Math.Min(count, 1048576L)];
		long num = count;
		while (num > 0)
		{
			int count2 = (int)Math.Min(num, array.Length);
			int num2 = ReadUpTo(input, array, 0, count2);
			if (num2 == 0)
			{
				throw new EndOfStreamException("Unexpected end of input while copying raw payload.");
			}
			output.Write(array, 0, num2);
			num -= num2;
		}
	}

	public static bool ShouldSkipExecutableCompression(string fileName, string relativePath)
	{
		string text = (fileName ?? string.Empty).ToLowerInvariant();
		string text2 = (relativePath ?? string.Empty).ToLowerInvariant().Replace('\\', '/');
		if ((!text.StartsWith("eboot", StringComparison.Ordinal) || !text.EndsWith(".bin", StringComparison.Ordinal)) && (!text.StartsWith("param", StringComparison.Ordinal) || !text.EndsWith(".sfx", StringComparison.Ordinal)) && !text.EndsWith(".prx", StringComparison.Ordinal) && !text.EndsWith(".sprx", StringComparison.Ordinal) && !text.EndsWith(".json", StringComparison.Ordinal) && !text.EndsWith(".txt", StringComparison.Ordinal) && !text.EndsWith(".png", StringComparison.Ordinal) && !text.EndsWith("keystone", StringComparison.Ordinal) && !text2.Contains("sce_module", StringComparison.Ordinal))
		{
			return text2.Contains("sce_sys", StringComparison.Ordinal);
		}
		return true;
	}
}
