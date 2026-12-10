// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace LibUltraPkg.Util;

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
