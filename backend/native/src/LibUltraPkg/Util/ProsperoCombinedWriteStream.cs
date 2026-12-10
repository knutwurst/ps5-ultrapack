// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;

namespace LibUltraPkg.Util;

internal sealed class ProsperoCombinedWriteStream : Stream
{
	public const int DefaultBufferSize = 4194304;

	private readonly Stream _inner;

	private readonly byte[] _buffer;

	private readonly bool _leaveOpen;

	private int _buffered;

	private bool _disposed;

	public long InputWriteCount { get; private set; }

	public long PhysicalWriteCount { get; private set; }

	public long CombinedBytes { get; private set; }

	public override bool CanRead => false;

	public override bool CanSeek
	{
		get
		{
			if (!_disposed)
			{
				return _inner.CanSeek;
			}
			return false;
		}
	}

	public override bool CanWrite
	{
		get
		{
			if (!_disposed)
			{
				return _inner.CanWrite;
			}
			return false;
		}
	}

	public override long Length
	{
		get
		{
			ThrowIfDisposed();
			if (_buffered != 0)
			{
				return Math.Max(_inner.Length, Position);
			}
			return _inner.Length;
		}
	}

	public override long Position
	{
		get
		{
			ThrowIfDisposed();
			return checked(_inner.Position + _buffered);
		}
		set
		{
			ThrowIfDisposed();
			if (value < 0)
			{
				throw new ArgumentOutOfRangeException("value");
			}
			if (value != Position)
			{
				FlushPending();
				_inner.Position = value;
			}
		}
	}

	public ProsperoCombinedWriteStream(Stream inner, int bufferSize = 4194304, bool leaveOpen = false)
	{
		ArgumentNullException.ThrowIfNull(inner, "inner");
		if (!inner.CanWrite || !inner.CanSeek)
		{
			throw new ArgumentException("The destination stream must be writable and seekable.", "inner");
		}
		if (bufferSize < 4096)
		{
			throw new ArgumentOutOfRangeException("bufferSize");
		}
		_inner = inner;
		_buffer = new byte[bufferSize];
		_leaveOpen = leaveOpen;
	}

	public override void Flush()
	{
		ThrowIfDisposed();
		FlushPending();
		_inner.Flush();
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		throw new NotSupportedException();
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		ThrowIfDisposed();
		long position = Position;
		FlushPending();
		if (origin != SeekOrigin.Current)
		{
			return _inner.Seek(offset, origin);
		}
		return _inner.Seek(checked(offset + position), SeekOrigin.Begin);
	}

	public override void SetLength(long value)
	{
		ThrowIfDisposed();
		FlushPending();
		_inner.SetLength(value);
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		ArgumentNullException.ThrowIfNull(buffer, "buffer");
		Write(buffer.AsSpan(offset, count));
	}

	public override void Write(ReadOnlySpan<byte> source)
	{
		ThrowIfDisposed();
		InputWriteCount++;
		if (source.Length == 0)
		{
			return;
		}
		if (source.Length >= _buffer.Length)
		{
			FlushPending();
			_inner.Write(source);
			PhysicalWriteCount++;
			return;
		}
		if (source.Length > _buffer.Length - _buffered)
		{
			FlushPending();
		}
		source.CopyTo(_buffer.AsSpan(_buffered));
		_buffered += source.Length;
		checked
		{
			CombinedBytes += source.Length;
			if (_buffered == _buffer.Length)
			{
				FlushPending();
			}
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (_disposed)
		{
			base.Dispose(disposing);
			return;
		}
		_disposed = true;
		try
		{
			if (!disposing)
			{
				return;
			}
			try
			{
				FlushPending();
			}
			finally
			{
				if (!_leaveOpen)
				{
					_inner.Dispose();
				}
			}
		}
		finally
		{
			base.Dispose(disposing);
		}
	}

	private void FlushPending()
	{
		if (_buffered != 0)
		{
			_inner.Write(_buffer.AsSpan(0, _buffered));
			PhysicalWriteCount++;
			_buffered = 0;
		}
	}

	private void ThrowIfDisposed()
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
	}
}
