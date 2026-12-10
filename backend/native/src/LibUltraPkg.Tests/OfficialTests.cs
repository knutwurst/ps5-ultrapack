// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.Json;
using LibUltraPkg.PFS;
using LibUltraPkg.PKG;
using LibUltraPkg.Util;

namespace LibUltraPkg.Tests;

static partial class Program
{
    static byte[] Self(int size)
    {
        var b = new byte[size];
        new Random(size).NextBytes(b);
        new byte[] { 0x54, 0x14, 0xF5, 0xEE }.CopyTo(b, 0);
        return b;
    }

    static string RealTemp(DirectoryInfo dir) => dir.FullName.StartsWith("/var/") ? "/private" + dir.FullName : dir.FullName;

    static (byte[] Superblock, long DataEnd) InnerSuperblock(string pkg)
    {
        var t = typeof(ProsperoPackageArchive);
        using var session = (IDisposable)t.GetMethod("OpenInnerPfsSession", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object[] { pkg, new string('0', 32), CancellationToken.None })!;
        var st = session.GetType();
        var stream = (Stream)st.GetProperty("InnerStream")!.GetValue(session)!;
        var plan = st.GetProperty("Plan")!.GetValue(session)!;
        long at = (long)t.GetMethod("LocateSuperblock", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object?[] { stream, plan, 65536 })!;
        var files = (Dictionary<string, PfsReader.File>)st.GetProperty("Files")!.GetValue(session)!;
        var sb = new byte[873];
        stream.Position = at;
        stream.ReadExactly(sb);
        return (sb, files.Values.Max(f => f.offset + f.size));
    }

    static byte[] CntEntry(string pkg, uint id)
    {
        var map = ProsperoPackageArchive.Inspect(pkg);
        var e = ProsperoPkgReader.Read(pkg).Entries.First(x => x.RawId == id);
        using var fs = File.OpenRead(pkg);
        var b = new byte[e.DataSize];
        fs.Position = map.CntOffset + e.DataOffset;
        fs.ReadExactly(b);
        return b;
    }

    static void OfficialTests()
    {
        All.Add(("build time: creationDate and SI member times come from CreationTime", () =>
        {
            var dir = Directory.CreateTempSubdirectory("lup_time_");
            try
            {
                var when = new DateTime(2026, 12, 10, 13, 14, 16, DateTimeKind.Utc);
                foreach (var (creation, wantDate, wantDos) in new[] {
                    ((DateTime?)when, "2026-12-10 13:14:16", (ushort)((46 << 9) | (12 << 5) | 10)),
                    ((DateTime?)null, "1970-01-01 00:00:00", (ushort)33) })
                {
                    var sub = Path.Combine(dir.FullName, creation == null ? "fixed" : "now");
                    var pkg = BuildTestPackage(sub, new() { ["eboot.bin"] = Self(8192) }, creation: creation);
                    var cnt = Path.Combine(RealTemp(dir), (creation == null ? "fixed" : "now") + "-cnt");
                    ProsperoPackageArchive.ExtractCntEntries(pkg, cnt, new string('0', 32), includeEncrypted: true);
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(cnt, "param.json")));
                    var date = doc.RootElement.GetProperty("pubtools").GetProperty("creationDate").GetString();
                    var map = ProsperoPackageArchive.Inspect(pkg);
                    var head = new byte[30];
                    using (var fs = File.OpenRead(pkg)) { fs.Position = map.SupplementOffset; fs.ReadExactly(head); }
                    ushort dos = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(12));
                    Check(date == wantDate && dos == wantDos, $"creation {creation}: creationDate {date}, SI DOS date {dos}");
                }
            }
            finally { dir.Delete(true); }
        }));

        All.Add(("naps: inner metadata starts at the data end rounded down to 256 KiB plus 4 MiB", () =>
        {
            var dir = Directory.CreateTempSubdirectory("lup_pad_");
            try
            {
                long pad = 100000;
                bool aligned = false;
                for (int round = 0; round < 6 && !aligned; round++)
                {
                    var sub = Path.Combine(dir.FullName, "r" + round);
                    var pkg = BuildTestPackage(sub, new() { ["eboot.bin"] = Self(8192), ["zz/pad.bin"] = new byte[pad] });
                    var (sb, end) = InnerSuperblock(pkg);
                    long start = (BinaryPrimitives.ReadInt64LittleEndian(sb.AsSpan(216)) - 1) * 65536;
                    Check(start == end / 262144 * 262144 + (4 << 20), $"data end {end:N0}: metadata at {start:N0}");
                    aligned = end % 262144 == 0;
                    pad += (262144 - end % 262144) % 262144;
                }
                Check(aligned, "no build with a 256 KiB aligned data end");
            }
            finally { dir.Delete(true); }
        }));

        All.Add(("strict: inode-table pointers, app digests and the non-game flag", () =>
        {
            var dir = Directory.CreateTempSubdirectory("lup_strict_");
            try
            {
                var files = new Dictionary<string, byte[]> { ["eboot.bin"] = Self(8192) };
                for (int i = 0; i < 400; i++) files[$"data/f{i:D3}.bin"] = new byte[] { (byte)i };
                files["sce_sys/param.json"] = Encoding.UTF8.GetBytes("{\"applicationCategoryType\":65536,\"applicationDrmType\":\"standard\",\"contentId\":\"UP9000-PPSA99099_00-PROSPERO00000000\",\"titleId\":\"PPSA99099\",\"contentVersion\":\"01.000.000\",\"masterVersion\":\"01.00\",\"requiredSystemSoftwareVersion\":\"0x0000000000000000\",\"localizedParameters\":{\"defaultLanguage\":\"en-US\",\"en-US\":{\"titleName\":\"T\"}}}");
                foreach (bool strict in new[] { false, true })
                {
                    SourceHooks.StrictOfficial = strict;
                    string pkg;
                    try { pkg = BuildTestPackage(Path.Combine(dir.FullName, strict ? "strict" : "plain"), files); }
                    finally { SourceHooks.StrictOfficial = false; }
                    var (sb, _) = InnerSuperblock(pkg);
                    bool ff = sb.AsSpan(224, 88).IndexOfAnyExcept(byte.MaxValue) < 0, zero = sb.AsSpan(224, 88).IndexOfAnyExcept((byte)0) < 0;
                    var gd = CntEntry(pkg, 128);
                    bool digests = gd.AsSpan(64, 32).IndexOfAnyExcept((byte)0) >= 0 && gd.AsSpan(384, 32).IndexOfAnyExcept((byte)0) >= 0;
                    var map = ProsperoPackageArchive.Inspect(pkg);
                    var hdr = new byte[128];
                    using (var fs = File.OpenRead(pkg)) { fs.Position = map.CntOffset; fs.ReadExactly(hdr); }
                    bool nonGame = (BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(120)) & (uint)ContentFlags.NON_GAME) != 0;
                    Check(strict ? ff && !digests && nonGame : zero && digests && !nonGame,
                          $"strict={strict}: db[1..11] {(ff ? "FF" : zero ? "0" : "mixed")}, game/target digests {digests}, non-game {nonGame}");
                }
            }
            finally { dir.Delete(true); }
        }));
    }
}
