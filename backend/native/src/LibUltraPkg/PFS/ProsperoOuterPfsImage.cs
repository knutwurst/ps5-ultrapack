// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;
using System.Threading;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public static class ProsperoOuterPfsImage
{
	public const int DefaultBlockSize = 65536;

	public static int MetadataBlockIndex(long imageOffset, long metadataOffset, int blockSize = 65536)
	{
		if (blockSize <= 0 || (blockSize & 0xF) != 0)
		{
			throw new ArgumentOutOfRangeException("blockSize", "Block size must be a positive multiple of 16.");
		}
		if (metadataOffset < imageOffset)
		{
			throw new ArgumentOutOfRangeException("metadataOffset", "Metadata offset must not precede the image offset.");
		}
		long num = metadataOffset - imageOffset;
		if (num % blockSize != 0L)
		{
			throw new ArgumentException("Metadata offset is not block-aligned within the image.", "metadataOffset");
		}
		checked
		{
			return (int)unchecked(num / blockSize);
		}
	}

	public static int Transform(Span<byte> image, ReadOnlySpan<byte> tweakKey, ReadOnlySpan<byte> dataKey, int blockSize, int plaintextBlockIndex, bool encrypt)
	{
		if (tweakKey.Length != 16)
		{
			throw new ArgumentException($"Tweak key must be 16 bytes (was {tweakKey.Length}).", "tweakKey");
		}
		if (dataKey.Length != 16)
		{
			throw new ArgumentException($"Data key must be 16 bytes (was {dataKey.Length}).", "dataKey");
		}
		if (blockSize <= 0 || (blockSize & 0xF) != 0)
		{
			throw new ArgumentOutOfRangeException("blockSize", "Block size must be a positive multiple of 16.");
		}
		using XtsBlockTransform xtsBlockTransform = new XtsBlockTransform(dataKey.ToArray(), tweakKey.ToArray());
		int num = (image.Length + blockSize - 1) / blockSize;
		int num2 = 0;
		for (int i = 0; i < num; i++)
		{
			if (i != plaintextBlockIndex)
			{
				int num3 = i * blockSize;
				int num4 = Math.Min(blockSize, image.Length - num3);
				if ((num4 & 0xF) != 0)
				{
					throw new ArgumentException($"Block {i} length {num4} is not a multiple of the AES block size (16).", "image");
				}
				byte[] array = image.Slice(num3, num4).ToArray();
				xtsBlockTransform.CryptSector(array, (ulong)i, encrypt);
				array.CopyTo(image.Slice(num3, num4));
				num2++;
			}
		}
		return num2;
	}

	public static int Transform(Span<byte> image, ReadOnlySpan<byte> tweakKey, ReadOnlySpan<byte> dataKey, int blockSize, ReadOnlySpan<ProsperoOuterBlockKind> blockKinds, bool encrypt)
	{
		return Transform(image, tweakKey, dataKey, blockSize, blockKinds, ReadOnlySpan<ulong>.Empty, encrypt);
	}

	public static int Transform(Span<byte> image, ReadOnlySpan<byte> tweakKey, ReadOnlySpan<byte> dataKey, int blockSize, ReadOnlySpan<ProsperoOuterBlockKind> blockKinds, ReadOnlySpan<ulong> blockSectors, bool encrypt)
	{
		if (tweakKey.Length != 16)
		{
			throw new ArgumentException($"Tweak key must be 16 bytes (was {tweakKey.Length}).", "tweakKey");
		}
		if (dataKey.Length != 16)
		{
			throw new ArgumentException($"Data key must be 16 bytes (was {dataKey.Length}).", "dataKey");
		}
		if (blockSize <= 0 || (blockSize & 0xF) != 0)
		{
			throw new ArgumentOutOfRangeException("blockSize", "Block size must be a positive multiple of 16.");
		}
		int num = (image.Length + blockSize - 1) / blockSize;
		if (blockKinds.Length != num)
		{
			throw new ArgumentException($"blockKinds length ({blockKinds.Length}) must equal the block count ({num}).", "blockKinds");
		}
		bool flag = !blockSectors.IsEmpty;
		if (flag && blockSectors.Length != num)
		{
			throw new ArgumentException($"blockSectors length ({blockSectors.Length}) must equal the block count ({num}).", "blockSectors");
		}
		using XtsBlockTransform xtsBlockTransform = new XtsBlockTransform(dataKey.ToArray(), tweakKey.ToArray());
		int num2 = 0;
		for (int i = 0; i < num; i++)
		{
			ProsperoOuterBlockKind prosperoOuterBlockKind = blockKinds[i];
			if (prosperoOuterBlockKind != ProsperoOuterBlockKind.Plaintext)
			{
				int num3 = i * blockSize;
				int num4 = Math.Min(blockSize, image.Length - num3);
				if ((num4 & 0xF) != 0)
				{
					throw new ArgumentException($"Block {i} length {num4} is not a multiple of the AES block size (16).", "image");
				}
				ulong sectorNum = (flag ? blockSectors[i] : ProsperoOuterPfsSignature.BlockSector(i, prosperoOuterBlockKind == ProsperoOuterBlockKind.Signed));
				byte[] array = image.Slice(num3, num4).ToArray();
				xtsBlockTransform.CryptSector(array, sectorNum, encrypt);
				array.CopyTo(image.Slice(num3, num4));
				num2++;
			}
		}
		return num2;
	}

	public static int Transform(Stream input, Stream output, long length, ReadOnlySpan<byte> tweakKey, ReadOnlySpan<byte> dataKey, int blockSize, ReadOnlySpan<ProsperoOuterBlockKind> blockKinds, bool encrypt, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null)
	{
		ArgumentNullException.ThrowIfNull(input, "input");
		ArgumentNullException.ThrowIfNull(output, "output");
		if (!input.CanRead)
		{
			throw new ArgumentException("Input stream must be readable.", "input");
		}
		if (!output.CanWrite)
		{
			throw new ArgumentException("Output stream must be writable.", "output");
		}
		if (input == output)
		{
			throw new ArgumentException("Streaming outer-PFS transform requires distinct input and output streams.");
		}
		if (length < 0)
		{
			throw new ArgumentOutOfRangeException("length");
		}
		if (tweakKey.Length != 16)
		{
			throw new ArgumentException($"Tweak key must be 16 bytes (was {tweakKey.Length}).", "tweakKey");
		}
		if (dataKey.Length != 16)
		{
			throw new ArgumentException($"Data key must be 16 bytes (was {dataKey.Length}).", "dataKey");
		}
		if (blockSize <= 0 || (blockSize & 0xF) != 0)
		{
			throw new ArgumentOutOfRangeException("blockSize", "Block size must be a positive multiple of 16.");
		}
		if ((length & 0xF) != 0L)
		{
			throw new ArgumentException("Outer-PFS length must be a multiple of the AES block size.", "length");
		}
		long num = checked(length + blockSize - 1) / blockSize;
		if (num > int.MaxValue)
		{
			throw new ArgumentOutOfRangeException("length", "Outer-PFS block count exceeds Int32.");
		}
		int num2 = (int)num;
		if (blockKinds.Length != num2)
		{
			throw new ArgumentException($"blockKinds length ({blockKinds.Length}) must equal the block count ({num2}).", "blockKinds");
		}
		using XtsBlockTransform xtsBlockTransform = new XtsBlockTransform(dataKey.ToArray(), tweakKey.ToArray());
		byte[] array = new byte[blockSize];
		int num3 = 0;
		long num4 = length;
		int num5 = 10;
		long num6 = Math.Max(1L, (long)Math.Ceiling((decimal)num2 * 0.10m));
		for (int i = 0; i < num2; i++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			int num7 = checked((int)Math.Min(blockSize, num4));
			input.ReadExactly(array, 0, num7);
			ProsperoOuterBlockKind prosperoOuterBlockKind = blockKinds[i];
			if (prosperoOuterBlockKind != ProsperoOuterBlockKind.Plaintext)
			{
				ulong sectorNum = ProsperoOuterPfsSignature.BlockSector(i, prosperoOuterBlockKind == ProsperoOuterBlockKind.Signed);
				if (num7 == array.Length)
				{
					xtsBlockTransform.CryptSector(array, sectorNum, encrypt);
				}
				else
				{
					byte[] array2 = array.AsSpan(0, num7).ToArray();
					xtsBlockTransform.CryptSector(array2, sectorNum, encrypt);
					array2.CopyTo(array, 0);
				}
				num3++;
			}
			output.Write(array, 0, num7);
			num4 -= num7;
			long num8 = (long)i + 1L;
			if (progress != null && (num8 >= num6 || num8 == num2))
			{
				int num9 = (int)((num8 == num2) ? 100 : (num8 * 100 / num2 / 10 * 10));
				progress(num9);
				num5 = ((num9 >= 100) ? 101 : Math.Min(100, num9 + 10));
				num6 = ((num5 > 100) ? long.MaxValue : Math.Max(1L, (long)Math.Ceiling((decimal)num2 * (decimal)num5 / 100m)));
			}
		}
		return num3;
	}

	public static int EncryptInPlace(Span<byte> image, byte[] ekpfs, byte[] seed, int plaintextBlockIndex, int blockSize = 65536)
	{
		var (array, array2) = ProsperoPfsKeys.DeriveImageEncryptionKeys(ekpfs, seed);
		return Transform(image, array, array2, blockSize, plaintextBlockIndex, encrypt: true);
	}

	public static int DecryptInPlace(Span<byte> image, byte[] ekpfs, byte[] seed, int plaintextBlockIndex, int blockSize = 65536)
	{
		var (array, array2) = ProsperoPfsKeys.DeriveImageEncryptionKeys(ekpfs, seed);
		return Transform(image, array, array2, blockSize, plaintextBlockIndex, encrypt: false);
	}

	public static int EncryptInPlace(Span<byte> image, string contentId, string passcode, byte[] seed, int plaintextBlockIndex, int blockSize = 65536)
	{
		return EncryptInPlace(image, ProsperoPfsKeys.DeriveEkpfs(contentId, passcode), seed, plaintextBlockIndex, blockSize);
	}

	public static int DecryptInPlace(Span<byte> image, string contentId, string passcode, byte[] seed, int plaintextBlockIndex, int blockSize = 65536)
	{
		return DecryptInPlace(image, ProsperoPfsKeys.DeriveEkpfs(contentId, passcode), seed, plaintextBlockIndex, blockSize);
	}
}
