// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using LibUltraPkg.PFS.Compression;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPfsLayoutOptions
{
	public uint BlockSize { get; set; } = 65536u;

	public bool CompressFilesWithKraken { get; set; }

	public PfsFileCompressionMethod FileCompression { get; set; }

	public int CompressionLevel { get; set; } = 8;

	public int ZlibMaxDegreeOfParallelism { get; set; }

	public int KrakenMaxDegreeOfParallelism { get; set; }

	public PfsZlibFileSelection ZlibFileSelection { get; set; }

	public int KrakenLevel
	{
		get
		{
			return CompressionLevel;
		}
		set
		{
			CompressionLevel = value;
		}
	}

	public long MinimumKrakenFileSize { get; set; }

	public bool KrakenOnlyWhenSmaller { get; set; }

	public int KrakenMinimumSavingsPercent { get; set; }

	public Func<string, IReadOnlyCollection<PprPfsRawRange>?>? KrakenRawRangeProvider { get; set; }

	public bool OptimizeFileLayoutForReadSpeed { get; set; }

	public long ReadPrioritySmallFileSize { get; set; } = 1048576L;

	public IReadOnlyCollection<string> ReadPriorityPatterns { get; set; } = PprPfsReadOptimizationOptions.DefaultLatencySensitivePatterns;

	public bool UsePublisherPprLayout { get; set; }

	public bool FilterOuterPackageEntries { get; set; } = true;

	public IReadOnlyCollection<string> KrakenExcludePatterns { get; set; } = DefaultKrakenExcludePatterns;

	public IReadOnlyCollection<string> CompressionExcludePatterns
	{
		get
		{
			return KrakenExcludePatterns;
		}
		set
		{
			KrakenExcludePatterns = value;
		}
	}

	public static IReadOnlyCollection<string> DefaultKrakenExcludePatterns { get; } = new string[1] { "sce_sys/**" };

	public DateTime TimeStamp { get; set; } = DateTime.UnixEpoch;

	public IReadOnlyCollection<string> ExcludeFileNames { get; set; } = DefaultExcludeFileNames;

	public static IReadOnlyCollection<string> DefaultExcludeFileNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "keystone", "disc_info.dat", "pfs-version.dat", "ext_info.dat" };

	public IReadOnlyCollection<string> ExcludeFileSuffixes { get; set; } = DefaultExcludeFileSuffixes;

	public static IReadOnlyCollection<string> DefaultExcludeFileSuffixes { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".gp4", ".gp5", ".esbak", ".dds" };
}
