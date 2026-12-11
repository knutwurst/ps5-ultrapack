# Changes made in this fork

This is the modification notice for GPL-3.0 section 5a. The fork starts from LibProsperoPkg 1.2.0,
build `a3ee4c1a` (see `README.md`). `Util/SourceHooks.cs` is new. The sections below name every place
that differs in behaviour from that build.

On 2026-12-10 the library was renamed LibUltraPkg (folder, assembly, root namespace and resource names)
and every comment in its code was removed, the upstream ones included. The file headers keep the
notices of the upstream authors.

From 2026-10-05 to 2026-12-10 these changes were IL patches applied to the compiled assembly with a
Mono.Cecil patcher (`patches/CecilPatch` in the tool's folder, removed with this fork). On 2026-12-10
they became source code here. The numbers are the patch numbers used in the changelog and in older
commits.

Since 3.0.0 LibUltraPkg carries the version of PS5 UltraPack it ships with. The informational version
is `3.0.0+lpp-1.2.0-a3ee4c1a`: the release, then the LibProsperoPkg build it started from.

## Kept files

**2, `fakelib/` stays whole.** `ProsperoPkgBuilder.BuildInnerTree`, local function
`FilterFakeLibraryDirectory`, does nothing. It removed `fakelib/libSceAmpr.sprx` and
`fakelib/libScePlayGo.sprx`. A backported game needs these AMPR and PlayGo emulators, and the jailbreak
overlays `/app0/fakelib` before the game starts. Without them the game's module imports fail and the
launch ends in CE-100022-5. Official packages carry other libraries in `fakelib/` too, so the folder is
kept as it is.

**3, `/ampr_emu.index` stays.** `BuildInnerTree` no longer drops it from the image root, and
`ProsperoPlayGo.IsOmittedSourcePath` no longer treats it as a host file. The AMPR emulator reads
`/app0/ampr_emu.index` at run time; the tool rebuilds the index over the packed files before a build.
`entitlements.txt` and `entitlement_key.dat` are still left out.

**5, localized icons and backgrounds.** `ProsperoPkgBuilder.CollectMediaEntries` writes `icon0.dds`,
`pic0.dds`, `pic1.dds` and `pic2.dds` from a fixed table. Its loop over the other `sce_sys` files
skipped every name ending in `.dds`, so `icon0_10.dds`, `pic1_10.dds` and the other localized
variants never reached the CNT although `EntryNames` has ids for them. The loop packs them now; the
four fixed names are already marked as written and are not written twice.

## SourceHooks

`Util/SourceHooks.cs` holds public static hooks for the tool. While a hook is null the library works
exactly as before.

**6, stand-in files.** `Open` and `Length` give the bytes and the size of a source file. The source
walk in `BuildInnerTree` (local function `Populate`) and `ProsperoPs5InnerFile` take sizes through
`LengthOf`, and `ProsperoPs5InnerFile.OpenRead` asks `TryOpen` first. The tool uses this to build a
package straight from a `.ffpfs`/`.ffpfsc` image or from an old package: small files go to a stub
folder, big files stay empty stand-ins whose size and bytes come from the image. The package is
byte-identical to one built from the unpacked folder.

**7, the inner image straight into the package.** `OpenFile` (path, `FileMode` as int) lets the tool
hand over a stream instead of the file the library would create. `BuildFileIO.Open` asks it first, the
NAPS reader of the physical inner image opens it through `BuildFileIO.Open`, and
`ProsperoOuterPfsBuilder.BuildForPackageToFile` sizes its source files through `LengthOf`. The tool
points the spool file of `pfs_image.dat` at its final place in the package, so the image is not
written twice.

**8, no OS junk in a package.** `IsJunk` matches `._*` and a list of OS and archiver names
(`.DS_Store`, `Thumbs.db`, `desktop.ini`, `.Trashes` and more; the same list as the tool's `FsJunk.cs`
and the Python side). The source walk skips such entries. macOS writes a `._` file next to every file
it writes on exFAT, and those went into the package.

**9, Kraken block reuse.** `ReuseBlock` (delegate `KrakenReuse`) can return a block an old package
already holds for exactly the bytes the encoder is given: null means encode, an empty array means store
the block raw, anything else is the stored payload. The local function `EncodeKraken` in
`ProsperoPs5InnerImageAssembler.CompressToStream` asks `TryReuse` first. A rebuild of a package then
compresses only the blocks that changed. The tool hands back a block only when the SHA-256 and length
of its decoded bytes match.

**13, the tool's own PlayGo writer.** `PlayGo` is called with `{ "capture", inner image, inner offset,
outer image size }` in `ProsperoPkgBuilder.BuildPublisherImage` once the outer image is built, and
with `{ "apply", entries }` in `BuildContainer` right after the five PlayGo entries are made. The tool
then replaces `playgo-chunk.dat`, `playgo-hash-table.dat` and `playgo-ficm.dat` with the layout
official packages use: every file in the chunk the game names, each chunk owning the image ranges of
its files, 16-bit chunk ids in the file map.

## Reading packages

**10, constant blocks read back.** The Kraken encoder stores a 128 KiB half that holds one byte value
as an 8-byte single-symbol array (a 5-byte header, then `00`, `0x40 | v >> 2`, `v << 6`). Official
packages store their all-zero halves the same way. `ProsperoNapsImage.DecodeSpan` asked
`IsDeduplicatedZeroSpan`, which only looks at the lengths and modes, and zero-filled every such span,
so a file of `0xFF` bytes read back as zeros in an extract and in a `.pkg` to `.pkg` rebuild. The new
`IsStoredZeroSpan` also requires bytes 6..7 of every half to be `40 00`; any other value goes through
the Kraken decoder.

## PlayGo

**11, every generated chunk keeps all languages.** With more than one generated chunk,
`ProsperoPlayGo.BuildLanguageChunkLayout` cleared the language masks of chunks 1..N-1 and spread the
package's languages over them round robin. A console installs only the chunks that carry its own
language, so on a console set to a language of the other group a chunk was missing, and an Unreal game
never mounted the pak tied to it. Official packages give every chunk the whole mask; the clearing loop
is gone.

**12, up to 1000 chunks.** The PlayGo format allows 1..1000 chunks (a u16 in `playgo-chunk.dat`), and
an Unreal game can tie paks to chunk 530. The limit was 255 in `BuildLanguageChunkLayout`,
`BuildMultiChunkDat`, `ReadSourceCounts`, `ReadChunkCounts` and the option checks of
`ProsperoPkgBuilder` and `ProsperoPackageBuilder`. The GP5 and file-map paths keep 255, they store
chunk ids as bytes. `BuildLanguageChunkLayout` also gave extents only to one extra chunk per language
(at most 31); every chunk gets one now.

**14, file data in chunk order.** `SourceHooks.DataChunk` (image path to chunk id) is set by the
tool's official PlayGo layout. With it the assembler sorts the file data by chunk id before it hands out
AFIDs, stable, so the order inside a chunk stays as before, as official packages do. It then keeps the
data in that order: the coalescing and relocation layouts, which move blocks and whole-block files to save
space, are skipped. Every chunk above 0 is one range and chunk 0 is the head plus the metadata tail. A
build where every file is in chunk 0, and the library layout, are unchanged byte for byte.

**15, at most 32 block entries per ublock.** Official packages hold at most 32 NAPS block entries per
256 KiB of the uncompressed image and insert a 256 KiB pad before a file that would push a ublock past
that. After the data is written, the assembler counts the real entries per ublock (shared blocks start a
RUN) and, where a ublock would pass 32, inserts such a pad as a sparse AFID slot and moves the following
files by 256 KiB; their compressed data stays where it is. A build that never passes 32 is unchanged byte
for byte. If a ublock still passes 32, or shared blocks overflow the U2C table, every shared block is
stored again; the partial adaptive layout of 1.2.0 is gone.

## Fixes after the reviews (2026-12-10)

Found by three independent reviews of the fork; each has a regression test in `../LibUltraPkg.Tests` or
`backend/tests/test_fpkg_pipelines.py` that fails on the 1.2.0 code.

- **Kraken offsets with scaling.** `KrakenDecoder.CombineScaledOffsets` computed `low - offset * scale`;
  the format is `offset * scale - low`, so matches pointed forwards. Only blocks from other encoders use
  scaling; the built-in encoder never writes it.
- **Truncated one-symbol Huffman arrays.** A code-length descriptor that reads past its input is
  malformed; it decoded a single symbol from the reader's padding zeros.
- **16-bit PlayGo file map ids.** `ValidateFicm` reads each id as 16 bits (it took the high byte as
  reserved), and `ReadSourceLayout` refuses ids above 254 instead of cutting them to a byte.
- **UTF-8 names.** `PfsDirent` wrote names as ASCII with a length in UTF-16 units, so every non-ASCII
  character became `?`. Names are UTF-8 now, the encoding the path hashes use; ASCII names are unchanged.
- **Block checks while reading.** `ProsperoOuterBlockVerifier` (new) checks each outer block against
  `imagedigs.dat` the first time it is read; the inner image stream of `ProsperoPackageArchive` uses it, so
  a damaged block stops an extract instead of being unpacked wrongly.
- **Clashing PlayGo paths.** `BuildFileMap` names the two paths whose hashes clash.
- **Generated param.json.** The minimal param.json carries `requiredSystemSoftwareVersion` as
  `0x` and 16 hex digits, the form the format uses; it was `00.00.00.00`.
- **PFSC end marker.** The Version 2 writer sets the top bit on the last offset-table entry, as the
  reader expects; its own containers did not unpack before.
- **Empty PFSC files.** The reader accepts zero blocks for zero bytes, the form the writer uses.
- **PFSv3 block coverage.** A container whose blocks do not cover its declared size is refused; it
  decompressed to zeros before.
- **NAPS decompress into a used stream.** The destination is cleared first, so holes the plan skips
  read as zeros.

## Matched to official packages (2026-12-10)

- **Exec attribute.** A file is marked executable when it starts with the SELF magic (54 14 F5 EE), in any
  folder; the name and the folder no longer count. A data file named `.prx` stays data, a SELF under another
  name is executable.
- **Chunk labels.** Generated chunk.dat files carry empty chunk labels (one NUL each) instead of
  `Chunk #N`; a source set with an empty label keeps it empty when read.
