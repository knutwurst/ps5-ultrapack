// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;

namespace LibUltraPkg.Util;

internal class BufferedMemoryReader : IMemoryReader, IDisposable
{
	private long bufferStart;

	private byte[] buffer;

	private IMemoryReader reader;

	public BufferedMemoryReader(IMemoryReader mr, int bufferSize)
	{
		buffer = new byte[bufferSize];
		reader = mr;
		bufferStart = -buffer.Length - 1;
	}

	public void Dispose()
	{
	}

	public void Read(long pos, byte[] buf, int offset, int count)
	{
		ArgumentNullException.ThrowIfNull(buf, "buf");
		ArgumentOutOfRangeException.ThrowIfNegative(pos, "pos");
		ArgumentOutOfRangeException.ThrowIfNegative(offset, "offset");
		ArgumentOutOfRangeException.ThrowIfNegative(count, "count");
		if (offset > buf.Length - count)
		{
			throw new ArgumentException("The destination range is outside the buffer.", "offset");
		}
		while (count > 0)
		{
			if (bufferStart > pos || pos >= bufferStart + buffer.Length)
			{
				bufferStart = pos;
				reader.Read(pos, buffer, 0, buffer.Length);
			}
			int num = (int)(pos - bufferStart);
			int num2 = Math.Min(buffer.Length - num, count);
			Buffer.BlockCopy(buffer, num, buf, offset, num2);
			pos += num2;
			offset += num2;
			count -= num2;
		}
	}
}
