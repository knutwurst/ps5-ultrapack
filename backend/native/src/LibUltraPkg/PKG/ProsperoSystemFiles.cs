// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LibUltraPkg.Util;

namespace LibUltraPkg.PKG;

public static class ProsperoSystemFiles
{
	public const uint NpbindMagic = 3532955672u;

	public const int NpbindSize = 532;

	public const int NptitleSize = 160;

	public const int LicenseDatSize = 1024;

	public const int LicenseInfoSize = 512;

	private const ushort NpbindCommIdTag = 16;

	private const int NpbindTlvStart = 128;

	private const int NpbindTlvEnd = 512;

	private static ReadOnlySpan<byte> NptitleMagic => "NPTD"u8;

	private static ReadOnlySpan<byte> RifMagic => "RIF\0"u8;

	public static byte[] BuildDebugApplicationLicenseDat(string contentId)
	{
		return BuildDebugLicenseDat(ProsperoVolumeType.Application, contentId);
	}

	public static byte[] BuildDebugLicenseDat(ProsperoVolumeType volumeType, string contentId, ReadOnlySpan<byte> entitlementKey = default(ReadOnlySpan<byte>), string? applicationDrmType = null)
	{
		byte[] array = EncodeContentId(contentId);
		ValidateEntitlementKey(entitlementKey);
		byte[] array2 = new byte[1024];
		RifMagic.CopyTo(array2);
		Convert.FromHexString("0001FFFF").CopyTo(array2, 4);
		Convert.FromHexString("515061437FFFFFFFFFFFFFFF").CopyTo(array2, 20);
		array.CopyTo(array2, 32);
		BinaryPrimitives.WriteUInt16BigEndian(array2.AsSpan(80), 512);
		BinaryPrimitives.WriteUInt16BigEndian(array2.AsSpan(82), 16);
		BinaryPrimitives.WriteUInt16BigEndian(array2.AsSpan(84), GetLicenseContentType(volumeType));
		BinaryPrimitives.WriteUInt16BigEndian(array2.AsSpan(86), (ushort)((volumeType != ProsperoVolumeType.Application) ? 0 : (applicationDrmType?.ToLowerInvariant() switch
		{
			"upgradable" => 2,
			"demo" => 1,
			_ => 3,
		})));
		array2[103] = 1;
		byte[] array3 = new byte[48];
		array.CopyTo(array3, 0);
		byte[] array4 = SHA256.HashData(array3);
		byte[] subArray = array4[..16];
		byte[] array5 = new byte[144];
		array4.AsSpan(16, 16).CopyTo(array5);
		if (!entitlementKey.IsEmpty)
		{
			entitlementKey.CopyTo(array5.AsSpan(112, 16));
		}
		Crypto.AesCbcCfb128Encrypt(array5, array5, array5.Length, CryptoKeys.rif_debug_key, subArray);
		subArray.CopyTo(array2, 608);
		array5.CopyTo(array2, 624);
		Crypto.RSA2048SignSha256(SHA256.HashData(array2.AsSpan(0, 768)), RSAKeyset.DebugRifKeyset).CopyTo(array2, 768);
		return array2;
	}

	public static byte[] BuildDebugApplicationLicenseInfo(string contentId)
	{
		return BuildDebugLicenseInfo(ProsperoVolumeType.Application, contentId);
	}

	public static byte[] BuildDebugLicenseInfo(ProsperoVolumeType volumeType, string contentId, ReadOnlySpan<byte> entitlementKey = default(ReadOnlySpan<byte>))
	{
		byte[] array = EncodeContentId(contentId);
		ValidateEntitlementKey(entitlementKey);
		byte[] array2 = new byte[512];
		array.CopyTo(array2, 0);
		if (!entitlementKey.IsEmpty)
		{
			entitlementKey.CopyTo(array2.AsSpan(48, 16));
		}
		BinaryPrimitives.WriteUInt32BigEndian(array2.AsSpan(64), (volumeType == ProsperoVolumeType.AdditionalContentNoData) ? 1u : 0u);
		BinaryPrimitives.WriteUInt32BigEndian(array2.AsSpan(68), GetLicenseContentType(volumeType));
		BinaryPrimitives.WriteUInt32BigEndian(array2.AsSpan(76), 1u);
		return array2;
	}

