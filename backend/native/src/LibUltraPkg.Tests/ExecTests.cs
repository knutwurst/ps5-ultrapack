// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System.Reflection;
using LibUltraPkg.PFS;
using LibUltraPkg.PKG;

namespace LibUltraPkg.Tests;

static partial class Program
{
    static string BuildTestPackage(string dir, Dictionary<string, byte[]> files, IProsperoLicenseProvider? license = null, DateTime? creation = null)
    {
        var src = Path.Combine(dir, "src");
        foreach (var (rel, data) in files)
        {
            var path = Path.Combine(src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, data);
        }
        return ProsperoPackageBuilder.Build(new ProsperoBuildOptions
        {
            SourceFolder = src,
            OutputFolder = Path.Combine(dir, "out"),
            ContentId = "UP9000-PPSA99099_00-PROSPERO00000000",
            TitleId = "PPSA99099",
            Mode = ProsperoPackageMode.Application,
            OutputFormat = ProsperoOutputFormat.DebugImage,
            InnerCompression = ProsperoInnerCompression.Kraken,
            KrakenBackend = ProsperoKrakenBackend.BuiltIn,
            Passcode = new string('0', 32),
            DeterministicBuild = true,
            TemporaryDirectory = dir,
            LicenseProvider = license,
            CreationTime = creation,
        }).OutputPath;
    }

    static void ExecTests()
    {
        All.Add(("pfs: the exec attribute follows the SELF magic, not the name", () =>
        {
            var dir = Directory.CreateTempSubdirectory("lup_exec_");
            try
            {
                var self = new byte[8192];
                new Random(4).NextBytes(self);
                new byte[] { 0x54, 0x14, 0xF5, 0xEE }.CopyTo(self, 0);
                var data = new byte[8192];
                var pkg = BuildTestPackage(dir.FullName, new()
                {
                    ["eboot.bin"] = self,
                    ["data/table.prx"] = data,
                    ["data/module.bin"] = self,
                    ["sce_module/libA.prx"] = self,
                });
                var open = typeof(ProsperoPackageArchive).GetMethod("OpenInnerPfsSession", BindingFlags.NonPublic | BindingFlags.Static)!;
                using var session = (IDisposable)open.Invoke(null, new object[] { pkg, new string('0', 32), CancellationToken.None })!;
                var files = (Dictionary<string, PfsReader.File>)session.GetType().GetProperty("Files")!.GetValue(session)!;
                var flags = files.Values.ToDictionary(f => f.FullName.TrimStart('/').Replace("uroot/", ""), f => ((uint)f.flags & 0x40) != 0);
                string Show(string k) => flags.TryGetValue(k, out var v) ? v.ToString() : "missing";
                Check(flags.GetValueOrDefault("data/module.bin") && flags.GetValueOrDefault("sce_module/libA.prx")
                      && flags.GetValueOrDefault("eboot.bin") && flags.TryGetValue("data/table.prx", out var t) && !t,
                      $"exec: eboot {Show("eboot.bin")}, module.bin {Show("data/module.bin")}, libA.prx {Show("sce_module/libA.prx")}, table.prx {Show("data/table.prx")}");
            }
            finally { dir.Delete(true); }
        }));
    }
}
