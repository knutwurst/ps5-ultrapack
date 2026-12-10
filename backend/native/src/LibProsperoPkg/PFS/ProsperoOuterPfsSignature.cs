using System;
using LibProsperoPkg.Util;

namespace LibProsperoPkg.PFS;

public static class ProsperoOuterPfsSignature
{
	public const int HashLength = 32;

	public const ulong SignedBlockTweakFlag = 140737488355328uL;

	public const int SuperblockIcvCoverage = 1440;

	public const int SuperblockIcvOffset = 896;

	public const int SuperblockRootHashOffset = 184;

	public const int SuperblockRootBlockIndexOffset = 216;

	public static byte[] ComputeBlockHash(ReadOnlySpan<byte> plaintextBlock)
	{
		return ProsperoSha3.HashData(plaintextBlock);
	}

	public static ulong BlockSector(int blockIndex, bool signed)
	{
		if (blockIndex < 0)
		{
			throw new ArgumentOutOfRangeException("blockIndex");
		}
		ulong num = (uint)blockIndex;
		if (signed)
		{
			num |= 0x800000000000L;
		}
		return num;
	}

	public static byte[] ComputeSuperblockIcv(ReadOnlySpan<byte> superblock)
	{
		if (superblock.Length < 1440)
		{
			throw new ArgumentException($"Superblock must be at least 0x{1440:x} bytes to compute the ICV.", "superblock");
		}
		Span<byte> span = stackalloc byte[1440];
		superblock.Slice(0, 1440).CopyTo(span);
		span.Slice(896, 32).Clear();
		return ProsperoSha3.HashData(span);
	}

	public static void WriteSuperblockIcv(Span<byte> superblock)
	{
		ComputeSuperblockIcv(superblock).CopyTo(superblock.Slice(896, 32));
	}
}
