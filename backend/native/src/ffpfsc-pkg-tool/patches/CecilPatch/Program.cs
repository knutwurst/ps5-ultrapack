// usage: dotnet run -- path/to/LibProsperoPkg.dll (1.2.0, a3ee4c1a or d7090eb6); patched in place, .orig kept
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 1) { Console.Error.WriteLine("usage: CecilPatch <LibProsperoPkg.dll>"); return 2; }
var dll = Path.GetFullPath(args[0]);
if (!File.Exists(dll)) { Console.Error.WriteLine($"not found: {dll}"); return 2; }
var orig = dll + ".orig";
if (!File.Exists(orig)) File.Copy(dll, orig);

int applied = 0;
using (var asm = AssemblyDefinition.ReadAssembly(dll, new ReaderParameters { ReadWrite = true }))
{
    var builder = asm.MainModule.GetType("LibProsperoPkg.PKG.ProsperoPkgBuilder")
                  ?? throw new InvalidOperationException("LibProsperoPkg.PKG.ProsperoPkgBuilder not found — wrong assembly?");

    // refuse pre-d7090eb6 builds: they stamp drm_type 0 and would ship without the fix
    foreach (var m in builder.Methods.Where(m => m.HasBody))
    {
        var il = m.Body.Instructions;
        for (int i = 4; i < il.Count; i++)
        {
            if (il[i].OpCode != OpCodes.Stfld || il[i].Operand is not FieldReference fr || fr.Name != "drm_type") continue;
            var ldc16 = il[i - 3]; var brf = il[i - 4];
            if (ldc16.OpCode == OpCodes.Ldc_I4_S && (sbyte)ldc16.Operand == 16 && brf.OpCode == OpCodes.Brfalse_S && brf.Operand == il[i - 1])
            {
                Console.Error.WriteLine($"[0] FAILED: {m.Name} still stamps drm_type = 0 for \"standard\" Application volumes — this is a pre-d7090eb6 build; use the patcher from ps5-ultrapack 2.0.2");
                return 3;
            }
        }
    }
    Console.WriteLine("[0] drm_type = 16 for Application volumes is upstream in this build (no patch needed)");

    // patch 2: keep fakelib's AMPR/PlayGo emulators, without them launch fails (CE-100022-5)
    var f = builder.Methods.FirstOrDefault(m => m.Name.Contains("FilterFakeLibraryDirectory") && m.HasBody);
    if (f == null) { Console.Error.WriteLine("[2] FAILED: FilterFakeLibraryDirectory not found (upstream changed?)"); return 3; }
    if (f.Body.Instructions.Count == 1 && f.Body.Instructions[0].OpCode == OpCodes.Ret)
        Console.WriteLine("[2] FilterFakeLibraryDirectory already a no-op");
    else
    {
        var ilp = f.Body.GetILProcessor();
        f.Body.Instructions.Clear(); f.Body.ExceptionHandlers.Clear(); f.Body.Variables.Clear();
        ilp.Append(ilp.Create(OpCodes.Ret));
        Console.WriteLine("[2] FilterFakeLibraryDirectory -> ret (fakelib emulators are kept)");
    }
    applied++;

    // patch 3: keep /ampr_emu.index for the AMPR emulator; a blank name never matches
    bool p3 = false;
    foreach (var m in builder.Methods.Where(m => m.HasBody))
    {
        var il = m.Body.Instructions;
        if (!il.Any(x => x.OpCode == OpCodes.Ldstr && (string)x.Operand == "entitlement_key.dat")) continue;
        var hit = il.FirstOrDefault(x => x.OpCode == OpCodes.Ldstr && (string)x.Operand == "ampr_emu.index");
        if (hit != null) { hit.Operand = ""; p3 = true; Console.WriteLine($"[3] ampr_emu.index root exclusion disabled in {m.Name}"); }
        else if (il.Any(x => x.OpCode == OpCodes.Ldstr && (string)x.Operand == "")) { p3 = true; Console.WriteLine($"[3] ampr_emu.index root exclusion already disabled in {m.Name}"); }
    }
    if (!p3) { Console.Error.WriteLine("[3] FAILED: root exclusion list (ampr_emu.index / entitlement_key.dat) not found (upstream changed?)"); return 3; }
    // same names again in IsOmittedSourcePath, blank ampr_emu.index there too
    var playgo = asm.MainModule.GetType("LibProsperoPkg.PlayGo.ProsperoPlayGo")
                 ?? throw new InvalidOperationException("LibProsperoPkg.PlayGo.ProsperoPlayGo not found — wrong assembly?");
    var omit = playgo.Methods.FirstOrDefault(m => m.Name == "IsOmittedSourcePath" && m.HasBody);
    if (omit == null) { Console.Error.WriteLine("[3] FAILED: ProsperoPlayGo.IsOmittedSourcePath not found (upstream changed?)"); return 3; }
    {
        var il = omit.Body.Instructions;
        var hit = il.FirstOrDefault(x => x.OpCode == OpCodes.Ldstr && (string)x.Operand == "ampr_emu.index");
        if (hit != null) { hit.Operand = ""; Console.WriteLine("[3] ampr_emu.index host-artifact rule disabled in IsOmittedSourcePath"); }
        else if (il.Any(x => x.OpCode == OpCodes.Ldstr && (string)x.Operand == "") && il.Any(x => x.OpCode == OpCodes.Ldstr && (string)x.Operand == "entitlement_key.dat"))
            Console.WriteLine("[3] ampr_emu.index host-artifact rule already disabled in IsOmittedSourcePath");
        else { Console.Error.WriteLine("[3] FAILED: IsOmittedSourcePath does not compare against ampr_emu.index (upstream changed?)"); return 3; }
    }
    applied++;

    // patch 5: keep icon0_NN.dds and pic1_NN.dds in the CNT; the generic sce_sys loop skipped every .dds
    // and only icon0/pic0/pic1/pic2 got theirs. A NUL never ends a file name, so the skip never matches
    var media = builder.NestedTypes.FirstOrDefault(t => t.Name.Contains("CollectMediaEntries"))
                ?.Methods.FirstOrDefault(m => m.Name == "MoveNext" && m.HasBody);
    if (media == null) { Console.Error.WriteLine("[5] FAILED: CollectMediaEntries iterator not found (upstream changed?)"); return 3; }
    {
        var il = media.Body.Instructions;
        bool EndsWithOrdinal(int i) => i + 2 < il.Count && il[i + 1].OpCode == OpCodes.Ldc_I4_4
            && il[i + 2].Operand is MethodReference mr && mr.Name == "EndsWith" && mr.Parameters.Count == 2;
        var hits = Enumerable.Range(0, il.Count).Where(i => il[i].OpCode == OpCodes.Ldstr && EndsWithOrdinal(i)).ToList();
        var dds = hits.Where(i => (string)il[i].Operand == ".dds").ToList();
        if (dds.Count == 1) { il[dds[0]].Operand = "\0"; Console.WriteLine("[5] .dds skip in CollectMediaEntries disabled (localized icon/pic DDS are kept)"); }
        else if (dds.Count == 0 && hits.Any(i => (string)il[i].Operand == "\0")) Console.WriteLine("[5] .dds skip in CollectMediaEntries already disabled");
        else { Console.Error.WriteLine($"[5] FAILED: expected one EndsWith(\".dds\", Ordinal) in CollectMediaEntries, found {dds.Count} (upstream changed?)"); return 3; }
    }
    applied++;

    // patch 6: SourceHooks, so the tool can hand over game files read straight from an image;
    // with no hook set the library reads its files exactly as before
    int p6 = PatchSourceHooks(asm.MainModule);
    if (p6 < 0) return 3;
    applied++;

    // patch 7: file hooks, so the tool can place the package's inner image straight into the package
    int p7 = PatchFileHooks(asm.MainModule);
    if (p7 < 0) return 3;
    applied++;

    // patch 8: the source walk skips macOS "._" sidecars and .DS_Store; on exFAT macOS writes one next to
    // every file the tool touches, and without this they went into the package
    int p8 = PatchSkipJunk(asm.MainModule);
    if (p8 < 0) return 3;
    applied++;

    // patch 9: a rebuild can hand the Kraken encoder the block an old package already holds for the same bytes
    int p9 = PatchKrakenReuse(asm.MainModule);
    if (p9 < 0) return 3;
    applied++;

    // patch 10: a span of 8-byte single-symbol halves is zeros only when the symbol is 0; the reader
    // zero-filled every such span, so runs of 0xFF and the like read back as 0x00
    int p10 = PatchConstantSpans(asm.MainModule);
    if (p10 < 0) return 3;
    applied++;

    // patch 11: generated PlayGo chunks keep every language; the library split the languages round robin over
    // chunks 1..N-1, and a console skips a chunk without its own language (Sony's reference gives each chunk all)
    int p11 = PatchLanguageChunkMasks(asm.MainModule);
    if (p11 < 0) return 3;
    applied++;

    // patch 12: up to 1000 PlayGo chunks (the format's limit) instead of 255, and with more chunks than
    // languages every generated chunk still gets an extent; an Unreal game can map paks to chunk 500 and more
    int p12 = PatchChunkLimit(asm.MainModule);
    if (p12 < 0) return 3;
    applied++;

    // patch 13: a PlayGo hook; the tool can write playgo-chunk.dat, ficm and hash table itself from the finished
    // inner image (every file in its own chunk, the official layout), with no hook set nothing changes
    int p13 = PatchPlayGoHook(asm.MainModule);
    if (p13 < 0) return 3;
    applied++;

    asm.Write();
}
Console.WriteLine($"OK: {applied} patch(es) applied to {dll}  (backup: {orig})");
return 0;

