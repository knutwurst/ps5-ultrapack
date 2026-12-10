// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System.Buffers.Binary;
using LibUltraPkg.PlayGo;

namespace LibUltraPkg.Tests;

static partial class Program
{
    static byte[] Ficm(params int[] ids)
    {
        var b = new byte[16 + 2 * ids.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), (uint)(2 * ids.Length));
        for (int i = 0; i < ids.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16 + 2 * i), (ushort)ids[i]);
        return b;
    }

    static byte[] HashTable(int n)
    {
        var b = new byte[56 + 8 * n];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 0x08000000);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 56);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), (uint)(8 * n));
        "\u007fFLT"u8.CopyTo(b.AsSpan(24));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(36), (uint)n);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(40), 10577419142525243217uL);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(48), 701355796979237965uL);
        for (int i = 0; i < n; i++) BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(56 + 8 * i), (ulong)(1000 + i));
        return b;
    }

    static void PlayGoTests()
    {
        All.Add(("playgo: ficm chunk ids are 16-bit", () =>
        {
            Check(ProsperoPlayGo.ValidateFicm(Ficm(0, 300, 530), 531) == 6, "ids up to 530 of 531 chunks");
            bool threw = false;
            try { ProsperoPlayGo.ValidateFicm(Ficm(0, 300), 300); } catch (InvalidDataException) { threw = true; }
            Check(threw, "chunk 300 of a 300-chunk set passed");
        }));

        All.Add(("playgo: a kept source set never truncates a chunk id above 254", () =>
        {
            var dir = Directory.CreateTempSubdirectory("lup_playgo_");
            try
            {
                var sizes = Enumerable.Repeat(65536uL, 531).ToArray();
                var chunk = ProsperoPlayGo.BuildMultiChunkDat("UP9000-PPSA99099_00-PROSPERO00000000", sizes, 0);
                string c = Path.Combine(dir.FullName, "playgo-chunk.dat"), h = Path.Combine(dir.FullName, "playgo-hash-table.dat"),
                       f = Path.Combine(dir.FullName, "playgo-ficm.dat");
                File.WriteAllBytes(c, chunk); File.WriteAllBytes(h, HashTable(3)); File.WriteAllBytes(f, Ficm(0, 1, 300));
                ProsperoPlayGo.SourceLayout? layout = null; Exception? err = null;
                try { layout = ProsperoPlayGo.ReadSourceLayout(c, h, f); } catch (InvalidDataException e) { err = e; }
                Check(err != null, layout == null ? "no layout and no error" :
                      $"chunk 300 kept as {string.Join(",", layout.FileChunks.Values)}");
            }
            finally { dir.Delete(true); }
        }));

        All.Add(("playgo: a duplicate path hash names both paths", () =>
        {
            string msg = "";
            try { ProsperoPlayGo.BuildFileMap(new[] { "data/a.bin", "data/b.bin", "data/a.bin" }, new byte[] { 0, 0, 1 }); }
            catch (ArgumentException e) { msg = e.Message; }
            Check(msg.Contains("data/a.bin"), $"message: '{msg}'");
        }));
    }
}
