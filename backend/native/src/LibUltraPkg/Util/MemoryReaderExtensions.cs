// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.Runtime.InteropServices;

namespace LibUltraPkg.Util;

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