static TypeReference FindTypeRef(ModuleDefinition module, string fullName)
    => module.GetTypeReferences().FirstOrDefault(t => t.FullName == fullName)
       ?? throw new InvalidOperationException($"{fullName} is not referenced by the assembly");

static MethodReference FindMemberRef(ModuleDefinition module, string declaringType, string name)
    => module.GetMemberReferences().OfType<MethodReference>()
           .FirstOrDefault(m => m.DeclaringType.FullName == declaringType && m.Name == name && !m.HasParameters)
       ?? throw new InvalidOperationException($"{declaringType}::{name} is not referenced by the assembly");

static int PatchSourceHooks(ModuleDefinition module)
{
    const string Ns = "LibProsperoPkg.Util", Name = "SourceHooks";
    var innerFile = module.GetType("LibProsperoPkg.PFS.ProsperoPs5InnerFile");
    var builder = module.GetType("LibProsperoPkg.PKG.ProsperoPkgBuilder");
    if (innerFile == null || builder == null) { Console.Error.WriteLine("[6] FAILED: ProsperoPs5InnerFile or ProsperoPkgBuilder not found"); return -1; }
    if (module.GetType(Ns + "." + Name) != null) { Console.WriteLine("[6] SourceHooks already in place"); return 1; }

    var ts = module.TypeSystem;
    var fileInfo = FindTypeRef(module, "System.IO.FileInfo");
    var stream = FindTypeRef(module, "System.IO.Stream");
    var func2 = FindTypeRef(module, "System.Func`2");
    var getLength = FindMemberRef(module, "System.IO.FileInfo", "get_Length");
    var getFullName = FindMemberRef(module, "System.IO.FileSystemInfo", "get_FullName");

    GenericInstanceType Func(TypeReference a, TypeReference r)
    {
        var g = new GenericInstanceType(func2); g.GenericArguments.Add(a); g.GenericArguments.Add(r); return g;
    }
    if (!func2.HasGenericParameters)
    {
        func2.GenericParameters.Add(new GenericParameter("T", func2));
        func2.GenericParameters.Add(new GenericParameter("TResult", func2));
    }
    MethodReference Invoke(GenericInstanceType f)
    {
        var m = new MethodReference("Invoke", func2.GenericParameters[1], f) { HasThis = true };
        m.Parameters.Add(new ParameterDefinition(func2.GenericParameters[0]));
        return m;
    }
    var funcOpen = Func(ts.String, stream);
    var funcLength = Func(ts.String, ts.Int64);

    var hooks = new TypeDefinition(Ns, Name,
        TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, ts.Object);
    var openField = new FieldDefinition("Open", FieldAttributes.Public | FieldAttributes.Static, funcOpen);
    var lengthField = new FieldDefinition("Length", FieldAttributes.Public | FieldAttributes.Static, funcLength);
    hooks.Fields.Add(openField); hooks.Fields.Add(lengthField);

    // public static long LengthOf(FileInfo f): the hook's length when it knows the path, else f.Length
    var lengthOf = new MethodDefinition("LengthOf", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, ts.Int64);
    lengthOf.Parameters.Add(new ParameterDefinition("file", ParameterAttributes.None, fileInfo));
    lengthOf.Body.Variables.Add(new VariableDefinition(ts.Int64));
    {
        var il = lengthOf.Body.GetILProcessor();
        var fallback = il.Create(OpCodes.Ldarg_0);
        il.Append(il.Create(OpCodes.Ldsfld, lengthField));
        il.Append(il.Create(OpCodes.Brfalse, fallback));
        il.Append(il.Create(OpCodes.Ldsfld, lengthField));
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Callvirt, getFullName));
        il.Append(il.Create(OpCodes.Callvirt, Invoke(funcLength)));
        il.Append(il.Create(OpCodes.Stloc_0));
        il.Append(il.Create(OpCodes.Ldloc_0));
        il.Append(il.Create(OpCodes.Ldc_I8, 0L));
        il.Append(il.Create(OpCodes.Blt, fallback));
        il.Append(il.Create(OpCodes.Ldloc_0));
        il.Append(il.Create(OpCodes.Ret));
        il.Append(fallback);
        il.Append(il.Create(OpCodes.Callvirt, getLength));
        il.Append(il.Create(OpCodes.Ret));
    }
    hooks.Methods.Add(lengthOf);

    // public static Stream TryOpen(string path): the hook's stream, or null for a normal open
    var tryOpen = new MethodDefinition("TryOpen", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, stream);
    tryOpen.Parameters.Add(new ParameterDefinition("path", ParameterAttributes.None, ts.String));
    {
        var il = tryOpen.Body.GetILProcessor();
        var none = il.Create(OpCodes.Ldnull);
        il.Append(il.Create(OpCodes.Ldsfld, openField));
        il.Append(il.Create(OpCodes.Brfalse, none));
        il.Append(il.Create(OpCodes.Ldsfld, openField));
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Callvirt, Invoke(funcOpen)));
        il.Append(il.Create(OpCodes.Ret));
        il.Append(none);
        il.Append(il.Create(OpCodes.Ret));
    }
    hooks.Methods.Add(tryOpen);
    module.Types.Add(hooks);

    // a) every FileInfo.Length in the source scan and in ProsperoPs5InnerFile goes through LengthOf
    int lengths = 0;
    var scan = builder.Methods.Where(m => m.HasBody && m.Name.Contains("Populate")).ToList();
    foreach (var m in scan.Concat(innerFile.Methods.Where(m => m.HasBody)))
    {
        foreach (var ins in m.Body.Instructions)
        {
            if ((ins.OpCode == OpCodes.Callvirt || ins.OpCode == OpCodes.Call) && ins.Operand is MethodReference mr
                && mr.DeclaringType.FullName == "System.IO.FileInfo" && mr.Name == "get_Length")
            {
                ins.OpCode = OpCodes.Call; ins.Operand = lengthOf; lengths++;
            }
        }
    }
    if (scan.Count == 0 || lengths < 3) { Console.Error.WriteLine($"[6] FAILED: expected FileInfo.Length in the source scan and ProsperoPs5InnerFile, found {lengths}"); return -1; }

    // b) ProsperoPs5InnerFile.OpenRead asks the hook first
    var openRead = innerFile.Methods.FirstOrDefault(m => m.Name == "OpenRead" && m.HasBody && !m.HasParameters);
    var getSource = innerFile.Methods.FirstOrDefault(m => m.Name == "get_SourcePath");
    if (openRead == null || getSource == null) { Console.Error.WriteLine("[6] FAILED: ProsperoPs5InnerFile.OpenRead or SourcePath not found"); return -1; }
    {
        var il = openRead.Body.GetILProcessor();
        var first = openRead.Body.Instructions[0];
        var cont = il.Create(OpCodes.Pop);
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Call, getSource));
        il.InsertBefore(first, il.Create(OpCodes.Call, tryOpen));
        il.InsertBefore(first, il.Create(OpCodes.Dup));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, cont));
        il.InsertBefore(first, il.Create(OpCodes.Ret));
        il.InsertBefore(first, cont);
    }
    Console.WriteLine($"[6] SourceHooks added: {lengths} FileInfo.Length read(s) and ProsperoPs5InnerFile.OpenRead go through it");
    return 1;
}