	public static ProsperoLicenseArtifacts BuildDebugLicense(ProsperoVolumeType volumeType, string contentId, ReadOnlySpan<byte> entitlementKey = default(ReadOnlySpan<byte>), string? applicationDrmType = null)
	{
		return new ProsperoLicenseArtifacts
		{
			LicenseDat = BuildDebugLicenseDat(volumeType, contentId, entitlementKey, applicationDrmType),
			LicenseInfo = BuildDebugLicenseInfo(volumeType, contentId, entitlementKey)
		};
	}

	public static bool ValidateNpbind(ReadOnlySpan<byte> data, out string? commId, out string? error)
	{
		commId = null;
		if (data.Length != 532)
		{
			error = $"npbind.dat must be {532} bytes (got {data.Length}).";
			return false;
		}
		if (BinaryPrimitives.ReadUInt32BigEndian(data) != 3532955672u)
		{
			error = "npbind.dat has a bad magic.";
			return false;
		}
		if (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != 1)
		{
			error = "npbind.dat has an unsupported version.";
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
		if (num != 532)
		{
			error = $"npbind.dat size field ({num}) does not match its length.";
			return false;
		}
		ushort num4;
		for (int i = 128; i + 4 <= 512; i += 4 + num4)
		{
			int num2 = i;
			ushort num3 = BinaryPrimitives.ReadUInt16BigEndian(data[num2..]);
			num2 = i + 2;
			num4 = BinaryPrimitives.ReadUInt16BigEndian(data[num2..]);
			if (num3 == 0)
			{
				break;
			}
			if (i + 4 + num4 > data.Length)
			{
				error = "npbind.dat has a truncated record.";
				return false;
			}
			if (num3 == 16)
			{
				commId = Encoding.ASCII.GetString(data.Slice(i + 4, num4)).TrimEnd('\0');
				break;
			}
		}
		if (string.IsNullOrEmpty(commId))
		{
			error = "npbind.dat is missing the communication id record.";
			return false;
		}
		Span<byte> span = stackalloc byte[20];
		SHA1.HashData(data.Slice(0, 512), span);
		if (!span.SequenceEqual(data[512..]))
		{
			error = "npbind.dat has an invalid trailing SHA-1 authentication code.";
			return false;
		}
		error = null;
		return true;
	}

	public static bool ValidateNptitle(ReadOnlySpan<byte> data, out string? titleId, out string? error)
	{
		titleId = null;
		if (data.Length != 160)
		{
			error = $"nptitle.dat must be {160} bytes (got {data.Length}).";
			return false;
		}
		if (!data.Slice(0, 4).SequenceEqual(NptitleMagic))
		{
			error = "nptitle.dat has a bad magic.";
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, data.Length - 4));
		if (num != 128)
		{
			error = $"nptitle.dat has an unexpected signature offset (0x{num:x}).";
			return false;
		}
		titleId = Encoding.ASCII.GetString(data.Slice(16, 16)).TrimEnd('\0');
		if (titleId.Length == 0)
		{
			error = "nptitle.dat is missing its title id.";
			return false;
		}
		error = null;
		return true;
	}

	public static bool ValidateLicenseDat(ReadOnlySpan<byte> data, out string? error)
	{
		return ValidateLicenseDat(data, null, out error);
	}

