// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
using System.Collections.Generic;

namespace LibUltraPkg.Util;

public static class DictionaryExtensions
{
    public static V GetOrDefault<K, V>(this Dictionary<K, V> d, K key, V def = default(V))
    {
        if (d.ContainsKey(key)) return d[key];
        return def;
    }
}

public static class ArrayExtensions
{
    public static T[] Fill<T>(this T[] arr, T val)
    {
        for (var i = 0; i < arr.Length; i++)
        {
            arr[i] = val;
        }
        return arr;
    }
}

public static class ByteArrayExtensions
{
    public static string ToHexCompact(this byte[] b)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var x in b) sb.AppendFormat("{0:X2}", x);
        return sb.ToString();
    }
}
#if !CORE_DISABLED_PSMT
#endif