static int PatchFileHooks(ModuleDefinition module)
{
    var hooks = module.GetType("LibProsperoPkg.Util.SourceHooks");
    var buildIO = module.GetType("LibProsperoPkg.Util.BuildFileIO");
    var naps = module.GetType("LibProsperoPkg.PKG.ProsperoNapsMeta");
    var outer = module.GetType("LibProsperoPkg.PFS.ProsperoOuterPfsBuilder");
    if (hooks == null || buildIO == null || naps == null || outer == null)
    { Console.Error.WriteLine("[7] FAILED: SourceHooks, BuildFileIO, ProsperoNapsMeta or ProsperoOuterPfsBuilder not found"); return -1; }
    if (hooks.Fields.Any(f => f.Name == "OpenFile")) { Console.WriteLine("[7] file hooks already in place"); return 1; }

    var ts = module.TypeSystem;
    var open = buildIO.Methods.FirstOrDefault(m => m.Name == "Open" && m.Parameters.Count == 6 && m.HasBody);
    if (open == null) { Console.Error.WriteLine("[7] FAILED: BuildFileIO.Open(6) not found"); return -1; }
    var fileStream = open.ReturnType;
    var func2 = FindTypeRef(module, "System.Func`2");
    var func3 = module.GetTypeReferences().FirstOrDefault(t => t.FullName == "System.Func`3")
                ?? new TypeReference("System", "Func`3", module, func2.Scope);
    if (!func3.HasGenericParameters)
    {
        func3.GenericParameters.Add(new GenericParameter("T1", func3));
        func3.GenericParameters.Add(new GenericParameter("T2", func3));
        func3.GenericParameters.Add(new GenericParameter("TResult", func3));
    }
    var funcOpenFile = new GenericInstanceType(func3);
    funcOpenFile.GenericArguments.Add(ts.String); funcOpenFile.GenericArguments.Add(ts.Int32); funcOpenFile.GenericArguments.Add(fileStream);
    var invoke = new MethodReference("Invoke", func3.GenericParameters[2], funcOpenFile) { HasThis = true };
    invoke.Parameters.Add(new ParameterDefinition(func3.GenericParameters[0]));
    invoke.Parameters.Add(new ParameterDefinition(func3.GenericParameters[1]));

    var field = new FieldDefinition("OpenFile", FieldAttributes.Public | FieldAttributes.Static, funcOpenFile);
    hooks.Fields.Add(field);

    // public static FileStream TryOpenFile(string path, int mode): the hook's stream, or null for a normal open
    var tryOpenFile = new MethodDefinition("TryOpenFile", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, fileStream);
    tryOpenFile.Parameters.Add(new ParameterDefinition("path", ParameterAttributes.None, ts.String));
    tryOpenFile.Parameters.Add(new ParameterDefinition("mode", ParameterAttributes.None, ts.Int32));
    {
        var il = tryOpenFile.Body.GetILProcessor();
        var none = il.Create(OpCodes.Ldnull);
        il.Append(il.Create(OpCodes.Ldsfld, field));
        il.Append(il.Create(OpCodes.Brfalse, none));
        il.Append(il.Create(OpCodes.Ldsfld, field));
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Ldarg_1));
        il.Append(il.Create(OpCodes.Callvirt, invoke));
        il.Append(il.Create(OpCodes.Ret));
        il.Append(none);
        il.Append(il.Create(OpCodes.Ret));
    }
    hooks.Methods.Add(tryOpenFile);

    // a) BuildFileIO.Open asks the hook first
    {
        var il = open.Body.GetILProcessor();
        var first = open.Body.Instructions[0];
        var cont = il.Create(OpCodes.Pop);
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(first, il.Create(OpCodes.Call, tryOpenFile));
        il.InsertBefore(first, il.Create(OpCodes.Dup));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, cont));
        il.InsertBefore(first, il.Create(OpCodes.Ret));
        il.InsertBefore(first, cont);
    }

    // b) the NAPS reader of the physical inner image opens it through BuildFileIO.Open too
    int naps6 = 0;
    foreach (var m in naps.Methods.Where(m => m.HasBody))
    {
        var il = m.Body.Instructions;
        if (!il.Any(x => x.Operand is MethodReference g && g.Name == "get_PhysicalInnerImagePath")) continue;
        foreach (var ins in il.Where(x => x.OpCode == OpCodes.Newobj && x.Operand is MethodReference c
                                          && c.DeclaringType.FullName == "System.IO.FileStream" && c.Parameters.Count == 6).ToList())
        {
            ins.OpCode = OpCodes.Call; ins.Operand = open; naps6++;
        }
    }
    if (naps6 != 1) { Console.Error.WriteLine($"[7] FAILED: expected one FileStream open of the physical inner image in ProsperoNapsMeta, found {naps6}"); return -1; }

    // c) the outer builder sizes its source files through LengthOf
    var lengthOf = hooks.Methods.First(m => m.Name == "LengthOf");
    int outerLen = 0;
    foreach (var m in outer.Methods.Where(m => m.HasBody && m.Name == "BuildForPackageToFile"))
        foreach (var ins in m.Body.Instructions)
            if ((ins.OpCode == OpCodes.Callvirt || ins.OpCode == OpCodes.Call) && ins.Operand is MethodReference mr
                && mr.DeclaringType.FullName == "System.IO.FileInfo" && mr.Name == "get_Length")
            { ins.OpCode = OpCodes.Call; ins.Operand = lengthOf; outerLen++; }
    if (outerLen != 1)
    {
        var where = outer.Methods.Where(m => m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference r
                        && r.DeclaringType.FullName == "System.IO.FileInfo" && r.Name == "get_Length")).Select(m => m.Name);
        Console.Error.WriteLine($"[7] FAILED: expected one FileInfo.Length in BuildForPackageToFile, found {outerLen}; FileInfo.Length is in: {string.Join(", ", where)}");
        return -1;
    }

    Console.WriteLine("[7] file hooks added: BuildFileIO.Open, the NAPS inner-image reader and the outer source sizes go through SourceHooks");
    return 1;
}

