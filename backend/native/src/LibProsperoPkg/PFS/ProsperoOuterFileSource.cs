// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;
using System.IO;
using LibProsperoPkg.Util;

namespace LibProsperoPkg.PFS;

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