	public static bool ValidateLicenseDat(ReadOnlySpan<byte> data, string? expectedContentId, out string? error)
	{
		if (data.Length != 1024)
		{
			error = $"license.dat must be {1024} bytes (got {data.Length}).";
			return false;
		}
		if (!data.Slice(0, RifMagic.Length).SequenceEqual(RifMagic))
		{
			error = "license.dat has a bad RIF magic.";
			return false;
		}
		if (!ValidateEmbeddedContentId(data, 32, "license.dat", expectedContentId, out error))
		{
			return false;
		}
		if (BinaryPrimitives.ReadUInt16BigEndian(data.Slice(80, data.Length - 80)) == 512 && !Crypto.RSA2048VerifySha256(SHA256.HashData(data.Slice(0, 768)), data.Slice(768, 256).ToArray(), RSAKeyset.DebugRifKeyset))
		{
			error = "license.dat has an invalid debug RSA-2048/SHA-256 signature.";
			return false;
		}
		error = null;
		return true;
	}

	public static bool ValidateLicenseInfo(ReadOnlySpan<byte> data, out string? error)
	{
		return ValidateLicenseInfo(data, null, out error);
	}

	public static bool ValidateLicenseInfo(ReadOnlySpan<byte> data, string? expectedContentId, out string? error)
	{
		return ValidateLicenseInfo(data, expectedContentId, default, out error);
	}

	public static bool ValidateLicenseInfo(ReadOnlySpan<byte> data, string? expectedContentId, ReadOnlySpan<byte> expectedEntitlementKey, out string? error)
	{
		if (data.Length != 512)
		{
			error = $"license.info must be {512} bytes (got {data.Length}).";
			return false;
		}
		if (!ValidateEmbeddedContentId(data, 0, "license.info", expectedContentId, out error))
		{
			return false;
		}
		if (!expectedEntitlementKey.IsEmpty && !data.Slice(48, 16).SequenceEqual(expectedEntitlementKey))
		{
			error = "license.info entitlement key does not match the GP5 package entitlement_key.";
			return false;
		}
		return true;
	}

	public static bool Validate(string relativeName, ReadOnlySpan<byte> data, out string? error)
	{
		string commId;
		switch (relativeName)
		{
		case "npbind.dat":
			return ValidateNpbind(data, out commId, out error);
		case "nptitle.dat":
			return ValidateNptitle(data, out commId, out error);
		case "license.dat":
			return ValidateLicenseDat(data, out error);
		case "license.info":
			return ValidateLicenseInfo(data, out error);
		default:
			error = null;
			return true;
		}
	}

	private static bool ValidateEmbeddedContentId(ReadOnlySpan<byte> data, int offset, string name, string? expectedContentId, out string? error)
	{
		string text = Encoding.ASCII.GetString(data.Slice(offset, 36));
		if (text.Any((char c) => (c < ' ' || c > '~') ? true : false))
		{
			error = name + " contains a non-ASCII content id.";
			return false;
		}
		if (expectedContentId != null && !string.Equals(text, expectedContentId, StringComparison.Ordinal))
		{
			error = $"{name} content id '{text}' does not match package content id '{expectedContentId}'.";
			return false;
		}
		error = null;
		return true;
	}

	private static byte[] EncodeContentId(string contentId)
	{
		ArgumentNullException.ThrowIfNull(contentId, "contentId");
		if (contentId.Length != 36 || contentId.Any((char c) => (c < ' ' || c > '~') ? true : false))
		{
			throw new ArgumentException("A Prospero content id must contain exactly 36 printable ASCII characters.", "contentId");
		}
		return Encoding.ASCII.GetBytes(contentId);
	}

	private static ushort GetLicenseContentType(ProsperoVolumeType volumeType)
	{
		return volumeType switch
		{
			ProsperoVolumeType.Application => (ushort)32, 
			ProsperoVolumeType.AdditionalContentData => (ushort)33, 
			ProsperoVolumeType.AdditionalContentNoData => (ushort)34, 
			_ => throw new ArgumentOutOfRangeException("volumeType"), 
		};
	}

	private static void ValidateEntitlementKey(ReadOnlySpan<byte> entitlementKey)
	{
		if (!entitlementKey.IsEmpty && entitlementKey.Length != 16)
		{
			throw new ArgumentException("A debug license entitlement key must be empty or exactly 16 bytes.", "entitlementKey");
		}
	}
}