static int PatchSkipJunk(ModuleDefinition module)
{
    var builder = module.GetType("LibProsperoPkg.PKG.ProsperoPkgBuilder");
    var hooks = module.GetType("LibProsperoPkg.Util.SourceHooks");
    var walk = builder?.Methods.Concat(builder.NestedTypes.SelectMany(t => t.Methods))
        .FirstOrDefault(m => m.HasBody && m.Name.Contains("Populate") && m.Body.Instructions.Any(
            x => x.Operand is MethodReference r && r.Name == "EnumerateFileSystemInfos"));
    if (walk == null || hooks == null) { Console.Error.WriteLine("[8] FAILED: the source walk (Populate over EnumerateFileSystemInfos) or SourceHooks not found"); return -1; }
    if (hooks.Methods.Any(m => m.Name == "IsJunk")) { Console.WriteLine($"[8] {walk.Name} already skips OS junk"); return 1; }
    var refs = module.GetMemberReferences().OfType<MethodReference>().ToList();
    var startsWith = refs.FirstOrDefault(m => m.DeclaringType.FullName == "System.String" && m.Name == "StartsWith" && m.HasThis
        && m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "System.StringComparison");
    var equals = refs.FirstOrDefault(m => m.DeclaringType.FullName == "System.String" && m.Name == "Equals" && !m.HasThis
        && m.Parameters.Count == 3 && m.Parameters[2].ParameterType.FullName == "System.StringComparison");
    var getName = refs.FirstOrDefault(m => m.DeclaringType.FullName == "System.IO.FileSystemInfo" && m.Name == "get_Name");
    if (startsWith == null || equals == null || getName == null)
    { Console.Error.WriteLine("[8] FAILED: String.StartsWith/Equals(StringComparison) or FileSystemInfo.Name not referenced"); return -1; }

    // same list as ffpfsc-pkg-tool/FsJunk.cs, ultra_core.py, cli.py and mkpfs/utils.py (a test keeps them equal)
    string[] JunkNames =
    {
        ".ds_store", ".localized", ".lsoverride", ".apdisk", ".volumeicon.icns", "icon\r",
        "thumbs.db", "ehthumbs.db", "desktop.ini",
        "__macosx", ".spotlight-v100", ".trashes", ".fseventsd", ".temporaryitems",
        ".documentrevisions-v100", ".appledouble", "$recycle.bin", "system volume information",
    };
    // public static bool IsJunk(string name): the same list as FsJunk.cs and the Python side
    var ts = module.TypeSystem;
    var isJunk = new MethodDefinition("IsJunk", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, ts.Boolean);
    isJunk.Parameters.Add(new ParameterDefinition("name", ParameterAttributes.None, ts.String));
    {
        var j = isJunk.Body.GetILProcessor();
        var yes = j.Create(OpCodes.Ldc_I4_1);
        j.Append(j.Create(OpCodes.Ldarg_0)); j.Append(j.Create(OpCodes.Ldstr, "._"));
        j.Append(j.Create(OpCodes.Ldc_I4, 4)); j.Append(j.Create(OpCodes.Callvirt, startsWith));
        j.Append(j.Create(OpCodes.Brtrue, yes));
        foreach (var junk in JunkNames)
        {
            j.Append(j.Create(OpCodes.Ldarg_0)); j.Append(j.Create(OpCodes.Ldstr, junk));
            j.Append(j.Create(OpCodes.Ldc_I4, 5)); j.Append(j.Create(OpCodes.Call, equals));
            j.Append(j.Create(OpCodes.Brtrue, yes));
        }
        j.Append(j.Create(OpCodes.Ldc_I4_0)); j.Append(j.Create(OpCodes.Ret));
        j.Append(yes); j.Append(j.Create(OpCodes.Ret));
    }
    hooks.Methods.Add(isJunk);

    var il = walk.Body.Instructions;
    int cur = Enumerable.Range(0, il.Count - 1).FirstOrDefault(i => il[i].Operand is MethodReference r && r.Name == "get_Current"
        && r.DeclaringType.FullName.Contains("FileSystemInfo") && il[i + 1].OpCode.Code is Code.Stloc or Code.Stloc_S
            or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3);
    int next = Enumerable.Range(1, il.Count - 1).FirstOrDefault(i => il[i].Operand is MethodReference r && r.Name == "MoveNext");
    if (cur <= 0 || next <= cur) { Console.Error.WriteLine("[8] FAILED: foreach over the file system entries not recognised"); return -1; }
    var store = il[cur + 1];
    VariableDefinition item = store.OpCode.Code switch
    {
        Code.Stloc_0 => walk.Body.Variables[0], Code.Stloc_1 => walk.Body.Variables[1],
        Code.Stloc_2 => walk.Body.Variables[2], Code.Stloc_3 => walk.Body.Variables[3],
        _ => (VariableDefinition)store.Operand,
    };
    var loopTest = il[next - 1];                 // ldloc enumerator; callvirt MoveNext: where "continue" goes
    var p = walk.Body.GetILProcessor();
    var at = store;
    void Add(Instruction x) { p.InsertAfter(at, x); at = x; }
    Add(p.Create(OpCodes.Ldloc, item)); Add(p.Create(OpCodes.Callvirt, getName));
    Add(p.Create(OpCodes.Call, isJunk)); Add(p.Create(OpCodes.Brtrue, loopTest));
    Console.WriteLine($"[8] {walk.Name} skips OS junk (._*, .DS_Store and {JunkNames.Length - 1} more names)");
    return 1;
}

