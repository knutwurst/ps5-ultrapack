// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BP = System.Buffers.Binary.BinaryPrimitives;
using LibUltraPkg.PFS;
using LibUltraPkg.PKG;

namespace PkgTool;

static partial class Program
{
    const string OfficialWhy = "it gives every file the chunk the game's chunk mapping gives";

    internal static (bool Own, string Why) PlayGoOwnSet(IReadOnlyList<string> paths, byte[]? chunk, byte[]? hash, byte[]? ficm, UeChunkMap.Result? map)
    {
        if (chunk == null || hash == null || ficm == null) return (false, "no PlayGo set");
        var why = PlayGoMismatch(paths, chunk, hash, ficm);
        if (why != null) return (false, "no file map for this image: " + why);
        int chunks = chunk[0x0A] | (chunk[0x0B] << 8);
        if (ficm.AsSpan(16).IndexOfAnyExcept((byte)0) < 0)
            return (false, $"it puts every file in chunk 0 ({chunks} chunk(s)), the shape a builder generates");
        if (map is { Rules.Count: > 0 })
        {
            if (chunks < map.Chunks) return (false, $"it has {chunks} chunk(s), the game's chunk mapping needs {map.Chunks}");
            var assign = UeChunkMap.Assigner(map.Rules);
            ulong seed = BP.ReadUInt64LittleEndian(hash.AsSpan(40)), key = BP.ReadUInt64LittleEndian(hash.AsSpan(48));
            int n = (int)U32(hash, 36);
            var slot = new Dictionary<ulong, int>();
            for (int i = 0; i < n; i++) slot[BP.ReadUInt64LittleEndian(hash.AsSpan(56 + 8 * i))] = i;
            bool same = paths.All(p => slot.TryGetValue(ProsperoPs5FlatPathTable.HashPath(p, seed, key), out var i)
                                       && (ficm[16 + 2 * i] | (ficm[17 + 2 * i] << 8)) == assign(p.TrimStart('/')));
            if (same) return (false, OfficialWhy);
        }
        return (true, "its file map fits this image");
    }

    static int CmdPlayGoOwn(string[] args)
    {
        if (args.Length < 2) return Bad("playgo-own <pkg|dir> [--passcode P]");
        string src = args[1], passcode = new string('0', 32);
        for (int i = 2; i < args.Length; i++)
            if (args[i] == "--passcode" && i + 1 < args.Length) passcode = args[++i];
            else return Bad("unknown playgo-own flag: " + args[i]);
        List<string> paths;
        byte[]? Read(string dir, string name) { var p = Path.Combine(dir, name); return File.Exists(p) ? File.ReadAllBytes(p) : null; }
        byte[]? chunk, hash, ficm;
        UeChunkMap.Result map;
        if (Directory.Exists(src))
        {
            paths = InnerImagePaths(src);
            var s = Path.Combine(src, "sce_sys");
            (chunk, hash, ficm) = (Read(s, "playgo-chunk.dat"), Read(s, "playgo-hash-table.dat"), Read(s, "playgo-ficm.dat"));
            map = UeChunkMap.FromFolder(src);
        }
        else
        {
            RequireWholePackage(src);
            using (var img = new InnerImage(src, passcode, verifyBlocks: false))
            {
                var dirs = new List<PfsReader.Dir> { img.Pfs.GetURoot() };
                dirs.AddRange(img.AllDirs());
                paths = dirs.SelectMany(d => d.children.OfType<PfsReader.File>()).Select(f => "/" + img.RelativePath(f)).ToList();
            }
            var tmp = Path.Combine(Path.GetTempPath(), "playgo-own-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmp);
                ProsperoPackageArchive.ExtractCntEntries(src, RealPath(tmp), passcode, includeEncrypted: true);
                (chunk, hash, ficm) = (Read(tmp, "playgo-chunk.dat"), Read(tmp, "playgo-hash-table.dat"), Read(tmp, "playgo-ficm.dat"));
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
            map = UeChunkMap.FromPackage(src, passcode);
        }
        var (own, why) = PlayGoOwnSet(paths, chunk, hash, ficm, map);
        Console.WriteLine(JsonSerializer.Serialize(new { own, official = why == OfficialWhy, why }));
        return 0;
    }
}
