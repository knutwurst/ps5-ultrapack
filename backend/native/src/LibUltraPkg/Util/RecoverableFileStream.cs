// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace LibUltraPkg.Util;

internal class RecoverableFileStream : FileStream
{
	private readonly ProsperoDiskSpaceRecovery.Session session;

	private readonly byte[] pending;

	private readonly SafeFileHandle handle;

	private int buffered;

	private bool disposed;

	public override long Position
	{
		get
		{
			return checked(base.Position + buffered);
		}
		set
		{
			ArgumentOutOfRangeException.ThrowIfNegative(value, "value");
			if (value != Position)
			{
				FlushPending();
				base.Position = value;
			}
		}
	}

	public override long Length
	{
		get
		{
			if (buffered != 0)
			{
				return Math.Max(base.Length, Position);
			}
			return base.Length;
		}
	}

	internal RecoverableFileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, FileOptions options, ProsperoDiskSpaceRecovery.Session session)
		: base(path, mode, access, share, 1, options)
	{
		this.session = session;
		pending = new byte[Math.Max(1, bufferSize)];
		handle = SafeFileHandle;
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		FlushPending();
		return base.Seek(offset, origin);
	}

	public override void SetLength(long value)
	{
		FlushPending();
		Retry(() =>
		{
			SetLengthCore(value);
		});
	}

	public override void Flush()
	{
		Flush(flushToDisk: false);
	}

	public override void Flush(bool flushToDisk)
	{
		FlushPending();
		Retry(() =>
		{
			FlushCore(flushToDisk);
		});
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		Write(buffer.AsSpan(offset, count));
	}

	public override void WriteByte(byte value)
	{
		Span<byte> span = stackalloc byte[1];
		span[0] = value;
		Write(span);
	}

	public override void Write(ReadOnlySpan<byte> buffer)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		if (buffer.Length != 0)
		{
			if (buffer.Length > pending.Length - buffered)
			{
				FlushPending();
			}
			if (buffer.Length >= pending.Length)
			{
				WriteTransfer(buffer);
				return;
			}
			buffer.CopyTo(pending.AsSpan(buffered));
			buffered += buffer.Length;
		}
	}

	private void FlushPending()
	{
		if (buffered == 0)
		{
			return;
		}
		try
		{
			WriteTransfer(pending.AsSpan(0, buffered));
		}
		finally
		{
			buffered = 0;
		}
	}

	private void WriteTransfer(ReadOnlySpan<byte> buffer)
	{
		long position = base.Position;
		while (true)
		{
			long generation = session.Generation;
			try
			{
				WriteCore(buffer);
				break;
			}
			catch (IOException error) when (ProsperoDiskSpaceRecovery.IsDiskFull(error))
			{
				base.Position = position;
				session.Recover(Name, error, generation);
			}
		}
	}

	protected virtual void WriteCore(ReadOnlySpan<byte> buffer)
	{
		long position = base.Position;
		RandomAccess.Write(handle, buffer, position);
		base.Position = checked(position + buffer.Length);
	}

	protected virtual void FlushCore(bool flushToDisk)
	{
		base.Flush(flushToDisk);
	}

	protected virtual void SetLengthCore(long value)
	{
		base.SetLength(value);
	}

	private void Retry(Action operation)
	{
		while (true)
		{
			long generation = session.Generation;
			try
			{
				operation();
				break;
			}
			catch (IOException error) when (ProsperoDiskSpaceRecovery.IsDiskFull(error))
			{
				session.Recover(Name, error, generation);
			}
		}
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		FlushPending();
		return base.Read(buffer, offset, count);
	}

	public override int Read(Span<byte> buffer)
	{
		FlushPending();
		return base.Read(buffer);
	}

	public override int ReadByte()
	{
		FlushPending();
		return base.ReadByte();
	}

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(Read(buffer, offset, count));
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default(CancellationToken))
	{
		cancellationToken.ThrowIfCancellationRequested();
		return ValueTask.FromResult(Read(buffer.Span));
	}

	public override void CopyTo(Stream destination, int bufferSize)
	{
		FlushPending();
		base.CopyTo(destination, bufferSize);
	}

	public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
	{
		FlushPending();
		return base.CopyToAsync(destination, bufferSize, cancellationToken);
	}

	public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		Write(buffer, offset, count);
		return Task.CompletedTask;
	}

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default(CancellationToken))
	{
		cancellationToken.ThrowIfCancellationRequested();
		Write(buffer.Span);
		return ValueTask.CompletedTask;
	}

	public override Task FlushAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		Flush();
		return Task.CompletedTask;
	}

	public override ValueTask DisposeAsync()
	{
		Dispose();
		return ValueTask.CompletedTask;
	}

	protected override void Dispose(bool disposing)
	{
		if (disposed)
		{
			return;
		}
		disposed = true;
		try
		{
			if (disposing)
			{
				FlushPending();
			}
		}
		finally
		{
			base.Dispose(disposing);
		}
	}
}
