// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace LibUltraPkg.Util;

public sealed class XtsBlockTransform : IDisposable
{
	private readonly Aes cipher;

	private readonly Aes tweakCipher;

	private readonly ICryptoTransform encryptor;

	private readonly ICryptoTransform decryptor;

	private readonly ICryptoTransform tweakEncryptor;

	private readonly byte[] tweak = new byte[16];

	private readonly byte[] xor = new byte[16];

	private readonly byte[] encryptedTweak = new byte[16];

	private byte[] tweakStream = Array.Empty<byte>();

	private byte[] workBuffer = Array.Empty<byte>();

	public XtsBlockTransform(byte[] dataKey, byte[] tweakKey)
	{
		cipher = CreateEcbAes(dataKey);
		tweakCipher = CreateEcbAes(tweakKey);
		encryptor = cipher.CreateEncryptor();
		decryptor = cipher.CreateDecryptor();
		tweakEncryptor = tweakCipher.CreateEncryptor();
	}

	private static Aes CreateEcbAes(byte[] key)
	{
		Aes aes = Aes.Create();
		aes.Mode = CipherMode.ECB;
		aes.KeySize = 128;
		aes.Key = key;
		aes.Padding = PaddingMode.None;
		aes.BlockSize = 128;
		return aes;
	}

	public void EncryptSector(byte[] sector, ulong sectorNum)
	{
		CryptSector(sector, sectorNum, encrypt: true);
	}

	public void DecryptSector(byte[] sector, ulong sectorNum)
	{
		CryptSector(sector, sectorNum);
	}

	public void CryptSector(byte[] sector, ulong sectorNum, bool encrypt = false)
	{
		ArgumentNullException.ThrowIfNull(sector, "sector");
		CryptSector(sector, sector.Length, sectorNum, encrypt);
	}

	public void CryptSector(byte[] sector, int length, ulong sectorNum, bool encrypt = false)
	{
		ArgumentNullException.ThrowIfNull(sector, "sector");
		ArgumentOutOfRangeException.ThrowIfNegative(length, "length");
		if (length > sector.Length)
		{
			throw new ArgumentOutOfRangeException("length");
		}
		if ((length & 0xF) != 0)
		{
			throw new ArgumentException("AES-XTS sector length must be a multiple of 16 bytes.", "length");
		}
		if (length == 0)
		{
			return;
		}
		BinaryPrimitives.WriteUInt64LittleEndian(tweak, sectorNum);
		Array.Clear(tweak, 8, 8);
		tweakEncryptor.TransformBlock(tweak, 0, 16, encryptedTweak, 0);
		ICryptoTransform cryptoTransform = (encrypt ? encryptor : decryptor);
		if (cryptoTransform.CanTransformMultipleBlocks)
		{
			EnsureSectorCapacity(length);
			for (int i = 0; i < length; i += 16)
			{
				encryptedTweak.AsSpan().CopyTo(tweakStream.AsSpan(i, 16));
				AdvanceEncryptedTweak();
			}
			XorBuffers(sector, tweakStream, workBuffer, length);
			int num = cryptoTransform.TransformBlock(workBuffer, 0, length, sector, 0);
			if (num != length)
			{
				throw new CryptographicException($"AES-ECB transformed {num} of {length} XTS bytes.");
			}
			XorBuffers(sector, tweakStream, sector, length);
			return;
		}
		for (int j = 0; j < length; j += 16)
		{
			for (int k = 0; k < 16; k++)
			{
				xor[k] = (byte)(sector[k + j] ^ encryptedTweak[k]);
			}
			cryptoTransform.TransformBlock(xor, 0, 16, xor, 0);
			for (int l = 0; l < 16; l++)
			{
				sector[l + j] = (byte)(xor[l] ^ encryptedTweak[l]);
			}
			AdvanceEncryptedTweak();
		}
	}

	private void EnsureSectorCapacity(int length)
	{
		if (tweakStream.Length < length)
		{
			tweakStream = new byte[length];
		}
		if (workBuffer.Length < length)
		{
			workBuffer = new byte[length];
		}
	}

	private static void XorBuffers(byte[] left, byte[] right, byte[] destination, int length)
	{
		int i = 0;
		for (int count = Vector<byte>.Count; i <= length - count; i += count)
		{
			(new Vector<byte>(left, i) ^ new Vector<byte>(right, i)).CopyTo(destination, i);
		}
		for (; i < length; i++)
		{
			destination[i] = (byte)(left[i] ^ right[i]);
		}
	}

	private void AdvanceEncryptedTweak()
	{
		ulong num = BinaryPrimitives.ReadUInt64LittleEndian(encryptedTweak);
		ulong num2 = BinaryPrimitives.ReadUInt64LittleEndian(encryptedTweak.AsSpan(8));
		bool flag = (num2 & 0x8000000000000000uL) != 0;
		num2 = (num2 << 1) | (num >> 63);
		num <<= 1;
		if (flag)
		{
			num ^= 0x87;
		}
		BinaryPrimitives.WriteUInt64LittleEndian(encryptedTweak, num);
		BinaryPrimitives.WriteUInt64LittleEndian(encryptedTweak.AsSpan(8), num2);
	}

	public void Dispose()
	{
		encryptor.Dispose();
		decryptor.Dispose();
		tweakEncryptor.Dispose();
		cipher.Dispose();
		tweakCipher.Dispose();
	}
}
