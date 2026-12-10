// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace LibUltraPkg.Util;

public static class Crypto
{
    public static byte[] RsaPkcs1EncryptKey(byte[] modulus, byte[] data, bool deterministic = false)
    {
        ArgumentNullException.ThrowIfNull(modulus);
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length > modulus.Length - 11)
            throw new ArgumentException("RSA PKCS#1 v1.5 input is too large for the modulus.", nameof(data));

        if (deterministic)
        {
            byte[] encoded = new byte[modulus.Length];
            encoded[1] = 2;
            int paddingLength = encoded.Length - data.Length - 3;
            byte[] seed = SHA256.HashData(SHA256.HashData(modulus.Concat(data).ToArray()));
            var seedWords = new uint[seed.Length / 4];
            for (int i = 0; i < seedWords.Length; i++)
            {
                int offset = i * 4;
                seedWords[i] =
                    ((uint)seed[offset] << 24) |
                    ((uint)seed[offset + 1] << 16) |
                    ((uint)seed[offset + 2] << 8) |
                    seed[offset + 3];
            }
            var mt = new MersenneTwister(seedWords);
            int cursor = 2;
            while (cursor < 2 + paddingLength)
            {
                byte[] source = new byte[12 * sizeof(uint)];
                for (int i = 0; i < 12; i++)
                {
                    uint value = mt.Int32();
                    int offset = i * 4;
                    source[offset] = (byte)(value >> 24);
                    source[offset + 1] = (byte)(value >> 16);
                    source[offset + 2] = (byte)(value >> 8);
                    source[offset + 3] = (byte)value;
                }
                foreach (byte value in SHA256.HashData(source))
                {
                    if (value == 0) continue;
                    encoded[cursor++] = value;
                    if (cursor == 2 + paddingLength) break;
                }
            }
            encoded[2 + paddingLength] = 0;
            data.CopyTo(encoded, 3 + paddingLength);
            return RsaPublicModExp(encoded, modulus, 65537);
        }

        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = modulus,
            Exponent = new byte[] { 0x01, 0x00, 0x01 },
        });
        return rsa.Encrypt(data, RSAEncryptionPadding.Pkcs1);
    }

    private static byte[] RsaPublicModExp(byte[] value, byte[] modulusBytes, int exponentValue)
    {
        var message = new BigInteger(value, isUnsigned: true, isBigEndian: true);
        var modulus = new BigInteger(modulusBytes, isUnsigned: true, isBigEndian: true);
        var exponent = new BigInteger(exponentValue);
        byte[] result = BigInteger.ModPow(message, exponent, modulus)
            .ToByteArray(isUnsigned: true, isBigEndian: true);
        if (result.Length > modulusBytes.Length)
            throw new CryptographicException("RSA result exceeds the modulus size.");
        if (result.Length == modulusBytes.Length)
            return result;
        byte[] padded = new byte[modulusBytes.Length];
        result.CopyTo(padded, padded.Length - result.Length);
        return padded;
    }

    public static byte[] PfsGenCryptoKey(byte[] ekpfs, byte[] seed, uint index)
    {
        byte[] d = new byte[4 + seed.Length];
        Array.Copy(BitConverter.GetBytes(index), d, 4);
        Array.Copy(seed, 0, d, 4, seed.Length);
        using (var hmac = new HMACSHA256(ekpfs))
        {
            return hmac.ComputeHash(d);
        }
    }

    public static Tuple<byte[], byte[]> PfsGenEncKey(byte[] ekpfs, byte[] seed, bool newCrypt = false)
    {
        var encKey = PfsGenCryptoKey(newCrypt ? HMACSHA256.HashData(ekpfs, seed) : ekpfs, seed, 1);
        var dataKey = new byte[16];
        var tweakKey = new byte[16];
        Buffer.BlockCopy(encKey, 0, tweakKey, 0, 16);
        Buffer.BlockCopy(encKey, 16, dataKey, 0, 16);
        return Tuple.Create(tweakKey, dataKey);
    }

    public static byte[] PfsGenSignKey(byte[] ekpfs, byte[] seed, bool newCrypt = false)
    {
        return PfsGenCryptoKey(newCrypt ? HMACSHA256.HashData(ekpfs, seed) : ekpfs, seed, 2);
    }

    public static byte[] DecryptEEKPfs(byte[] eekpfs, RSAKeyset keyset)
    {
        var @params = new RSAParameters
        {
            D = keyset.PrivateExponent,
            DP = keyset.Exponent1,
            DQ = keyset.Exponent2,
            Exponent = keyset.PublicExponent,
            InverseQ = keyset.Coefficient,
            Modulus = keyset.Modulus,
            P = keyset.Prime1,
            Q = keyset.Prime2
        };
        using (var rsa = RSA.Create())
        {
            rsa.KeySize = 2048;
            rsa.ImportParameters(@params);
            return RsaRawModExp(eekpfs, keyset.Modulus, keyset.PrivateExponent);
        }
    }

    private static byte[] RsaRawModExp(byte[] value, byte[] modulus, byte[] exponent)
    {
        var message = new BigInteger(value.AsEnumerable().Reverse().Concat(new byte[] { 0 }).ToArray());
        var mod = new BigInteger(modulus.AsEnumerable().Reverse().Concat(new byte[] { 0 }).ToArray());
        var exp = new BigInteger(exponent.AsEnumerable().Reverse().Concat(new byte[] { 0 }).ToArray());
        var leResult = BigInteger.ModPow(message, exp, mod).ToByteArray().Take(256).ToArray();
        return leResult
          .Concat(Enumerable.Range(0, 256 - leResult.Length).Select(_ => (byte)0))
          .Reverse()
          .ToArray();
    }

    public static byte[] RSA2048EncryptKey(byte[] modulus, byte[] hash)
    {
        var buffer = new byte[256 + 32];
        Buffer.BlockCopy(modulus, 0, buffer, 0, 256);
        Buffer.BlockCopy(hash, 0, buffer, 256, 32);
        var final_hash = Sha256(Sha256(buffer));
        var final_hash_ints = new uint[8];
        for (int i = 0; i < 32; i += 4)
        {
            final_hash_ints[i / 4] = ((uint)final_hash[0 + i] << 24) |
                                      ((uint)final_hash[1 + i] << 16) |
                                      ((uint)final_hash[2 + i] << 8) |
                                      ((uint)final_hash[3 + i] << 0);
        }
        var mt = new MersenneTwister(final_hash_ints);

        var sha_source = new MemoryStream(48);
        var padded_input = new byte[256];
        padded_input[0] = 0;
        padded_input[1] = 2;
        padded_input[223] = 0;
        Buffer.BlockCopy(hash, 0, padded_input, 224, 32);
        for (int k = 2; k < 223;)
        {
            sha_source.Position = 0;
            for (int i = 0; i < 12; i++)
            {
                sha_source.WriteUInt32BE(mt.Int32());
            }
            var random = Sha256(sha_source);
            foreach (var r in random)
            {
                if (k >= 223)
                    break;
                if (r != 0)
                    padded_input[k++] = r;
            }
        }

        return RSA2048Encrypt(padded_input, modulus);
    }

    public static byte[] RSA2048SignSha256(byte[] sha256Hash, RSAKeyset keyset)
    {
        using RSA rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            P = keyset.Prime1,
            Q = keyset.Prime2,
            Exponent = keyset.PublicExponent,
            Modulus = keyset.Modulus,
            DP = keyset.Exponent1,
            DQ = keyset.Exponent2,
            InverseQ = keyset.Coefficient,
            D = keyset.PrivateExponent
        });
        return rsa.SignHash(sha256Hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static bool RSA2048VerifySha256(byte[] sha256Hash, byte[] signature, RSAKeyset keyset)
    {
        using RSA rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            P = keyset.Prime1,
            Q = keyset.Prime2,
            Exponent = keyset.PublicExponent,
            Modulus = keyset.Modulus,
            DP = keyset.Exponent1,
            DQ = keyset.Exponent2,
            InverseQ = keyset.Coefficient,
            D = keyset.PrivateExponent
        });
        return rsa.VerifyHash(sha256Hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static byte[] RSA2048Encrypt(byte[] value, byte[] mod, int exp = 65537)
    {
        var message = new BigInteger(value.AsEnumerable().Reverse().ToArray());
        var modulus = new BigInteger(mod.AsEnumerable().Reverse().Concat(new byte[] { 0 }).ToArray());
        var exponent = new BigInteger(exp);
        var leResult = BigInteger.ModPow(message, exponent, modulus).ToByteArray().Take(256);
        return leResult
          .Concat(Enumerable.Range(0, 256 - leResult.Count()).Select(x => (byte)0))
          .Reverse()
          .ToArray();
    }

    public static byte[] RSA2048Decrypt(byte[] ciphertext, RSAKeyset keyset)
    {
        using RSA rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            P = keyset.Prime1,
            Q = keyset.Prime2,
            Exponent = keyset.PublicExponent,
            Modulus = keyset.Modulus,
            DP = keyset.Exponent1,
            DQ = keyset.Exponent2,
            InverseQ = keyset.Coefficient,
            D = keyset.PrivateExponent
        });
        return rsa.Decrypt(ciphertext, RSAEncryptionPadding.Pkcs1);
    }

    public static int AesCbcCfb128Encrypt(byte[] @out, byte[] @in, int size, byte[] key, byte[] iv)
    {
        AesCbcCfb128Crypt(@out, @in, size, key, iv, decrypt: false);
        return 0;
    }

    public static int AesCbcCfb128Decrypt(byte[] @out, byte[] @in, int size, byte[] key, byte[] iv)
    {
        AesCbcCfb128Crypt(@out, @in, size, key, iv, decrypt: true);
        return 0;
    }

    private static void AesCbcCfb128Crypt(
        byte[] output, byte[] input, int size, byte[] key, byte[] iv, bool decrypt)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(iv);
        if (size < 0 || size > input.Length || size > output.Length)
            throw new ArgumentOutOfRangeException(nameof(size));
        if (key.Length != 16)
            throw new ArgumentException("AES-CBC-CFB128 requires a 16-byte key.", nameof(key));
        if (iv.Length != 16)
            throw new ArgumentException("AES-CBC-CFB128 requires a 16-byte IV.", nameof(iv));
        if (size == 0)
            return;

        using var aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.KeySize = 128;
        aes.Key = key;
        aes.Padding = PaddingMode.None;
        using ICryptoTransform encryptor = aes.CreateEncryptor();
        using ICryptoTransform decryptor = decrypt ? aes.CreateDecryptor() : null;

        byte[] feedback = iv.ToArray();
        byte[] sourceBlock = new byte[16];
        byte[] workBlock = new byte[16];
        int fullLength = size & ~15;
        int offset = 0;
        while (offset < fullLength)
        {
            Buffer.BlockCopy(input, offset, sourceBlock, 0, 16);
            if (decrypt)
            {
                decryptor.TransformBlock(sourceBlock, 0, 16, workBlock, 0);
                for (int i = 0; i < 16; i++)
                    output[offset + i] = (byte)(workBlock[i] ^ feedback[i]);
                Buffer.BlockCopy(sourceBlock, 0, feedback, 0, 16);
            }
            else
            {
                for (int i = 0; i < 16; i++)
                    workBlock[i] = (byte)(sourceBlock[i] ^ feedback[i]);
                encryptor.TransformBlock(workBlock, 0, 16, feedback, 0);
                Buffer.BlockCopy(feedback, 0, output, offset, 16);
            }
            offset += 16;
        }

        int residual = size - fullLength;
        if (residual == 0)
            return;
        if (decrypt)
        {
            Array.Clear(output, offset, residual);
            return;
        }

        Array.Clear(sourceBlock);
        Buffer.BlockCopy(input, offset, sourceBlock, 0, residual);
        for (int i = 0; i < 16; i++)
            workBlock[i] = (byte)(sourceBlock[i] ^ feedback[i]);
        encryptor.TransformBlock(workBlock, 0, 16, sourceBlock, 0);
        Buffer.BlockCopy(sourceBlock, 0, output, offset, residual);
    }

    public static byte[] Sha256(byte[] data) => SHA256.HashData(data);
    public static byte[] Sha256(Stream data)
    {
        data.Position = 0;
        return SHA256.HashData(data);
    }
    public static byte[] Sha256(Stream data, long start, long length)
    {
        using (var s = new SubStream(data, start, length))
        {
            return Sha256(s);
        }
    }

    public static byte[] Sha3_256(byte[] data)
        => ProsperoSha3.HashData(data);

    public static byte[] Sha3_256(Stream data)
    {
        data.Position = 0;
        return ProsperoSha3.HashData(data);
    }

    public static byte[] Sha3_256(Stream data, long start, long length)
    {
        using (var s = new SubStream(data, start, length))
        {
            return Sha3_256(s);
        }
    }


    public static byte[] HmacSha256(byte[] key, byte[] data)
      => HMACSHA256.HashData(key, data);
    public static byte[] HmacSha256(byte[] key, Stream data)
    {
        data.Position = 0;
        return HMACSHA256.HashData(key, data);
    }
    public static byte[] HmacSha256(byte[] key, Stream data, long start, long length)
    {
        using (var s = new SubStream(data, start, length))
        {
            return HmacSha256(key, s);
        }
    }

    public static byte[] ComputeKeys(string ContentId, string Passcode, uint Index)
        => ComputeKeys(ContentId, Passcode, Index, useSha3: false);

    public static byte[] ComputeKeys(string ContentId, string Passcode, uint Index, bool useSha3)
    {
        if (ContentId.Length != 36)
            throw new Exception("Content ID must be 36 characters long");
        if (Passcode.Length != 32)
            throw new Exception("Passcode must be 32 characters long");

        Func<byte[], byte[]> h = useSha3 ? Sha3_256 : Sha256;
        byte[] data = new byte[96];
        Buffer.BlockCopy(h(BitConverter.GetBytes(Index).AsEnumerable().Reverse().ToArray()), 0, data, 0, 32);
        Buffer.BlockCopy(h(Encoding.ASCII.GetBytes(ContentId.PadRight(48, '\0'))), 0, data, 32, 32);
        Buffer.BlockCopy(Encoding.ASCII.GetBytes(Passcode), 0, data, 64, 32);

        return h(data);
    }

    public static byte[] CreateKeystone(string passcode, ushort version = 2)
    {
        var keystoneHeader = new byte[0x20];
        Encoding.ASCII.GetBytes("keystone").CopyTo(keystoneHeader, 0);
        BitConverter.GetBytes(version).CopyTo(keystoneHeader, 8);
        keystoneHeader[10] = 0x01;

        var (hmacKey, macData) = version >= 3
            ? (CryptoKeys.keystone_hmac_key_ps5, CryptoKeys.keystone_mac_data_ps5)
            : (CryptoKeys.keystone_hmac_key, CryptoKeys.keystone_mac_data);

        var fingerprint = HmacSha256(hmacKey, Encoding.ASCII.GetBytes(passcode));
        var final = HmacSha256(macData, keystoneHeader.Concat(fingerprint).ToArray());
        return keystoneHeader.Concat(fingerprint).Concat(final).ToArray();
    }

    public static byte[] Xor(this byte[] a, byte[] b)
    {
        for (var i = 0; i < a.Length; i++)
        {
            a[i] ^= b[i];
        }
        return a;
    }
    public static string AsHexCompact(this byte[] k)
    {
        StringBuilder sb = new StringBuilder(k.Length * 2);
        foreach (var b in k)
        {
            sb.AppendFormat("{0:X2}", b);
        }
        return sb.ToString();
    }

    public static byte[] FromHexCompact(this string k)
    {
        var b = new List<byte>();
        var key = k.Replace(" ", "");
        for (var x = 0; x < key.Length - 1;)
        {
            byte result = 0;
            int sub;
            for (var i = 0; i < 2; i++, x++)
            {
                result <<= 4;
                if (key[x] >= '0' && key[x] <= '9')
                    sub = '0';
                else if (key[x] >= 'a' && key[x] <= 'f')
                    sub = 'a' - 10;
                else if (key[x] >= 'A' && key[x] <= 'F')
                    sub = 'A' - 10;
                else
                    continue;
                result |= (byte)(key[x] - sub);
            }
            b.Add(result);
        }
        return b.ToArray();
    }

    public static int CombineHashCodes(params int[] hashCodes)
    {
        int hash1 = (5381 << 16) + 5381;
        int hash2 = hash1;

        int i = 0;
        foreach (var hashCode in hashCodes)
        {
            if (i % 2 == 0)
                hash1 = ((hash1 << 5) + hash1 + (hash1 >> 27)) ^ hashCode;
            else
                hash2 = ((hash2 << 5) + hash2 + (hash2 >> 27)) ^ hashCode;

            ++i;
        }

        return hash1 + (hash2 * 1566083941);
    }
}
