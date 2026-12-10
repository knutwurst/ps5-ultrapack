using System;
using System.IO;
using System.Security.Cryptography;
using LibProsperoPkg.Keys;
using LibProsperoPkg.Util;

namespace LibProsperoPkg.PFS;

public static class ProsperoPfsKeys
{
	public const uint EkpfsIndex = 1u;

	public static byte[] DeriveEkpfs(string contentId, string passcode)
	{
		ArgumentNullException.ThrowIfNull(contentId, "contentId");
		ArgumentNullException.ThrowIfNull(passcode, "passcode");
		return Crypto.ComputeKeys(contentId, passcode, 1u, useSha3: true);
	}

	public static byte[] DerivePublisherPfsImageKey(string primaryId, string passcode, byte[] pfsImageSeed)
	{
		ValidateSeed(pfsImageSeed);
		return HMACSHA256.HashData(DeriveEkpfs(primaryId, passcode), pfsImageSeed);
	}

	public static byte[] BuildPublisherImageKey(byte[] pfsImageKey)
	{
		ValidateEkpfs(pfsImageKey);
		byte[] array = ProsperoKeys.MountImageKey.ToArray();
		if (array.Length != 384)
		{
			throw new InvalidDataException("The publisher mount-image modulus must be exactly 0x180 bytes.");
		}
		byte[] array2 = new byte[2048];
		Crypto.RsaPkcs1EncryptKey(array, pfsImageKey, deterministic: true).CopyTo(array2, 0);
		ProsperoSha3.Shake128Data(ProsperoSha3.HashData(pfsImageKey), array2.AsSpan(384));
		return array2;
	}

	public static (byte[] TweakKey, byte[] DataKey) DeriveImageEncryptionKeys(byte[] ekpfs, byte[] seed)
	{
		ValidateEkpfs(ekpfs);
		ValidateSeed(seed);
		Tuple<byte[], byte[]> tuple = Crypto.PfsGenEncKey(ekpfs, seed, newCrypt: true);
		return (TweakKey: tuple.Item1, DataKey: tuple.Item2);
	}

	public static (byte[] TweakKey, byte[] DataKey) DeriveImageEncryptionKeys(string contentId, string passcode, byte[] seed)
	{
		return DeriveImageEncryptionKeys(DeriveEkpfs(contentId, passcode), seed);
	}

	public static byte[] DeriveImageSignKey(byte[] ekpfs, byte[] seed)
	{
		ValidateEkpfs(ekpfs);
		ValidateSeed(seed);
		return Crypto.PfsGenSignKey(ekpfs, seed, newCrypt: true);
	}

	private static void ValidateEkpfs(byte[] ekpfs)
	{
		ArgumentNullException.ThrowIfNull(ekpfs, "ekpfs");
		if (ekpfs.Length != 32)
		{
			throw new ArgumentException($"EKPFS must be exactly 32 bytes (was {ekpfs.Length}).", "ekpfs");
		}
	}

	private static void ValidateSeed(byte[] seed)
	{
		ArgumentNullException.ThrowIfNull(seed, "seed");
		if (seed.Length != 16)
		{
			throw new ArgumentException($"PFS seed must be exactly 16 bytes (was {seed.Length}).", "seed");
		}
	}
}
