using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using PkgTool;

// encoder-check <pkg> [--samples N]: was the package's inner image compressed by this library's built-in
// Kraken encoder? That encoder is deterministic, so a sample of compressed spans is decoded and encoded
// again; the same bytes at one level mean this encoder (or a rebuild that kept its blocks) made them.
// A .pkg -> .pkg rebuild keeps the old package's blocks, so this names the encoder of its source.
static class EncoderCheck
{
    static readonly int[] Levels = { 0, 7, 1, 2, 3, 4, 5, 6, 8, 9, -1, -2, -3, -4 };

    // byte[] Encode(byte[] data, int level) -> the payload OodleKrakenEncoder writes, or null
    static Func<byte[], int, byte[]?> Bind()
    {
        var asm = typeof(LibProsperoPkg.PFS.Compression.ProsperoNapsImage).Assembly;
        var enc = asm.GetType("LibProsperoPkg.PFS.Compression.Oodle.OodleKrakenEncoder", true)!;
        var m = enc.GetMethods(BindingFlags.Public | BindingFlags.Static).First(x => x.Name == "EncodeBlock"
            && x.GetParameters().Select(p => p.ParameterType.Name).SequenceEqual(new[] { "ReadOnlySpan`1", "Boolean", "Int32", "Boolean", "Boolean" }));
        var nullable = m.ReturnType;                        // Nullable<EncodedBlock>
        var block = nullable.GetGenericArguments()[0];
        var payload = block.GetField("Payload")!;
        var dm = new DynamicMethod("EncodeProbe", typeof(byte[]), new[] { typeof(byte[]), typeof(int) }, typeof(EncoderCheck).Module, true);
        var il = dm.GetILGenerator();
        var res = il.DeclareLocal(nullable);
        var blk = il.DeclareLocal(block);
        var none = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Newobj, typeof(ReadOnlySpan<byte>).GetConstructor(new[] { typeof(byte[]) })!);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Call, m);
        il.Emit(OpCodes.Stloc, res);
        il.Emit(OpCodes.Ldloca, res);
        il.Emit(OpCodes.Call, nullable.GetProperty("HasValue")!.GetGetMethod()!);
        il.Emit(OpCodes.Brfalse, none);
        il.Emit(OpCodes.Ldloca, res);
        il.Emit(OpCodes.Call, nullable.GetMethod("GetValueOrDefault", Type.EmptyTypes)!);
        il.Emit(OpCodes.Stloc, blk);
        il.Emit(OpCodes.Ldloca, blk);
        il.Emit(OpCodes.Ldfld, payload);
        il.Emit(OpCodes.Ret);
        il.MarkLabel(none);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        return (Func<byte[], int, byte[]?>)dm.CreateDelegate(typeof(Func<byte[], int, byte[]?>));
    }

    public static int Cmd(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("encoder-check needs <pkg>"); return 2; }
        string passcode = new string('0', 32);
        int samples = 24;
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--passcode" && i + 1 < args.Length) passcode = args[++i];
            else if (args[i] == "--samples" && i + 1 < args.Length) samples = int.Parse(args[++i]);
            else { Console.Error.WriteLine("unknown encoder-check flag: " + args[i]); return 2; }
        }
        var encode = Bind();
        using var img = new InnerImage(args[1], passcode);
        // real Kraken spans only: not stored raw, not shuffled, not the tiny constant ones
        var pool = img.Plan.Spans.Where(s => s.ShuffleIndex == 0 && s.KdePredictor == 0 && s.CompressedLength > 64
                                             && s.CompressedLength < s.UncompressedLength).ToList();
        var pick = new List<LibProsperoPkg.PFS.Compression.ProsperoNapsSpan>();
        for (int k = 0; k < samples && pool.Count > 0; k++)
            pick.Add(pool[(int)((long)k * pool.Count / samples)]);
        pick = pick.Distinct().ToList();
        int? level = null;
        int same = 0, other = 0;
        foreach (var s in pick)
        {
            var stored = img.ReadStored(s);
            var data = NapsBlockReader.DecodeStored(img.Layout, s, stored);
            var tryLevels = level.HasValue ? new[] { level.Value } : Levels;
            bool hit = false;
            foreach (var l in tryLevels)
            {
                var p = encode(data, l);
                if (p != null && p.AsSpan().SequenceEqual(stored)) { level ??= l; hit = true; break; }
            }
            if (hit) same++; else other++;
        }
        var doc = new Dictionary<string, object?>
        {
            ["compressed_spans"] = pool.Count,
            ["sampled"] = pick.Count,
            ["same_as_builtin"] = same,
            ["different"] = other,
            ["level"] = level,
            ["verdict"] = pick.Count == 0 ? "no compressed spans" : same == pick.Count ? "builtin" : same == 0 ? "other encoder" : "mixed",
        };
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(doc));
        return 0;
    }
}
