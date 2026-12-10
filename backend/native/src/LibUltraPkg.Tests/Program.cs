// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
using System.Reflection;

namespace LibUltraPkg.Tests;

static partial class Program
{
    static readonly List<(string Name, Action Run)> All = new();
    static int failed;

    static int Main(string[] args)
    {
        Register();
        foreach (var (name, run) in All.Where(t => args.Length == 0 || args.Any(a => t.Name.Contains(a))))
        {
            try { run(); Console.WriteLine($"[PASS] {name}"); }
            catch (Exception e) { failed++; Console.WriteLine($"[FAIL] {name}: {e.GetType().Name}: {e.Message}"); if (Environment.GetEnvironmentVariable("LUP_TRACE") == "1") Console.WriteLine(e); }
        }
        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed == 0 ? 0 : 1;
    }

    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

    static object? Call(Type t, string method, params object?[] args)
    {
        var m = t.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                 .Single(x => x.Name == method && x.GetParameters().Length == args.Length);
        return m.Invoke(null, args);
    }

    static Type Lib(string name) => typeof(LibUltraPkg.Util.SourceHooks).Assembly.GetType(name, true)!;
}
