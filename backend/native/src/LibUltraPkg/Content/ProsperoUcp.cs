// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace LibUltraPkg.Content;

public static class ProsperoUcp
{
	public const uint Magic = 2989016586u;

	public const uint Version = 1u;

	private const int HeaderSize = 96;

	private const int EntryRecordSize = 64;

	private const int NameFieldSize = 32;

	private const int CountOffset = 16;

	private const int RecordSizeOffset = 20;

	private const int DigestOffset = 28;

	private const int DigestSize = 20;

	private const int BlobAlignment = 16;

	public static bool IsUcp(ReadOnlySpan<byte> data)
	{
		if (data.Length >= 96)
		{
			return BinaryPrimitives.ReadUInt32BigEndian(data) == 2989016586u;
		}
		return false;
	}

	public static IReadOnlyList<UcpEntry> Read(ReadOnlySpan<byte> data)
	{
		if (!Validate(data, out string error))
		{
			throw new InvalidDataException(error);
		}
		int num = (int)BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
		List<UcpEntry> list = new List<UcpEntry>(num);
		for (int i = 0; i < num; i++)
		{
			int num2 = 96 + i * 64;
			ReadOnlySpan<byte> readOnlySpan = data.Slice(num2, 32);
			int num3 = readOnlySpan.IndexOf((byte)0);
			string name = Encoding.Latin1.GetString((num3 < 0) ? readOnlySpan : readOnlySpan.Slice(0, num3));
			int num4 = num2 + 32;
			ulong num5 = BinaryPrimitives.ReadUInt64BigEndian(data[num4..]);
			num4 = num2 + 32 + 8;
			ulong num6 = BinaryPrimitives.ReadUInt64BigEndian(data[num4..]);
			list.Add(new UcpEntry(name, data.Slice((int)num5, (int)num6).ToArray()));
		}
		return list;
	}

	public static byte[] Build(IEnumerable<UcpEntry> entries)
	{
		ArgumentNullException.ThrowIfNull(entries, "entries");
		UcpEntry[] array = entries.OrderBy((UcpEntry e) => e.Name, StringComparer.Ordinal).ToArray();
		byte[][] array2 = new byte[array.Length][];
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		for (int num = 0; num < array.Length; num++)
		{
			string name = array[num].Name;
			if (string.IsNullOrEmpty(name))
			{
				throw new ArgumentException("A UCP entry name must not be empty.", "entries");
			}
			byte[] bytes = Encoding.Latin1.GetBytes(name);
			if (bytes.Length > 32)
			{
				throw new ArgumentException($"UCP entry name '{name}' exceeds {32} bytes.", "entries");
			}
			if (!hashSet.Add(name))
			{
				throw new ArgumentException("Duplicate UCP entry name '" + name + "'.", "entries");
			}
			array2[num] = bytes;
		}
		long[] array3 = new long[array.Length];
		long num2 = 96 + (long)array.Length * 64L;
		for (int num3 = 0; num3 < array.Length; num3++)
		{
			array3[num3] = num2;
			num2 = AlignUpStrict(num2 + array[num3].Data.Length);
		}
		long num4 = ((array.Length == 0) ? 96 : num2);
		byte[] array4 = new byte[num4];
		Span<byte> destination = array4.AsSpan();
		BinaryPrimitives.WriteUInt32BigEndian(destination, 2989016586u);
		BinaryPrimitives.WriteUInt32BigEndian(destination[4..], 1u);
		BinaryPrimitives.WriteUInt64BigEndian(destination[8..], (ulong)num4);
		BinaryPrimitives.WriteUInt32BigEndian(destination[16..], (uint)array.Length);
		BinaryPrimitives.WriteUInt32BigEndian(destination[20..], 64u);
		for (int num5 = 0; num5 < array.Length; num5++)
		{
			int num6 = 96 + num5 * 64;
			byte[] source = array2[num5];
			int num7 = num6;
			source.CopyTo(destination[num7..]);
			num7 = num6 + 32;
			BinaryPrimitives.WriteUInt64BigEndian(destination[num7..], (ulong)array3[num5]);
			num7 = num6 + 32 + 8;
			BinaryPrimitives.WriteUInt64BigEndian(destination[num7..], (ulong)array[num5].Data.Length);
			byte[] data = array[num5].Data;
			num7 = (int)array3[num5];
			data.CopyTo(destination[num7..]);
		}
		WriteDigest(array4);
		return array4;
	}

	public static byte[] BuildFromDirectory(string directory)
	{
		ArgumentException.ThrowIfNullOrEmpty(directory, "directory");
		if (!Directory.Exists(directory))
		{
			throw new DirectoryNotFoundException("UCP source directory not found: " + directory);
		}
		return Build(from p in Directory.EnumerateFiles(directory)
			select new UcpEntry(Path.GetFileName(p), File.ReadAllBytes(p)));
	}

	public static bool Validate(ReadOnlySpan<byte> data, out string? error)
	{
		if (data.Length < 96)
		{
			error = "Buffer is smaller than a UCP header.";
			return false;
		}
		if (BinaryPrimitives.ReadUInt32BigEndian(data) != 2989016586u)
		{
			error = "Bad UCP magic.";
			return false;
		}
		if (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != 1)
		{
			error = "Unsupported UCP version.";
			return false;
		}
		ulong num = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
		if (num != (ulong)data.Length)
		{
			error = $"UCP size field ({num}) does not match buffer length ({data.Length}).";
			return false;
		}
		uint num2 = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
		if (num2 != 64)
		{
			error = $"Unexpected UCP entry-record size {num2}.";
			return false;
		}
		long num3 = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
		long num4 = 96 + num3 * 64;
		if (num4 > data.Length)
		{
			error = "UCP entry table overruns the buffer.";
			return false;
		}
		for (int i = 0; i < num3; i++)
		{
			int num5 = 96 + i * 64;
			int num6 = num5 + 32;
			ulong num7 = BinaryPrimitives.ReadUInt64BigEndian(data[num6..]);
			num6 = num5 + 32 + 8;
			ulong num8 = BinaryPrimitives.ReadUInt64BigEndian(data[num6..]);
			if (num7 < (ulong)num4 || num7 + num8 > num)
			{
				error = $"UCP entry {i} range [{num7},{num7 + num8}) is outside the blob region.";
				return false;
			}
		}
		error = null;
		return true;
	}

	public static bool VerifyDigest(ReadOnlySpan<byte> data)
	{
		if (data.Length < 96)
		{
			return false;
		}
		Span<byte> span = stackalloc byte[20];
		data.Slice(28, 20).CopyTo(span);
		byte[] array = data.ToArray();
		Array.Clear(array, 28, 20);
		Span<byte> span2 = stackalloc byte[20];
		SHA1.HashData(array, span2);
		return span2.SequenceEqual(span);
	}

	public static byte[] WithRepairedDigest(ReadOnlySpan<byte> data)
	{
		if (!IsUcp(data))
		{
			throw new InvalidDataException("Buffer is not a UCP archive.");
		}
		byte[] array = data.ToArray();
		WriteDigest(array);
		return array;
	}

	private static void WriteDigest(byte[] buffer)
	{
		Array.Clear(buffer, 28, 20);
		Span<byte> destination = stackalloc byte[20];
		SHA1.HashData(buffer, destination);
		destination.CopyTo(buffer.AsSpan(28));
	}

	private static long AlignUpStrict(long value)
	{
		return (value / 16 + 1) * 16;
	}
}
