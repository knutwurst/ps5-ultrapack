// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Additional terms under section 7 of the GPL apply, see the NOTICE file.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PkgTool;

// Unreal Engine games can tie pak files to PlayGo chunks in their PS5 engine config:
// +CustomChunkMapping=(Pattern=".../pakchunk1-ps5.pak",ChunkId=1,Type=Main)
// A package needs at least that many chunks, or the engine never mounts those paks (console-verified).
// Only unencrypted pak indexes (version 11) and stored or zlib entries are read; anything else counts as "no mapping".
static class UeChunkMap
{
    public sealed record Result(int Chunks, string Why, List<string> Mappings)
    {
        // the mapping lines in config order: wildcard pattern and PlayGo chunk id
        public List<(string Pattern, int Chunk)> Rules { get; init; } = new();
        // every file of the source, relative to its root
        public List<string> Files { get; init; } = new();
    }

    // a file the caller can read in ranges
    public delegate byte[]? RangeReader(long offset, int length);

    static readonly Regex PakChunkFile = new(@"(?:^|/)pakchunk(\d+)[^/]*\.(?:pak|ucas|utoc|sig)$", RegexOptions.IgnoreCase);
    static readonly Regex PakName = new(@"(?:^|/)pakchunk(\d+)[^/]*\.pak$", RegexOptions.IgnoreCase);
    static readonly Regex Mapping = new(@"CustomChunkMapping\s*=\s*\(\s*Pattern\s*=\s*""([^""]*)""\s*,\s*ChunkId\s*=\s*""?(-?\d+)",
                                        RegexOptions.IgnoreCase);

    // files: relative path and size; open: a range reader for one of them, or null
    public static Result Find(IEnumerable<(string rel, long size)> files, Func<string, RangeReader?> open)
    {
        var all = files.ToList();
        var r = FindIn(all, open);
        if (r.Rules.Count == 0) return r with { Files = all.Select(f => f.rel).ToList() };
        // with a mapping every file goes to a chunk (rule, else pakchunkN to N, else 0): the highest one counts
        var of = Assigner(r.Rules);
        int top = all.Where(f => f.size > 0).Select(f => of(f.rel)).DefaultIfEmpty(0).Max();
        return r with { Chunks = Math.Min(Math.Max(r.Chunks, top + 1), 1000), Files = all.Select(f => f.rel).ToList() };
    }

    static Result FindIn(List<(string rel, long size)> files, Func<string, RangeReader?> open)
    {
        var paks = files.Select(f => (f.rel, f.size, m: PakName.Match(f.rel)))
                        .Where(x => x.m.Success && x.size > 0)
                        .Select(x => (x.rel, x.size, x.m, n: ChunkOfName(x.rel, x.m.Groups[1].Value)))
                        .OrderBy(x => x.n).ThenBy(x => x.rel, StringComparer.Ordinal)
                        .ToList();
        if (paks.Count == 0) return new Result(0, "no pak files", new List<string>());
        var notes = new List<string>();
        var maps = new List<string>();
        var rules = new List<(string, int)>();
        int best = 0;
        // configs live in the first chunk's pak; read at most a few paks
        foreach (var (rel, size, _, _) in paks.Take(3))
        {
            var read = open(rel);
            if (read == null) { notes.Add($"{rel}: not readable"); continue; }
            try
            {
                foreach (var (name, text) in EngineInis(read, size))
                    ApplyIni(text, name, rules, maps);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is NotSupportedException
                                       || ex is ArgumentOutOfRangeException || ex is IndexOutOfRangeException)
            {
                notes.Add($"{rel}: {ex.Message}");
            }
            if (maps.Count > 0) break;
        }
        foreach (var (_, id) in rules)
            if (id + 1 > best) best = id + 1;
        string why = maps.Count > 0 ? $"{maps.Count} CustomChunkMapping line(s)"
                   : notes.Count > 0 ? string.Join("; ", notes) : "no CustomChunkMapping in the engine config";
        return new Result(Math.Min(best, 1000), why, maps) { Rules = rules };
    }

