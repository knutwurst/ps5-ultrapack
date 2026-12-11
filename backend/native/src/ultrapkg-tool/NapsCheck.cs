// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using LibUltraPkg.PKG;

namespace PkgTool;

static class NapsCheck
{
    public const int MaxEntriesPerUblock = 32;

    public sealed record Result(int Ublocks, int Entries, int MaxEntries, int MaxEntriesAt, int OverLimit, int MaxDelta,
                                int OutOfOrder, int Unresolvable, int Runs, string? FirstProblem);

    public static Result Analyze(NapsLayoutDocument d)
    {
        int n = d.Counts.UBlockCount, count = d.CblockInfos.Count;
        var idx = new long[n + 1];
        int maxDelta = 0, unresolvable = 0;
        string? first = null;
        for (int u = 0; u < n; u++)
        {
            var g = d.CblockInfoOffsetByUblock[u >> 3];
            idx[u] = (u & 7) == 0 ? g.InfoOffset9BBase : (long)g.InfoOffset9BBase + g.DeltaFromBase[(u & 7) - 1];
            if ((u & 7) != 0) maxDelta = Math.Max(maxDelta, g.DeltaFromBase[(u & 7) - 1]);
            if (idx[u] < 0 || idx[u] >= count || (d.CblockInfos[(int)idx[u]].IsRunBase))
            {
                unresolvable++;
                first ??= $"ublock {u}: u2c index {idx[u]} does not point at a block entry";
            }
        }
        idx[n] = count - 1;
        long Start(long i) => i > 0 && i < count && d.CblockInfos[(int)i - 1].IsRunBase ? i - 1 : i;
        int maxEntries = 0, maxAt = 0, over = 0, outOfOrder = 0;
        for (int u = 0; u < n; u++)
        {
            long e = Start(idx[u + 1]) - Start(idx[u]);
            if (e > maxEntries) { maxEntries = (int)e; maxAt = u; }
            if (e > MaxEntriesPerUblock)
            {
                over++;
                first ??= $"ublock {u} holds {e} block entries, official packages hold at most {MaxEntriesPerUblock}";
            }
            long prev = -1;
            for (long i = Math.Max(0, idx[u]); i < Math.Min(idx[u + 1], count); i++)
            {
                var c = d.CblockInfos[(int)i];
                if (c.IsRunBase || c.IsTerminal) continue;
                if (c.UoffsetStart <= prev)
                {
                    outOfOrder++;
                    first ??= $"ublock {u}: block entry {i} goes back to uoffset 0x{c.UoffsetStart:X} after 0x{prev:X}";
                }
                prev = c.UoffsetStart;
            }
        }
        int runs = d.CblockInfos.Count(c => c.IsRunBase);
        return new Result(n, count, maxEntries, maxAt, over, maxDelta, outOfOrder, unresolvable, runs, first);
    }

    public static bool Bad(Result r) => r.OutOfOrder > 0 || r.Unresolvable > 0;

    public static string Text(Result r) =>
        $"{r.Ublocks:N0} ublock(s), {r.Entries:N0} block entries ({r.Runs:N0} runs), at most {r.MaxEntries} per ublock (ublock {r.MaxEntriesAt}), "
        + $"largest u2c delta {r.MaxDelta}" + (r.OverLimit > 0 ? $", {r.OverLimit} ublock(s) over the official {MaxEntriesPerUblock} (34 starts on a console)" : "")
        + (Bad(r) ? $"; {r.OutOfOrder} out of order, {r.Unresolvable} unresolvable: {r.FirstProblem}" : "");

    public static int Cmd(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("naps-check <pkg> [--passcode P]"); return 2; }
        string passcode = new string('0', 32);
        for (int i = 2; i + 1 < args.Length; i++) if (args[i] == "--passcode") passcode = args[++i];
        using var img = new InnerImage(args[1], passcode, verifyBlocks: false);
        var r = Analyze(img.Layout);
        Console.WriteLine(JsonSerializer.Serialize(r));
        return Bad(r) ? 1 : 0;
    }
}
