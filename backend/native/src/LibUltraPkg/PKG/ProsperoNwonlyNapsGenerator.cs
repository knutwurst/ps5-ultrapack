// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibUltraPkg.PFS;
using LibUltraPkg.PFS.Compression;

namespace LibUltraPkg.PKG;

public static class ProsperoNwonlyNapsGenerator
{
	private const int Block64K = 65536;

	private const long Ublock256K = 262144L;

	public static byte[] Generate(ProsperoPs5InnerImageResult result, IReadOnlyCollection<long>? runOverride = null, byte[]? outerBlockCmacKey = null)
	{
		ArgumentNullException.ThrowIfNull(result, "result");
		if (outerBlockCmacKey != null && outerBlockCmacKey.Length != 16)
		{
			throw new ArgumentException("NAPS outer-block CMAC key must be exactly 16 bytes.", "outerBlockCmacKey");
		}
		IReadOnlyList<ProsperoPs5InnerPlacement> placements = result.Placements;
		long num = result.Ndblock * 65536;
		long metaBaseLogical = result.MetaBaseLogical;
		long dataEndLogical = result.DataEndLogical;
		ProsperoPfsShufflePattern[] source = (from pattern in (from chunk in placements.SelectMany((ProsperoPs5InnerPlacement placement) => placement.CompressionBlocks ?? Array.Empty<ProsperoInnerDataBlockChunk>())
				select chunk.ShufflePattern into pattern
				where pattern != ProsperoPfsShufflePattern.None
				select pattern).Distinct()
			orderby pattern
			select pattern).ToArray();
		Dictionary<ProsperoPfsShufflePattern, byte> shuffleIndexes = source.Select((ProsperoPfsShufflePattern pattern, int index) => (pattern: pattern, index: checked((byte)(index + 1)))).ToDictionary(((ProsperoPfsShufflePattern pattern, byte index) item) => item.pattern, ((ProsperoPfsShufflePattern pattern, byte index) item) => item.index);
		IReadOnlyList<byte[]> shufflePatterns = source.Select(ToShuffleDescriptor).ToArray();
		List<NapsFilePlacement> files = placements.Select((ProsperoPs5InnerPlacement p) => new NapsFilePlacement
		{
			OnDiskOffset = p.OnDiskOffset,
			LogicalOffset = p.LogicalOffset,
			OnDiskSize = p.OnDiskSize,
			UncompressedSize = p.UncompressedSize,
			StoreRaw = p.StoreRaw,
			CompressedKde = 2,
			CompressionBlocks = (p.CompressionBlocks ?? Array.Empty<ProsperoInnerDataBlockChunk>())
		}).ToList();
		HashSet<long> runStartOnDiskOffsets = ((runOverride == null) ? new HashSet<long>() : new HashSet<long>(runOverride));
		List<NapsCblockPlanEntry> list = new List<NapsCblockPlanEntry>();
		long num2 = metaBaseLogical - dataEndLogical;
		int num3 = (int)((num2 > 0) ? ((num2 + 262144 - 1) / 262144) : 0);
		for (int num4 = 0; num4 < num3; num4++)
		{
			bool flag = Math.Min(262144L, num2 - (long)num4 * 262144L) > 131072;
			list.Add(new NapsCblockPlanEntry
			{
				StartRun = (num4 == 0),
				OnDiskOffset = result.BlockInfoOnDiskOffset,
				LogicalOffset = dataEndLogical + (long)num4 * 262144L,
				EvenChunkCompressedLength = 8L,
				StreamLength = (flag ? 16 : 8),
				Even = 1,
				Odd = (flag ? ((byte)1) : ((byte)0)),
				KdePredictor = 0,
				ShuffleIndex = 0
			});
		}
		IReadOnlyList<ProsperoInnerMetaBlockChunk> readOnlyList = result.MetadataBlocks;
		if (readOnlyList.Count == 0)
		{
			readOnlyList = ProsperoCompressedPfsFile.Parse(ProsperoCompressedPfsImage.Pack(result.MetadataPlaintext, 7, result.CompressionBlockSize)).Blocks.Select((ProsperoPfsBlock b) => new ProsperoInnerMetaBlockChunk(b.CompressedSize, b.UncompressedSize, b.IsMultiChunk, b.FirstChunkCompressedSize, b.Flags)).ToList();
		}
		long num5 = result.MetadataOnDiskOffset;
		long num6 = metaBaseLogical;
		int count = readOnlyList.Count;
		for (int num7 = 0; num7 < count; num7++)
		{
			ProsperoInnerMetaBlockChunk prosperoInnerMetaBlockChunk = readOnlyList[num7];
			bool flag2 = prosperoInnerMetaBlockChunk.CompressedSize == prosperoInnerMetaBlockChunk.UncompressedSize;
			int num8;
			if (flag2)
			{
				num8 = Math.Min(prosperoInnerMetaBlockChunk.CompressedSize, 131072);
			}
			else
			{
				num8 = (prosperoInnerMetaBlockChunk.IsMultiChunk ? prosperoInnerMetaBlockChunk.FirstChunkCompressedSize : prosperoInnerMetaBlockChunk.CompressedSize);
			}
			list.Add(new NapsCblockPlanEntry
			{
				StartRun = (num7 == 0),
				OnDiskOffset = num5,
				LogicalOffset = num6,
				EvenChunkCompressedLength = num8,
				StreamLength = prosperoInnerMetaBlockChunk.CompressedSize,
				Even = (byte)(flag2 ? 1 : ToNapsHalfMode(prosperoInnerMetaBlockChunk.BoundaryFlags, firstHalf: true)),
				Odd = (flag2 ? ((prosperoInnerMetaBlockChunk.CompressedSize > 131072) ? ((byte)1) : ((byte)0)) : ((byte)(prosperoInnerMetaBlockChunk.IsMultiChunk ? ToNapsHalfMode(prosperoInnerMetaBlockChunk.BoundaryFlags, firstHalf: false) : 0))),
				KdePredictor = 0,
				ShuffleIndex = 0
			});
			num5 += prosperoInnerMetaBlockChunk.CompressedSize;
			num6 += prosperoInnerMetaBlockChunk.UncompressedSize;
		}
		list.Add(new NapsCblockPlanEntry
		{
			StartRun = true,
			OnDiskOffset = num5,
			LogicalOffset = num,
			Terminator = true
		});
		List<long> list2 = new List<long>(result.AfidLogicalOffsets);
		if (list2.Count != 0)
		{
			if (list2[list2.Count - 1] == dataEndLogical)
			{
				goto IL_0469;
			}
		}
		list2.Add(dataEndLogical);
		goto IL_0469;
		IL_0469:
		list2.Add(metaBaseLogical);
		list2.Add(num);
		byte[] array = Enumerable.Repeat((byte)0, list2.Count).ToArray();
		int numUBlocks;
		int num9;
		IReadOnlyList<byte[]> outerBlockDigests;
		checked
		{
			foreach (ProsperoPs5SparseAfidHole sparseAfidHole in result.SparseAfidHoles)
			{
				array[(int)sparseAfidHole.Afid] = 64;
			}
			array[^1] = 64;
			numUBlocks = (int)unchecked(checked(num + 262144 - 1) / 262144) + 1;
			num9 = (int)unchecked(checked(result.ImageLength + 65536 - 1) / 65536);
			outerBlockDigests = null;
		}
		if (outerBlockCmacKey != null)
		{
			List<byte[]> list3 = new List<byte[]>(num9);
			using Stream stream = result.OpenImage();
			byte[] array2 = new byte[65536];
			for (int num10 = 0; num10 < num9; num10++)
			{
				Array.Clear(array2);
				int num11;
				checked
				{
					num11 = (int)Math.Min(65536L, result.ImageLength - unchecked((long)num10) * 65536L);
				}
				stream.Position = (long)num10 * 65536L;
				if (num11 > 0)
				{
					stream.ReadExactly(array2.AsSpan(0, num11));
				}
				list3.Add(ProsperoNapsImage.ComputeOuterBlockDigest(array2, outerBlockCmacKey));
			}
			outerBlockDigests = list3;
		}
		List<NapsCblockPlanEntry> source2 = ProsperoNapsLayoutBuilder.DeriveDataRegionBlocks(files, runStartOnDiskOffsets, shuffleIndexes);
		source2 = source2.OrderBy((NapsCblockPlanEntry block) => block.LogicalOffset).ToList();
		source2.AddRange(list);
		return ProsperoNapsLayout.BuildLayout(ProsperoNapsLayoutBuilder.BuildDocument(new NapsGenerationRequest
		{
			NumUBlocks = numUBlocks,
			NumOuterBlocks = num9,
			FileLogicalOffsets = list2,
			FileOffsetTypes = array,
			Blocks = source2,
			OuterBlockDigests = outerBlockDigests,
			ShufflePatterns = shufflePatterns
		}));
	}

	private static byte[] ToShuffleDescriptor(ProsperoPfsShufflePattern pattern)
	{
		int[] item = ProsperoPfsShuffle.Describe(pattern).Fields;
		if (item.Length > 8)
		{
			throw new InvalidDataException($"Shuffle pattern {pattern} has too many fields.");
		}
		byte[] array = new byte[8];
		for (int i = 0; i < item.Length; i++)
		{
			array[i] = checked((byte)item[i]);
		}
		return array;
	}

	private static byte ToNapsHalfMode(int boundaryFlags, bool firstHalf)
	{
		int num = (firstHalf ? 2 : 32);
		int num2 = (firstHalf ? 1 : 16);
		int num3 = (((boundaryFlags & num) != 0) ? 4 : ((!firstHalf) ? 1 : 0));
		if ((boundaryFlags & num2) != 0)
		{
			num3 |= 2;
		}
		if (firstHalf)
		{
			num3 |= 1;
		}
		return checked((byte)num3);
	}
}
