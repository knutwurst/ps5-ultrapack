// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;
using System.IO;

namespace LibProsperoPkg.Util;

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
