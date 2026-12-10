// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS.Compression;

public static class ProsperoPfsDigest
{
	public const int DigestLength = 32;

	public const int FileDigestHeaderParamsLength = 24;

	public static bool IsSupported => ProsperoSha3.IsSupported;

	public static byte[] ComputeBlockDigest(ReadOnlySpan<byte> uncompressedBlock)
	{
		return ProsperoSha3.HashData(uncompressedBlock);
	}

	public static int ComputeBlockDigest(ReadOnlySpan<byte> data, Span<byte> destination)
	{
		return ProsperoSha3.HashData(data, destination);
	}

	public static bool VerifyBlockDigest(ReadOnlySpan<byte> uncompressedBlock, ReadOnlySpan<byte> expected)
	{
		if (expected.Length != 32)
		{
			return false;
		}
		Span<byte> span = stackalloc byte[32];
		ProsperoSha3.HashData(uncompressedBlock, span);
		return CryptographicOperations.FixedTimeEquals(span, expected);
	}

	private static void EnsureSupported()
	{
		_ = ProsperoSha3.IsSupported;
	}

	public static byte[] ComputeFileDigest(ReadOnlySpan<byte> headerParams, ReadOnlySpan<byte> shuffleSection, ReadOnlySpan<byte> boundarySection, ReadOnlySpan<byte> blockHashSection)
	{
		if (headerParams.Length != 24)
		{
			throw new ArgumentException($"headerParams must be exactly {24} bytes (container[0x08..0x20]).", "headerParams");
		}
		EnsureSupported();
		Span<byte> span = stackalloc byte[32];
		BinaryPrimitives.WriteUInt32LittleEndian(span, 1u);
		ReadOnlySpan<byte> readOnlySpan = headerParams.Slice(0, 8);
		readOnlySpan.CopyTo(span[4..]);
		readOnlySpan = headerParams.Slice(8, headerParams.Length - 8);
		readOnlySpan.CopyTo(span[16..]);
		using ProsperoSha3.Incremental incremental = new ProsperoSha3.Incremental();
		incremental.AppendData(span);
		incremental.AppendData(shuffleSection);
		incremental.AppendData(boundarySection);
		incremental.AppendData(blockHashSection);
		return incremental.GetHashAndReset();
	}

	public static bool VerifyFileDigest(ReadOnlySpan<byte> headerParams, ReadOnlySpan<byte> shuffleSection, ReadOnlySpan<byte> boundarySection, ReadOnlySpan<byte> blockHashSection, ReadOnlySpan<byte> expected)
	{
		if (expected.Length != 32)
		{
			return false;
		}
		return CryptographicOperations.FixedTimeEquals(ComputeFileDigest(headerParams, shuffleSection, boundarySection, blockHashSection), expected);
	}
}
