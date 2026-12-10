// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPs5InnerImageResult
{
	public int CompressionBlockSize { get; init; } = 262144;

	public IReadOnlyList<ProsperoPfsRegionHint> GeneratedCompressionRegionHints { get; init; } = Array.Empty<ProsperoPfsRegionHint>();

	public int AnalyzedShuffleBlockCount { get; init; }

	public required byte[] Image { get; init; }

	public string? ImagePath { get; init; }

	public required long ImageLength { get; init; }

	internal Func<Stream>? ImageStreamFactory { get; init; }

	public required byte[] MetadataPlaintext { get; init; }

	public required IReadOnlyList<ProsperoPs5MetaNode> Nodes { get; init; }

	public required long Ndblock { get; init; }

	public required IReadOnlyList<long> AfidLogicalOffsets { get; init; }

	public IReadOnlyList<long> EmptyFileLogicalOffsets { get; init; } = Array.Empty<long>();

	public IReadOnlyList<ProsperoPs5InnerPlacement> Placements { get; init; } = Array.Empty<ProsperoPs5InnerPlacement>();

	public bool HasCapturedPlaintextIntegrity => Placements.All((ProsperoPs5InnerPlacement placement) => placement.PlaintextIntegrityBlocks.Count != 0);

	public byte[] PhysicalBlockDigests { get; internal set; } = Array.Empty<byte>();

	public byte[] PhysicalBlockCheckCodes { get; internal set; } = Array.Empty<byte>();

	public int DeduplicatedBlockCount { get; init; }

	public long DeduplicatedBytes { get; init; }

	public int CoalescedBlockCount { get; init; }

	public long CoalescedBytes { get; init; }

	public int AlignmentRelocatedExtentCount { get; init; }

	public long AlignmentRelocatedBytes { get; init; }

	public long AlignmentBytesSaved { get; init; }

	public long PayloadInputWriteCount { get; init; }

	public long PayloadPhysicalWriteCount { get; init; }

	public long CombinedPayloadBytes { get; init; }

	public IReadOnlyList<ProsperoPs5SparseAfidHole> SparseAfidHoles { get; init; } = Array.Empty<ProsperoPs5SparseAfidHole>();

	public long BlockInfoOnDiskOffset { get; init; }

	public long MetadataOnDiskOffset { get; init; }

	public byte[] CompressedMetadata { get; init; } = Array.Empty<byte>();

	public IReadOnlyList<ProsperoInnerMetaBlockChunk> MetadataBlocks { get; init; } = Array.Empty<ProsperoInnerMetaBlockChunk>();

	public long DataEndLogical { get; init; }

	public long MetaBaseLogical { get; init; }

	public Stream OpenImage()
	{
		if (ImageStreamFactory != null)
		{
			return ImageStreamFactory();
		}
		if (ImagePath != null)
		{
			return BuildFileIO.Open(ImagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.RandomAccess);
		}
		return new MemoryStream(Image, writable: false);
	}
}
