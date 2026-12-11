// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PkgTool;

static class NameRules
{
    public const int MaxNameBytes = 255;
    public const int MaxPathBytes = 999;
    public const int MaxFolderDepth = 32;
    const string Forbidden = "\"*/:;<>?\\|";

    public sealed record Finding(string Rule, bool Error, string Path, string Text);

    public static readonly Dictionary<string, string> Summary = new()
    {
        ["name-length"] = "names longer than 255 bytes (UTF-8); the format stops at 255",
        ["name-case"] = "names in one folder that differ only in upper and lower case; the format needs more than that",
        ["name-chars"] = "names with bytes outside printable ASCII or with one of \" * / : ; < > ? \\ |; official packages use neither",
        ["name-form"] = "names that are empty, only dots, or end in a space or a dot; official packages have none",
        ["path-length"] = "paths longer than 999 bytes from the image root; official packages stay within that",
        ["path-depth"] = "folders deeper than 32 levels; official packages stay within that",
    };

    public static List<Finding> Check(IEnumerable<string> files, IEnumerable<string> dirs)
    {
        var nodes = new Dictionary<string, bool>(StringComparer.Ordinal);
        void AddDir(string p)
        {
            for (int i = p.IndexOf('/'); i > 0; i = p.IndexOf('/', i + 1)) nodes.TryAdd(p[..i], true);
            nodes[p] = true;
        }
        foreach (var d in dirs.Select(Clean).Where(p => p.Length > 0)) AddDir(d);
        foreach (var f in files.Select(Clean).Where(p => p.Length > 0))
        {
            int cut = f.LastIndexOf('/');
            if (cut > 0) AddDir(f[..cut]);
            nodes.TryAdd(f, false);
        }
        var found = new List<Finding>();
        foreach (var (path, isDir) in nodes.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            int cut = path.LastIndexOf('/');
            var name = cut < 0 ? path : path[(cut + 1)..];
            var bytes = Encoding.UTF8.GetBytes(name);
            if (bytes.Length > MaxNameBytes)
                found.Add(new("name-length", true, path, $"{path}: the name is {bytes.Length} bytes, the format allows {MaxNameBytes}"));
            if (bytes.Any(b => b < 0x20 || b > 0x7E || Forbidden.IndexOf((char)b) >= 0))
                found.Add(new("name-chars", false, path, $"{path}: the name has bytes outside printable ASCII or one of {Forbidden}"));
            if (name.Length == 0 || name.All(c => c == '.') || name.EndsWith(' ') || name.EndsWith('.'))
                found.Add(new("name-form", false, path, $"{path}: the name is empty, only dots, or ends in a space or a dot"));
            int pathBytes = Encoding.UTF8.GetByteCount(path);
            if (pathBytes > MaxPathBytes)
                found.Add(new("path-length", false, path, $"{path}: the path is {pathBytes} bytes, the format allows {MaxPathBytes}"));
            int depth = path.Count(c => c == '/') + 1;
            if (isDir && depth > MaxFolderDepth)
                found.Add(new("path-depth", false, path, $"{path}: a folder at level {depth}, the format allows {MaxFolderDepth}"));
        }
        foreach (var folder in nodes.Keys.GroupBy(p => { int c = p.LastIndexOf('/'); return c < 0 ? "" : p[..c]; }))
            foreach (var same in folder.GroupBy(FoldAscii, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                var names = same.OrderBy(p => p, StringComparer.Ordinal).ToList();
                found.Add(new("name-case", true, names[0], $"{string.Join(" and ", names)} differ only in upper and lower case"));
            }
        return found;
    }

    public static void Refuse(IEnumerable<string> files, IEnumerable<string> dirs)
    {
        var errors = Check(files, dirs).Where(f => f.Error).ToList();
        if (errors.Count > 0)
            throw new System.IO.InvalidDataException($"{errors.Count} name(s) break the format's limits, e.g. {errors[0].Text}; rename them first, nothing was built");
    }

    static string Clean(string p) => p.Replace('\\', '/').Trim('/');

    static string FoldAscii(string p)
    {
        var b = new StringBuilder(p.Length);
        foreach (var c in p) b.Append(c is >= 'A' and <= 'Z' ? (char)(c + 32) : c);
        return b.ToString();
    }
}
