// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System.Text;
using LibUltraPkg.PFS;

namespace LibUltraPkg.Tests;

static partial class Program
{
    static void PfsTests()
    {
        All.Add(("pfs: directory entries keep UTF-8 names byte for byte", () =>
        {
            string[] names = { "cafe.txt", "café.txt", "café.txt", "ä", "ö", "日本語.bin",
                               "\U0001F600.dat", "trail ", "a b", new string('x', 255) };
            foreach (var n in names)
            {
                var d = new PfsDirent { InodeNumber = 7, Type = DirentType.File, Name = n };
                var ms = new MemoryStream();
                d.WriteToStream(ms);
                Check(d.NameLength == Encoding.UTF8.GetByteCount(n), $"{n}: name length {d.NameLength}");
                Check(ms.Length == d.EntSize && d.EntSize % 8 == 0 && d.EntSize >= 17 + d.NameLength, $"{n}: entry size {d.EntSize}");
                Check(ms.ToArray().AsSpan(16, d.NameLength).SequenceEqual(Encoding.UTF8.GetBytes(n)), $"{n}: stored bytes");
                ms.Position = 0;
                var back = PfsDirent.ReadFromStream(ms);
                Check(back.Name == n && back.InodeNumber == 7 && ms.Position == d.EntSize, $"{n}: read back as {back.Name}");
            }
        }));
    }
}
