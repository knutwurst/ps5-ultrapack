// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable enable
using System;
using System.IO;

namespace LibUltraPkg.PKG;

public sealed class ProsperoLicenseRequest
{
    public required ProsperoVolumeType VolumeType { get; init; }

    public required string ContentId { get; init; }

    public byte[]? EntitlementKey { get; init; }

    public string? ApplicationDrmType { get; init; }
}

public sealed class ProsperoLicenseArtifacts
{
    public required byte[] LicenseDat { get; init; }

    public required byte[] LicenseInfo { get; init; }

    public static ProsperoLicenseArtifacts Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string fullDirectory = Path.GetFullPath(directory);
        return new ProsperoLicenseArtifacts
        {
            LicenseDat = File.ReadAllBytes(Path.Combine(fullDirectory, "license.dat")),
            LicenseInfo = File.ReadAllBytes(Path.Combine(fullDirectory, "license.info")),
        };
    }

    public void Validate(ProsperoLicenseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ProsperoSystemFiles.ValidateLicenseDat(
                LicenseDat, request.ContentId, out string? datError))
            throw new InvalidDataException($"license.dat: {datError}");
        if (!ProsperoSystemFiles.ValidateLicenseInfo(
                LicenseInfo, request.ContentId,
                request.EntitlementKey ?? Array.Empty<byte>(), out string? infoError))
            throw new InvalidDataException($"license.info: {infoError}");
    }
}

public interface IProsperoLicenseProvider
{
    ProsperoLicenseArtifacts GetLicense(ProsperoLicenseRequest request);
}

public sealed class ProsperoDirectoryLicenseProvider : IProsperoLicenseProvider
{
    private readonly string _directory;

    public ProsperoDirectoryLicenseProvider(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
    }

    public ProsperoLicenseArtifacts GetLicense(ProsperoLicenseRequest request) =>
        ProsperoLicenseArtifacts.Load(_directory);
}
