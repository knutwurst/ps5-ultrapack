// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
// Changed for PS5 UltraPack by Knutwurst (2026): the "ultrapack:" comments, see CHANGES.md.
using System;
using System.IO;
using System.Threading;
using LibProsperoPkg.PFS.Compression;
using LibProsperoPkg.Util;

namespace LibProsperoPkg.PFS;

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
		// ultrapack: a stand-in file is read through SourceHooks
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
