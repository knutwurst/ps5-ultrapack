// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;

namespace LibUltraPkg.Util;

public class StreamWrapper : Stream
{
	private IMemoryReader reader;

	private long position;

	public override bool CanRead => true;

	public override bool CanSeek => true;

	public override bool CanWrite => false;

	public override long Length { get; }

	public override long Position
	{
		get
		{
			return position;
		}
		set
		{
			ArgumentOutOfRangeException.ThrowIfNegative(value, "value");
			position = value;
		}
	}

	public StreamWrapper(IMemoryReader r, long size)
	{
		ArgumentNullException.ThrowIfNull(r, "r");
		ArgumentOutOfRangeException.ThrowIfNegative(size, "size");
		reader = r;
		Length = size;
	}

	public override void Flush()
	{
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		ArgumentNullException.ThrowIfNull(buffer, "buffer");
		ArgumentOutOfRangeException.ThrowIfNegative(offset, "offset");
		ArgumentOutOfRangeException.ThrowIfNegative(count, "count");
		if (offset > buffer.Length - count)
		{
			throw new ArgumentException("The destination range is outside the buffer.", "offset");
		}
		if (count == 0 || position >= Length)
		{
			return 0;
		}
		int num = checked((int)Math.Min(count, Length - position));
		reader.Read(position, buffer, offset, num);
		position += num;
		return num;
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		long num = checked(origin switch
		{
			SeekOrigin.Begin => offset, 
			SeekOrigin.Current => position + offset, 
			SeekOrigin.End => Length + offset, 
			_ => throw new ArgumentOutOfRangeException("origin"), 
		});
		if (num < 0)
		{
			throw new IOException("Cannot seek before the beginning of the stream.");
		}
		position = num;
		return position;
	}

	public override void SetLength(long value)
	{
		throw new NotSupportedException("StreamWrapper is read-only.");
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		throw new NotSupportedException("StreamWrapper is read-only.");
	}
}
