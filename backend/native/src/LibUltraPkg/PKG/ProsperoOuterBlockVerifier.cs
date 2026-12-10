// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using LibUltraPkg.PFS;
using LibUltraPkg.Util;

namespace LibUltraPkg.PKG;

public sealed class ProsperoOuterBlockVerifier
{
	private readonly byte[] digests;

	private readonly byte[] legacySignKey;

	private readonly byte[] nativeSignKey;

	private readonly bool[] checkedBlocks;

	public int BlockCount { get; }

	private ProsperoOuterBlockVerifier(byte[] digests, byte[] legacySignKey, byte[] nativeSignKey, int blockCount)
	{
		this.digests = digests;
		this.legacySignKey = legacySignKey;
		this.nativeSignKey = nativeSignKey;
		BlockCount = blockCount;
		checkedBlocks = new bool[blockCount];
	}

	public static ProsperoOuterBlockVerifier? Open(string packagePath, string passcode)
	{
		using FileStream input = File.OpenRead(packagePath);
		ProsperoPkg package = ProsperoPkgReader.Read(input);
		ProsperoPackageMap map = ProsperoPackageArchive.Inspect(input);
		byte[] superblock = new byte[65536];
		input.Position = checked(map.OuterPfsOffset + (long)map.OuterSuperblockIndex * 65536L);
		input.ReadExactly(superblock);
		return Create(ProsperoPackageArchive.TryReadCntEntry(packagePath, passcode, 1034u), package, map, passcode, superblock);
	}

	internal static ProsperoOuterBlockVerifier? Create(byte[]? imageDigests, ProsperoPkg package, ProsperoPackageMap map, string passcode, byte[] outerSuperblock)
	{
		if (imageDigests == null || package.Header == null || map.OuterPfsSize <= 0 || map.OuterPfsSize % 65536 != 0L)
		{
			return null;
		}
		long blocks = map.OuterPfsSize / 65536;
		if (blocks > int.MaxValue || imageDigests.LongLength != blocks * 32)
		{
			throw new InvalidDataException($"imagedigs.dat is {imageDigests.Length:N0} bytes; the outer image has {blocks:N0} blocks.");
		}
		byte[] seed = outerSuperblock.AsSpan(880, 16).ToArray();
		byte[] ekpfs = ProsperoPfsKeys.DeriveEkpfs(package.Header.ContentId, passcode);
		return new ProsperoOuterBlockVerifier(imageDigests, Crypto.PfsGenSignKey(ekpfs, seed), Crypto.PfsGenSignKey(ekpfs, seed, newCrypt: true), (int)blocks);
	}

	public bool Matches(int index, ReadOnlySpan<byte> block)
	{
		if ((uint)index >= (uint)BlockCount || block.Length != 65536)
		{
			return false;
		}
		ReadOnlySpan<byte> expected = digests.AsSpan(index * 32, 32);
		return Reversed(ProsperoImageDigests.Sha3_256(block)).AsSpan().SequenceEqual(expected)
			|| Reversed(HMACSHA256.HashData(legacySignKey, block)).AsSpan().SequenceEqual(expected)
			|| Reversed(HMACSHA256.HashData(nativeSignKey, block)).AsSpan().SequenceEqual(expected);
	}

	public bool IsChecked(int index)
	{
		if ((uint)index < (uint)BlockCount)
		{
			return checkedBlocks[index];
		}
		return false;
	}

	public void Check(int index, ReadOnlySpan<byte> block)
	{
		if ((uint)index < (uint)BlockCount && checkedBlocks[index])
		{
			return;
		}
		if (!Matches(index, block))
		{
			throw new InvalidDataException($"Package block {index:N0} does not match its checksum in imagedigs.dat: the package is damaged.");
		}
		checkedBlocks[index] = true;
	}

	private static byte[] Reversed(byte[] digest)
	{
		Array.Reverse(digest);
		return digest;
	}
}
