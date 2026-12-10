// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System.Buffers.Binary;
using System.Text;
using LibUltraPkg.PKG;

namespace LibUltraPkg.Tests;

static partial class Program
{
    sealed class DrmLicense : IProsperoLicenseProvider
    {
        public ProsperoLicenseArtifacts GetLicense(ProsperoLicenseRequest request)
            => ProsperoSystemFiles.BuildDebugLicense(request.VolumeType, request.ContentId, request.EntitlementKey ?? Array.Empty<byte>(), request.ApplicationDrmType);
    }

    static void LicenseTests()
    {
        All.Add(("license: field 0x56 follows the DRM type", () =>
        {
            const string cid = "UP9000-PPSA99099_00-PROSPERO00000000";
            int Field(string? drm) => BinaryPrimitives.ReadUInt16BigEndian(ProsperoSystemFiles.BuildDebugLicenseDat(ProsperoVolumeType.Application, cid, default, drm).AsSpan(0x56));
            Check(Field("standard") == 3 && Field(null) == 3 && Field("upgradable") == 2 && Field("demo") == 1,
                  $"standard {Field("standard")}, none {Field(null)}, upgradable {Field("upgradable")}, demo {Field("demo")}");
        }));

        All.Add(("license: a package keeps the DRM type of its param.json in the license", () =>
        {
            var dir = Directory.CreateTempSubdirectory("lup_lic_");
            try
            {
                var self = new byte[8192];
                new byte[] { 0x54, 0x14, 0xF5, 0xEE }.CopyTo(self, 0);
                var param = Encoding.UTF8.GetBytes("{\"applicationDrmType\":\"upgradable\",\"contentId\":\"UP9000-PPSA99099_00-PROSPERO00000000\",\"titleId\":\"PPSA99099\",\"contentVersion\":\"01.000.000\",\"masterVersion\":\"01.00\",\"requiredSystemSoftwareVersion\":\"0x0000000000000000\",\"localizedParameters\":{\"defaultLanguage\":\"en-US\",\"en-US\":{\"titleName\":\"T\"}}}");
                var pkg = BuildTestPackage(dir.FullName, new() { ["eboot.bin"] = self, ["sce_sys/param.json"] = param }, new DrmLicense());
                var real = dir.FullName.StartsWith("/var/") ? "/private" + dir.FullName : dir.FullName;
                var cnt = Path.Combine(real, "cnt");
                ProsperoPackageArchive.ExtractCntEntries(pkg, cnt, new string('0', 32), includeEncrypted: true);
                var lic = Directory.EnumerateFiles(cnt, "license.dat", SearchOption.AllDirectories).FirstOrDefault();
                Check(lic != null, "no license.dat in the CNT");
                int v = BinaryPrimitives.ReadUInt16BigEndian(File.ReadAllBytes(lic!).AsSpan(0x56));
                Check(v == 2, $"field 0x56 = {v}");
            }
            finally { dir.Delete(true); }
        }));
    }
}
