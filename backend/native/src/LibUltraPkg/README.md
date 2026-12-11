# LibUltraPkg

PS5 UltraPack's fork of LibProsperoPkg, with substantial changes. It reads, builds and inspects PS5
packages; `ultrapkg-tool` (`../ultrapkg-tool/`) is built on it and links this project.

- **Author and copyright holder:** SvenGDK, <https://github.com/SvenGDK/LibProsperoPKG>.
- **The 1.2.0 line:** drakmor's fork, <https://github.com/drakmor/LibProsperoPkg>.
- **Derived code:** parts come from LibOrbisPkg by maxton, <https://github.com/maxton/LibOrbisPkg>,
  and the Kraken decoder from ooz by Powzix, <https://github.com/powzix/ooz>. Details in
  `../../NOTICE.LibProsperoPkg`.
- **License:** GPL-3.0-or-later, full text in `LICENSE` in this folder. The changes made here are under
  the same license and are listed in `CHANGES.md`. Whoever copies LibUltraPkg, alone or as part of
  another program, has to keep it under the GPL, ship or offer its source, and keep these notices.
- **Headers:** every file starts with the SPDX tag and my copyright line. Below it, each file derived
  from upstream names LibProsperoPkg (SvenGDK) and drakmor's 1.2.0 fork, and where it applies
  LibOrbisPkg (maxton) or ooz (Powzix). The code itself carries no comments; the reasons for the
  changes are in `CHANGES.md`.

## Where the code comes from

UltraPack used LibProsperoPkg 1.2.0, informational version
`1.2.0+a3ee4c1a6c37c6689717416c4962fa544e063e2c`, as a compiled assembly taken unmodified from drakmor's
fpkg-gui 0.6.12 release (files dated 2026-10-26; SHA-256 of the assembly
`7e6a55f4b331bc30dec31d56c35c0a7368bdfe1abe23b6e86324e0688ab8f32a`). The source of that build is not
public. On 2026-12-10 the commit `a3ee4c1a` was in none of these places: SvenGDK's and drakmor's GitHub
repositories, their branches, tags and forks (the GitHub API resolves commits across a fork network
and found none), and the mirror `drakmor/LibProsperoPKG` on git.etawen.dev.

The nearest public code is drakmor's branch `feature/full-ppr-pkg-roundtrip`, commit
`5e26c8ae65f4b3cf88dcc7c84226ea9718c38e5e` (also version 1.2.0). Built and decompiled with the same
decompiler, 156 of the 299 type files of build `a3ee4c1a` come out the same as from that commit, 95
differ, among them the builder, the image assembler, the Kraken encoder and PlayGo, and 48 do not exist
there. So this project is made of two parts:

- **25 files taken from that commit**, where every
  type the file declares decompiles to the same code from that commit as from the 1.2.0 assembly:
  `GP5/Gp5Creator.cs`, `Keys/ProsperoKeys.cs`, `PFS/Compression/Oodle/KrakenBitReader.cs`,
  `KrakenBitWriter.cs`, `KrakenOptimalCost.cs`, `PFS/FlatPathTable.cs`, `PFSCWriter.cs`,
  `PfsProperties.cs`, `ProsperoOuterPfsSignature.cs`, `ProsperoPfsImageTree.cs`, `ProsperoPfsKeys.cs`,
  `XtsDecryptReader.cs`, `PKG/Pkg.cs`, `PkgWriter.cs`, `ProsperoDirectoryRetailFinalizationProvider.cs`,
  `ProsperoLicenseProvider.cs`, `ProsperoPkg.cs`, `ProsperoPkgSigner.cs`, `ProsperoPublisherRsa.cs`,
  `ProsperoRetailFinalization.cs`, `Util/Crypto.cs`, `Extensions.cs`, `Keys.cs`, `MersenneTwister.cs`,
  `WriterBase.cs`. Their code is unchanged apart from the namespace; their comments were removed with
  all others on 2026-12-10.
- **Everything else recovered from the 1.2.0 assembly** with ILSpy (ilspycmd 11.2.0.10050), one file per
  type. The decompiler's span ref-locals were written back as range slices; the
  few places it got wrong are repaired, see the end of `CHANGES.md`.

`Resources/` holds the six embedded resources of the assembly, byte for byte (`-text` in
`.gitattributes`), named `LibUltraPkg.*` since 2026-12-10. The type names and public API are those of
1.2.0, plus `SourceHooks`; the root namespace and the assembly are `LibUltraPkg`. Strings that feed
into package bytes keep their old text, for example the seeds of a deterministic build
(`"LibProsperoPkg deterministic outer seed"`) and the first line of an AFID map.

## How it was checked

Against the 1.2.0 assembly (unchanged code) and against the IL-patched assembly UltraPack shipped
until 2.8.1 (code with the changes):

- **IL, per method.** The build of this project and the reference assembly were compared method by
  method, lambdas and local functions folded into their method: calls, field accesses, constants,
  conversions and checked arithmetic. What differs is compiler output for the same code (boolean
  lowering, `span[n..]` as `Slice(n)`, closure classes) and the spots in `CHANGES.md`. Where closures
  are created inside loops was compared separately; that check found the `PfsReader` error.
- **Decompile round trip.** The build decompiles to the same text as the 1.2.0 assembly for 250 of 310
  files; the rest differ in the same compiler-output ways.
- **Nullability.** Every field, parameter and return value carries the same nullable metadata as in
  1.2.0.
- **The rename.** Renaming to LibUltraPkg and removing the comments left the IL of every method, the
  nullability of every member and every closure the same; only the six resource names differ.
- **Packages.** `ultrapkg-tool` built against the patched assembly and against this project
  produced byte-identical output with `--deterministic`: a homebrew sample uncompressed, zlib and
  Kraken, with 3 and 531 PlayGo chunks, a source with OS junk, `fakelib/` emulators, `ampr_emu.index`,
  a localized icon and a constant-byte file, a `.pkg` to `.pkg` rebuild, and a 1 GB retail image
  built straight into a Kraken package. `inspect`, `list-inner`, `validate`, `verify-blocks`,
  `constant-spans` and `extract-inner` gave the same results. A rebuild with Kraken block reuse took
  over the same blocks with both.

## Where packages differ from official ones

On purpose, and listed in `CHANGES.md` under "Deliberate differences from official packages": empty
pak files left out, every PlayGo chunk initial, the game's keystone kept, the firmware requirement
never raised, uk-UA kept in the PlayGo languages, the retail bit set on program files of a retail
dump.

## Building

`../ultrapkg-tool/PkgTool.csproj` references this project; `BUILD_PKG_TOOL.sh` (macOS) and
`BUILD_PKG_TOOL.ps1` (Windows) build both. The project targets net9.0 with C# 13 (newer compilers
bind some calls differently under C# 14) and needs a .NET 9 SDK or newer. The NuGet dependencies are
the versions 1.2.0 was compiled against, BCnEncoder.Net 2.3.0 and Magick.NET-Q8-AnyCPU 14.15.0, and
CommunityToolkit.HighPerformance 8.4.2 (1.2.0 had 8.4.0).
