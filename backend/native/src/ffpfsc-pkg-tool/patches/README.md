# LibProsperoPkg.dll patches

`ffpfsc-pkg-tool` links against drakmor's LibProsperoPkg 1.2.0, build
`a3ee4c1a` (GPL-3.0-or-later; `d7090eb6` until 2026-11-18, the patches apply to both). Both the pristine upstream assembly
(`lib/LibProsperoPkg.dll.orig`) and the patched one the tool links against
(`lib/LibProsperoPkg.dll`) are tracked in git, with SHA-256 sums in
`lib/SHA256SUMS`; `lib/README.md` records the provenance and the
modification notice. Two upstream behaviours keep a backported title from
launching on a jailbroken PS5, and a third drops localized icons from the
package; all are fixed by rewriting IL in the assembly before the tool is
compiled.

## Applying

`CecilPatch/` is a small .NET console project using Mono.Cecil. It patches
the DLL in place, writes a `.orig` backup next to it, finds each site by
instruction pattern (not by file offset), and is idempotent — running it on
an already patched DLL reports "already" for each site and changes nothing.

```bash
cd backend/native/src/ffpfsc-pkg-tool/patches/CecilPatch
dotnet run -- ../../lib/LibProsperoPkg.dll
```

Then `dotnet publish` the tool as usual. If upstream changes and a pattern
is not found, the patcher exits 3 and names the patch — do not ship a tool
built from an unpatched DLL.

## Lineage check — `drm_type = 16` is upstream now

Builds before `d7090eb6` stamped the CNT header's `drm_type` with 0 for a
`"standard"`-DRM Application volume (Sony's publisher writes 16; with 0 and
real license records the homescreen shows a padlock and the launch fails
with CE-100022-5). That needed a branch retarget, "patch 1" of the
`4f71489e` era. Upstream now writes `isFree ? 0 : 16`. The patcher no
longer changes this site; it refuses an assembly that still carries the old
pattern, so an old build is never shipped without its fix.

## Patch 2 — keep `fakelib/libSceAmpr.sprx` and `libScePlayGo.sprx`

The local function `FilterFakeLibraryDirectory` in `BuildInnerTree` removes
exactly these two files from a source's `fakelib/` directory. They are the
AMPR and PlayGo emulators a backported dump ships so the title runs on
firmware older than the one it was built for; ShadowMountPlus overlays
`/app0/fakelib` into the sandbox before spawn. Without them the eboot's
module imports fail and the launch dies with CE-100022-5. Retail packages
built with Sony's own tools carry other emulators in `fakelib/` (libSceAgc,
libScePsml, …) and some ship an `ampr_emu.index` too, so keeping the
directory intact is the right shape.

The patcher replaces the function body with a single `ret`.

## Patch 3 — keep `/ampr_emu.index`

Since `d7090eb6`, `BuildInnerTree` drops three files from the image root:

```csharp
new string[3] { "ampr_emu.index", "entitlements.txt", "entitlement_key.dat" }
```

