// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;

namespace LibUltraPkg.Util;

public class StreamReader : IMemoryReader, IDisposable
{
	private bool owns;

	private long startOffset;

	private Stream stream;

	public StreamReader(Stream s, long offset = 0L, bool takeOwnership = false)
	{
		stream = s;
		owns = takeOwnership;
		startOffset = offset;
	}

	public void Dispose()
	{
		if (owns)
		{
			stream.Dispose();
		}
	}

	public void Read(long pos, byte[] buf, int offset, int count)
	{
		stream.Position = pos + startOffset;
		stream.ReadExactly(buf, offset, count);
	}
}
