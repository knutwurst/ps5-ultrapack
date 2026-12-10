// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System.Buffers.Binary;
using System.Reflection;
using LibUltraPkg.PFS.Compression;
using LibUltraPkg.PKG;

namespace LibUltraPkg.Tests;

static partial class Program
{
    static byte[] Unpacked(byte[] container)
    {
        using var src = new MemoryStream(container);
        using var dst = new MemoryStream();
        PprPfsKraken.Unpack(src, 0, dst);
        return dst.ToArray();
    }

    static void CompressionTests()
    {
        All.Add(("pfsc: a Version 2 container from the writer unpacks", () =>
        {
            var data = new byte[131072];
            new Random(1).NextBytes(data);
            var c = ProsperoCompressedPfsFileWriter.WriteCompressed(data, format: ProsperoPfsCompressionFormat.Version2);
            Check(Unpacked(c).AsSpan().SequenceEqual(data), "unpacked bytes differ");
        }));

        All.Add(("pfsc: an empty Version 2 container unpacks to nothing", () =>
        {
            var c = ProsperoCompressedPfsFileWriter.WriteCompressed(ReadOnlySpan<byte>.Empty, format: ProsperoPfsCompressionFormat.Version2);
            Check(Unpacked(c).Length == 0, "not empty");
        }));

        All.Add(("pfsc: Version 3 blocks must cover the declared size", () =>
        {
            var data = new byte[300000];
            new Random(2).NextBytes(data);
            var c = ProsperoCompressedPfsFileWriter.WriteCompressed(data, format: ProsperoPfsCompressionFormat.Version3);
            ProsperoCompressedPfsFile.Parse(c);
            BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(24), (ulong)data.Length + 131072);
            bool threw = false;
            try { ProsperoCompressedPfsFile.Parse(c); } catch (InvalidDataException) { threw = true; }
            Check(threw, "a container that declares more than its blocks hold parsed");
        }));

        All.Add(("naps: decompressing into a used stream leaves no old bytes", NapsIntoUsedStream));
    }

    static void NapsIntoUsedStream()
    {
        {
            var dir = Directory.CreateTempSubdirectory("lup_naps_");
            try
            {
                var src = Directory.CreateDirectory(Path.Combine(dir.FullName, "src"));
                File.WriteAllBytes(Path.Combine(src.FullName, "eboot.bin"), new byte[4096]);
                Directory.CreateDirectory(Path.Combine(src.FullName, "data"));
                var rnd = new byte[200000];
                new Random(3).NextBytes(rnd);
                File.WriteAllBytes(Path.Combine(src.FullName, "data", "a.bin"), rnd);
                for (int i = 0; i < 100; i++)
                    File.WriteAllBytes(Path.Combine(src.FullName, "data", $"s{i:D3}.bin"), rnd.AsSpan(i * 100, 100).ToArray());
                var res = ProsperoPackageBuilder.Build(new ProsperoBuildOptions
                {
                    SourceFolder = src.FullName,
                    OutputFolder = Path.Combine(dir.FullName, "out"),
                    ContentId = "UP9000-PPSA99099_00-PROSPERO00000000",
                    TitleId = "PPSA99099",
                    Mode = ProsperoPackageMode.Application,
                    OutputFormat = ProsperoOutputFormat.DebugImage,
                    InnerCompression = ProsperoInnerCompression.Kraken,
                    KrakenBackend = ProsperoKrakenBackend.BuiltIn,
                    Passcode = new string('0', 32),
                    DeterministicBuild = true,
                    TemporaryDirectory = dir.FullName,
                });
                var clean = ProsperoPackageArchive.DecodeInnerPfs(res.OutputPath, new string('0', 32));
                var outer = ProsperoPackageArchive.DecryptOuterPfs(res.OutputPath, new string('0', 32));
                var fih = ProsperoPkgReader.Read(res.OutputPath).Fih!;
                int sb = (int)Call(typeof(ProsperoPackageArchive), "ResolveSuperblockIndex", fih, outer.Length / 65536)!;
                var used = new MemoryStream();
                used.Write(Enumerable.Repeat((byte)0xA5, clean.Length).ToArray());
                typeof(ProsperoPackageArchive).GetMethod("DecodeInnerPfs", BindingFlags.NonPublic | BindingFlags.Static,
                        new[] { typeof(Stream), typeof(int), typeof(Stream), typeof(CancellationToken), typeof(Action<int>) })!
                    .Invoke(null, new object?[] { new MemoryStream(outer, false), sb, used, default(CancellationToken), null });
                Check(used.ToArray().AsSpan().SequenceEqual(clean), "old bytes survived in the decoded image");
            }
            finally { dir.Delete(true); }
        }
    }
}
