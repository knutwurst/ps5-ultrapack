// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable enable
using LibUltraPkg.Util;
using System;
using System.IO;
using System.Security.Cryptography;

namespace LibUltraPkg.PFS;

public static class ProsperoPfsKeys
{
    public const uint EkpfsIndex = 1;

    public static byte[] DeriveEkpfs(string contentId, string passcode)
    {
        ArgumentNullException.ThrowIfNull(contentId);
        ArgumentNullException.ThrowIfNull(passcode);
        return Crypto.ComputeKeys(contentId, passcode, EkpfsIndex, useSha3: true);
    }

    public static byte[] DerivePublisherPfsImageKey(
        string primaryId,
        string passcode,
        byte[] pfsImageSeed)
    {
        ValidateSeed(pfsImageSeed);
        byte[] ekpfs = DeriveEkpfs(primaryId, passcode);
        return HMACSHA256.HashData(ekpfs, pfsImageSeed);
    }

    public static byte[] BuildPublisherImageKey(byte[] pfsImageKey)
    {
        ValidateEkpfs(pfsImageKey);

        const int rsaSize = 0x180;
        const int imageKeySize = 0x800;
        byte[] modulus = LibUltraPkg.Keys.ProsperoKeys.MountImageKey.ToArray();
        if (modulus.Length != rsaSize)
            throw new InvalidDataException(
                "The publisher mount-image modulus must be exactly 0x180 bytes.");

        byte[] result = new byte[imageKeySize];
        byte[] wrapped = Crypto.RsaPkcs1EncryptKey(
            modulus, pfsImageKey, deterministic: true);
        wrapped.CopyTo(result, 0);

        byte[] digest = ProsperoSha3.HashData(pfsImageKey);
        ProsperoSha3.Shake128Data(digest, result.AsSpan(rsaSize));
        return result;
    }

    public static (byte[] TweakKey, byte[] DataKey) DeriveImageEncryptionKeys(byte[] ekpfs, byte[] seed)
    {
        ValidateEkpfs(ekpfs);
        ValidateSeed(seed);
        var pair = Crypto.PfsGenEncKey(ekpfs, seed, newCrypt: true);
        return (pair.Item1, pair.Item2);
    }

    public static (byte[] TweakKey, byte[] DataKey) DeriveImageEncryptionKeys(
        string contentId, string passcode, byte[] seed)
        => DeriveImageEncryptionKeys(DeriveEkpfs(contentId, passcode), seed);

    public static byte[] DeriveImageSignKey(byte[] ekpfs, byte[] seed)
    {
        ValidateEkpfs(ekpfs);
        ValidateSeed(seed);
        return Crypto.PfsGenSignKey(ekpfs, seed, newCrypt: true);
    }

    private static void ValidateEkpfs(byte[] ekpfs)
    {
        ArgumentNullException.ThrowIfNull(ekpfs);
        if (ekpfs.Length != 32)
            throw new ArgumentException($"EKPFS must be exactly 32 bytes (was {ekpfs.Length}).", nameof(ekpfs));
    }

    private static void ValidateSeed(byte[] seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        if (seed.Length != 16)
            throw new ArgumentException($"PFS seed must be exactly 16 bytes (was {seed.Length}).", nameof(seed));
    }
}
