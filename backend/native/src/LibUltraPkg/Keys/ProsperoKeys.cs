// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace LibUltraPkg.Keys;

public static class ProsperoKeys
{
    private const string RsaPemResource = "LibUltraPkg.Keys.Data.pkg_meta_rsa_key.pem";
    private const string PasscodeResource = "LibUltraPkg.Keys.Data.passcode.bin";
    private const string MountImageResource = "LibUltraPkg.Keys.Data.mount_image.bin";
    private const string TokenResource = "LibUltraPkg.Keys.Data.token.hex";

    private static readonly Lazy<RSAParameters?> _metadataRsa = new(LoadMetadataRsaParameters);
    private static readonly Lazy<byte[]?> _passcodeKey = new(() => TryLoadBytes(PasscodeResource));
    private static readonly Lazy<byte[]?> _mountImageKey = new(() => TryLoadBytes(MountImageResource));
    private static readonly Lazy<byte[]?> _tokenKey = new(() => TryLoadHex(TokenResource));

    public static bool IsAvailable =>
        _metadataRsa.Value is not null
        && IsPublisherRsaProfileAvailable;

    public static bool IsPublisherRsaProfileAvailable =>
        _passcodeKey.Value is { Length: 7 * 384 }
        && _mountImageKey.Value is { Length: 384 }
        && _tokenKey.Value is { Length: 384 };

    public static RSA CreateMetadataRsa()
    {
        if (_metadataRsa.Value is not { } parameters)
            throw new InvalidOperationException("The PS5 PKG-metadata RSA-3072 key is unavailable.");

        var rsa = RSA.Create();
        rsa.ImportParameters(parameters);
        return rsa;
    }

    public static ReadOnlySpan<byte> PasscodeKey =>
        _passcodeKey.Value ?? throw new InvalidOperationException("The PS5 passcode key is unavailable.");

    public static ReadOnlySpan<byte> MountImageKey =>
        _mountImageKey.Value ?? throw new InvalidOperationException("The PS5 mount-image key is unavailable.");

    public static ReadOnlySpan<byte> TokenKey =>
        _tokenKey.Value ?? throw new InvalidOperationException("The PS5 token key is unavailable.");

    public static ReadOnlySpan<byte> GetPasscodeModulus(int index)
    {
        if ((uint)index >= 7)
            throw new ArgumentOutOfRangeException(nameof(index));
        return PasscodeKey.Slice(index * 384, 384);
    }

    private static RSAParameters? LoadMetadataRsaParameters()
    {
        try
        {
            var pem = LoadText(RsaPemResource);
            if (pem is null) return null;

            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            return rsa.ExportParameters(true);
        }
        catch
        {
            return null;
        }
    }

    private static string? LoadText(string resourceName)
    {
        using var stream = OpenResource(resourceName);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static byte[]? TryLoadBytes(string resourceName)
    {
        try
        {
            using var stream = OpenResource(resourceName);
            if (stream is null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? TryLoadHex(string resourceName)
    {
        try
        {
            string? value = LoadText(resourceName);
            return value is null ? null : Convert.FromHexString(value.Trim());
        }
        catch
        {
            return null;
        }
    }

    private static Stream? OpenResource(string resourceName) =>
        typeof(ProsperoKeys).GetTypeInfo().Assembly.GetManifestResourceStream(resourceName);
}
