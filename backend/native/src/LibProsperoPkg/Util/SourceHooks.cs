// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Added to this fork of LibProsperoPkg. With no hook set the library behaves as before.
using System;
using System.IO;
using LibProsperoPkg.PFS.Compression.Oodle;

namespace LibProsperoPkg.Util;

public static class SourceHooks
{
	// source files that are stand-ins: their real size and bytes (a build straight from an image or a package)
	public static Func<string?, Stream?>? Open;

	public static Func<string, long>? Length;

	// path, FileMode -> the stream the library should use instead of opening the file itself
	public static Func<string, int, FileStream?>? OpenFile;

	public delegate byte[]? KrakenReuse(ReadOnlySpan<byte> input, int level, out bool multiChunk, out int firstChunkSize, out int boundaryFlags);

	// an already compressed block for exactly these bytes: null = encode, empty = store raw
	public static KrakenReuse? ReuseBlock;

	// called with { "capture", inner image result, inner offset, outer image size } and { "apply", PlayGo entries }
	public static Func<object, object?>? PlayGo;

	private static readonly string[] JunkNames =
	{
		".ds_store", ".localized", ".lsoverride", ".apdisk", ".volumeicon.icns", "icon\r",
		"thumbs.db", "ehthumbs.db", "desktop.ini",
		"__macosx", ".spotlight-v100", ".trashes", ".fseventsd", ".temporaryitems",
		".documentrevisions-v100", ".appledouble", "$recycle.bin", "system volume information",
	};

	public static long LengthOf(FileInfo file)
	{
		if (Length != null)
		{
			long n = Length(file.FullName);
			if (n >= 0)
			{
				return n;
			}
		}
		return file.Length;
	}

	public static Stream? TryOpen(string? path)
	{
		return Open?.Invoke(path);
	}

	public static FileStream? TryOpenFile(string path, int mode)
	{
		return OpenFile?.Invoke(path, mode);
	}

	// macOS sidecars and OS clutter; the same list as the tool's FsJunk.cs and the Python side
	public static bool IsJunk(string name)
	{
		if (name.StartsWith("._", StringComparison.Ordinal))
		{
			return true;
		}
		foreach (string junk in JunkNames)
		{
			if (string.Equals(name, junk, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	// false: encode as usual; true with null: store the block raw; true with a block: use it
	internal static bool TryReuse(ReadOnlySpan<byte> input, int level, out EncodedBlock? result)
	{
		KrakenReuse? hook = ReuseBlock;
		if (hook != null)
		{
			byte[]? payload = hook(input, level, out bool multiChunk, out int firstChunkSize, out int boundaryFlags);
			if (payload != null)
			{
				result = payload.Length == 0 ? null : new EncodedBlock(payload, multiChunk, firstChunkSize, boundaryFlags);
				return true;
			}
		}
		result = null;
		return false;
	}

	public static void CapturePlayGo(object inner, ulong innerOffset, ulong imageSize)
	{
		PlayGo?.Invoke(new object[] { "capture", inner, innerOffset, imageSize });
	}

	public static void ApplyPlayGo(object entries)
	{
		PlayGo?.Invoke(new object[] { "apply", entries });
	}
}
