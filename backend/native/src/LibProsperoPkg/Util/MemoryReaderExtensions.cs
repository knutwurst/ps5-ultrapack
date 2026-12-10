// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;
using System.Runtime.InteropServices;

namespace LibProsperoPkg.Util;

internal static class MemoryReaderExtensions
{
	public static void Read<T>(this IMemoryReader reader, long pos, out T value) where T : struct
	{
		int num = Marshal.SizeOf(typeof(T));
		byte[] array = new byte[num];
		reader.Read(pos, array, 0, num);
		value = ByteArrayToStructure<T>(array, 0);
	}

	public static void ReadArray<T>(this IMemoryReader reader, long pos, T[] value, int offset, int count) where T : struct
	{
		ArgumentNullException.ThrowIfNull(value, "value");
		ArgumentOutOfRangeException.ThrowIfNegative(offset, "offset");
		ArgumentOutOfRangeException.ThrowIfNegative(count, "count");
		if (offset > value.Length - count)
		{
			throw new ArgumentException("The destination range is outside the array.", "offset");
		}
		if (count == 0)
		{
			return;
		}
		if (value is byte[] buf)
		{
			reader.Read(pos, buf, offset, count);
			return;
		}
		int num = Marshal.SizeOf(typeof(T));
		byte[] array = new byte[checked(num * count)];
		reader.Read(pos, array, 0, array.Length);
		for (int i = 0; i < count; i++)
		{
			value[offset + i] = ByteArrayToStructure<T>(array, i * num);
		}
	}

	private unsafe static T ByteArrayToStructure<T>(byte[] bytes, int offset) where T : struct
	{
		fixed (byte* ptr = &bytes[offset])
		{
			return (T)Marshal.PtrToStructure((nint)ptr, typeof(T));
		}
	}
}
