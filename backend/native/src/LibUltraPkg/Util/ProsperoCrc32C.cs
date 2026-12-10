// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace LibUltraPkg.Util;

public static class ProsperoCrc32C
{
	public const uint ReflectedPolynomial = 2197175160u;

	private static readonly uint[] Table = BuildTable();

	private static uint[] BuildTable()
	{
		uint[] array = new uint[256];
		for (uint num = 0u; num < 256; num++)
		{
			uint num2 = num;
			for (int i = 0; i < 8; i++)
			{
				num2 = (((num2 & 1) != 0) ? (0x82F63B78u ^ (num2 >> 1)) : (num2 >> 1));
			}
			array[num] = num2;
		}
		return array;
	}

	public static uint Update(uint crc, ReadOnlySpan<byte> data)
	{
		if (Sse42.X64.IsSupported)
		{
			return UpdateX86X64(crc, data);
		}
		if (Crc32.Arm64.IsSupported)
		{
			return UpdateArm64(crc, data);
		}
		if (Sse42.IsSupported)
		{
			return UpdateX86(crc, data);
		}
		if (Crc32.IsSupported)
		{
			return UpdateArm(crc, data);
		}
		return UpdateSoftware(crc, data);
	}

	private static uint UpdateX86X64(uint crc, ReadOnlySpan<byte> data)
	{
		ulong num = crc;
		while (data.Length >= 8)
		{
			num = Sse42.X64.Crc32(num, BinaryPrimitives.ReadUInt64LittleEndian(data));
			data = data.Slice(8, data.Length - 8);
		}
		return UpdateX86(checked((uint)num), data);
	}

	private static uint UpdateX86(uint crc, ReadOnlySpan<byte> data)
	{
		uint num = crc;
		while (data.Length >= 4)
		{
			num = Sse42.Crc32(num, BinaryPrimitives.ReadUInt32LittleEndian(data));
			data = data[4..];
		}
		if (data.Length >= 2)
		{
			num = Sse42.Crc32(num, BinaryPrimitives.ReadUInt16LittleEndian(data));
			data = data[2..];
		}
		if (!data.IsEmpty)
		{
			num = Sse42.Crc32(num, data[0]);
		}
		return num;
	}

	private static uint UpdateArm64(uint crc, ReadOnlySpan<byte> data)
	{
		uint crc2 = crc;
		while (data.Length >= 8)
		{
			crc2 = Crc32.Arm64.ComputeCrc32C(crc2, BinaryPrimitives.ReadUInt64LittleEndian(data));
			data = data.Slice(8, data.Length - 8);
		}
		return UpdateArm(crc2, data);
	}

	private static uint UpdateArm(uint crc, ReadOnlySpan<byte> data)
	{
		uint num = crc;
		while (data.Length >= 4)
		{
			num = Crc32.ComputeCrc32C(num, BinaryPrimitives.ReadUInt32LittleEndian(data));
			data = data[4..];
		}
		if (data.Length >= 2)
		{
			num = Crc32.ComputeCrc32C(num, BinaryPrimitives.ReadUInt16LittleEndian(data));
			data = data[2..];
		}
		if (!data.IsEmpty)
		{
			num = Crc32.ComputeCrc32C(num, data[0]);
		}
		return num;
	}

	internal static uint UpdateSoftware(uint crc, ReadOnlySpan<byte> data)
	{
		uint num = crc;
		ReadOnlySpan<byte> readOnlySpan = data;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			byte b = readOnlySpan[i];
			num = Table[(num ^ b) & 0xFF] ^ (num >> 8);
		}
		return num;
	}

	public static uint Compute(ReadOnlySpan<byte> data)
	{
		return ~Update(uint.MaxValue, data);
	}
}