static int PatchKrakenReuse(ModuleDefinition module)
{
    var hooks = module.GetType("LibProsperoPkg.Util.SourceHooks");
    var asm = module.GetType("LibProsperoPkg.PFS.ProsperoPs5InnerImageAssembler");
    var block = module.GetType("LibProsperoPkg.PFS.Compression.Oodle.EncodedBlock");
    if (hooks == null || asm == null || block == null)
    { Console.Error.WriteLine("[9] FAILED: SourceHooks, ProsperoPs5InnerImageAssembler or EncodedBlock not found"); return -1; }
    var encode = asm.Methods.Concat(asm.NestedTypes.SelectMany(t => t.Methods))
        .Where(m => m.HasBody && m.Name.Contains("g__EncodeKraken|")).ToList();
    if (encode.Count != 1) { Console.Error.WriteLine($"[9] FAILED: expected one local function EncodeKraken, found {encode.Count}"); return -1; }
    var enc = encode[0];
    if (hooks.Methods.Any(m => m.Name == "TryReuse")) { Console.WriteLine($"[9] {enc.Name} already asks SourceHooks.ReuseBlock"); return 1; }

    var input = enc.Parameters.FirstOrDefault(p => p.ParameterType.FullName == "System.ReadOnlySpan`1<System.Byte>");
    var level = enc.Parameters.FirstOrDefault(p => p.ParameterType.FullName == "System.Int32");
    var nullable = enc.ReturnType as GenericInstanceType;
    if (input == null || level == null || nullable == null || nullable.ElementType.FullName != "System.Nullable`1"
        || nullable.GenericArguments[0].FullName != block.FullName)
    { Console.Error.WriteLine("[9] FAILED: EncodeKraken is not EncodedBlock? (ReadOnlySpan<byte>, int)"); return -1; }
    var blockCtor = block.Methods.FirstOrDefault(m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 4
        && m.Parameters[0].ParameterType.FullName == "System.Byte[]" && m.Parameters[1].ParameterType.FullName == "System.Boolean");
    var nullableCtor = module.GetMemberReferences().OfType<MethodReference>()
        .FirstOrDefault(m => m.Name == ".ctor" && m.DeclaringType.FullName == nullable.FullName);
    if (blockCtor == null || nullableCtor == null)
    { Console.Error.WriteLine("[9] FAILED: EncodedBlock(byte[], bool, int, int) or Nullable<EncodedBlock>(EncodedBlock) not found"); return -1; }

    var ts = module.TypeSystem;
    var mcd = module.GetTypeReferences().FirstOrDefault(t => t.FullName == "System.MulticastDelegate")
              ?? new TypeReference("System", "MulticastDelegate", module, ts.Object.Scope);
    var bytes = new ArrayType(ts.Byte);

    // public delegate byte[] KrakenReuse(ReadOnlySpan<byte> input, int level, out bool multiChunk, out int firstChunkSize, out int boundaryFlags)
    var del = new TypeDefinition("", "KrakenReuse", TypeAttributes.NestedPublic | TypeAttributes.Sealed, mcd);
    var ctor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName
        | MethodAttributes.RTSpecialName, ts.Void) { ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed };
    ctor.Parameters.Add(new ParameterDefinition("object", ParameterAttributes.None, ts.Object));
    ctor.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, ts.IntPtr));
    del.Methods.Add(ctor);
    var invoke = new MethodDefinition("Invoke", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.NewSlot
        | MethodAttributes.Virtual, bytes) { ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed };
    invoke.Parameters.Add(new ParameterDefinition("input", ParameterAttributes.None, input.ParameterType));
    invoke.Parameters.Add(new ParameterDefinition("level", ParameterAttributes.None, ts.Int32));
    invoke.Parameters.Add(new ParameterDefinition("multiChunk", ParameterAttributes.Out, new ByReferenceType(ts.Boolean)));
    invoke.Parameters.Add(new ParameterDefinition("firstChunkSize", ParameterAttributes.Out, new ByReferenceType(ts.Int32)));
    invoke.Parameters.Add(new ParameterDefinition("boundaryFlags", ParameterAttributes.Out, new ByReferenceType(ts.Int32)));
    del.Methods.Add(invoke);
    hooks.NestedTypes.Add(del);
    var field = new FieldDefinition("ReuseBlock", FieldAttributes.Public | FieldAttributes.Static, del);
    hooks.Fields.Add(field);

    // TryReuse: false = encode as before; true with null = store the block raw; true with a block = use it
    var tryReuse = new MethodDefinition("TryReuse", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, ts.Boolean);
    tryReuse.Parameters.Add(new ParameterDefinition("input", ParameterAttributes.None, input.ParameterType));
    tryReuse.Parameters.Add(new ParameterDefinition("level", ParameterAttributes.None, ts.Int32));
    tryReuse.Parameters.Add(new ParameterDefinition("result", ParameterAttributes.Out, new ByReferenceType(nullable)));
    var vHook = new VariableDefinition(del); var vPay = new VariableDefinition(bytes);
    var vMulti = new VariableDefinition(ts.Boolean); var vFirst = new VariableDefinition(ts.Int32); var vFlags = new VariableDefinition(ts.Int32);
    foreach (var v in new[] { vHook, vPay, vMulti, vFirst, vFlags }) tryReuse.Body.Variables.Add(v);
    tryReuse.Body.InitLocals = true;
    {
        var il = tryReuse.Body.GetILProcessor();
        var miss = il.Create(OpCodes.Ldarg_2);
        var hit = il.Create(OpCodes.Ldarg_2);
        il.Append(il.Create(OpCodes.Ldsfld, field)); il.Append(il.Create(OpCodes.Stloc, vHook));
        il.Append(il.Create(OpCodes.Ldloc, vHook)); il.Append(il.Create(OpCodes.Brfalse, miss));
        il.Append(il.Create(OpCodes.Ldloc, vHook)); il.Append(il.Create(OpCodes.Ldarg_0)); il.Append(il.Create(OpCodes.Ldarg_1));
        il.Append(il.Create(OpCodes.Ldloca, vMulti)); il.Append(il.Create(OpCodes.Ldloca, vFirst)); il.Append(il.Create(OpCodes.Ldloca, vFlags));
        il.Append(il.Create(OpCodes.Callvirt, invoke)); il.Append(il.Create(OpCodes.Stloc, vPay));
        il.Append(il.Create(OpCodes.Ldloc, vPay)); il.Append(il.Create(OpCodes.Brfalse, miss));
        il.Append(il.Create(OpCodes.Ldloc, vPay)); il.Append(il.Create(OpCodes.Ldlen)); il.Append(il.Create(OpCodes.Conv_I4));
        il.Append(il.Create(OpCodes.Brtrue, hit));
        // an empty payload: the old package stored this block, so no encoding
        il.Append(il.Create(OpCodes.Ldarg_2)); il.Append(il.Create(OpCodes.Initobj, nullable));
        il.Append(il.Create(OpCodes.Ldc_I4_1)); il.Append(il.Create(OpCodes.Ret));
        il.Append(hit);
        il.Append(il.Create(OpCodes.Ldloc, vPay)); il.Append(il.Create(OpCodes.Ldloc, vMulti));
        il.Append(il.Create(OpCodes.Ldloc, vFirst)); il.Append(il.Create(OpCodes.Ldloc, vFlags));
        il.Append(il.Create(OpCodes.Newobj, blockCtor)); il.Append(il.Create(OpCodes.Newobj, nullableCtor));
        il.Append(il.Create(OpCodes.Stobj, nullable));
        il.Append(il.Create(OpCodes.Ldc_I4_1)); il.Append(il.Create(OpCodes.Ret));
        il.Append(miss); il.Append(il.Create(OpCodes.Initobj, nullable));
        il.Append(il.Create(OpCodes.Ldc_I4_0)); il.Append(il.Create(OpCodes.Ret));
    }
    hooks.Methods.Add(tryReuse);

    // EncodeKraken asks TryReuse first and runs the encoder only when it says no
    {
        var tmp = new VariableDefinition(nullable);
        enc.Body.Variables.Add(tmp);
        enc.Body.InitLocals = true;
        var il = enc.Body.GetILProcessor();
        var first = enc.Body.Instructions[0];
        il.InsertBefore(first, il.Create(OpCodes.Ldarg, input));
        il.InsertBefore(first, il.Create(OpCodes.Ldarg, level));
        il.InsertBefore(first, il.Create(OpCodes.Ldloca, tmp));
        il.InsertBefore(first, il.Create(OpCodes.Call, tryReuse));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
        il.InsertBefore(first, il.Create(OpCodes.Ldloc, tmp));
        il.InsertBefore(first, il.Create(OpCodes.Ret));
    }
    Console.WriteLine($"[9] {enc.Name} asks SourceHooks.ReuseBlock before it encodes a block");
    return 1;
}

