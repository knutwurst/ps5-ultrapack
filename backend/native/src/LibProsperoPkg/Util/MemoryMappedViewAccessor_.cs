// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace LibProsperoPkg.Util;

public class MemoryMappedViewAccessor_ : IMemoryAccessor, IMemoryReader, IDisposable
{
	private MemoryMappedViewAccessor _va;

	private bool shouldDispose;

	public MemoryMappedViewAccessor_(MemoryMappedViewAccessor v, bool shouldDispose = false)
	{
		_va = v;
		this.shouldDispose = shouldDispose;
	}

	public void Dispose()
	{
		if (shouldDispose)
		{
			_va.Dispose();
		}
	}

	public void Read<T>(long pos, out T value) where T : struct
	{
		_va.Read<T>(pos, out value);
	}

	public void ReadArray<T>(long pos, T[] value, int offset, int count) where T : struct
	{
		if (_va.ReadArray(pos, value, offset, count) != count)
		{
			throw new EndOfStreamException("Read extends beyond the mapped view.");
		}
	}

	public void Read(long pos, byte[] buf, int offset, int count)
	{
		if (_va.ReadArray(pos, buf, offset, count) != count)
		{
			throw new EndOfStreamException("Read extends beyond the mapped view.");
		}
	}
}
