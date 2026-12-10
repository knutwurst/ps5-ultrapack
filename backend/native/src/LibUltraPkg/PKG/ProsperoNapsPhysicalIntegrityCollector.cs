// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Threading;
using LibUltraPkg.Util;

namespace LibUltraPkg.PKG;

internal sealed class ProsperoNapsPhysicalIntegrityCollector : IDisposable
{
	private const int BlockSize = 65536;

	private readonly byte[] checkCodes;

	private readonly ThreadLocal<XtsBlockTransform> transforms;

	public ProsperoNapsPhysicalIntegrityCollector(int blockCount, ReadOnlySpan<byte> pfsImageKey, ReadOnlySpan<byte> pfsImageSeed)
	{
		if (blockCount < 0)
		{
			throw new ArgumentOutOfRangeException("blockCount");
		}
		if (pfsImageKey.Length != 32 || pfsImageSeed.Length != 16)
		{
			throw new ArgumentException("NAPS pfs-image-key and pfs-image-seed must contain exactly 32 and 16 bytes.");
		}
		Span<byte> span = stackalloc byte[20];
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0, 4), 1u);
		pfsImageSeed.CopyTo(span.Slice(4, span.Length - 4));
		byte[] array = HMACSHA256.HashData(pfsImageKey, span);
		byte[] dataKey = array.AsSpan(16, 16).ToArray();
		byte[] tweakKey = array.AsSpan(0, 16).ToArray();
		checkCodes = new byte[checked(blockCount * 4)];
		transforms = new ThreadLocal<XtsBlockTransform>(() => new XtsBlockTransform(dataKey, tweakKey), trackAllValues: true);
	}

	public void Observe(int blockIndex, ReadOnlyMemory<byte> plaintext)
	{
		if ((uint)blockIndex >= (uint)(checkCodes.Length / 4))
		{
			throw new ArgumentOutOfRangeException("blockIndex");
		}
		if (plaintext.Length != 65536)
		{
			throw new ArgumentException("A physical NAPS block must contain exactly 64 KiB.");
		}
		byte[] array = ArrayPool<byte>.Shared.Rent(65536);
		try
		{
			plaintext.Span.CopyTo(array);
			transforms.Value.CryptSector(array, 65536, (ulong)blockIndex, encrypt: true);
			BinaryPrimitives.WriteUInt32LittleEndian(checkCodes.AsSpan(blockIndex * 4, 4), ProsperoCrc32C.Compute(array.AsSpan(0, 65536)));
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(array);
		}
	}

	public byte[] GetCheckCodes()
	{
		return checkCodes;
	}

	public void Dispose()
	{
		foreach (XtsBlockTransform value in transforms.Values)
		{
			value.Dispose();
		}
		transforms.Dispose();
	}
}
