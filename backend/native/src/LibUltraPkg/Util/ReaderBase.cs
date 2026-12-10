// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LibUltraPkg.Util;

public class ReaderBase
{
	[StructLayout(LayoutKind.Explicit, Size = 8)]
	private struct Storage
	{
		[FieldOffset(0)]
		public byte u8;

		[FieldOffset(0)]
		public sbyte s8;

		[FieldOffset(0)]
		public ushort u16;

		[FieldOffset(0)]
		public short s16;

		[FieldOffset(0)]
		public uint u32;

		[FieldOffset(0)]
		public int s32;

		[FieldOffset(0)]
		public ulong u64;

		[FieldOffset(0)]
		public long s64;

		[FieldOffset(0)]
		public float f32;

		[FieldOffset(0)]
		public double f64;

		[FieldOffset(0)]
		public unsafe fixed byte buf[8];
	}

	private Storage buffer;

	protected Stream s;

	protected bool flipEndian;

	protected ReaderBase(bool flipEndian, Stream stream)
	{
		s = stream;
		this.flipEndian = flipEndian;
	}

	private unsafe ref Storage ReadEndian(int count)
	{
		fixed (byte* buf = buffer.buf)
		{
			Span<byte> span = new Span<byte>(buf, count);
			s.ReadExactly(span);
			if (flipEndian)
			{
				span.Reverse();
			}
		}
		return ref buffer;
	}

	protected byte Byte()
	{
		return ReadEndian(1).u8;
	}

	protected sbyte SByte()
	{
		return ReadEndian(1).s8;
	}

	protected ushort UShort()
	{
		return ReadEndian(2).u16;
	}

	protected short Short()
	{
		return ReadEndian(2).s16;
	}

	protected uint UInt()
	{
		return ReadEndian(4).u32;
	}

	protected int Int()
	{
		return ReadEndian(4).s32;
	}

	protected ulong ULong()
	{
		return ReadEndian(8).u64;
	}

	protected long Long()
	{
		return ReadEndian(8).s64;
	}

	protected byte[] ReadBytes(int count)
	{
		byte[] result = new byte[count];
		s.ReadExactly(result, 0, count);
		return result;
	}
}