    // one engine config in order: only the PS5 target settings count; ; and # start a comment;
    // + and . add a mapping, - removes the same one, ! clears the list
    internal static void ApplyIni(string text, string name, List<(string Pattern, int Chunk)> rules, List<string> maps)
    {
        bool inSection = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
            if (line[0] == '[')
            {
                inSection = line.EndsWith("TargetSettings]", StringComparison.OrdinalIgnoreCase)
                            && line.Contains("PS5", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inSection) continue;
            char op = line[0] is '+' or '.' or '-' or '!' ? line[0] : ' ';
            var body = op == ' ' ? line : line[1..];
            if (!body.StartsWith("CustomChunkMapping", StringComparison.OrdinalIgnoreCase)) continue;
            if (op == '!')
            {
                rules.Clear(); maps.Clear();
                continue;
            }
            var m = Mapping.Match(body);
            if (!m.Success || m.Index != 0) continue;
            if (!int.TryParse(m.Groups[2].Value, out int chunkId) || chunkId >= MaxChunks)
                throw new UeConfigException($"{name} maps \"{m.Groups[1].Value}\" to PlayGo chunk {m.Groups[2].Value}; the format allows 0..{MaxChunks - 1}");
            var rule = (m.Groups[1].Value, chunkId);
            if (op == '-')
            {
                int at = rules.FindIndex(r => string.Equals(r.Pattern, rule.Item1, StringComparison.OrdinalIgnoreCase) && r.Chunk == rule.Item2);
                if (at >= 0) { rules.RemoveAt(at); maps.RemoveAt(at); }
                continue;
            }
            rules.Add(rule);
            maps.Add($"{rule.Item1} -> {rule.Item2} ({name})");
        }
    }

    const int MaxChunks = 1000;

    // a config or pak name the format cannot express; never swallowed like an unreadable pak
    public sealed class UeConfigException(string message) : Exception(message);

    static int ChunkOfName(string rel, string digits)
    {
        if (!int.TryParse(digits, out int n) || n >= MaxChunks)
            throw new UeConfigException($"{rel} names PlayGo chunk {digits}; the format allows 0..{MaxChunks - 1}");
        return n;
    }

