// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;
using System.Threading;
using LibUltraPkg.PFS.Compression;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPs5InnerFile
{
	private long _cachedLength = -1L;

	public required string Path { get; init; }

	public byte[]? Data { get; init; }

	public string? SourcePath { get; init; }

	internal long? KnownLength { get; init; }

	public ProsperoPfsShufflePattern ShufflePattern { get; init; }

	public long Length
	{
		get
		{
			long? knownLength = KnownLength;
			if (knownLength.HasValue)
			{
				return knownLength.GetValueOrDefault();
			}
			long num = Volatile.Read(in _cachedLength);
			if (num >= 0)
			{
				return num;
			}
			long num2 = ((SourcePath != null) ? SourceHooks.LengthOf(new FileInfo(SourcePath)) : (Data?.LongLength ?? 0));
			long num3 = Interlocked.CompareExchange(ref _cachedLength, num2, -1L);
			if (num3 < 0)
			{
				return num2;
			}
			return num3;
		}
	}

	internal Stream OpenRead()
	{
		Stream? stream = SourceHooks.TryOpen(SourcePath);
		if (stream != null)
		{
			return stream;
		}
		if (SourcePath == null)
		{
			return new MemoryStream(Data ?? Array.Empty<byte>(), writable: false);
		}
		return BuildFileIO.Open(SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan);
	}
}
