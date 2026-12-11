// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Additional terms under section 7 of the GPL apply, see the NOTICE file.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LibUltraPkg.PFS;

namespace PkgTool;

// PlayGo files the way official packages lay them out: every file sits in its own chunk, a chunk owns the
// image ranges its files occupy, chunks without files are kept as used chunks without ranges, and the file map
// (hash table + ficm) carries 16-bit chunk ids. The library calls in through SourceHooks.PlayGo (library
// patch 13): "capture" after the outer image is laid out, "apply" on the PlayGo entries of the package.
static class PlayGoLayout
{
    public sealed record Layout(byte[] ChunkDat, byte[] HashTable, byte[] Ficm, int Chunks, int Runs, string Note);

    // file path in the image (no leading slash) -> chunk id; set before a build to switch the writer on
    static Func<string, int>? chunkOf;
    static int chunkCount;
    static bool chunkCountExplicit;
    static int guardSourceRanges = -1;
    static (ProsperoPs5InnerImageResult inner, ulong innerOffset, ulong imageSize)? captured;
    public static Layout? Last { get; private set; }

    public static void Enable(Func<string, int> assign, int chunks, bool explicitCount = false)
    {
        chunkOf = assign;
        chunkCount = chunks;
        chunkCountExplicit = explicitCount;
        captured = null;
        Last = null;
        LibUltraPkg.Util.SourceHooks.PlayGo = Hook;
        LibUltraPkg.Util.SourceHooks.DataChunk = assign;
    }

    public static void EnableGuard(int sourceRanges)
    {
        chunkOf = null;
        guardSourceRanges = Math.Max(0, sourceRanges);
        captured = null;
        Last = null;
        LibUltraPkg.Util.SourceHooks.PlayGo = Hook;
    }

    public static void Disable()
    {
        guardSourceRanges = -1;
        LibUltraPkg.Util.SourceHooks.PlayGo = null;
        LibUltraPkg.Util.SourceHooks.DataChunk = null;
        chunkOf = null;
        captured = null;
    }

    static object? Hook(object arg)
    {
        var a = (object[])arg;
        if ((string)a[0] == "capture")
            captured = ((ProsperoPs5InnerImageResult)a[1], (ulong)a[2], (ulong)a[3]);
        else if ((string)a[0] == "apply" && captured is { } c && (chunkOf != null || guardSourceRanges >= 0))
            Apply((ValueTuple<uint, string, byte[]>[])a[1], c.inner, c.innerOffset, c.imageSize);
        return null;
    }

