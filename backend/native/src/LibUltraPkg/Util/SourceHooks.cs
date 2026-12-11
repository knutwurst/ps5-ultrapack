// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System;
using System.IO;
using LibUltraPkg.PFS.Compression.Oodle;

namespace LibUltraPkg.Util;

public static class SourceHooks
{
	public static Func<string?, Stream?>? Open;

	public static Func<string, long>? Length;

	public static Func<string, int, FileStream?>? OpenFile;

	public delegate byte[]? KrakenReuse(ReadOnlySpan<byte> input, int level, out bool multiChunk, out int firstChunkSize, out int boundaryFlags);

	public static KrakenReuse? ReuseBlock;

	public static Func<object, object?>? PlayGo;

	public static Func<string, int>? DataChunk;

	public static bool StrictOfficial;

	public static bool NoDedup;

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