    // the *Engine.ini files of a pak as text
    static IEnumerable<(string name, string text)> EngineInis(RangeReader read, long size)
    {
        int tailLen = (int)Math.Min(size, 4096);
        var tail = read(size - tailLen, tailLen) ?? throw new InvalidDataException("tail not readable");
        int at = -1;
        for (int i = tail.Length - 4; i >= 17; i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == 0x5A6F12E1) { at = i; break; }
        if (at < 0) throw new InvalidDataException("no pak footer");
        bool encrypted = tail[at - 1] != 0;
        int version = BinaryPrimitives.ReadInt32LittleEndian(tail.AsSpan(at + 4));
        long indexOffset = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(at + 8));
        long indexSize = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(at + 16));
        if (encrypted) throw new NotSupportedException("pak index is encrypted");
        if (version != 11) throw new NotSupportedException($"pak version {version} is not read");
        var names = new List<string>();
        for (int i = at + 44; i + 32 <= tail.Length && names.Count < 5; i += 32)
            names.Add(Encoding.ASCII.GetString(tail, i, 32).TrimEnd('\0'));
        if (indexSize <= 0 || indexSize > 64 << 20) throw new InvalidDataException("odd pak index size");
        var idx = read(indexOffset, (int)indexSize) ?? throw new InvalidDataException("index not readable");

        int p = 0;
        ReadFString(idx, ref p);                                  // mount point
        p += 4 + 8;                                               // entry count, path hash seed
        if (BinaryPrimitives.ReadInt32LittleEndian(idx.AsSpan(p)) != 0) p += 4 + 8 + 8 + 20; else p += 4;
        if (BinaryPrimitives.ReadInt32LittleEndian(idx.AsSpan(p)) == 0) throw new InvalidDataException("no full directory index");
        p += 4;
        long dirOffset = BinaryPrimitives.ReadInt64LittleEndian(idx.AsSpan(p));
        long dirSize = BinaryPrimitives.ReadInt64LittleEndian(idx.AsSpan(p + 8));
        p += 8 + 8 + 20;
        int encSize = BinaryPrimitives.ReadInt32LittleEndian(idx.AsSpan(p)); p += 4;
        var enc = idx.AsSpan(p, encSize).ToArray();
        if (dirSize <= 0 || dirSize > 64 << 20) throw new InvalidDataException("odd directory index size");
        var dir = read(dirOffset, (int)dirSize) ?? throw new InvalidDataException("directory index not readable");

        int q = 0;
        int dirs = BinaryPrimitives.ReadInt32LittleEndian(dir.AsSpan(q)); q += 4;
        var wanted = new List<(string name, int enc)>();
        for (int d = 0; d < dirs; d++)
        {
            string dn = ReadFString(dir, ref q);
            int nf = BinaryPrimitives.ReadInt32LittleEndian(dir.AsSpan(q)); q += 4;
            for (int f = 0; f < nf; f++)
            {
                string fn = ReadFString(dir, ref q);
                int eo = BinaryPrimitives.ReadInt32LittleEndian(dir.AsSpan(q)); q += 4;
                string full = dn + fn;
                if (eo >= 0 && fn.EndsWith("Engine.ini", StringComparison.OrdinalIgnoreCase)
                    && full.Contains("/Config/", StringComparison.OrdinalIgnoreCase))
                    wanted.Add((full, eo));
            }
        }
        // the engine reads its config layers in order: engine base, engine platform, game default, game platform
        foreach (var (name, eo) in wanted.OrderBy(w => ConfigLayer(w.name)).ThenBy(w => w.name, StringComparer.OrdinalIgnoreCase))
        {
            var text = ReadEntry(read, enc, eo, names);
            if (text != null) yield return (name, text);
        }
    }

    static int ConfigLayer(string path)
    {
        var p = path.Replace('\\', '/');
        var file = Path.GetFileName(p);
        bool game = !p.TrimStart('/').StartsWith("Engine/", StringComparison.OrdinalIgnoreCase);
        bool platform = p.Contains("/PS5/", StringComparison.OrdinalIgnoreCase)
                        || file.Contains("PS5", StringComparison.OrdinalIgnoreCase);
        return (game ? 2 : 0) + (platform ? 1 : 0);
    }

    static string? ReadEntry(RangeReader read, byte[] enc, int eo, List<string> methods)
    {
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(enc.AsSpan(eo)); eo += 4;
        int blockSize = (int)(v & 0x3F);
        int blocks = (int)((v >> 6) & 0xFFFF);
        bool encrypted = (v & (1u << 22)) != 0;
        int method = (int)((v >> 23) & 0x3F);
        if (blockSize == 0x3F) { blockSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(enc.AsSpan(eo)); eo += 4; } else blockSize <<= 11;
        long Next(bool small) { long x = small ? BinaryPrimitives.ReadUInt32LittleEndian(enc.AsSpan(eo)) : BinaryPrimitives.ReadInt64LittleEndian(enc.AsSpan(eo)); eo += small ? 4 : 8; return x; }
        long offset = Next((v & (1u << 31)) != 0);
        long usize = Next((v & (1u << 30)) != 0);
        long csize = method != 0 ? Next((v & (1u << 29)) != 0) : usize;
        if (encrypted || usize > 16 << 20) return null;
        // the entry's own header first: offset, size, uncompressed size, method, sha1, [blocks], flags, block size
        int headerLen = 8 + 8 + 8 + 4 + 20 + (method != 0 ? 4 + 16 * blocks : 0) + 1 + 4;
        var head = read(offset, headerLen) ?? throw new InvalidDataException("entry header not readable");
        if (method == 0)
        {
            var data = read(offset + headerLen, (int)usize);
            return data == null ? null : Encoding.UTF8.GetString(data);
        }
        string name = method - 1 < methods.Count ? methods[method - 1] : "";
        if (!name.Equals("Zlib", StringComparison.OrdinalIgnoreCase)) return null;   // Oodle and others: not read
        var outBuf = new MemoryStream();
        int bp = 8 + 8 + 8 + 4 + 20 + 4;
        for (int b = 0; b < blocks; b++)
        {
            long start = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(bp + 16 * b));
            long end = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(bp + 16 * b + 8));
            var comp = read(offset + start, (int)(end - start));
            if (comp == null) return null;
            using var z = new ZLibStream(new MemoryStream(comp), CompressionMode.Decompress);
            z.CopyTo(outBuf);
        }
        return Encoding.UTF8.GetString(outBuf.ToArray());
    }

    static string ReadFString(byte[] b, ref int p)
    {
        int n = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p)); p += 4;
        if (n == 0) return "";
        if (n < 0)
        {
            var s = Encoding.Unicode.GetString(b, p, -2 * n).TrimEnd('\0'); p += -2 * n; return s;
        }
        var a = Encoding.UTF8.GetString(b, p, n).TrimEnd('\0'); p += n; return a;
    }

    // a finalized package: only the pak index and the config entries are decoded
    public static Result FromPackage(string pkg, string passcode)
    {
        using var img = new InnerImage(pkg, passcode, cacheBlockSize: 1 << 20, cacheBlocks: 16);
        var files = new Dictionary<string, LibUltraPkg.PFS.PfsReader.File>(StringComparer.Ordinal);
        var dirs = new List<LibUltraPkg.PFS.PfsReader.Dir> { img.Pfs.GetURoot() };
        dirs.AddRange(img.AllDirs());
        foreach (var d in dirs)
            foreach (var c in d.children)
                if (c is LibUltraPkg.PFS.PfsReader.File f) files[img.RelativePath(f)] = f;
        return Find(files.Select(kv => (kv.Key, kv.Value.size)),
                    rel => files.TryGetValue(rel, out var f) ? (off, len) => img.ReadFileRange(f, off, len) : null);
    }

    // a folder (or a stage whose stand-ins read through SourceHooks)
    public static Result FromFolder(string root)
    {
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => (rel: Path.GetRelativePath(root, f).Replace('\\', '/'), full: f))
            .Where(x => !FsJunk.PathHasJunk(x.rel))
            .Select(x => (x.rel, size: LibUltraPkg.Util.SourceHooks.LengthOf(new FileInfo(x.full))))
            .ToList();
        return Find(files, rel => (off, len) =>
        {
            var full = Path.Combine(root, rel);
            using var s = LibUltraPkg.Util.SourceHooks.TryOpen(full) ?? File.OpenRead(full);
            s.Seek(off, SeekOrigin.Begin);
            var buf = new byte[len];
            int got = 0;
            while (got < len) { int n = s.Read(buf, got, len - got); if (n <= 0) return null; got += n; }
            return buf;
        });
    }

    // the PlayGo chunk of a file in the image (path relative to the image root): the last rule whose pattern
    // matches the file, or the file's pak (.ucas/.utoc/.sig of an IoStore container go with their .pak); else 0
    public static Func<string, int> Assigner(List<(string Pattern, int Chunk)> rules)
    {
        var compiled = rules.Where(r => r.Chunk >= 0)
            .Select(r => (re: new Regex("(?:^|/)" + Regex.Escape(r.Pattern.Replace('\\', '/').TrimStart('/', '.'))
                                        .Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), r.Chunk))
            .ToList();
        // configs list a broad pattern first and narrower ones after it ("movie/menu/*" then "movie/menu/de/*"),
        // so the last matching line wins
        int Match(string rel)
        {
            for (int i = compiled.Count - 1; i >= 0; i--)
                if (compiled[i].re.IsMatch(rel)) return compiled[i].Chunk;
            return -1;
        }
        return path =>
        {
            var rel = path.Replace('\\', '/').TrimStart('/');
            int c = Match(rel);
            if (c >= 0) return c;
            // .ucas/.utoc/.sig of an IoStore container go where a rule puts their .pak
            var ext = Path.GetExtension(rel);
            if (ext.Equals(".ucas", StringComparison.OrdinalIgnoreCase) || ext.Equals(".utoc", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".sig", StringComparison.OrdinalIgnoreCase))
            {
                c = Match(rel[..^ext.Length] + ".pak");
                if (c >= 0) return c;
            }
            // Unreal names the pak files of chunk N pakchunkN; without a rule they stay at N
            var pak = PakChunkFile.Match(rel);
            if (pak.Success && int.TryParse(pak.Groups[1].Value, out int n) && n < 1000) return n;
            return 0;
        };
    }
}