static int PatchConstantSpans(ModuleDefinition module)
{
    var naps = module.GetType("LibProsperoPkg.PFS.Compression.ProsperoNapsImage");
    var check = naps?.Methods.FirstOrDefault(m => m.Name == "IsDeduplicatedZeroSpan" && m.Parameters.Count == 1);
    var decode = naps?.Methods.FirstOrDefault(m => m.Name == "DecodeSpan" && m.Parameters.Count == 3 && m.HasBody);
    if (naps == null || check == null || decode == null)
    { Console.Error.WriteLine("[10] FAILED: ProsperoNapsImage.DecodeSpan or IsDeduplicatedZeroSpan not found"); return -1; }
    if (naps.Methods.Any(m => m.Name == "IsStoredZeroSpan")) { Console.WriteLine("[10] DecodeSpan already checks the stored symbol"); return 1; }

    var il = decode.Body.Instructions;
    var calls = il.Where(x => x.OpCode == OpCodes.Call && x.Operand is MethodReference mr && mr.Name == check.Name).ToList();
    // the stored bytes: the first byte[] the method allocates (new byte[span.CompressedLength])
    VariableDefinition stored = null;
    for (int k = 0; k + 1 < il.Count && stored == null; k++)
        if (il[k].OpCode == OpCodes.Newarr && il[k].Operand is TypeReference tr && tr.FullName == "System.Byte")
            stored = LocalOf(decode.Body, il[k + 1]);
    if (calls.Count != 1 || stored == null)
    { Console.Error.WriteLine("[10] FAILED: DecodeSpan does not allocate its stored bytes into a local and call IsDeduplicatedZeroSpan once"); return -1; }

    var ts = module.TypeSystem;
    // static bool IsStoredZeroSpan(ProsperoNapsSpan span, byte[] stored): the old test, and every 8-byte
    // half carries symbol 0 (bytes 6..7 of a single-symbol half are 0x40 0x00 for 0x00)
    var m = new MethodDefinition("IsStoredZeroSpan", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, ts.Boolean);
    m.Parameters.Add(new ParameterDefinition("span", ParameterAttributes.None, check.Parameters[0].ParameterType));
    m.Parameters.Add(new ParameterDefinition("stored", ParameterAttributes.None, new ArrayType(ts.Byte)));
    var i = new VariableDefinition(ts.Int32);
    m.Body.Variables.Add(i); m.Body.InitLocals = true;
    var p = m.Body.GetILProcessor();
    var retFalse = p.Create(OpCodes.Ldc_I4_0);
    var retTrue = p.Create(OpCodes.Ldc_I4_1);
    var loop = p.Create(OpCodes.Ldloc, i);
    p.Append(p.Create(OpCodes.Ldarg_0));
    p.Append(p.Create(OpCodes.Call, check));
    p.Append(p.Create(OpCodes.Brfalse, retFalse));
    p.Append(p.Create(OpCodes.Ldc_I4_0));
    p.Append(p.Create(OpCodes.Stloc, i));
    p.Append(loop);
    p.Append(p.Create(OpCodes.Ldc_I4_8));
    p.Append(p.Create(OpCodes.Add));
    p.Append(p.Create(OpCodes.Ldarg_1));
    p.Append(p.Create(OpCodes.Ldlen));
    p.Append(p.Create(OpCodes.Conv_I4));
    p.Append(p.Create(OpCodes.Bgt, retTrue));          // i + 8 > length: every whole half checked
    p.Append(p.Create(OpCodes.Ldarg_1));
    p.Append(p.Create(OpCodes.Ldloc, i));
    p.Append(p.Create(OpCodes.Ldc_I4_6));
    p.Append(p.Create(OpCodes.Add));
    p.Append(p.Create(OpCodes.Ldelem_U1));
    p.Append(p.Create(OpCodes.Ldc_I4, 0x40));
    p.Append(p.Create(OpCodes.Bne_Un, retFalse));
    p.Append(p.Create(OpCodes.Ldarg_1));
    p.Append(p.Create(OpCodes.Ldloc, i));
    p.Append(p.Create(OpCodes.Ldc_I4_7));
    p.Append(p.Create(OpCodes.Add));
    p.Append(p.Create(OpCodes.Ldelem_U1));
    p.Append(p.Create(OpCodes.Brtrue, retFalse));
    p.Append(p.Create(OpCodes.Ldloc, i));
    p.Append(p.Create(OpCodes.Ldc_I4_8));
    p.Append(p.Create(OpCodes.Add));
    p.Append(p.Create(OpCodes.Stloc, i));
    p.Append(p.Create(OpCodes.Br, loop));
    p.Append(retTrue);
    p.Append(p.Create(OpCodes.Ret));
    p.Append(retFalse);
    p.Append(p.Create(OpCodes.Ret));
    naps.Methods.Add(m);

    // DecodeSpan: ldarg span; call IsDeduplicatedZeroSpan  ->  ldarg span; ldloc stored; call IsStoredZeroSpan
    var call = calls[0];
    var dp = decode.Body.GetILProcessor();
    dp.InsertBefore(call, dp.Create(OpCodes.Ldloc, stored));
    call.Operand = m;
    Console.WriteLine("[10] DecodeSpan zero-fills a single-symbol span only when its symbol is 0");
    return 0;
}

static VariableDefinition LocalOf(MethodBody body, Instruction st)
{
    if (st.OpCode == OpCodes.Stloc_0) return body.Variables[0];
    if (st.OpCode == OpCodes.Stloc_1) return body.Variables[1];
    if (st.OpCode == OpCodes.Stloc_2) return body.Variables[2];
    if (st.OpCode == OpCodes.Stloc_3) return body.Variables[3];
    if (st.OpCode == OpCodes.Stloc_S || st.OpCode == OpCodes.Stloc) return st.Operand as VariableDefinition;
    return null;
}

