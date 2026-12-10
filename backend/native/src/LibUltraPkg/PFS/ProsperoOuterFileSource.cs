// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public sealed class ProsperoOuterFileSource
{
	internal Func<Stream>? OpenStream { get; init; }

	internal long? StreamLength { get; init; }

	public required string Name { get; init; }

	public required string Path { get; init; }

	public long? SizeCompressed { get; init; }

	public bool Signed { get; init; }

	public Action<int, ReadOnlyMemory<byte>>? PlaintextBlockObserver { get; init; }

	internal Stream OpenRead()
	{
		Stream stream = ((OpenStream == null) ? BuildFileIO.Open(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan) : OpenStream());
		if (stream.CanRead && stream.CanSeek)
		{
			long? streamLength = StreamLength;
			if (streamLength.HasValue)
			{
				long valueOrDefault = streamLength.GetValueOrDefault();
				if (stream.Length != valueOrDefault)
				{
					goto IL_005f;
				}
			}
			return stream;
		}
		goto IL_005f;
		IL_005f:
		stream.Dispose();
		throw new InvalidDataException("Outer-PFS source stream does not match its declared image length.");
	}
}
