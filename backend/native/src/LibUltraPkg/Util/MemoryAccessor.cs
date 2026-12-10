// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;

namespace LibUltraPkg.Util;

internal class MemoryAccessor : IMemoryAccessor, IMemoryReader, IDisposable
{
	private IMemoryReader reader;

	private long offset;

	public MemoryAccessor(IMemoryReader mr, long offset = 0L)
	{
		if (mr is MemoryAccessor memoryAccessor)
		{
			this.offset = offset + memoryAccessor.offset;
			reader = memoryAccessor.reader;
		}
		else
		{
			this.offset = offset;
			reader = mr;
		}
	}

	public void Dispose()
	{
	}

	public void Read<T>(long pos, out T value) where T : struct
	{
		reader.Read<T>(pos + offset, out value);
	}

	public void Read(long pos, byte[] buf, int offset, int count)
	{
		reader.Read(pos + this.offset, buf, offset, count);
	}

	public void ReadArray<T>(long pos, T[] value, int offset, int count) where T : struct
	{
		reader.ReadArray(pos + this.offset, value, offset, count);
	}
}