static int PatchLanguageChunkMasks(ModuleDefinition module)
{
    var pg = module.GetType("LibProsperoPkg.PlayGo.ProsperoPlayGo");
    var m = pg?.Methods.FirstOrDefault(x => x.Name == "BuildLanguageChunkLayout" && x.HasBody);
    if (m == null) { Console.Error.WriteLine("[11] FAILED: ProsperoPlayGo.BuildLanguageChunkLayout not found (upstream changed?)"); return -1; }
    var il = m.Body.Instructions;
    // the loop that clears chunks 1..num before the round robin: array2[num2 + 1] = 0uL
    var clears = Enumerable.Range(2, Math.Max(0, il.Count - 2))
        .Where(i => il[i].OpCode == OpCodes.Stelem_I8 && il[i - 1].OpCode == OpCodes.Conv_I8 && il[i - 2].OpCode == OpCodes.Ldc_I4_0)
        .ToList();
    if (clears.Count == 0 && Enumerable.Range(2, Math.Max(0, il.Count - 2)).Any(i =>
            il[i].OpCode == OpCodes.Nop && il[i - 1].OpCode == OpCodes.Pop && il[i - 2].OpCode == OpCodes.Pop))
    { Console.WriteLine("[11] language masks of generated chunks already kept"); return 1; }
    if (clears.Count != 1) { Console.Error.WriteLine($"[11] FAILED: expected one cleared language mask in BuildLanguageChunkLayout, found {clears.Count}"); return -1; }
    int at = clears[0];
    // array, index stay on the stack: drop both instead of storing 0
    il[at - 2].OpCode = OpCodes.Pop; il[at - 2].Operand = null;
    il[at - 1].OpCode = OpCodes.Pop; il[at - 1].Operand = null;
    il[at].OpCode = OpCodes.Nop; il[at].Operand = null;
    Console.WriteLine("[11] generated PlayGo chunks keep every language of the package");
    return 0;
}

static int PatchChunkLimit(ModuleDefinition module)
{
    const int Old = 255, New = 1000;
    var pg = module.GetType("LibProsperoPkg.PlayGo.ProsperoPlayGo");
    if (pg == null) { Console.Error.WriteLine("[12] FAILED: ProsperoPlayGo not found"); return -1; }
    bool done = false;
    // range checks on the chunk count: (x < 1 || x > 255) in the methods a generated or read-back set goes through
    foreach (var name in new[] { "BuildLanguageChunkLayout", "BuildMultiChunkDat", "ReadSourceCounts", "ReadChunkCounts" })
    {
        var m = pg.Methods.FirstOrDefault(x => x.Name == name && x.HasBody);
        if (m == null) { Console.Error.WriteLine($"[12] FAILED: ProsperoPlayGo.{name} not found"); return -1; }
        var hits = m.Body.Instructions.Where(x => x.OpCode == OpCodes.Ldc_I4 && (int)x.Operand == Old).ToList();
        if (hits.Count == 0 && m.Body.Instructions.Any(x => x.OpCode == OpCodes.Ldc_I4 && (int)x.Operand == New)) { done = true; continue; }
        if (hits.Count != 1) { Console.Error.WriteLine($"[12] FAILED: expected one {Old} in {name}, found {hits.Count}"); return -1; }
        hits[0].Operand = New;
        foreach (var s in m.Body.Instructions.Where(x => x.OpCode == OpCodes.Ldstr && ((string)x.Operand).Contains("1..255")))
            s.Operand = ((string)s.Operand).Replace("1..255", "1..1000");
    }
    // the builders' option check: the 255 right before "PlayGo chunk count must be in the range 1..255."
    foreach (var typeName in new[] { "LibProsperoPkg.PKG.ProsperoPkgBuilder", "LibProsperoPkg.ProsperoPackageBuilder" })
    {
        var t = module.GetType(typeName);
        if (t == null) { Console.Error.WriteLine($"[12] FAILED: {typeName} not found"); return -1; }
        int found = 0;
        foreach (var m in t.Methods.Where(x => x.HasBody))
        {
            var il = m.Body.Instructions;
            for (int i = 0; i < il.Count; i++)
            {
                if (il[i].OpCode != OpCodes.Ldstr || !((string)il[i].Operand).StartsWith("PlayGo chunk count must be in the range 1..")) continue;
                found++;
                if (((string)il[i].Operand).Contains("1..1000")) { done = true; continue; }
                var lim = Enumerable.Range(Math.Max(0, i - 12), i - Math.Max(0, i - 12)).Reverse()
                    .Select(j => il[j]).FirstOrDefault(x => x.OpCode == OpCodes.Ldc_I4 && (int)x.Operand == Old);
                if (lim == null) { Console.Error.WriteLine($"[12] FAILED: no {Old} before the chunk count message in {typeName}.{m.Name}"); return -1; }
                lim.Operand = New;
                il[i].Operand = ((string)il[i].Operand).Replace("1..255", "1..1000");
            }
        }
        if (found != 1) { Console.Error.WriteLine($"[12] FAILED: expected one chunk count check in {typeName}, found {found}"); return -1; }
    }
    // BuildLanguageChunkLayout: extra chunks = Math.Min(languages.Length, chunkCount - 1); with more chunks than
    // languages the rest had no extent at all. Now every chunk gets one: Math.Min(int.MaxValue, chunkCount - 1)
    var layout = pg.Methods.First(x => x.Name == "BuildLanguageChunkLayout" && x.HasBody);
    var lil = layout.Body.Instructions;
    var mins = Enumerable.Range(0, lil.Count).Where(i => lil[i].OpCode == OpCodes.Call && lil[i].Operand is MethodReference mr
        && mr.Name == "Min" && mr.DeclaringType.FullName == "System.Math" && mr.Parameters.Count == 2
        && mr.Parameters[0].ParameterType.FullName == "System.Int32").ToList();
    if (mins.Count != 1) { Console.Error.WriteLine($"[12] FAILED: expected one Math.Min(int, int) in BuildLanguageChunkLayout, found {mins.Count}"); return -1; }
    int c = mins[0];
    // ... ldloc languages; ldlen; conv.i4; ldarg chunkCount; ldc.i4.1; sub; call Min
    if (c >= 6 && lil[c - 6].OpCode == OpCodes.Ldc_I4 && (int)lil[c - 6].Operand == int.MaxValue) done = true;
    else
    {
        if (c < 6 || lil[c - 5].OpCode != OpCodes.Ldlen || lil[c - 4].OpCode != OpCodes.Conv_I4 || lil[c - 1].OpCode != OpCodes.Sub)
        { Console.Error.WriteLine("[12] FAILED: BuildLanguageChunkLayout's Math.Min(languages.Length, chunkCount - 1) has another shape"); return -1; }
        lil[c - 6].OpCode = OpCodes.Ldc_I4; lil[c - 6].Operand = int.MaxValue;
        lil[c - 5].OpCode = OpCodes.Nop; lil[c - 5].Operand = null;
        lil[c - 4].OpCode = OpCodes.Nop; lil[c - 4].Operand = null;
    }
    Console.WriteLine(done ? "[12] chunk limit already 1000, every generated chunk already gets an extent"
                           : "[12] up to 1000 PlayGo chunks; every generated chunk gets an extent");
    return done ? 1 : 0;
}