- **License field 0x56.** The debug license takes the app's DRM type from the license request:
  2 for upgradable, 1 for demo, 3 for standard. `ProsperoLicenseRequest.ApplicationDrmType` is new.
- **pfs-version.dat.** Always written from param.json's contentVersion (10 bytes, `NN.NNN.NNN`); a
  file of that name in the source is replaced.
- **Build time.** `ProsperoBuildOptions.CreationTime` (new) sets pubtools.creationDate and the DOS
  time of every SI archive member, as official packages carry the build time. Without it (the tool's
  `--deterministic`) both keep their fixed values.
- **Inner metadata start.** The inner metadata starts 4 MiB after the data end rounded down to
  256 KiB. It started 60 blocks after the data end rounded up, which is the same place unless the data
  ends exactly on a 256 KiB boundary.
- **Scenario images.** `playgo-scenarioNN.png` and `.dds` from the source go into the CNT; the
  generated placeholders only fill scenarios without an image.
- **Inode-table pointers.** The direct block pointers 1 to 11 of the inode-table dinode are 0xFF when
  the table spans more than one block.
- **App digests.** An application leaves the game and target digests of the general digests empty;
  a patch keeps them.
- **Strict switch (console test, off by default).** `SourceHooks.StrictOfficial` sets the NON_GAME
  content flag when param.json's applicationCategoryType has bits above 0xFFFF.

