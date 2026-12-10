// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.IO;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public class FSFile : FSNode
{
	public int LayoutPriority;

	private long _compressedSize;

	public readonly Action<Stream> Write;

	public bool Compress;

	public bool PprKrakenCompression;

	public string SourcePath { get; }

	public override long CompressedSize => _compressedSize;

	public FSFile(string origFileName)
		: this(origFileName, new FileInfo(origFileName).Length)
	{
	}

	internal FSFile(string origFileName, long size)
	{
		SourcePath = Path.GetFullPath(origFileName);
		Write = (Stream destination) =>
		{
			using FileStream fileStream = new FileStream(SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan);
			fileStream.CopyTo(destination, 1048576);
		};
		Size = size;
		_compressedSize = Size;
	}

	public FSFile(PfsBuilder b)
	{
		PFSCWriter pfsc = new PFSCWriter(b.CalculatePfsSize());
		Write = (Stream s) =>
		{
			pfsc.WritePFSCHeader(s);
			b.WriteImage(new OffsetStream(s, s.Position));
		};
		_compressedSize = b.CalculatePfsSize();
		Size = _compressedSize + pfsc.HeaderSize;
		name = "pfs_image.dat";
		Compress = true;
	}

	public FSFile(Action<Stream> writer, string name, long size)
	{
		Write = writer;
		base.name = name;
		Size = size;
		_compressedSize = Size;
	}

	public FSFile(Action<Stream> writer, string name, long size, long compressedSize, bool compress)
	{
		Write = writer;
		base.name = name;
		Size = size;
		_compressedSize = compressedSize;
		Compress = compress;
	}
}