static int PatchPlayGoHook(ModuleDefinition module)
{
    var hooks = module.GetType("LibProsperoPkg.Util.SourceHooks");
    var builder = module.GetType("LibProsperoPkg.PKG.ProsperoPkgBuilder");
    if (hooks == null || builder == null) { Console.Error.WriteLine("[13] FAILED: SourceHooks (patch 6) or ProsperoPkgBuilder not found"); return -1; }
    if (hooks.Fields.Any(f => f.Name == "PlayGo")) { Console.WriteLine("[13] PlayGo hook already in place"); return 1; }
    var ts = module.TypeSystem;
    var func2 = FindTypeRef(module, "System.Func`2");
    var funcObj = new GenericInstanceType(func2); funcObj.GenericArguments.Add(ts.Object); funcObj.GenericArguments.Add(ts.Object);
    var invoke = new MethodReference("Invoke", func2.GenericParameters[1], funcObj) { HasThis = true };
    invoke.Parameters.Add(new ParameterDefinition(func2.GenericParameters[0]));
    // public static Func<object, object> PlayGo: called with object[] { "capture", inner, innerOffset, imageSize }
    // after the outer PFS is built, and with object[] { "apply", entries } on the five PlayGo entries
    var field = new FieldDefinition("PlayGo", FieldAttributes.Public | FieldAttributes.Static, funcObj);
    hooks.Fields.Add(field);

    MethodDefinition Caller(string name, params (string Name, TypeReference Type)[] args)
    {
        var m = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, ts.Void);
        foreach (var (n, t) in args) m.Parameters.Add(new ParameterDefinition(n, ParameterAttributes.None, t));
        var il = m.Body.GetILProcessor();
        var end = il.Create(OpCodes.Ret);
        il.Append(il.Create(OpCodes.Ldsfld, field));
        il.Append(il.Create(OpCodes.Brfalse, end));
        il.Append(il.Create(OpCodes.Ldsfld, field));
        il.Append(il.Create(OpCodes.Ldc_I4, args.Length + 1));
        il.Append(il.Create(OpCodes.Newarr, ts.Object));
        il.Append(il.Create(OpCodes.Dup)); il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Ldstr, name == "CapturePlayGo" ? "capture" : "apply"));
        il.Append(il.Create(OpCodes.Stelem_Ref));
        for (int i = 0; i < args.Length; i++)
        {
            il.Append(il.Create(OpCodes.Dup)); il.Append(il.Create(OpCodes.Ldc_I4, i + 1));
            il.Append(il.Create(OpCodes.Ldarg, m.Parameters[i]));
            if (args[i].Type.IsValueType) il.Append(il.Create(OpCodes.Box, args[i].Type));
            il.Append(il.Create(OpCodes.Stelem_Ref));
        }
        il.Append(il.Create(OpCodes.Callvirt, invoke));
        il.Append(il.Create(OpCodes.Pop));
        il.Append(end);
        hooks.Methods.Add(m);
        return m;
    }
    var capture = Caller("CapturePlayGo", ("inner", ts.Object), ("innerOffset", ts.UInt64), ("imageSize", ts.UInt64));
    var apply = Caller("ApplyPlayGo", ("entries", ts.Object));

    // a) the build method: after "mapped = SourceLayout == null ? null : BuildMappedExtents(inner, afid, offset, size)"
    //    call CapturePlayGo(inner, offset, size), with the same argument code
    var calls = builder.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions
        .Where(x => x.OpCode == OpCodes.Call && x.Operand is MethodReference mr && mr.Name == "BuildMappedExtents")
        .Select(x => (m, x))).ToList();
    if (calls.Count != 1) { Console.Error.WriteLine($"[13] FAILED: expected one BuildMappedExtents call, found {calls.Count}"); return -1; }
    var (bm, call) = calls[0];
    var bil = bm.Body.Instructions;
    int c = bil.IndexOf(call);
    bool IsLdloc(Instruction x) => x.OpCode.Code is Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3;
    var size = bil[c - 1];
    int afid = Enumerable.Range(c - 20, 19).LastOrDefault(i => i > 0 && IsLdloc(bil[i]) && LocalOf2(bm.Body, bil[i]) is VariableDefinition v
                                                           && v.VariableType.FullName.StartsWith("System.Collections.Generic.Dictionary`2<System.UInt32,System.Byte>"), -1);
    if (!IsLdloc(size) || afid < 1 || !IsLdloc(bil[afid - 1]))
    { Console.Error.WriteLine("[13] FAILED: BuildMappedExtents' arguments have another shape"); return -1; }
    var inner = bil[afid - 1];
    var offset = bil.Skip(afid + 1).Take(c - 1 - (afid + 1)).ToList();
    // ternary: call; br merge; ldnull; merge: stloc
    var store = bil[c + 1].OpCode.Code is Code.Br or Code.Br_S && bil[c + 2].OpCode == OpCodes.Ldnull
                && bil[c + 1].Operand == bil[c + 3] ? bil[c + 3] : bil[c + 1];
    if (!(store.OpCode.Code is Code.Stloc or Code.Stloc_S or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3))
    { Console.Error.WriteLine("[13] FAILED: BuildMappedExtents' result is not stored right away: " + string.Join(" | ", bil.Skip(c - 3).Take(7))); return -1; }
    var bp = bm.Body.GetILProcessor();
    var at = store;
    Instruction Clone(Instruction x) => x.Operand switch
    {
        null => Instruction.Create(x.OpCode),
        VariableDefinition v => Instruction.Create(x.OpCode, v),
        FieldReference f => Instruction.Create(x.OpCode, f),
        MethodReference mr2 => Instruction.Create(x.OpCode, mr2),
        TypeReference t => Instruction.Create(x.OpCode, t),
        int i => Instruction.Create(x.OpCode, i),
        sbyte sb => Instruction.Create(x.OpCode, sb),
        long l => Instruction.Create(x.OpCode, l),
        _ => throw new InvalidOperationException($"[13] cannot copy {x}")
    };
    foreach (var x in new[] { inner }.Concat(offset).Append(size).Select(Clone).Append(Instruction.Create(OpCodes.Call, capture)))
    { bp.InsertAfter(at, x); at = x; }

    // b) BuildContainer: right after the five PlayGo entries are put in their array, call ApplyPlayGo(array)
    var bc = builder.Methods.FirstOrDefault(m => m.Name == "BuildContainer" && m.HasBody);
    if (bc == null) { Console.Error.WriteLine("[13] FAILED: BuildContainer not found"); return -1; }
    var cil = bc.Body.Instructions;
    int n = Enumerable.Range(0, cil.Count).FirstOrDefault(i => cil[i].OpCode == OpCodes.Newarr && cil[i].Operand is TypeReference t
        && t.FullName.StartsWith("System.ValueTuple`3<System.UInt32,System.String,System.Byte[]>"), -1);
    if (n < 0) { Console.Error.WriteLine("[13] FAILED: the PlayGo entry array in BuildContainer was not found"); return -1; }
    int st = Enumerable.Range(n, cil.Count - n).FirstOrDefault(i => cil[i].OpCode.Code is Code.Stloc or Code.Stloc_S or Code.Stloc_0
        or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3 && LocalOf2(bc.Body, cil[i]) is VariableDefinition v && v.VariableType.IsArray, -1);
    if (st < 0) { Console.Error.WriteLine("[13] FAILED: the PlayGo entry array is not stored in a local"); return -1; }
    var arr = LocalOf2(bc.Body, cil[st]);
    var cp = bc.Body.GetILProcessor();
    var load = cp.Create(OpCodes.Ldloc, arr);
    cp.InsertAfter(cil[st], load);
    cp.InsertAfter(load, cp.Create(OpCodes.Call, apply));
    Console.WriteLine($"[13] PlayGo hook: capture in {bm.Name}, apply in BuildContainer");
    return 0;
}

static VariableDefinition LocalOf2(MethodBody body, Instruction x) => x.OpCode.Code switch
{
    Code.Ldloc_0 or Code.Stloc_0 => body.Variables[0],
    Code.Ldloc_1 or Code.Stloc_1 => body.Variables[1],
    Code.Ldloc_2 or Code.Stloc_2 => body.Variables[2],
    Code.Ldloc_3 or Code.Stloc_3 => body.Variables[3],
    _ => x.Operand as VariableDefinition
};
