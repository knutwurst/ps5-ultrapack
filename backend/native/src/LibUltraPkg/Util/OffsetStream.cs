// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
using System;
using System.IO;

namespace LibUltraPkg.Util;

public class OffsetStream : Stream
{
	private readonly Stream src;

	private readonly long offset;

	private long position;

	private bool disposed;

	public override bool CanRead
	{
		get
		{
			if (!disposed)
			{
				return src.CanRead;
			}
			return false;
		}
	}

	public override bool CanSeek
	{
		get
		{
			if (!disposed)
			{
				return src.CanSeek;
			}
			return false;
		}
	}

	public override bool CanWrite
	{
		get
		{
			if (!disposed)
			{
				return src.CanWrite;
			}
			return false;
		}
	}

	public override long Length
	{
		get
		{
			ThrowIfDisposed();
			return Math.Max(0L, src.Length - offset);
		}
	}

	public override long Position
	{
		get
		{
			ThrowIfDisposed();
			return position;
		}
		set
		{
			ArgumentOutOfRangeException.ThrowIfNegative(value, "value");
			Seek(value, SeekOrigin.Begin);
		}
	}

	public OffsetStream(Stream s, long offset)
	{
		ArgumentNullException.ThrowIfNull(s, "s");
		ArgumentOutOfRangeException.ThrowIfNegative(offset, "offset");
		if (!s.CanSeek)
		{
			throw new ArgumentException("Parent stream must be seekable.", "s");
		}
		if (offset > s.Length)
		{
			if (!s.CanWrite)
			{
				throw new ArgumentException("Offset is beyond the read-only parent stream.", "offset");
			}
			s.SetLength(offset);
		}
		s.Position = offset;
		src = s;
		this.offset = offset;
	}

	public override void Flush()
	{
		ThrowIfDisposed();
		src.Flush();
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		Stream.ValidateBufferArguments(buffer, offset, count);
		return Read(buffer.AsSpan(offset, count));
	}

	public override int Read(Span<byte> buffer)
	{
		ThrowIfDisposed();
		src.Position = checked(offset + position);
		int num = src.Read(buffer);
		position += num;
		return num;
	}

	public override int ReadByte()
	{
		Span<byte> buffer = stackalloc byte[1];
		if (Read(buffer) != 0)
		{
			return buffer[0];
		}
		return -1;
	}

	public override long Seek(long where, SeekOrigin origin)
	{
		ThrowIfDisposed();
		checked
		{
			long num = origin switch
			{
				SeekOrigin.Begin => where, 
				SeekOrigin.Current => position + where, 
				SeekOrigin.End => Length + where, 
				_ => throw new ArgumentOutOfRangeException("origin"), 
			};
			if (num < 0)
			{
				throw new IOException("Cannot seek before the beginning of the window.");
			}
			src.Position = offset + num;
			position = num;
			return position;
		}
	}

	public override void SetLength(long value)
	{
		ThrowIfDisposed();
		ArgumentOutOfRangeException.ThrowIfNegative(value, "value");
		src.SetLength(checked(value + offset));
		if (position > value)
		{
			position = value;
		}
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		Stream.ValidateBufferArguments(buffer, offset, count);
		Write(buffer.AsSpan(offset, count));
	}

	public override void Write(ReadOnlySpan<byte> buffer)
	{
		ThrowIfDisposed();
		checked
		{
			long num = position + buffer.Length;
			_ = offset + num;
			src.Position = offset + position;
			src.Write(buffer);
			position = num;
		}
	}

	public override void WriteByte(byte value)
	{
		byte copy = value;
		ReadOnlySpan<byte> buffer = new ReadOnlySpan<byte>(in copy);
		Write(buffer);
	}

	protected override void Dispose(bool disposing)
	{
		disposed = true;
		base.Dispose(disposing);
	}

	private void ThrowIfDisposed()
	{
		ObjectDisposedException.ThrowIf(disposed, this);
	}
}
