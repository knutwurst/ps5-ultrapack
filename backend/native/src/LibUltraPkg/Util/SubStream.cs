// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;

namespace LibUltraPkg.Util;

public class SubStream : Stream
{
	private readonly Stream parent;

	private readonly long offset;

	private long position;

	private bool disposed;

	public override bool CanRead
	{
		get
		{
			if (!disposed)
			{
				return parent.CanRead;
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
				return parent.CanSeek;
			}
			return false;
		}
	}

	public override bool CanWrite => false;

	public override long Length { get; }

	public override long Position
	{
		get
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			return position;
		}
		set
		{
			Seek(value, SeekOrigin.Begin);
		}
	}

	public SubStream(Stream s, long offset, long length)
	{
		ArgumentNullException.ThrowIfNull(s, "s");
		if (!s.CanRead || !s.CanSeek)
		{
			throw new ArgumentException("Parent stream must be readable and seekable.", "s");
		}
		ArgumentOutOfRangeException.ThrowIfNegative(offset, "offset");
		ArgumentOutOfRangeException.ThrowIfNegative(length, "length");
		if (offset > s.Length || length > s.Length - offset)
		{
			throw new ArgumentException("The window lies outside the parent stream.");
		}
		parent = s;
		this.offset = offset;
		Length = length;
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		Stream.ValidateBufferArguments(buffer, offset, count);
		return Read(buffer.AsSpan(offset, count));
	}

	public override int Read(Span<byte> buffer)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		if (position >= Length || buffer.IsEmpty)
		{
			return 0;
		}
		int length = (int)Math.Min(buffer.Length, Length - position);
		parent.Position = offset + position;
		int num = parent.Read(buffer.Slice(0, length));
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

	public override long Seek(long offset, SeekOrigin origin)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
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

	protected override void Dispose(bool disposing)
	{
		disposed = true;
		base.Dispose(disposing);
	}

	public override void Flush()
	{
		throw new NotSupportedException();
	}

	public override void SetLength(long value)
	{
		throw new NotSupportedException();
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		throw new NotSupportedException();
	}
}
