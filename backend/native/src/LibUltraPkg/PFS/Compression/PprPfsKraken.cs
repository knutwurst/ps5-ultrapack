// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LibUltraPkg.PFS.Compression.Oodle;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS.Compression;

public static class PprPfsKraken
{
	public const uint Magic = 1129530960u;

	public const uint Version = 2u;

	public const int BlockSize = 131072;

	public const int CompressionGroupSize = 262144;

	public const int DefaultLevel = 8;

	private const int HeaderSize = 1024;

	private const int TableAlignment = 32;

	private const ulong Low48Mask = 281474976710655uL;

	private const ulong GroupBoundaryFlag = 32768uL;

	private const ulong CompressedFlag = 16384uL;

	public static long UnpackFile(string inputPath, string outputPath)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(inputPath, "inputPath");
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		string fullPath = Path.GetFullPath(inputPath);
		string fullPath2 = Path.GetFullPath(outputPath);
		if (PathsEqual(fullPath, fullPath2))
		{
			throw new IOException("PFSC input and output paths must be different.");
		}
		string? obj = Path.GetDirectoryName(fullPath2) ?? Directory.GetCurrentDirectory();
		BuildFileIO.CreateDirectory(obj);
		string text = Path.Combine(obj, ".pfsc-unpack-" + Guid.NewGuid().ToString("N") + ".tmp");
		try
		{
			long result;
			using (FileStream source = BuildFileIO.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan))
			{
				using FileStream destination = BuildFileIO.Open(text, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1048576, FileOptions.SequentialScan);
				result = Unpack(source, 0L, destination);
			}
			BuildFileIO.Move(text, fullPath2, overwrite: true);
			return result;
		}
		finally
		{
			try
			{
				File.Delete(text);
			}
			catch
			{
			}
		}
	}

	public static long Unpack(Stream source, long containerOffset, Stream destination)
	{
		return Unpack(source, containerOffset, destination, CancellationToken.None, null);
	}

	public static long Unpack(Stream source, long containerOffset, Stream destination, CancellationToken cancellationToken, Action<long, long>? progress)
	{
		ArgumentNullException.ThrowIfNull(source, "source");
		ArgumentNullException.ThrowIfNull(destination, "destination");
		ArgumentOutOfRangeException.ThrowIfNegative(containerOffset, "containerOffset");
		if (!source.CanRead || !source.CanSeek)
		{
			throw new ArgumentException("Source stream must be readable and seekable.", "source");
		}
		if (!destination.CanWrite)
		{
			throw new ArgumentException("Destination stream must be writable.", "destination");
		}
		if (containerOffset > source.Length - 128)
		{
			throw new InvalidDataException("PFSC header extends past the source stream.");
		}
		byte[] array = new byte[128];
		source.Position = containerOffset;
		ReadExactly(source, array, array.Length);
		ReadOnlySpan<byte> readOnlySpan = array;
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan[4..]);
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan[8..]);
		uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan[12..]);
		uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan[16..]);
		int num6;
		long num7;
		long num8;
		long num9;
		long num10;
		checked
		{
			num6 = (int)BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan[20..]);
			num7 = (long)BinaryPrimitives.ReadUInt64LittleEndian(readOnlySpan[24..]);
			num8 = (long)BinaryPrimitives.ReadUInt64LittleEndian(readOnlySpan[32..]);
			num9 = (long)BinaryPrimitives.ReadUInt64LittleEndian(readOnlySpan[48..]);
			num10 = (long)BinaryPrimitives.ReadUInt64LittleEndian(readOnlySpan[64..]);
			if (num != 1129530960 || num2 != 2 || num3 != 2 || num4 != 131072 || num5 != 32)
			{
				throw new InvalidDataException($"Unsupported PFSC header: magic=0x{num:X8}, version={num2}, algorithm={num3}, block=0x{num4:X}.");
			}
		}
		if (num6 != Math.Max(1L, (num7 + 131072 - 1) / 131072) && !(num6 == 0 && num7 == 0))
		{
			throw new InvalidDataException("PFSC block count does not match the logical size.");
		}
		long num11 = Align(1024 + checked(unchecked((long)checked(num6 + 1)) * 8L), 32);
		if (num9 != 1024 || num10 != num11 || num8 < num10 || num8 > source.Length - containerOffset)
		{
			throw new InvalidDataException("PFSC offset table or data offset is invalid.");
		}
		byte[] array2 = new byte[checked((num6 + 1) * 8)];
		source.Position = containerOffset + num9;
		ReadExactly(source, array2, array2.Length);
		if (BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan(num6 * 8)) != (ulong)(long.MinValue | num8))
		{
			throw new InvalidDataException("PFSC final offset-table entry is invalid.");
		}
		byte[] array3 = new byte[262144];
		long num12 = 0L;
		progress?.Invoke(0L, num7);
		int num13 = 0;
		while (num13 < num6)
		{
			cancellationToken.ThrowIfCancellationRequested();
			ulong num14 = BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan(num13 * 8));
			ulong num15 = BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan((num13 + 1) * 8));
			long num16;
			long num17;
			ushort num18;
			checked
			{
				num16 = (long)(num14 & 0xFFFFFFFFFFFFL);
				num17 = (long)(num15 & 0xFFFFFFFFFFFFL);
				if (num16 < num10 || num17 < num16 || num17 > num8)
				{
					throw new InvalidDataException($"PFSC block {num13} has an invalid stored range.");
				}
				num18 = (ushort)(num14 >> 48);
			}
			if (((ulong)num18 & 0x4000uL) != 0)
			{
				bool flag = (ulong)num18 == 49152;
				bool flag2 = num13 + 1 < num6 && (ulong)(ushort)(num15 >> 48) == 16384;
				if (!flag)
				{
					throw new InvalidDataException($"PFSC block {num13} is an orphaned Kraken continuation.");
				}
				int num19 = ((!flag2) ? 1 : 2);
				int num21;
				checked
				{
					long num20 = (long)(BinaryPrimitives.ReadUInt64LittleEndian(array2.AsSpan(unchecked((num13 + num19) * 8))) & 0xFFFFFFFFFFFFL);
					if (num20 <= num16 || num20 > num8)
					{
						throw new InvalidDataException($"PFSC Kraken group at block {num13} has an invalid stored range.");
					}
					byte[] array4 = new byte[(int)(num20 - num16)];
					source.Position = unchecked(containerOffset + num16);
					ReadExactly(source, array4, array4.Length);
					num21 = (int)Math.Min(unchecked((long)num19) * 131072L, num7 - num12);
					int flags = ((num19 == 2) ? 34 : 2);
					int firstChunkComp = ((num19 == 2) ? ((int)(num17 - num16)) : 0);
					Span<byte> span = array3.AsSpan(0, num21);
					KrakenDecodeStatus krakenDecodeStatus = KrakenDecoder.DecodeBlock(array4, flags, firstChunkComp, span);
					if (krakenDecodeStatus != KrakenDecodeStatus.Success)
					{
						throw new InvalidDataException($"PFSC Kraken group at block {num13} decode failed ({krakenDecodeStatus}).");
					}
					destination.Write(span);
				}
				num12 += num21;
				progress?.Invoke(num12, num7);
				num13 += num19;
				continue;
			}
			if ((ulong)num18 != 32768)
			{
				throw new InvalidDataException($"PFSC block {num13} has unsupported flags 0x{num18:X4}.");
			}
			int num22;
			int num23;
			byte[] array5;
			checked
			{
				num22 = (int)(num17 - num16);
				num23 = (int)Math.Min(131072L, num7 - num12);
				array5 = new byte[num22];
			}
			source.Position = containerOffset + num16;
			ReadExactly(source, array5, array5.Length);
			if (num7 == 0L && num13 == 0)
			{
				if (num22 != 131072 || Array.Exists(array5, (byte value) => value != 0))
				{
					throw new InvalidDataException("An empty PFSC file must contain one stored zero block.");
				}
			}
			else
			{
				if (num22 != num23)
				{
					throw new InvalidDataException($"PFSC block {num13} stored size does not match its logical size.");
				}
				destination.Write(array5);
			}
			num12 += num23;
			progress?.Invoke(num12, num7);
			num13++;
		}
		if (num12 != num7)
		{
			throw new InvalidDataException($"PFSC produced {num12:N0} bytes, expected {num7:N0} bytes.");
		}
		return num12;
	}

	private static void ReadExactly(Stream source, byte[] buffer, int count)
	{
		int num;
		for (int i = 0; i < count; i += num)
		{
			num = source.Read(buffer, i, count - i);
			if (num == 0)
			{
				throw new InvalidDataException("Source stream ended before the declared logical length.");
			}
		}
	}

	private static long Align(long value, int alignment)
	{
		checked
		{
			return unchecked(checked(value + alignment - 1) / alignment) * alignment;
		}
	}

	private static bool PathsEqual(string left, string right)
	{
		return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
	}
}
