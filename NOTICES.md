# NOTICES

## Trademark

**Not affiliated with, endorsed by, or sponsored by Sony Interactive
Entertainment Inc.** "PlayStation", "PS4", "PS5", "Prospero", and related
marks are trademarks or registered trademarks of Sony Interactive
Entertainment Inc. Use of these names in this repository is nominative fair
use to identify the format and console this tool interoperates with.

## User responsibility

This tool builds and processes PS5 package formats (`.ffpfsc`, `.ffpfs`,
`.pkg`) from files that **you supply**. It does not decrypt, decode,
distribute, or download any Sony-owned content, firmware, executables, or
cryptographic keys. The console-side jailbreak stack this tool's output is
compatible with (kstuff-lite, etaHEN, and similar) is developed and hosted
by third parties and is **not** included with this software.

You are responsible for having the legal right to any content you process
with this tool, in your jurisdiction:

  * dumps of games you own on consoles you own;
  * homebrew you have written yourself or that has been licensed for such
    use by its author;
  * fake packages you build for those two categories.

Circumventing technological protection measures may be regulated
differently where you live. Nothing in this repository is legal advice.

## Bundled third-party components

Each component below is bundled as source or as a compiled artifact.
Their upstream authors and licenses:

| Component | Upstream | License | Location in this repo |
|---|---|---|---|
| **MkPFS** 1.1.0 | [PSBrew/MkPFS](https://github.com/PSBrew/MkPFS) | **GPL-3.0-or-later** | `backend/mkpfs/` (LICENSE: `backend/mkpfs/LICENSE`) |
| **LibUltraPkg**, this project's fork of LibProsperoPkg 1.2.0 build `a3ee4c1a` | SvenGDK's [LibProsperoPKG](https://github.com/SvenGDK/LibProsperoPKG), in the form of drakmor's 1.2.0 line ([drakmor/LibProsperoPkg](https://github.com/drakmor/LibProsperoPkg)); parts derive from maxton's [LibOrbisPkg](https://github.com/maxton/LibOrbisPkg) and from Powzix's [ooz](https://github.com/powzix/ooz). The source of build `a3ee4c1a` is not public: 25 files come from drakmor's branch `feature/full-ppr-pkg-roundtrip` (commit `5e26c8a`), the rest was recovered from the assembly of drakmor's fpkg-gui 0.6.12 release (2026-10-26) | **GPL-3.0-or-later** | `backend/native/src/LibUltraPkg/`, built from source into `backend/native/ultrapkg-tool`. A fork with substantial changes, **modified** by me (IL patches from 2026-10-05, source from 2026-12-10): `README.md` there records the provenance and the checks, `CHANGES.md` every change (LICENSE: `backend/native/LICENSE.LibProsperoPkg`, NOTICE: `backend/native/NOTICE.LibProsperoPkg`, bundling notice: `backend/native/NOTICE.fpkg`) |
| **BCnEncoder.NET** 2.3.0 | [Nominom/BCnEncoder.NET](https://github.com/Nominom/BCnEncoder.NET) (NuGet, pinned in `PkgTool.csproj`; dependency of LibProsperoPkg) | **MIT OR Unlicense** | embedded into `backend/native/ultrapkg-tool` |
| **CommunityToolkit.HighPerformance** 8.4.2 | [CommunityToolkit/dotnet](https://github.com/CommunityToolkit/dotnet) (NuGet, pinned) | **MIT** | embedded into `backend/native/ultrapkg-tool` |
| **Magick.NET** 14.15.0 (Q8-AnyCPU + Core, with the native ImageMagick library) | [dlemstra/Magick.NET](https://github.com/dlemstra/Magick.NET) (NuGet, pinned; PNG→DDS for the package icon) | **Apache-2.0** (native ImageMagick: ImageMagick License) | managed part embedded into `backend/native/ultrapkg-tool`; the native library ships beside it as `backend/native/Magick.Native-Q8-arm64.dll.dylib` (Intel: `Magick.Native-Q8-x64.dll.dylib`) |
| **.NET 9 runtime** | [dotnet/runtime](https://github.com/dotnet/runtime) | **MIT** | self-contained inside `backend/native/ultrapkg-tool` |
| **UnRAR** sources | [rarlab.com](https://www.rarlab.com/) by Alexander Roshal / RARLAB | **UnRAR license** (free for extraction; **may not** be used to reverse-engineer the RAR compression algorithm or to build a RAR-compatible compressor) | `backend/unrar/src/` (LICENSE: `backend/unrar/license.txt`) |
| **7-Zip** 26.06 (Intel Mac build: `7zz` 25.01, which runs on macOS 15) | [7-zip.org](https://www.7-zip.org/) by Igor Pavlov; `7zz` from the macOS package (the slice of the app's architecture), `7za.exe` from 7-Zip Extra (x64), both unmodified otherwise | **GNU LGPL-2.1-or-later**, parts **BSD-3-Clause** and **BSD-2-Clause**; `7zz` also has code under the LGPL with the **unRAR license restriction** | fetched by `FETCH_7ZIP.sh` (pinned SHA-256) into `backend/native/7zz` and `backend/native/7za.exe`, not tracked in git; license texts ship beside them as `backend/native/LICENSE.7-Zip.macos` and `backend/native/LICENSE.7-Zip.windows` |
| **ampr_emu** 0.4.2.1 (commit `e0b24bd`), format origin only | [drakmor/ampr_emu](https://github.com/drakmor/ampr_emu), whose LZ4 asset pack format (`AMPRPAK4`, `AMPRDAT3`, `AMPRCRC1`, `AMPRCFG1`) and `ampr_emu.index` (`AMPRIDX3`) the app writes | **GPL-3.0** | Nothing of ampr_emu ships any more. Up to 2.8.1 its packer was vendored in `backend/ampr_pack/`. Since 3.0.0 the LZ4 pack writer and reader (`backend/lz4_format.py`) and the `ampr_emu.index` builder (`backend/ampr_index.py`) are this project's own code, written from ps5-dump-forge's LZ4 reader and docs and ampr-emu-ng's manifest code. Their packing choices follow ampr_emu's `ampr_pack.py` 4.0, so the same game and profile give the same bytes; no code was copied. The console runtime for LZ4 packs is ampr-emu-ng (next row). |
| **ampr-emu-ng** 0.5.2 (commit `ae5e1d1`) | [quer3q/ampr-emu-ng](https://github.com/quer3q/ampr-emu-ng), a hard fork of drakmor/ampr_emu; the console runtime that reads zstd and LZ4 packs (it statically links libzstd, BSD-3-Clause) | **GPL-3.0-or-later** | `libSceAmpr.sprx` from the v0.5.2 release, fetched by `FETCH_AMPR_EMU.sh` (pinned SHA-256) into `backend/native/ampr-ng/`, not tracked in git, shipped with the app and copied into a game's `fakelib/` by a zstd or LZ4 job; LICENSE beside it as `LICENSE.ampr-emu-ng`. The source archive of that commit goes next to each PS5 UltraPack release. The zstd pack writer and reader in `backend/zstd_packs.py` are this project's own code, written from ampr-emu-ng's `docs/zstd-format.md` and ps5-dump-forge's `docs/zstd.md`; no code was copied. |
| **OpenSSL** 3.5.10 | [openssl/openssl](https://github.com/openssl/openssl) | **Apache-2.0** | built by `BUILD_OPENSSL.sh` (pinned SHA-256) into `backend/native/libcrypto.3.dylib` and `libssl.3.dylib` for the fPKG tool on macOS; LICENSE beside them as `backend/native/LICENSE.OpenSSL` |
| **make_fself** | Alex Free's [ps5-make-fself-recursive](https://github.com/alex-free/ps5-make-fself-recursive), which redistributes `make_fself.py` from the [ps5-payload-dev SDK](https://github.com/ps5-payload-dev/sdk), originally by flatz | **BSD-3-Clause** | `backend/make_fself.py` (attribution in the file header) |
| **BackPork BPS patches** | [BestPig/BackPork](https://github.com/BestPig/BackPork) — small BPS deltas that turn a PS5 10.01 system library into the version an older firmware loads | **GPL-3.0-or-later** (same as BackPork) | **Downloaded on demand** from the upstream repo by Settings → "Prepare 7.61 / 6.02 libraries"; cached under `~/Library/Application Support/PS5_UltraPack/backport-patches/`. The patches are applied to the user's own 10.01 libraries, which are never bundled with this app. |
| **BPS format** (byuu, 2014) | [byuu.org — BPS specification](https://www.romhacking.net/utilities/1040/) | Public domain | `backend/bps_patch.py` — an independent Python implementation of the format; no external code copied. |
| **Bizkut's ps5-ffpfs-cli** (the backend wrapper `backend/cli.py` grew out of) | [bizkut/ps5-ffpfs-cli](https://github.com/bizkut/ps5-ffpfs-cli) | **No license file upstream.** No license is claimed here for whatever remains of the upstream code; this project's own contributions are GPL-3.0-or-later (they were MIT up to and including 2.4.1). If you are Bizkut and want a specific licensing statement or attribution change, please open an issue. | `backend/cli.py` started as that tool's backend wrapper (imported with this repository's first commit) and has been rewritten extensively since. The UnRAR Python binding under `backend/unrar/` (`rarfile.py`, which mirrors the subset of the `rarfile` API that tool used, `_unrar.cpp`, `setup.py`) came in with the same import. |

## Bundled runtime libraries (inside the .app)

The compiled `.app` carries its own Python runtime and every Python library
the program imports (macOS system frameworks are used from the system). Licenses are as declared by each
project in its package metadata or license file, checked 2026-09-27 against
the build environment and the contents of the built bundle. The LGPL
components are used unmodified; their compiled extension modules ship as
separate shared libraries inside the bundle.

* **Python 3.13** runtime and standard library — PSF-2.0. With its native
  helpers: **OpenSSL 3** (`libcrypto`, `libssl`) — Apache-2.0; **mpdecimal**
  (`libmpdec`) — BSD-2-Clause.
* **Tcl/Tk 9** (`libtcl9`, `libtcl9tk9`, the `_tkinter` module) — Tcl/Tk
  license (BSD-style); **libtommath** (bundled with Tcl) — public domain
  (Unlicense).
* **customtkinter** — MIT. **darkdetect** (its dependency) — BSD-3-Clause.
* **tkinterdnd2** — MIT, with the **TkDnD** Tcl extension it ships —
  BSD-style (Tcl license terms).
* **Pillow** — MIT-CMU (the license formerly listed as HPND). With the native
  libraries its wheel ships: **libjpeg-turbo** — IJG license, BSD-3-Clause
  and zlib; **libtiff** — libtiff license (BSD-style); **libwebp** (incl.
  `libsharpyuv`, `libwebpmux`, `libwebpdemux`) — BSD-3-Clause; **OpenJPEG**
  — BSD-2-Clause; **Little-CMS 2** — MIT; **libavif** — BSD-2-Clause;
  **liblzma** (xz) — 0BSD (older parts public domain); **zlib-ng** — zlib
  license; **libxcb** and **libXau** — MIT (X11 style).
* **psutil** — BSD-3-Clause.
* **lz4** (python-lz4, with the LZ4 library) — BSD-3-Clause (LZ4 itself BSD-2-Clause); used by the LZ4 pack writer and reader.
* **py7zr** — LGPL-2.1-or-later. With its helper packages: **pybcj**,
  **inflate64**, **pyppmd**, **multivolumefile** — LGPL-2.1-or-later;
  **backports.zstd** — PSF-2.0; **brotli** — MIT; **pycryptodomex** —
  BSD-2-Clause and public domain.
* **rarfile** — ISC.
* **cryptography** — Apache-2.0 OR BSD-3-Clause. With **cffi** — MIT-0 (as
  declared by cffi 2.x) and **pycparser** — BSD-3-Clause.
* **pyobjc** (`objc`, `Foundation`, `CoreFoundation`, `AppKit` wrappers) —
  MIT.
* **setuptools** — MIT. **packaging** — Apache-2.0 OR BSD-2-Clause.

Inside `ultrapkg-tool` (see `backend/native/NOTICE.fpkg`):

* **.NET 9 runtime** (self-contained) — MIT.
* **Magick.NET-Q8-AnyCPU** and **Magick.NET.Core** (PNG→DDS) — Apache-2.0;
  the embedded native ImageMagick library — ImageMagick License.
* **BCnEncoder.NET** (dependency of LibProsperoPkg) — MIT OR Unlicense.
* **CommunityToolkit.HighPerformance** — MIT.

All of the above are compatible with the GPL-3-or-later that governs the
combined compiled binary.

## What the compiled binary is, legally

The code written for this project is under the **GNU General Public
License version 3, or (at your option) any later version** (`LICENSE`), with
the additional terms in `NOTICE`. Versions up to and including 2.4.1 were
released under MIT, and copies of those stay under MIT. trongio's
contributions came in under MIT, see `NOTICE`.

The compiled app bundles MkPFS (GPL-3.0-or-later), LibUltraPkg, a fork of
LibProsperoPkg (GPL-3.0-or-later), and ampr-emu-ng (GPL-3.0-or-later) and is distributed as a whole
under the GPL version 3. Source code required to reproduce it is present in
this repository; ampr-emu-ng's source archive is attached to every release.

The UnRAR license is not compatible with the GPL. `NOTICE` grants an
additional permission to combine the code written for this project with
UnRAR. That permission can only cover this project's own code; it does not
change the licenses of MkPFS, LibUltraPkg or ampr-emu-ng.
