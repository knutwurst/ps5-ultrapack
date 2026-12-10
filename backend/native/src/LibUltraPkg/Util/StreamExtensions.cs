// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;
using System.Text;

namespace LibUltraPkg.Util;

internal static class StreamExtensions
{
	public static sbyte ReadInt8(this Stream s)
	{
		return (sbyte)s.ReadUInt8();
	}

	public static byte ReadUInt8(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[1];
		s.ReadExactly(buffer);
		return buffer[0];
	}

	public static ushort ReadUInt16LE(this Stream s)
	{
		return (ushort)s.ReadInt16LE();
	}

	public static short ReadInt16LE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[2];
		s.ReadExactly(buffer);
		return (short)((buffer[0] & 0xFF) | ((buffer[1] << 8) & 0xFF00));
	}

	public static void WriteInt16LE(this Stream s, short i)
	{
		s.WriteUInt16LE((ushort)i);
	}

	public static void WriteUInt16LE(this Stream s, ushort i)
	{
		Span<byte> span = stackalloc byte[2];
		span[0] = (byte)(i & 0xFF);
		span[1] = (byte)((i >> 8) & 0xFF);
		s.Write(span);
	}

	public static ushort ReadUInt16BE(this Stream s)
	{
		return (ushort)s.ReadInt16BE();
	}

	public static short ReadInt16BE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[2];
		s.ReadExactly(buffer);
		return (short)(((buffer[0] << 8) & 0xFF00) | (buffer[1] & 0xFF));
	}

	public static void WriteInt16BE(this Stream s, short i)
	{
		s.WriteUInt16BE((ushort)i);
	}

	public static void WriteUInt16BE(this Stream s, ushort i)
	{
		Span<byte> span = stackalloc byte[2];
		span[0] = (byte)((i >> 8) & 0xFF);
		span[1] = (byte)(i & 0xFF);
		s.Write(span);
	}

	public static int ReadUInt24LE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[3];
		s.ReadExactly(buffer);
		return (buffer[0] & 0xFF) | ((buffer[1] << 8) & 0xFF00) | ((buffer[2] << 16) & 0xFF0000);
	}

	public static int ReadInt24LE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[3];
		s.ReadExactly(buffer);
		int num = buffer[0] & 0xFF;
		num |= (buffer[1] << 8) & 0xFF00;
		num |= (buffer[2] << 16) & 0xFF0000;
		if ((buffer[2] & 0x80) == 128)
		{
			num |= -16777216;
		}
		return num;
	}

	public static uint ReadUInt24BE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[3];
		s.ReadExactly(buffer);
		return (uint)((buffer[2] & 0xFF) | ((buffer[1] << 8) & 0xFF00) | ((buffer[0] << 16) & 0xFF0000));
	}

	public static int ReadInt24BE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[3];
		s.ReadExactly(buffer);
		int num = buffer[2] & 0xFF;
		num |= (buffer[1] << 8) & 0xFF00;
		num |= (buffer[0] << 16) & 0xFF0000;
		if ((buffer[0] & 0x80) == 128)
		{
			num |= -16777216;
		}
		return num;
	}

	public static uint ReadUInt32LE(this Stream s)
	{
		return (uint)s.ReadInt32LE();
	}

	public static int ReadInt32LE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[4];
		s.ReadExactly(buffer);
		return (buffer[0] & 0xFF) | ((buffer[1] << 8) & 0xFF00) | ((buffer[2] << 16) & 0xFF0000) | (buffer[3] << 24);
	}

	public static void WriteInt32LE(this Stream s, int i)
	{
		s.WriteUInt32LE((uint)i);
	}

	public static void WriteUInt32LE(this Stream s, uint i)
	{
		Span<byte> span = stackalloc byte[4];
		span[0] = (byte)(i & 0xFF);
		span[1] = (byte)((i >> 8) & 0xFF);
		span[2] = (byte)((i >> 16) & 0xFF);
		span[3] = (byte)((i >> 24) & 0xFF);
		s.Write(span);
	}

	public static uint ReadUInt32BE(this Stream s)
	{
		return (uint)s.ReadInt32BE();
	}

	public static int ReadInt32BE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[4];
		s.ReadExactly(buffer);
		return (buffer[0] << 24) | ((buffer[1] << 16) & 0xFF0000) | ((buffer[2] << 8) & 0xFF00) | (buffer[3] & 0xFF);
	}

	public static void WriteInt32BE(this Stream s, int i)
	{
		s.WriteUInt32BE((uint)i);
	}

	public static void WriteUInt32BE(this Stream s, uint i)
	{
		Span<byte> span = stackalloc byte[4];
		span[3] = (byte)(i & 0xFF);
		span[2] = (byte)((i >> 8) & 0xFF);
		span[1] = (byte)((i >> 16) & 0xFF);
		span[0] = (byte)((i >> 24) & 0xFF);
		s.Write(span);
	}

	public static ulong ReadUInt64LE(this Stream s)
	{
		return (ulong)s.ReadInt64LE();
	}

	public static long ReadInt64LE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[8];
		s.ReadExactly(buffer);
		return (long)(((((ulong)buffer[4] & 0xFFuL) | ((ulong)(buffer[5] << 8) & 0xFF00uL) | ((ulong)(buffer[6] << 16) & 0xFF0000uL) | (ulong)((buffer[7] << 24) & 0xFF000000u)) << 32) | ((ulong)buffer[0] & 0xFFuL) | ((ulong)(buffer[1] << 8) & 0xFF00uL) | ((ulong)(buffer[2] << 16) & 0xFF0000uL)) | ((buffer[3] << 24) & 0xFF000000u);
	}

	public static void WriteInt64LE(this Stream s, long i)
	{
		s.WriteUInt64LE((ulong)i);
	}

	public static void WriteUInt64LE(this Stream s, ulong i)
	{
		Span<byte> span = stackalloc byte[8];
		span[0] = (byte)(i & 0xFF);
		span[1] = (byte)((i >> 8) & 0xFF);
		span[2] = (byte)((i >> 16) & 0xFF);
		span[3] = (byte)((i >> 24) & 0xFF);
		i >>= 32;
		span[4] = (byte)(i & 0xFF);
		span[5] = (byte)((i >> 8) & 0xFF);
		span[6] = (byte)((i >> 16) & 0xFF);
		span[7] = (byte)((i >> 24) & 0xFF);
		s.Write(span);
	}

	public static ulong ReadUInt64BE(this Stream s)
	{
		return (ulong)s.ReadInt64BE();
	}

	public static long ReadInt64BE(this Stream s)
	{
		Span<byte> buffer = stackalloc byte[8];
		s.ReadExactly(buffer);
		return (long)(((((ulong)buffer[3] & 0xFFuL) | ((ulong)(buffer[2] << 8) & 0xFF00uL) | ((ulong)(buffer[1] << 16) & 0xFF0000uL) | (ulong)((buffer[0] << 24) & 0xFF000000u)) << 32) | ((ulong)buffer[7] & 0xFFuL) | ((ulong)(buffer[6] << 8) & 0xFF00uL) | ((ulong)(buffer[5] << 16) & 0xFF0000uL)) | ((buffer[4] << 24) & 0xFF000000u);
	}

	public static void WriteInt64BE(this Stream s, long i)
	{
		s.WriteUInt64BE((ulong)i);
	}

	public static void WriteUInt64BE(this Stream s, ulong i)
	{
		Span<byte> span = stackalloc byte[8];
		span[7] = (byte)(i & 0xFF);
		span[6] = (byte)((i >> 8) & 0xFF);
		span[5] = (byte)((i >> 16) & 0xFF);
		span[4] = (byte)((i >> 24) & 0xFF);
		i >>= 32;
		span[3] = (byte)(i & 0xFF);
		span[2] = (byte)((i >> 8) & 0xFF);
		span[1] = (byte)((i >> 16) & 0xFF);
		span[0] = (byte)((i >> 24) & 0xFF);
		s.Write(span);
	}

	public static long ReadMultibyteBE(this Stream s, byte bytes)
	{
		if (bytes > 8)
		{
			return 0L;
		}
		long num = 0L;
		byte[] array = s.ReadBytes(bytes);
		for (uint num2 = 0u; num2 < array.Length; num2++)
		{
			num <<= 8;
			num |= array[num2];
		}
		return num;
	}

	public static float ReadFloat(this Stream s)
	{
		Span<byte> span = stackalloc byte[4];
		s.ReadExactly(span);
		return BitConverter.ToSingle(span);
	}

	public static string ReadASCIINullTerminated(this Stream s, int limit = -1)
	{
		StringBuilder stringBuilder = new StringBuilder(255);
		int num;
		while ((limit == -1 || stringBuilder.Length < limit) && (num = s.ReadByte()) > 0)
		{
			stringBuilder.Append((char)num);
		}
		return stringBuilder.ToString();
	}

	public static string ReadLengthPrefixedString(this Stream s, Encoding e)
	{
		int num = s.ReadInt32LE();
		byte[] array = new byte[num];
		s.ReadExactly(array, 0, num);
		return e.GetString(array);
	}

	public static string ReadLengthUTF8(this Stream s)
	{
		return s.ReadLengthPrefixedString(Encoding.UTF8);
	}

	public static byte[] ReadBytes(this Stream s, int count)
	{
		int num = (int)((s.Position + count > s.Length) ? (s.Length - s.Position) : count);
		byte[] array = new byte[num];
		s.ReadExactly(array, 0, num);
		return array;
	}

	public static int ReadMidiMultiByte(this Stream s)
	{
		int num = 0;
		byte b = (byte)s.ReadByte();
		num += b & 0x7F;
		if (128 == (b & 0x80))
		{
			num <<= 7;
			b = (byte)s.ReadByte();
			num += b & 0x7F;
			if (128 == (b & 0x80))
			{
				num <<= 7;
				b = (byte)s.ReadByte();
				num += b & 0x7F;
				if (128 == (b & 0x80))
				{
					num <<= 7;
					b = (byte)s.ReadByte();
					num += b & 0x7F;
					if (128 == (b & 0x80))
					{
						throw new InvalidDataException("Variable-length MIDI number > 4 bytes");
					}
				}
			}
		}
		return num;
	}

	public static void WriteLE(this Stream s, ushort i)
	{
		s.WriteUInt16LE(i);
	}

	public static void WriteLE(this Stream s, uint i)
	{
		s.WriteUInt32LE(i);
	}

	public static void WriteLE(this Stream s, ulong i)
	{
		s.WriteUInt64LE(i);
	}

	public static void WriteLE(this Stream s, short i)
	{
		s.WriteInt16LE(i);
	}

	public static void WriteLE(this Stream s, int i)
	{
		s.WriteInt32LE(i);
	}

	public static void WriteLE(this Stream s, long i)
	{
		s.WriteInt64LE(i);
	}
}