    static void Apply((uint id, string name, byte[] data)[] entries, ProsperoPs5InnerImageResult inner,
                      ulong innerOffset, ulong imageSize)
    {
        int at = Array.FindIndex(entries, e => e.id == 4097u);
        if (at < 0) throw new InvalidOperationException("playgo-chunk.dat entry missing");
        var lib = entries[at].data;
        if (chunkOf == null)
        {
            int n = BinaryPrimitives.ReadUInt16LittleEndian(lib.AsSpan(0x0A));
            int ranges = (int)BinaryPrimitives.ReadUInt32LittleEndian(lib.AsSpan(0x20));
            int limit = Math.Max(guardSourceRanges, n + 1);
            if (ranges <= limit)
            {
                Console.Error.WriteLine($"  [playgo] the kept set lies in {ranges} range(s) (source {guardSourceRanges}); kept");
                return;
            }
            var flat = Build(lib, inner, innerOffset, imageSize, _ => 0, n);
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].id == 4097u) entries[i].data = flat.ChunkDat;
                else if (entries[i].id == 8208u) entries[i].data = flat.HashTable;
                else if (entries[i].id == 8209u) entries[i].data = flat.Ficm;
            }
            Last = flat;
            Console.Error.WriteLine($"  [WARN] [playgo] the kept set would lie in {ranges} range(s), the source set in {guardSourceRanges}; "
                                    + $"laid out anew with every file in chunk 0: {flat.Chunks} chunk(s), {flat.Runs} range(s)");
            return;
        }
        var layout = Build(lib, inner, innerOffset, imageSize, chunkOf!, chunkCount, chunkCountExplicit);
        for (int i = 0; i < entries.Length; i++)
        {
            if (entries[i].id == 4097u) entries[i].data = layout.ChunkDat;
            else if (entries[i].id == 8208u) entries[i].data = layout.HashTable;
            else if (entries[i].id == 8209u) entries[i].data = layout.Ficm;
        }
        Last = layout;
        Console.Error.WriteLine($"  [playgo] official layout: {layout.Chunks} chunk(s), {layout.Runs} range(s); {layout.Note}");
    }

    // lib: the chunk.dat the library made, for content id, language mask, default language and scenario count
    public static Layout Build(byte[] lib, ProsperoPs5InnerImageResult inner, ulong innerOffset, ulong imageSize,
                               Func<string, int> assign, int chunks, bool explicitCount = false)
    {
        if (lib.Length < 0x100 || lib[0] != (byte)'p' || lib[1] != (byte)'l' || lib[2] != (byte)'g' || lib[3] != (byte)'x')
            throw new InvalidOperationException("the library's playgo-chunk.dat is not readable");
        var files = inner.Nodes.Where(n => !n.IsDirectory && n.ParentInode >= 0)
                               .Select(n => (afid: n.Afid, path: n.FullPath.TrimStart('/'), size: n.Size)).ToList();
        var fileChunk = files.ToDictionary(f => f.afid, f => assign(f.path));
        int need = files.Where(f => f.size > 0).Select(f => fileChunk[f.afid]).DefaultIfEmpty(0).Max() + 1;
        if (need > chunks && explicitCount)
            throw new InvalidDataException($"the chunk mapping needs {need} PlayGo chunks, --playgo-chunks asked for {chunks}");
        int n = Math.Max(chunks, need);
        foreach (var f in files.Where(f => f.size == 0 && fileChunk[f.afid] >= n)) fileChunk[f.afid] = 0;
        // console test only: PKGTOOL_PLAYGO_TEST=emptychunk:N puts chunk N's files in chunk 0, so chunk N stays
        // without files and ranges (the state of a made-up set past its 31st chunk)
        var test = Environment.GetEnvironmentVariable("PKGTOOL_PLAYGO_TEST") ?? "";
        bool split = test.Split(',').Contains("split");
        var ec = test.Split(',').FirstOrDefault(t => t.StartsWith("emptychunk:"));
        if (ec != null && int.TryParse(ec["emptychunk:".Length..], out int empty) && empty > 0)
        {
            foreach (var k in fileChunk.Keys.Where(k => fileChunk[k] == empty).ToList()) fileChunk[k] = 0;
            Console.Error.WriteLine($"  [playgo] TEST: chunk {empty} keeps no files and no ranges");
        }
        if (n < 1 || n > 1000) throw new InvalidOperationException($"{n} PlayGo chunks is outside 1..1000");

        // ranges in outer image offsets: every compressed block of a file with the file's chunk, the inner
        // image's own metadata and everything after the inner image with chunk 0
        var ranges = new List<(ulong start, ulong end, int chunk)>();
        void Add(long offset, long size, int chunk)
        {
            if (size <= 0) return;
            ulong s = innerOffset + (ulong)offset;
            ranges.Add((s, s + (ulong)size, chunk));
        }
        foreach (var p in inner.Placements)
        {
            int ch = fileChunk.TryGetValue(p.Afid, out var c) ? c : 0;
            var blocks = p.CompressionBlocks;
            if (blocks != null && blocks.Count > 0)
            {
                long cur = p.OnDiskOffset;
                foreach (var b in blocks)
                {
                    long off = b.OnDiskOffset >= 0 ? b.OnDiskOffset : cur;
                    Add(off, b.CompressedSize, ch);
                    cur = off + b.CompressedSize;
                }
            }
            else Add(p.OnDiskOffset, p.OnDiskSize, ch);
        }
        if (inner.CompressedMetadata.Length != 0)
        {
            Add(inner.BlockInfoOnDiskOffset, 256, 0);
            Add(inner.MetadataOnDiskOffset, inner.CompressedMetadata.LongLength, 0);
        }
        ulong innerEnd = innerOffset + (ulong)inner.ImageLength;
        if (innerEnd < imageSize) ranges.Add((innerEnd, imageSize, 0));

        // runs: maximal stretches of one chunk in on-disk order; a block shared by files of two chunks
        // (deduplicated data) stays with the run that reached it first
        var runs = new List<(ulong start, int chunk)>();
        var owned = new List<(ulong start, ulong end, int chunk)>();
        ulong covered = 0;
        int shared = 0;
        foreach (var r in ranges.OrderBy(r => r.start).ThenBy(r => r.chunk))
        {
            if (r.end <= covered) { if (runs.Count > 0 && runs[^1].chunk != r.chunk) shared++; continue; }
            ulong start = Math.Max(r.start, covered);
            if (start > r.start && runs.Count > 0 && runs[^1].chunk != r.chunk) shared++;
            if (runs.Count == 0 || runs[^1].chunk != r.chunk) runs.Add((start, r.chunk));
            owned.Add((start, r.end, r.chunk));
            covered = Math.Max(covered, r.end);
        }
        if (runs.Count == 0 || runs[0].chunk != 0) runs.Insert(0, (0, 0));
        if (runs.Count >= 0x10000) throw new InvalidOperationException($"PlayGo chunks are too fragmented ({runs.Count} ranges)");

        // mchunks: start floor 64K (0 for the first), end ceil 64K of the next start, the last ends at the image end
        var mch = new List<(ulong start, ulong size, int chunk)>();
        // console test only (split): no overlap, the block where the chunk changes goes to the later chunk
        if (split)
        {
            var kept = new List<(ulong start, int chunk)>();
            foreach (var r in runs)
            {
                ulong b0 = kept.Count == 0 ? 0 : r.start / 0x10000 * 0x10000;
                while (kept.Count > 0 && kept[^1].start >= b0 && kept.Count > 1) kept.RemoveAt(kept.Count - 1);
                if (kept.Count > 0 && kept[^1].chunk == r.chunk) continue;
                kept.Add((b0, r.chunk));
            }
            runs = kept;
        }
        for (int i = 0; i < runs.Count; i++)
        {
            ulong s = i == 0 ? 0 : runs[i].start / 0x10000 * 0x10000;
            ulong e = i + 1 < runs.Count
                ? (split ? runs[i + 1].start : (runs[i + 1].start + 0xFFFF) / 0x10000 * 0x10000) : imageSize;
            if (e <= s) throw new InvalidOperationException("PlayGo range ends before it starts");
            mch.Add((s, e - s, runs[i].chunk));
        }
        var lists = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < mch.Count; i++) lists[mch[i].chunk].Add(i);

        // self-check: every byte a file owns lies in a range of its own chunk
        int mi = 0;
        foreach (var r in owned)
        {
            while (mi < mch.Count && mch[mi].start + mch[mi].size <= r.start) mi++;
            ulong pos = r.start;
            for (int x = mi; x < mch.Count && mch[x].start <= pos && pos < r.end; x++)
                if (mch[x].chunk == r.chunk) pos = Math.Max(pos, mch[x].start + mch[x].size);
            if (pos < r.end && !(split && r.end - pos < 0x10000)) throw new InvalidOperationException(
                $"PlayGo self-check: data of chunk {r.chunk} at 0x{pos:X} is not in a range of that chunk");
        }

        ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(lib.AsSpan(0x38));
        byte defLang = lib[0x24];
        int scenarios = BinaryPrimitives.ReadUInt16LittleEndian(lib.AsSpan(0x0E));
        int defScenario = BinaryPrimitives.ReadUInt16LittleEndian(lib.AsSpan(0x14));
        if (scenarios < 1 || scenarios > 5) scenarios = 1;
        if (defScenario >= scenarios) defScenario = 0;
        var contentId = lib.AsSpan(0x40, 0x80).ToArray();

        // sections: 1 chunk attributes, 2 mchunk id lists (no alignment), 3 chunk labels, 4 mchunks,
        // 5 scenario attributes, 6 scenario chunk lists, 7 scenario labels; 3..7 and the end aligned to 16.
        // Labels are empty strings (one NUL each), the default without project labels.
        static int A16(int v) => (v + 15) & ~15;
        int o1 = 0x100, s1 = n * 0x20;
        int o2 = o1 + s1, s2 = 4 * mch.Count;
        int o3 = A16(o2 + s2), s3 = n;
        int o4 = A16(o3 + s3), s4 = 16 * mch.Count;
        int o5 = A16(o4 + s4), s5 = 32 * scenarios;
        int o6 = A16(o5 + s5), s6 = 2 * n * scenarios;
        int o7 = A16(o6 + s6), s7 = scenarios;
        int size = A16(o7 + s7);
        var d = new byte[size];
        var sp = d.AsSpan();
        "plgx"u8.CopyTo(sp);
        BinaryPrimitives.WriteUInt16LittleEndian(sp[0x04..], 0x1000);
        BinaryPrimitives.WriteUInt16LittleEndian(sp[0x08..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(sp[0x0A..], (ushort)n);
        BinaryPrimitives.WriteUInt16LittleEndian(sp[0x0E..], (ushort)scenarios);
        BinaryPrimitives.WriteUInt32LittleEndian(sp[0x10..], (uint)size);
        BinaryPrimitives.WriteUInt16LittleEndian(sp[0x14..], (ushort)defScenario);
        BinaryPrimitives.WriteUInt16LittleEndian(sp[0x16..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(sp[0x1E..], 0x0085);
        BinaryPrimitives.WriteUInt32LittleEndian(sp[0x20..], (uint)mch.Count);
        sp[0x24] = defLang;
        BinaryPrimitives.WriteUInt16LittleEndian(sp[0x30..], 0x11);
        BinaryPrimitives.WriteUInt64LittleEndian(sp[0x38..], mask);
        contentId.CopyTo(sp[0x40..]);
        var ptrs = new[] { (o1, s1), (o2, s2), (o3, s3), (o4, s4), (o5, s5), (o6, s6), (o7, s7) };
        for (int i = 0; i < ptrs.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(sp[(0xC0 + 8 * i)..], (uint)ptrs[i].Item1);
            BinaryPrimitives.WriteUInt32LittleEndian(sp[(0xC4 + 8 * i)..], (uint)ptrs[i].Item2);
        }
        int listOff = 0;
        for (int c = 0; c < n; c++)
        {
            int at = o1 + c * 0x20;
            sp[at] = 0x80; sp[at + 1] = 0; sp[at + 2] = 3;
            BinaryPrimitives.WriteUInt32LittleEndian(sp[(at + 4)..], (uint)lists[c].Count);
            BinaryPrimitives.WriteUInt16LittleEndian(sp[(at + 8)..], 0x11);
            BinaryPrimitives.WriteUInt64LittleEndian(sp[(at + 0x10)..], mask);
            BinaryPrimitives.WriteUInt32LittleEndian(sp[(at + 0x18)..], (uint)listOff);
            BinaryPrimitives.WriteUInt32LittleEndian(sp[(at + 0x1C)..], (uint)c);
            foreach (int id in lists[c])
            {
                BinaryPrimitives.WriteUInt32LittleEndian(sp[(o2 + listOff)..], (uint)id);
                listOff += 4;
            }
        }
        for (int i = 0; i < mch.Count; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(sp[(o4 + 16 * i)..], mch[i].start & 0xFFFF_FFFF_FFFFUL);
            BinaryPrimitives.WriteUInt64LittleEndian(sp[(o4 + 16 * i + 8)..], mch[i].size & 0xFFFF_FFFF_FFFFUL);
        }
        for (int s = 0; s < scenarios; s++)
        {
            int at = o5 + s * 0x20;
            sp[at] = 0x21;
            BinaryPrimitives.WriteUInt16LittleEndian(sp[(at + 0x14)..], (ushort)n);
            BinaryPrimitives.WriteUInt16LittleEndian(sp[(at + 0x16)..], (ushort)n);
            BinaryPrimitives.WriteUInt32LittleEndian(sp[(at + 0x18)..], (uint)(s * n * 2));
            BinaryPrimitives.WriteUInt32LittleEndian(sp[(at + 0x1C)..], (uint)s);
            for (int c = 0; c < n; c++)
                BinaryPrimitives.WriteUInt16LittleEndian(sp[(o6 + (s * n + c) * 2)..], (ushort)c);
        }

        var bare = fileChunk.Values.Distinct().Where(c => c > 0 && lists[c].Count == 0).OrderBy(c => c).ToList();
        if (bare.Count > 0)
            Console.Error.WriteLine($"  [playgo] WARNING: {bare.Count} chunk(s) hold files but no range, all their data is shared"
                                    + $" with other chunks (first: chunk {bare[0]})");
        var (hash, ficm) = FileMap(files.Select(f => (f.path, fileChunk[f.afid])).ToList());
        int withFiles = fileChunk.Values.Distinct().Count();
        int multi = lists.Count(l => l.Count > 2);
        string note = $"{withFiles} chunk(s) hold files, {n - withFiles} hold none"
                      + (shared > 0 ? $", {shared} block range(s) shared with another chunk stay with the first" : "")
                      + (multi > 0 ? $", {multi} chunk(s) in more than 2 ranges" : "");
        return new Layout(d, hash, ficm, n, mch.Count, note);
    }

    // hash table and ficm: every file of the image, the PlayGo path hash; on a collision the key goes up by one,
    // after 0x10000 tries the seed; hashes sorted ascending, ficm holds each entry's 16-bit chunk in that order
    public static (byte[] hash, byte[] ficm) FileMap(IReadOnlyList<(string path, int chunk)> files)
    {
        ulong seed = 0x92CA8AAB26A24F51UL, key = 0x09BBB761A41BC44DUL;
        int tries = 0, seeds = 0;
        (ulong h, int chunk)[] e;
        while (true)
        {
            var hashed = files.Select(f => (h: ProsperoPs5FlatPathTable.HashPath(f.path, seed, key), f.chunk, f.path)).ToArray();
            Array.Sort(hashed, (x, y) => x.h.CompareTo(y.h));
            int dup = -1;
            for (int i = 1; i < hashed.Length && dup < 0; i++) if (hashed[i].h == hashed[i - 1].h) dup = i;
            e = hashed.Select(x => (x.h, x.chunk)).ToArray();
            if (dup < 0) break;
            if (string.Equals(UpperAscii(hashed[dup].path), UpperAscii(hashed[dup - 1].path), StringComparison.Ordinal) || seeds > 4)
                throw new InvalidDataException($"PlayGo path hashes of '{hashed[dup - 1].path}' and '{hashed[dup].path}' keep colliding");
            key++;
            if (++tries > 0xFFFF) { seed++; tries = 0; seeds++; }
        }
        var ht = new byte[0x38 + 8 * e.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(ht.AsSpan(0x00), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(ht.AsSpan(0x04), 0x08000000);
        BinaryPrimitives.WriteUInt32LittleEndian(ht.AsSpan(0x08), 0x38);
        BinaryPrimitives.WriteUInt32LittleEndian(ht.AsSpan(0x0C), (uint)(8 * e.Length));
        ht[0x18] = 0x7F; ht[0x19] = (byte)'F'; ht[0x1A] = (byte)'L'; ht[0x1B] = (byte)'T';
        BinaryPrimitives.WriteUInt32LittleEndian(ht.AsSpan(0x24), (uint)e.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(ht.AsSpan(0x28), seed);
        BinaryPrimitives.WriteUInt64LittleEndian(ht.AsSpan(0x30), key);
        var fi = new byte[0x10 + 2 * e.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(fi.AsSpan(0x00), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(fi.AsSpan(0x08), 0x10);
        BinaryPrimitives.WriteUInt32LittleEndian(fi.AsSpan(0x0C), (uint)(2 * e.Length));
        for (int i = 0; i < e.Length; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(ht.AsSpan(0x38 + 8 * i), e[i].h);
            BinaryPrimitives.WriteUInt16LittleEndian(fi.AsSpan(0x10 + 2 * i), (ushort)e[i].chunk);
        }
        return (ht, fi);
    }

    public static string UpperAscii(string s)
    {
        var c = s.ToCharArray();
        for (int i = 0; i < c.Length; i++) if (c[i] >= 'a' && c[i] <= 'z') c[i] = (char)(c[i] - 32);
        return new string(c);
    }
}
