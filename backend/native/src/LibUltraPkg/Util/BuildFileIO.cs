// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;
using System.Text;

namespace LibUltraPkg.Util;

internal static class BuildFileIO
{
	internal static T Retry<T>(string path, Func<T> operation)
	{
		ProsperoDiskSpaceRecovery.Session current = ProsperoDiskSpaceRecovery.Current;
		while (true)
		{
			long observedGeneration = current?.Generation ?? 0;
			try
			{
				return operation();
			}
			catch (IOException error) when (current != null && ProsperoDiskSpaceRecovery.IsDiskFull(error))
			{
				current.Recover(path, error, observedGeneration);
			}
		}
	}

	internal static FileStream Open(string path, FileMode mode, FileAccess access = FileAccess.ReadWrite, FileShare share = FileShare.None, int bufferSize = 4096, FileOptions options = FileOptions.None)
	{
		FileStream? hooked = SourceHooks.TryOpenFile(path, (int)mode);
		if (hooked != null)
		{
			return hooked;
		}
		ArgumentOutOfRangeException.ThrowIfNegative(bufferSize, "bufferSize");
		return Retry(path, () =>
		{
			ProsperoDiskSpaceRecovery.Session current = ProsperoDiskSpaceRecovery.Current;
			return (current == null || access == FileAccess.Read) ? new FileStream(path, mode, access, share, bufferSize, options) : new RecoverableFileStream(path, mode, access, share, bufferSize, options, current);
		});
	}

	internal static DirectoryInfo CreateDirectory(string path)
	{
		return Retry(path, () => Directory.CreateDirectory(path));
	}

	internal static void Move(string source, string destination, bool overwrite = false)
	{
		Retry(destination, () =>
		{
			File.Move(source, destination, overwrite);
			return true;
		});
	}

	internal static void WriteAllBytes(string path, byte[] bytes)
	{
		using FileStream fileStream = Open(path, FileMode.Create, FileAccess.Write);
		fileStream.Write(bytes);
	}

	internal static void WriteAllText(string path, string text, Encoding encoding)
	{
		using FileStream stream = Open(path, FileMode.Create, FileAccess.Write);
		using StreamWriter streamWriter = new StreamWriter(stream, encoding);
		streamWriter.Write(text);
	}

	internal static void Copy(string source, string destination, bool overwrite = false)
	{
		if (ProsperoDiskSpaceRecovery.Current == null)
		{
			File.Copy(source, destination, overwrite);
			return;
		}
		using FileStream fileStream = File.OpenRead(source);
		using FileStream destination2 = Open(destination, (!overwrite) ? FileMode.CreateNew : FileMode.Create, FileAccess.Write);
		fileStream.CopyTo(destination2);
	}
}
