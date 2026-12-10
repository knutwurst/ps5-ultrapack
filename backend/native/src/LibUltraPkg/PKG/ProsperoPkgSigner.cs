// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using LibUltraPkg.Keys;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LibUltraPkg.PKG;

public interface IProsperoMetadataSigner
{
    string ProfileName { get; }

    byte[] SignSha256(ReadOnlySpan<byte> sha256Digest);
}

public interface IProsperoMetadataSignatureVerifier
{
    bool VerifySha256(ReadOnlySpan<byte> sha256Digest, ReadOnlySpan<byte> signature);
}

public sealed class ProsperoRsaMetadataSigner :
    IProsperoMetadataSigner, IProsperoMetadataSignatureVerifier, IDisposable
{
    private readonly RSA rsa;

    private ProsperoRsaMetadataSigner(RSA rsa, string profileName)
    {
        this.rsa = rsa;
        ProfileName = profileName;
        if (rsa.KeySize != 3072)
            throw new ArgumentException($"Publisher metadata key must be RSA-3072, not RSA-{rsa.KeySize}.");
    }

    public string ProfileName { get; }

    public static ProsperoRsaMetadataSigner LoadPem(string path, string? profileName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        RSA rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(File.ReadAllText(path));
            return new ProsperoRsaMetadataSigner(rsa, profileName ?? Path.GetFileName(path));
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    public byte[] SignSha256(ReadOnlySpan<byte> sha256Digest)
    {
        if (sha256Digest.Length != 32)
            throw new ArgumentException("A SHA-256 digest is exactly 32 bytes.", nameof(sha256Digest));
        byte[] signature = rsa.SignHash(sha256Digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (signature.Length != ProsperoPkgSigner.SignatureSize)
            throw new CryptographicException("Publisher metadata signer returned a non-RSA-3072 signature.");
        return signature;
    }

    public bool VerifySha256(ReadOnlySpan<byte> sha256Digest, ReadOnlySpan<byte> signature)
    {
        if (sha256Digest.Length != 32 || signature.Length != ProsperoPkgSigner.SignatureSize)
            return false;
        return rsa.VerifyHash(
            sha256Digest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public void Dispose() => rsa.Dispose();
}

public static class ProsperoPkgSigner
{
    private sealed class EmbeddedSigner :
        IProsperoMetadataSigner, IProsperoMetadataSignatureVerifier
    {
        public string ProfileName => "embedded research RSA-3072";
        public byte[] SignSha256(ReadOnlySpan<byte> sha256Digest) => SignDigest(sha256Digest.ToArray());
        public bool VerifySha256(ReadOnlySpan<byte> sha256Digest, ReadOnlySpan<byte> signature) =>
            VerifyDigest(sha256Digest.ToArray(), signature.ToArray());
    }

    public static IProsperoMetadataSigner EmbeddedMetadataSigner { get; } = new EmbeddedSigner();
    public const int SignatureSize = 384;

    private static readonly byte[] EmbeddedModulusPrefix =
    [
        0xAB, 0x1D, 0xBD, 0x43, 0x39, 0x49, 0x33, 0x16,
        0xA3, 0x5C, 0x40, 0x4E, 0x2C, 0x22, 0x97, 0xB8,
    ];

    public static bool IsAvailable => ProsperoKeys.IsAvailable;

    public static byte[] SignMetadata(ReadOnlySpan<byte> data)
    {
        using var rsa = ProsperoKeys.CreateMetadataRsa();
        return rsa.SignData(data.ToArray(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static bool VerifyMetadata(ReadOnlySpan<byte> data, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        using var rsa = ProsperoKeys.CreateMetadataRsa();
        return rsa.VerifyData(data.ToArray(), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static byte[] SignDigest(byte[] sha256Digest)
    {
        ArgumentNullException.ThrowIfNull(sha256Digest);
        if (sha256Digest.Length != 32)
            throw new ArgumentException("A SHA-256 digest is exactly 32 bytes.", nameof(sha256Digest));

        using var rsa = ProsperoKeys.CreateMetadataRsa();
        return rsa.SignHash(sha256Digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static bool VerifyDigest(byte[] sha256Digest, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(sha256Digest);
        ArgumentNullException.ThrowIfNull(signature);
        using var rsa = ProsperoKeys.CreateMetadataRsa();
        return rsa.VerifyHash(sha256Digest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static byte[] MetadataModulus()
    {
        using var rsa = ProsperoKeys.CreateMetadataRsa();
        var modulus = rsa.ExportParameters(false).Modulus
            ?? throw new InvalidOperationException("The PKG-metadata key exposes no modulus.");
        return modulus;
    }

    public static bool VerifyKeyMaterial()
    {
        if (!IsAvailable)
            return false;

        var modulus = MetadataModulus();
        if (modulus.Length != SignatureSize)
            return false;
        for (int i = 0; i < EmbeddedModulusPrefix.Length; i++)
        {
            if (modulus[i] != EmbeddedModulusPrefix[i])
                return false;
        }

        var probe = SHA256.HashData(Encoding.ASCII.GetBytes("PSMT-PS5-PKG-SIGNER"));
        var signature = SignDigest(probe);
        return signature.Length == SignatureSize && VerifyDigest(probe, signature);
    }

    public static byte[] ComputeEkpfs(string contentId, string passcode) =>
        ComputeKeys(contentId, passcode, 1);

    public static byte[] ComputeKeys(string contentId, string passcode, uint index)
    {
        ArgumentNullException.ThrowIfNull(contentId);
        ArgumentNullException.ThrowIfNull(passcode);
        if (contentId.Length != 36)
            throw new ArgumentException($"Content id must be exactly 36 characters (was {contentId.Length}).", nameof(contentId));
        if (passcode.Length != 32)
            throw new ArgumentException($"Passcode must be exactly 32 characters (was {passcode.Length}).", nameof(passcode));

        Span<byte> indexBe = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(indexBe, index);

        byte[] data = new byte[96];
        SHA256.HashData(indexBe).CopyTo(data.AsSpan(0));
        SHA256.HashData(Encoding.ASCII.GetBytes(contentId.PadRight(48, '\0'))).CopyTo(data.AsSpan(32));
        Encoding.ASCII.GetBytes(passcode).CopyTo(data.AsSpan(64));

        return SHA256.HashData(data);
    }

    public static (byte[] TweakKey, byte[] DataKey) DerivePfsEncryptionKeys(byte[] ekpfs, byte[] seed, bool newCrypt = false)
    {
        ArgumentNullException.ThrowIfNull(ekpfs);
        ArgumentNullException.ThrowIfNull(seed);

        byte[] baseKey = newCrypt ? HMACSHA256.HashData(ekpfs, seed) : ekpfs;
        byte[] enc = PfsGenCryptoKey(baseKey, seed, 1);
        if (enc.Length < 32)
            throw new InvalidOperationException("PFS key derivation returned an undersized key.");
        byte[] tweak = enc[..16];
        byte[] dataKey = enc[16..32];
        return (tweak, dataKey);
    }

    public static byte[] DerivePfsSignKey(byte[] ekpfs, byte[] seed) => PfsGenCryptoKey(ekpfs, seed, 2);

    private static byte[] PfsGenCryptoKey(byte[] ekpfs, byte[] seed, uint index)
    {
        ArgumentNullException.ThrowIfNull(ekpfs);
        ArgumentNullException.ThrowIfNull(seed);

        byte[] message = new byte[4 + seed.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(0, 4), index);
        seed.CopyTo(message.AsSpan(4));
        return HMACSHA256.HashData(ekpfs, message);
    }
}
