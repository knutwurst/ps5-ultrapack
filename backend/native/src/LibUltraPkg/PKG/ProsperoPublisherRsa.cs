// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable enable
using LibUltraPkg.Keys;
using LibUltraPkg.Util;
using System;
using System.Security.Cryptography;

namespace LibUltraPkg.PKG;

public static class ProsperoPublisherRsa
{
    public const int ModulusSize = 384;
    public const int PasscodeBankCount = 7;
    public const int CntHeaderSize = 0x1000;
    public const int CntWrapPasscodeIndex = 3;

    public static byte[] BuildCntHeaderWrap(ReadOnlySpan<byte> cntHeader)
    {
        if (cntHeader.Length < CntHeaderSize)
            throw new ArgumentException(
                $"The CNT header wrap requires at least 0x{CntHeaderSize:X} bytes.",
                nameof(cntHeader));

        byte[] digest = ProsperoSha3.HashData(cntHeader[..CntHeaderSize]);
        return Crypto.RsaPkcs1EncryptKey(
            ProsperoKeys.GetPasscodeModulus(CntWrapPasscodeIndex).ToArray(),
            digest,
            deterministic: true);
    }

    public static bool VerifyCntHeaderWrap(
        ReadOnlySpan<byte> cntHeader,
        ReadOnlySpan<byte> storedWrap)
    {
        if (storedWrap.Length != ModulusSize)
            return false;
        return CryptographicOperations.FixedTimeEquals(
            BuildCntHeaderWrap(cntHeader),
            storedWrap);
    }

    public static bool VerifyTokenRs256(
        ReadOnlySpan<byte> signedData,
        ReadOnlySpan<byte> signature)
    {
        if (signature.Length != ModulusSize)
            return false;

        using RSA rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = ProsperoKeys.TokenKey.ToArray(),
            Exponent = [0x01, 0x00, 0x01],
        });
        return rsa.VerifyData(
            signedData,
            signature,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
    }
}