The AMPR emulator kept by patch 2 reads `/app0/ampr_emu.index` at runtime,
and the tool rebuilds that index over the packed files before the build
(`--no-ampr-index` keeps the source's copy). The patcher blanks the first
string of the array: no file has an empty name, so that `RemoveAll` never
matches, while `entitlements.txt` and `entitlement_key.dat` stay excluded.

## Former patch 4 — single-threaded package reading (removed 2026-10-06)

From 2026-10-05 to 2026-10-06 the patcher also made
`ProsperoPackageArchive.ResolveParallelism` return 1, because the parallel
inner-PFS sessions of `ExtractInnerFiles` crashed the process on macOS arm64
(`AccessViolationException` on a thread-pool worker). The crash was the
compressed single-file bundle the tool was published as, not the library:
every multithreaded pass died that way, the Kraken encoder included. With
`EnableCompressionInSingleFile` off (`../PkgTool.csproj`), 36 parallel
extractions of two test packages matched the single-threaded tree byte for
byte, so the library's own worker count is back.

## Patch 5 — keep localized `icon0_NN.dds` and `pic1_NN.dds`

`CollectMediaEntries` writes `icon0.dds`, `pic0.dds`, `pic1.dds` and
`pic2.dds` from a fixed table. Its generic loop over the other `sce_sys`
entries then skips every name ending in `.dds`, so the localized variants
(`icon0_10.dds`, `icon0_11.dds`, `pic1_10.dds`, …) never reach the CNT even
though `EntryNames` has ids for them and the PNG twins are packed. The tool's
validate step fails such a package (issue #12). The patcher replaces the
`".dds"` in that `EndsWith(…, StringComparison.Ordinal)` with `"\0"`; no file
name ends in a NUL, so the loop now packs them. The four fixed-table names
are already in `emitted` and are not written twice.

## What is deliberately not patched

- The PlayGo prepared-set handling. Upstream never copies a source set into
  the package any more: it keeps the set's file assignments, chunk labels,
  languages and scenario presentation and rebuilds the image ranges for the
  image it just made (up to 255 chunks and 5 scenarios). `Program.cs` still
  validates a source set against its on-wire format and the packed tree
  before the build and drops a corrupt or stale set from the staged mirror,
  so upstream generates one instead of throwing.
- Keystone generation. Upstream keeps a present `sce_sys/keystone` and only
  generates one when missing — which is correct: the keystone is the
  save-data key, and a regenerated one makes every existing save unreadable.

## Patch 6 — SourceHooks: build from an image without unpacking it

A `.ffpfs`/`.ffpfsc` used to be unpacked in full before a package could be built from it,
which needs the whole game in temp. The patcher adds a small public static class
`LibProsperoPkg.Util.SourceHooks` with two delegates, `Open` (path → stream or null) and
`Length` (path → size or -1). It routes the `FileInfo.Length` reads of the source scan
(`BuildInnerTree`'s `Populate`) and of `ProsperoPs5InnerFile` through `LengthOf`, and makes
`ProsperoPs5InnerFile.OpenRead` try `Open` before it opens the file. With no delegate set the
library behaves exactly as before.

The tool (`SourceImage.cs`) writes the image's small and special files to a stub folder
(`sce_sys`, `sce_module`, `fakelib*`, executables, anything under 1 MiB) and leaves the big
files as empty stand-ins whose size and bytes the hooks take from the image through the
library's own `PfsReader`/`PFSCReader`. The package is byte-identical to one built from the
unpacked folder (checked in `test_fpkg_pipelines.py`, `chain4.read-in-place-same-package`).

## Patch 7 — file hooks: the inner image straight into the package

The library writes the package's inner image (`pfs_image.dat`) to a spool file in temp and then
copies it into the package, where it starts at 0x10000. At the end both exist at once, about
twice the package. The patcher adds `SourceHooks.OpenFile` (path, mode → `FileStream` or null)
and makes `BuildFileIO.Open` ask it first; the NAPS reader of the physical inner image, which
opened the spool with `new FileStream`, goes through `BuildFileIO.Open`, and the outer PFS
builder takes its source sizes through `LengthOf`.

The tool (`InnerInPackage.cs`) points the spool at a file of its own in the output folder, at
offset 0x10000. When the library creates the package, that file is renamed into it, and the
outer PFS writes each data block back where it already is. If the layout pass re-ordered
blocks, a range the writer would overwrite before it was read is kept in a side file first.
`--no-inner-in-package` restores the library's own way; `chain4.inner-in-package` in
`test_fpkg_pipelines.py` builds both ways, with the layout pass forced to re-order, and compares
the bytes.

## Patch 8 — the source walk never reads macOS sidecars

On exFAT (the usual temp SSD) macOS stores extended attributes in a `._<name>` file next to
every file and folder it writes. The tool writes into its stage (signing, `param.json`,
images), and for a build straight from an image it writes the whole stand-in tree there, so
the stage filled up with `._` files. The library reads the stage with its own walk
(`BuildInnerTree`, local function `Populate`) and took them into the package: a direct build
had one per file. The patcher adds `SourceHooks.IsJunk(name)` (`._*` ordinal, and the names of
`FsJunk.cs` in any case: `.DS_Store`, `Thumbs.db`, `desktop.ini`, `.Trashes` ...) and puts a call
at the top of that `foreach`: such an entry is skipped. Nothing is deleted; the files are just
never read. `validate` fails a package that holds any of them (`inner.junk`). `sidecars never in the package` in `test_fpkg_pipelines.py` builds a stage that holds such
files and lists the package.

## Patch 9 — a rebuild takes over the Kraken blocks of the old package

Rebuilding a package (for example to drop OS junk an older build took in) used to unpack it and
compress every block again. Kraken is most of the build time, and the old package already holds
a compressed block for nearly every 256 KiB of the new one. The patcher adds the public delegate
`SourceHooks.KrakenReuse` (`byte[] (ReadOnlySpan<byte> input, int level, out bool multiChunk,
out int firstChunkSize, out int boundaryFlags)`), the field `SourceHooks.ReuseBlock` and the
internal `SourceHooks.TryReuse`, and puts a call to `TryReuse` at the top of the local function
`EncodeKraken` in `ProsperoPs5InnerImageAssembler.CompressToStream`. The hook returns null to let
the encoder run, an empty array to store the block raw (what the encoder's `null` means), or a
payload, which becomes an `EncodedBlock` through its `(payload, multiChunk, firstChunkSize,
boundaryFlags)` constructor. With no delegate set the encoder runs as before.

The tool (`PkgSource.cs`) builds from the old `.pkg` like `SourceImage.cs` does from an image: the
tree `extract-inner` would write, with the big files as stand-ins. Each NAPS span it decodes for
the library is kept under the SHA-256 and length of its decoded bytes, together with its stored
bytes; the hook hashes the block the encoder gets and hands back the stored one only when both
match, so a block is only ever replaced by one that decodes to exactly its bytes. `multiChunk`
is "more than 128 KiB", `firstChunkSize` is the span's even-chunk length, and the boundary flags
are rebuilt per half (verbatim when the half's stored length equals its plain length, else LZ or
bare entropy from the span's even/odd mode, plus the sub-literal bit); a span whose rebuilt flags
would not give back its own NAPS modes, or that is shuffled, is not reused. A stored span means
the encoder refused that block, so it is stored again (unless the package holds no Kraken block
at all, i.e. it was built uncompressed). The built-in encoder is deterministic, so a rebuild at
the old package's level gives the same bytes as compressing again (`pkg rebuild reuses Kraken
blocks` in `test_fpkg_pipelines.py`). A package built at another level keeps its old blocks:
valid, with that level's sizes.

## Patch 10 — a run of one byte value is not a zero block

The Kraken encoder stores a 128 KiB half that holds one byte value as an 8-byte single-symbol
Huffman array: a 5-byte header, then `00`, `0x40 | v >> 2` and `v << 6`. Sony's own encoder writes
its all-zero halves the same way (`27 FF FC 00 03 00 40 00`). The reader's `DecodeSpan` asked
`IsDeduplicatedZeroSpan`, which only looks at the span's lengths and modes, and zero-filled every
such span without reading the symbol. A file of 0xFF bytes came back as zeros, and so did any
constant run in an extract, in Look inside and in a .pkg -> .pkg rebuild, which then wrote those
zeros into the new package. The stored package itself was right.

The patcher adds `IsStoredZeroSpan(ProsperoNapsSpan span, byte[] stored)`: the old test, and every
8-byte half's bytes 6..7 are `40 00`. In `DecodeSpan` the call to `IsDeduplicatedZeroSpan(span)`
gets the stored bytes (the method's first `byte[]` local) as a second argument and is redirected
to the new method. Every other span decodes through the Kraken decoder, which handles
single-symbol arrays. `constant blocks read back` in `test_fpkg_pipelines.py` covers extract and
rebuild; `ffpfsc-pkg-tool constant-spans <pkg>` counts such spans per byte value in a package.

## Patch 11 — every generated PlayGo chunk keeps all languages

With more than one generated chunk, `ProsperoPlayGo.BuildLanguageChunkLayout` cleared the
language masks of chunks 1..N-1 and then spread the package's languages over them round robin:
in a three-chunk build chunk 1 got the even language ids, chunk 2 the odd ones. A console installs
only the chunks whose mask holds its own language, so on a console set to a language of the other
group a chunk counted as missing. An Unreal game that maps a pak file to that chunk then never
mounts it. Sony's tools give every chunk the package's mask.

The patcher finds the one `array[i + 1] = 0uL` store (`ldc.i4.0`, `conv.i8`, `stelem.i8`) in the
method and turns it into `pop`, `pop`, `nop`, so the masks stay as they were initialised: the whole
package mask for every chunk. The round robin `|=` that follows then changes nothing. The extents
the method gives the extra chunks are unchanged. `unreal paks get PlayGo chunks` in
`test_fpkg_pipelines.py` reads the masks of a built three-chunk package.

## Patch 12 — up to 1000 PlayGo chunks, every chunk with an extent

An Unreal game can map its paks to high chunk ids, up to chunk 530 in one case. The
engine mounts such a pak only when the package has that chunk. LibProsperoPkg refused more than
255 chunks, while the PlayGo format allows 1..1000. The chunk
count is a u16 in `playgo-chunk.dat`, and a generated set puts every file in chunk 0, so the
library's byte-sized file-to-chunk ids are not involved.

The patcher sets the one `ldc.i4 255` in `ProsperoPlayGo.BuildLanguageChunkLayout`,
`BuildMultiChunkDat`, `ReadSourceCounts` and `ReadChunkCounts` to 1000, and the `255` right before
the "PlayGo chunk count must be in the range 1..255." message in `ProsperoPkgBuilder` and
`ProsperoPackageBuilder`; the messages say 1..1000. The GP5 and file-map paths keep 255, they store
chunk ids as bytes.

`BuildLanguageChunkLayout` gave extents only to `Math.Min(languages, chunkCount - 1)` extra chunks,
at most 31; the chunks after those had none. The patcher replaces the language count
(`ldloc`, `ldlen`, `conv.i4`) with `ldc.i4 int.MaxValue`, `nop`, `nop`, so every chunk gets an
extent. Builds with up to 32 chunks do not change. `unreal paks beyond 255 chunks` in
`test_fpkg_pipelines.py` builds 531 chunks and checks the count, the extents and the masks.

## Patch 13 — a PlayGo hook for the tool's own writer

LibProsperoPkg's generated PlayGo set puts every file in chunk 0 and gives the other chunks made-up slices of
the image; its file-to-chunk path stores chunk ids as bytes. Official packages put each file in its own
chunk, give a chunk the image ranges its files occupy and write 16-bit chunk ids. The tool now writes the
three PlayGo files itself (`PlayGoLayout.cs`), so the library only has to hand over the finished layout.

The patcher adds the public static field `SourceHooks.PlayGo` (a `Func<object, object>`) and two helpers:

- `CapturePlayGo(object inner, ulong innerOffset, ulong imageSize)`, called in
  `ProsperoPkgBuilder.BuildPublisherImage` right after the `BuildMappedExtents` ternary is stored. The
  arguments are copies of the instructions that load `BuildMappedExtents`' first, third and fourth
  arguments: the inner image result, the inner image's offset in the outer image, and the outer image size.
- `ApplyPlayGo(object entries)`, called in `BuildContainer` right after the array of the five PlayGo entries
  is stored. The tool replaces `playgo-chunk.dat`, `playgo-hash-table.dat` and `playgo-ficm.dat` in that
  array.

Both helpers do nothing while the field is null, so a build without the hook is unchanged. The library's
fix-up of the last range after the entries are laid out still runs and still ends that range at the image
end.