## Deliberate differences from official packages

- Empty pak files are left out of a game with a chunk mapping (an official build of that case did
  not start).
- Every PlayGo chunk is an initial chunk; a fake package is always installed whole.
- A game's own keystone is kept, so saves of the original stay readable.
- requiredSystemSoftwareVersion is written as given and never raised, so backports keep their lower
  firmware.
- uk-UA stays in playgo-scenario.json and in the language masks at any firmware; raising the firmware
  would break backports, and leaving it out would leave chunks uninstalled on a console set to
  Ukrainian.
- Program files of a retail dump get the retail bit (byte 0x0B); without it a retail dump does not
  start. Modules in `fakelib/` are taken over byte for byte.
- Outside `--deterministic` the outer seed is random; loudnessSnd0 is copied from the source; the SI
  archive carries playgo-scenario.json and naps_meta_304 too; DDS pixels come from our own encoder on
  systems other than Windows; a source `.dds` and PNGs whose sides are not multiples of 4 are accepted.
- Localized `pic2_NN.png` is not converted to DDS: the entry ids are not known.
- File and folder names outside the official character set (printable ASCII without " * / : ; < > ? \ |)
  are kept as their UTF-8 bytes and only warned about; names over 255 bytes and names that differ only in
  case are refused.

## Removed

Unreachable from the tool, and each with a review finding that had no small fix:

- `PprPfsKraken.Write` and `PackFile` (they marked bare-entropy blocks as LZ and left the final block
  unpadded), and with them `ProsperoPfsLayout`, `ProsperoPublisherPprBuilder`,
  `ProsperoPackageBuilder.BuildInnerPfsLayout` and `BuildInnerImage`, and their option and result types.
- `ProsperoNapsImage.Pack` (it left out the RUN record each 16-entry window needs).
- `ProsperoCompressedPfsFile.Decompress` and `ProsperoCompressedPfsImage.Unpack`, `UnpackFile` and
  `ValidateRoundTrip` (Version 2 final blocks were read as full 128 KiB halves).

## Repairs of the recovered code

These keep the behaviour of the 1.2.0 assembly where the decompiled code did not:

- `PFS/PfsReader.cs`, `LoadDir`: the decompiler declared the directory entry outside the loop, so all
  deferred `LoadDir` closures saw the last entry and reading a package with a subfolder recursed until
  the stack overflowed. Each entry has its own variable again.
- Object initialisers the decompiler split into assignments after construction (init-only and required
  members) are back in their initialisers, in the same order; three index expressions inside
  `checked(...)` are unchecked, as in the assembly.
- Compiler helper types the decompiler printed (`<>z__ReadOnlyArray` and others) are collection
  expressions and `params` calls again, so the compiler makes its own.
- `#nullable disable` on the types that were compiled without nullable context, so the public API
  carries the same nullability as before.
