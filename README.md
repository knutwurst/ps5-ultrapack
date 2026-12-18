# PS5 UltraPack

<p align="center">
  <img src="images/overview.png" alt="New in 3.0: own code for every package format. Below: sources on the left, the steps of a job in the middle, the output formats on the right, the tools below" width="900">
</p>

A desktop app for macOS, Windows and Linux that packs, converts, patches, backports and signs PS5 games, shrinks them with LZ4 or zstd asset packs, builds installable `.pkg` files, and checks and fixes PS4 and PS5 packages. You add a game folder, an archive, a disk image, a `.ffpfs`/`.ffpfsc` or a `.pkg`, pick what should happen to it and what should come out, and the queue works through it.

The app used to be called PS5 FFPFSC ULTRA.

<p align="center">
  <img src="https://img.shields.io/badge/macOS%2026+-Apple%20Silicon-22c55e?style=for-the-badge&logo=apple&logoColor=white" alt="macOS 26 or newer (Apple Silicon)">
  <img src="https://img.shields.io/badge/macOS%2015+-Intel-22c55e?style=for-the-badge&logo=apple&logoColor=white" alt="macOS 15 or newer (Intel)">
  <img src="https://img.shields.io/badge/Windows-x64-0ea5e9?style=for-the-badge&logo=windows&logoColor=white" alt="Windows x64">
  <img src="https://img.shields.io/badge/Linux-x64-3b82f6?style=for-the-badge&logo=linux&logoColor=white" alt="Linux x64">
  <img src="https://img.shields.io/badge/FW%2011.60-verified-22c55e?style=for-the-badge" alt="FW 11.60 verified">
  <img src="https://img.shields.io/badge/license-GPL--3.0--or--later-3a3a3a?style=for-the-badge" alt="License GPL-3.0 or later">
</p>

<p align="center">
  If you like what I do, you can buy me a coffee*: <br>
  <a href="https://ko-fi.com/knutwurst"><img src="https://img.shields.io/badge/%E2%98%95%20Buy%20me%20a%20coffee-on%20Ko--fi-00BFA5?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Support me on Ko-fi" height="56"></a><br>
  <sub>*It doesn't have to be a big donation. A few cents show me who uses the tool and cares about where it goes next. That keeps me motivated, and I know I'm not coding for the bin ;)</sub>
</p>

---

## New in 3.0: own code for every format

**Since 3.0.0, UltraPack builds and reads every package format with its own code.** No part comes in as a foreign binary any more; all of it is built from source in this repo.

<p align="center">
  <img src="images/libultrapkg.png" alt="LibUltraPkg compared with LibProsperoPkg 1.2.0, row by row" width="900">
</p>

- **fPKG: LibUltraPkg, UltraPack's own package library.** It started from LibProsperoPkg 1.2.0 and has been reworked throughout. **Packages follow the format of official PS5 packages:** file system layout, PlayGo with up to 1000 chunks and the chunk layout official packages use, block deduplication within the official block limits, digests, license, build time, metadata placement, executable flags. **A rebuilt game comes out about the size of the official package.**
- **24 bugs and quirks of the base library are gone.** 16 bugs fixed, among them Kraken offsets, file names with non-ASCII characters, files of 0xFF bytes that read back as zeros, PlayGo chunks lost on consoles in other languages and the 255-chunk limit. In 8 more places packages now match official ones. Each fix has a test that fails on the old code.
- **zstd and LZ4 packs and the AMPR index:** own writers and readers, byte for byte the same output as the reference tools. **PlayGo tables:** own writer, with the file data sorted by chunk as in official packages, also when a rebuild keeps the game's own PlayGo set.
- **Tested on the console** and compared byte for byte with the old library on real games.

The few deliberate differences from official packages keep backported games and fake packages working; [`CHANGES.md`](backend/native/src/LibUltraPkg/CHANGES.md) lists every one of them with its reason, next to every change made to LibProsperoPkg. Thanks to SvenGDK and drakmor, whose LibProsperoPkg made this possible.

---

## Download

Grab the latest build from [Releases](https://github.com/knutwurst/ps5-ultrapack/releases).

Official builds are only published there. GitHub Actions builds each one from the tagged source, and the release notes list the SHA-256 of every file. If you got PS5 UltraPack from somewhere else, compare it with `shasum -a 256 <file>` (macOS, Linux) or `certutil -hashfile <file> SHA256` (Windows). Settings › About shows the repo and commit an official build came from.

- **macOS** 26 or newer on Apple Silicon (every M1 or later Mac can update to it for free): `PS5-UltraPack-<version>-macos-arm64.zip`. On an Intel Mac with macOS 15 or newer, take `PS5-UltraPack-<version>-macos-x64.zip` (from 2.5.1 on). Unzip and start the app. The app is only ad-hoc signed, so if macOS refuses to open it, run this once:
  ```bash
  xattr -dr com.apple.quarantine "PS5 UltraPack.app"
  ```
  The Intel build is built and tested on GitHub's Intel Macs with every release, the same tests as the Apple Silicon build. I don't have an Intel Mac myself. Drag and drop is off on Intel because tkinterdnd2 has no Tcl/Tk 9 library for it; **Add job** does the same.
- **Windows x64**: unzip and start `PS5 UltraPack.exe`. SmartScreen will warn on first start because the exe isn't signed ("More info", then "Run anyway"). Every release is built and tested on Windows: the unit, pipeline and GUI tests, every function of the finished app, and a start of it. I haven't tried a package built on Windows on a console yet.
- **Linux x64** (from 2.4.0 on): unpack `PS5-UltraPack-<version>-linux-x64.tar.gz` anywhere and run `./PS5 UltraPack`; `./install.sh` adds it to the app menu (`--uninstall` removes it). Every release is built and tested on Ubuntu 24.04: the build, the unit, pipeline and GUI tests, and a start of the finished app. Trash uses `gio trash` (or `kioclient`/`trash-cli`), notifications use `notify-send`. Thanks to [@trongio](https://github.com/trongio) for the Linux port.

## Screenshots

<p align="center">
  <img src="images/main-window.jpg" alt="Main window with four jobs in the queue and the details of the selected one" width="900">
</p>

<table>
  <tr>
    <td align="center" width="50%"><img src="images/queue.jpg" width="400" alt="The queue at full width"><br><sub>Queue</sub></td>
    <td align="center" width="50%"><img src="images/add-job.jpg" width="400" alt="Add job: source, changes, output"><br><sub>Add job</sub></td>
  </tr>
  <tr>
    <td align="center" width="50%"><img src="images/add-job-mixed.jpg" width="400" alt="Add job with a folder of PS4 and PS5 games, each with its own output folder"><br><sub>A folder with PS4 and PS5 games</sub></td>
    <td align="center" width="50%"><img src="images/settings-auto.jpg" width="400" alt="Settings, Compression, with the Auto output table"><br><sub>Auto output in Settings</sub></td>
  </tr>
  <tr>
    <td align="center" width="50%"><img src="images/add-job-ps4.jpg" width="400" alt="Add job with a PS4 package that carries the default keystone and a merged update"><br><sub>A PS4 package that needs a fix</sub></td>
    <td align="center" width="50%"><img src="images/ps4-keystone.jpg" width="400" alt="PS4 PKG Tools with a package, a keystone and one update"><br><sub>PS4 PKG Tools</sub></td>
  </tr>
  <tr>
    <td align="center" width="50%"><img src="images/add-job-ps5.jpg" width="400" alt="Add job with a PS5 package and what the checks found"><br><sub>A PS5 package that needs a fix</sub></td>
    <td align="center" width="50%"><img src="images/ps5-repair.jpg" width="400" alt="PS5 PKG Tools with a package that has the default keystone"><br><sub>PS5 PKG Tools</sub></td>
  </tr>
  <tr>
    <td align="center" width="50%"><img src="images/add-job-zstd.jpg" width="400" alt="Add job with zstd packs at level 9 and .exfat as output"><br><sub>zstd packs</sub></td>
    <td align="center" width="50%"><img src="images/main-window-light.jpg" width="400" alt="Main window in light mode"><br><sub>Light mode</sub></td>
  </tr>
</table>

Older versions of the UI are in [docs/screenshots](docs/screenshots/README.md).

## What it does

**Inputs:** a decrypted game folder (`eboot.bin` + `sce_sys/param.json`), a folder full of games (one job each), ZIP/RAR/7z archives including multi-part RAR sets and encrypted headers, `.exfat`/`.ffpkg` disk images, `.ffpfs`, `.ffpfsc`, and PS5 or PS4 `.pkg` files.

**Outputs:** `.ffpfsc` (compressed), `.ffpfs` (uncompressed, faster to mount), `.exfat` (an exFAT image with 64 KiB clusters, which ShadowMountPlus reads fastest from USB), an installable `.pkg`, a plain folder, or "Organize", which files the source into your library as it is. **Auto** picks one of these per source: you set in Settings › Compression what a game folder, an image or a `.pkg` turns into, and an archive counts as what it holds.

**On the way** a job can integrate a patch, backport the game to an older firmware, fake-sign the executables and put the game into LZ4 or zstd asset packs, in that order (see [Asset packs](#asset-packs-lz4-and-zstd)). All of that happens on a working copy. Your source only changes if you ask for it (signing or backporting a folder in place), and if a patch job on your own folder fails, the patch is rolled back.

Some things that make day-to-day use easier:

- Archives can go straight in. Saved passwords are tried first, and the app only asks if none of them works. The queue shows what an archive holds (`.pkg`, Folder, `.exfat`) instead of `.rar`. An archive with several games in it is unpacked once and each game gets its own job.
- A folder with PS4 and PS5 games side by side gives one job each, and the two platforms get their own output folder. Each "Save to" field remembers the folders you last used for that platform.
- A download folder with one game and a folder of add-ons next to it gives one job. After the game is done, its DLC and updates are unpacked and sorted into the game's title folder in the library, and anything else in the folder is copied next to the output. The add-ons don't show up as jobs of their own.
- Output files are named from the game itself: `<Title> [PPSA12345] [v01.200] [fw8.00].ffpfsc` in a folder per title. The firmware tag comes from the SDK version in `eboot.bin`. Names stay within ShadowMountPlus's length limit.
- Extras that come with a release (notes, checksums, backport files, DLC folders) don't go into the image, but they aren't thrown away either. They end up next to the output. macOS and Windows junk like `.DS_Store`, `._*` and `Thumbs.db` is dropped.
- Work is spread across drives. The image is built on your fast temp SSD and the result is written to the output drive. If the SSD is too small, the app splits the work or falls back to the output drive. On Linux the temp files of a job can go to RAM instead (Settings › Drives & space). A job that won't fit is skipped up front, with the numbers, so it doesn't fail halfway, and a drive that isn't plugged in is reported as not connected. For a `.ffpfs`/`.ffpfsc` source the app reads the size of the game from the image's own directory, also through an `.exfat` inside it. A `.pkg` is built straight from a `.ffpfs`/`.ffpfsc` without unpacking it first. With temp on another drive than the output, the package's image is built in temp and the package written afterwards, so a hard disk as output never reads and writes at once (Settings › Drives & space); otherwise the image goes straight into the package.
- The queue keeps its order, can be rearranged by drag and drop, and shows overall progress and time left. Failed jobs stay in the list and can be edited and retried. Pause lets the running job finish first.
- After a job the source can stay, go to the Trash, be moved somewhere or be deleted.
- After a folder scan, Add job shows every format it found with its count. Untick a format, and its sources don't become jobs: pick a whole drive, keep only `.ffpfsc`, and only those are queued.
- **In place** in Add job puts each result into the folder its source is in, named from the game, without making folders. A result that is already there is skipped. With Delete under "After the job", a collection turns into another format one game at a time, and the old file goes once the new one is done. On a hard disk with no temp folder on another drive, the dialog warns that reading and writing one disk at once is slow.

## Asset packs: LZ4 and zstd

<p align="center">
  <img src="images/add-job-zstd.jpg" alt="Add job with zstd packs at level 9 and .exfat as output" width="760">
</p>

Asset packs make a game smaller and keep it a plain folder or `.exfat`. A runtime in the game's `fakelib/` reads the packs while the game runs. The app copies the runtime in and writes a fresh `ampr_emu.index` that lists every file, packed or loose.

| | LZ4 asset packs | zstd packs |
|---|---|---|
| Games | Only games that load through AMPR (their `eboot.bin` imports libSceAmpr) | Any game |
| What goes in | Data in subfolders; executables, configs and media stay loose (or your own profile) | Everything except `eboot.bin`, `.elf`/`.self`/`.prx`/`.sprx`, `.ini`, `sce_sys/`, `sce_module/` and `fakelib*/` |
| Runtime | quer3q's ampr-emu-ng 0.5.2 | quer3q's ampr-emu-ng 0.5.2 |
| Files | `ampr_assets-NNN.pak`, `ampr_assets.index` | `ampr_zstd-NNN.pak`, `ampr_zstd.index` |
| Settings | Optional TOML profile | Level 1 (fast), 5, 9 or 19 (smallest) |

In Add job, tick **LZ4 asset packs** or **zstd packs** under "Change the content". A game holds one kind of packs, so ticking one clears the other. The output switches to `.exfat`; a folder works too, and the result then lands as `<name> [LZ4]` or `<name> [zstd]` in the output folder, never in the source. An `.ffpfsc` would compress the packs a second time and an installed `.pkg` uses Kraken anyway, so those outputs turn the option off.

Every packed file is compared with the original before the originals go. A game that would shrink by less than 5 % stays as it is. **Unpack** turns a packed game back into plain files and works into any output; Add job picks it by itself when the source already holds packs.

In ShadowMountPlus, turn on **Ignore global fakelib** for the game and turn off emulator updates, otherwise it replaces the bundled runtime. Keep the original until the game ran.

The zstd packs follow format version 1 of ampr-emu-ng and ps5-dump-forge. ps5-dump-forge's writer makes byte-identical volumes from the same files, and ampr-emu-ng's own index and mount code accepts the result.

The LZ4 packs use ampr_emu's pack format (`AMPRPAK4` index, `AMPRDAT3` volumes). The writer and reader are my own code. For the same game and profile they write the same bytes as ampr_emu's packer, and a test checks that.

On the command line:

```bash
python3 backend/cli.py <game folder> <out>/Game.exfat --to exfat --zstd --zstd-level 9
python3 backend/cli.py <out>/Game.exfat "<out>/Game [unpacked]" --to folder --zstd-unpack
python3 backend/cli.py <game folder> <out>/Game.exfat --to exfat --lz4 [--lz4-profile <toml>]
```

## Building `.pkg` files

The app builds PS5 debug fake packages natively, without Wine or Sony's DLL, through LibUltraPkg, its own package library (`backend/native/src/LibUltraPkg/`), inside a .NET tool that ships with the app. LibUltraPkg grew out of SvenGDK's LibProsperoPkg (drakmor's 1.2.0 fork) and is built from source in this repo. It writes the PlayGo tables with up to 1000 chunks, every file in its own chunk and 16-bit chunk ids, lays the file data out in chunk order, stores identical blocks once with at most 32 block entries per 256 KiB as official packages do, checks file and folder names against the limits of the format, and checks every package against the rules of the format.

I've tested this on a retail PS5 on firmware 11.60 with kstuff-lite: both homebrew and a retail game built this way install and launch, and the game keeps its saves. Which firmware a package runs on depends on the jailbreak, not on the builder.

<p align="center">
  <img src="images/add-job-pkg.jpg" alt="Add job with .pkg as output and More options open" width="760">
</p>

- Any input can become a `.pkg`. Content ID, title ID, version and title are read from the game's `param.json`. If a folder has none, "More options" asks for them.
- The app fixes common problems in the working copy before building, such as icons in the wrong format, stale DDS files or a PlayGo set that doesn't match the files. A broken `param.json` or an empty `eboot.bin` stops the build with a message.
- Unreal Engine games that tie their files to PlayGo chunks get every chunk their config names, up to 1000, and each file goes into its own chunk, the way official packages are laid out. Games that spread their videos or levels over hundreds of chunks build and run.
- Every build is checked afterwards (container, signatures, PlayGo, images, license, NP files, versions, eboot). If something is off, the log tells you which check failed.
- Compression uses Kraken, level 0 to 13 (default 4). Higher levels take a lot longer for very little gain.
- It also works the other way round: a `.pkg` with "Folder" as output unpacks the whole game including `sce_sys`. Building that folder again gives the same file byte for byte.

## Backporting

<table>
  <tr>
    <td align="center" width="50%"><img src="images/add-job-backport.jpg" width="400" alt="Add job with Backport to 7.61"><br><sub>Backport in Add job</sub></td>
    <td align="center" width="50%"><img src="images/settings-backport.jpg" width="400" alt="Settings, Backport and libraries"><br><sub>Settings › Backport & libraries</sub></td>
  </tr>
</table>

A backport lowers the SDK version the game declares in `eboot.bin` and its modules. If the older firmware is missing functions the game uses, the game also needs patched system libraries in its `fakelib/` folder, which ShadowMountPlus loads instead of the system ones.

The app does the SDK part itself, also on fake-signed files (only the two SDK values inside the signature change). It doesn't ship any system libraries. You extract them from your own firmware, and the app can apply the public patches for you.

| Target | Notes |
|---|---|
| 7.61 | Public library patches exist. This is the usual route. |
| 6.02 | Experimental, smaller patch set, only some games run. |
| 10.xx | SDK only, for games slightly newer than the console. |
| Any firmware in your folder | SDK values taken from that firmware's own libraries. |

How to set it up:

1. In Settings › Backport & libraries, point the app at a folder with one subfolder per firmware (`7.61`, `9.60`, `10.01`, …), each containing that firmware's original libraries. Each subfolder shows up as a target.
2. Put your 10.01 libraries in the `10.01` folder, choose an output folder for patched libraries and click **Prepare 7.61** or **Prepare 6.02**. The app downloads the BPS patches from [BestPig/BackPork](https://github.com/BestPig/BackPork) and applies them.
3. In Add job, **Check** tells you whether a game runs on the target with a lower SDK alone or needs the patched libraries. Every build runs this check first and stops before touching anything if libraries are missing.

Whether a particular game runs after a backport depends on the game and on the jailbreak's fakelib support.

The same is available on the command line:

```bash
python3 backend/cli.py --backport-analyze <game folder> --backport-target 9.60 --fw-libs-root <firmware folder>
python3 backend/cli.py --prepare-backport-libs 7.61 --fw-libs-root <firmware folder> --backport-libs <patched folder>
python3 backend/cli.py <game>.ffpfsc <output folder> --to ffpfsc --backport-target 7.61 --fw-libs-root <firmware folder> --backport-libs <patched folder>
```

## PS4 PKG Tools

A PS4 save holds the keystone of the game that wrote it. A fake package built with a different keystone (most builders use a default one) shows saves of the retail game as corrupted. A full game with an update merged in can have a second problem: if its app version stayed at the game's, the console keeps offering the official update. Add job tells you about both.

<p align="center">
  <img src="images/ps4-keystone.jpg" alt="PS4 PKG Tools with a package, a keystone and one update" width="760">
</p>

**PS4 PKG Tools** in the sidebar fix them:

1. Pick the game package.
2. Give the keystone of the retail game, or leave the field empty to keep the one the package has. On a jailbroken console, open Apollo Save Tool, pick a save of the game, and either **Export Keystone** (then fetch `/data/apollo/<user id>/<title id>/keystone` by FTP and pick the file) or **Show Keystone Fingerprint** (then type the 64 hex digits).
3. If the package has the version problem, a **Version** line shows up. Checked, the job swaps app version and master version in its param.sfo, so the app version is the merged update's.
4. Check the updates of the game. The tool lists the ones next to the package; add others with **Add…**. Each update records the package it belongs to, and the job points it at the changed package so it still installs. An update whose saves would go to another folder than the game's gets the game's folder. An update converted from another region is marked, because its language can differ from the game's.
5. **Add to queue** and start the queue.

The packages are changed in place, nothing is rebuilt. Everything the job replaces is kept in the app folder under `keystone-undo/`, and **Undo last change** puts it back, one run at a time and newest first. A run that is stopped half-way can be undone too.

## PS5 PKG Tools

<p align="center">
  <img src="images/ps5-repair.jpg" alt="PS5 PKG Tools with a package that has the default keystone" width="760">
</p>

**PS5 PKG Tools** in the sidebar check a PS5 package without unpacking it. They run the validate checklist (package layout, param.json, PlayGo tables, images, license, executables) and compare the firmware the game needs with the firmware your console runs. They also look at the keystone, at update markers in param.json, for a stray param.sfo, at the checksums of the trophy archives, at the AMPR index of a game that ships the AMPR emulator, and, for an update package, at the game package next to it (the update has to be newer). Each finding says whether the rebuild fixes it. Add job shows the result for a PS5 package too.

The tools build a new package in the output folder and leave the original as it is. The rebuild already puts images, license and PlayGo tables right. On top of that you can:

- put in the keystone from the game's own dump (its folder, .ffpfsc or .pkg) or from a keystone file, instead of the default keystone a builder makes when the source has none,
- lower the firmware to the one your console runs,
- regenerate the PlayGo tables,
- make it a standalone game, which clears the update-check URL in param.json.

A trophy archive with a wrong checksum gets the right one, and a missing or stale AMPR index is written again. An update package is only checked, since the rebuild is for full games.

The view also has **Look inside** and **Unpack** for the package.

## Organize

Organize (in the sidebar) cleans up an existing library. Pick a folder and press Scan. You get a list of every game folder, image, package and archive in it with its current and new name. Apply only renames, so it's fast even on a large drive, and **Undo last organize** puts things back, one Apply at a time.

Each game ends up in one title folder named after the newest version it has. PS4 packages get their own layout with UPDATE and DLC entries. Archives keep their file names. If the app can't tell which game an archive belongs to, it leaves that folder alone and says so.

## Look inside

<p align="center">
  <img src="images/look-inside.jpg" alt="Look inside a .ffpfsc" width="760">
</p>

Look inside opens a `.ffpfs`, `.ffpfsc` or `.pkg` and shows the file tree. You can extract single files or folders without unpacking the whole thing. Only the blocks you need are read and decompressed, so even a 100 GB container opens quickly. Extracted files are identical to the originals. **Unpack all as a job** puts the whole image into a folder through the queue.

## Other bits

- **PlayGo/APR titles:** the app detects `playgo-chunk.dat`, adds the fakelib module and the `AMPRIDX3` index, and signs before indexing so the sizes are right.
- **HDR:** the HDR flag in `param.json` is kept in `.pkg` builds (`--fpkg-hdr-flag auto|on|off`). `python3 backend/cli.py --param-report <folder>` lists title ID, version, HDR flag, required system software and SDK version for a whole folder.
- **Fake-sign** uses a vendored, pure-Python `make_fself`. Files that are already signed are skipped, so running it twice is harmless.
- **Block size:** images are always packed with 64 KiB PFS blocks. Smaller blocks pass a local check but crash on the console.

## Running from source

You need Python 3.10 or newer. This is also the way to run the app on a macOS older than 26: the release builds need macOS 26, but a source run uses whatever your Python is built for. I don't test or support older systems, though.

```bash
python3 -m pip install customtkinter pillow tkinterdnd2 py7zr rarfile psutil cryptography lz4 backports.zstd
python3 -m pip install ./backend/unrar
./FETCH_AMPR_EMU.sh          # the runtimes for LZ4 and zstd packs
python3 PS5_UltraPack.py
```

The RAR module needs a C++ compiler (Xcode Command Line Tools on macOS). For `.pkg` features build the fPKG helper once with `./BUILD_PKG_TOOL.sh` (needs the [.NET SDK](https://dotnet.microsoft.com/download) 9+) and its OpenSSL with `./BUILD_OPENSSL.sh`. Without the bundled 7-Zip, the app uses an installed 7-Zip or falls back to a slower Python path for `.7z`. AES and Deflate64 ZIPs need 7-Zip in any case.

On Windows, `run.bat` installs the packages from `requirements-build.txt` and starts the app. Build the fPKG helper with `BUILD_PKG_TOOL.ps1`. `run.bat` doesn't build the RAR module, so RAR needs 7-Zip or WinRAR installed. Windows has a 260-character path limit unless long paths are enabled, so keep temp and output folders short (e.g. `D:\ps5`).

## Building the app

**macOS**, from the repo root in a virtual environment (the script refuses to run outside one). It builds the fPKG helper first, so it needs the .NET SDK 9+:

```bash
python3 -m venv .venv && source .venv/bin/activate
./BUILD_MACOS_APP.sh
```

This writes `dist/PS5 UltraPack.app` plus `dist/PS5-UltraPack-<version>-macos-arm64.zip` and its `.sha256`. On an Intel Mac the native parts follow the venv's Python and the zip ends in `-macos-x64.zip`. `FETCH_7ZIP.sh` downloads the pinned 7-Zip binaries for the bundle.

**Windows:** build the native parts on a Mac first with `WIN_PYTHON=<copy of the Windows Python folder> ./BUILD_WINDOWS_PARTS.sh` (needs the .NET SDK and `mingw-w64`). Then run `BUILD_WINDOWS_APP.ps1` on Windows. It writes `dist\windows\PS5 UltraPack\PS5 UltraPack.exe` and the release zip.

**Linux x64**, from the repo root. Use the distro Python, not a uv/pyenv standalone build: those have Tk compiled in with their own Xlib, which crashes against tkdnd's system Xlib on startup. The script checks for this.

```bash
sudo apt install python3-venv python3-dev python3-tk g++   # plus the .NET SDK 9+
/usr/bin/python3 -m venv .venv && source .venv/bin/activate
./BUILD_LINUX_APP.sh
```

This writes `dist/PS5 UltraPack/` plus `dist/PS5-UltraPack-<version>-linux-x64.tar.gz` and its `.sha256`. Unpack it anywhere and run `./PS5 UltraPack`; `./install.sh` adds it to the app menu (`--uninstall` removes it). Settings live in `~/.local/share/PS5_UltraPack`. Trash uses `gio trash` (or `kioclient`/`trash-cli`), notifications use `notify-send`.

## Credits

This isn't a fork, but it builds on a lot of other people's work. Thanks to:

- [Bizkut](https://github.com/bizkut/ps5-ffpfs-cli) for ps5-ffpfs-cli. `backend/cli.py` started out as its backend wrapper.
- [PSBrew](https://github.com/PSBrew/MkPFS) for MkPFS, which does the PFS images and compression (bundled, 1.1.0).
- [SvenGDK](https://github.com/SvenGDK/LibProsperoPKG) for LibProsperoPkg, used for building and reading `.pkg` files, and [drakmor](https://github.com/drakmor/LibProsperoPkg) for the fork (1.2.0) that LibUltraPkg, UltraPack's own fork in `backend/native/src/LibUltraPkg/`, is based on. My tool around it and its PlayGo writer are in `backend/native/src/ultrapkg-tool/`.
- [maxton](https://github.com/maxton/LibOrbisPkg) for LibOrbisPkg, which reads and edits PS4 packages here and on which parts of LibProsperoPkg are built.
- The ps5-payload-dev / flatz lineage for `make_fself` (BSD-3).
- RARLAB for [UnRAR](https://www.rarlab.com/), vendored as C++ source for the RAR module.
- The authors of ShadowMountPlus and MicroMount, which load the `.ffpfsc` containers.
- EchoStretch for kstuff-lite, and Drakmor and ArkSama for the fpkg launch fixes. Without them fPKG on 11.60 wouldn't launch at all.
- [BestPig](https://github.com/BestPig/BackPork) for the BackPork library patches.
- [drakmor](https://github.com/drakmor/ampr_emu) for ampr_emu and its LZ4 asset pack format and packer. My LZ4 writer follows that packer byte for byte. Thanks also to Nazky and the other Lazy_AMPR authors for showing what it can do.
- [quer3q](https://github.com/quer3q/ampr-emu-ng) for ampr-emu-ng, the runtime that reads the LZ4 and zstd packs on the console (bundled, GPL-3.0-or-later), and for the zstd pack format as ps5-dump-forge documents it. My zstd packer is written from those documents. I checked it against ps5-dump-forge's reader and writer, ampr-emu-ng's own index and mount code, Alembic's format checker and strongt1me's implementation. My LZ4 reader follows ps5-dump-forge's LZ4 reader and ampr-emu-ng's manifest checks.
- titoum-be, who got it running on Windows and sent the launcher and build script the Windows version is based on ([#1](https://github.com/knutwurst/ps5-ultrapack/issues/1)).

Python libraries: customtkinter, py7zr, rarfile, tkinterdnd2, Pillow, psutil, cryptography, backports.zstd, lz4.

## License

The details, including trademark notes, are in [`NOTICES.md`](NOTICES.md). Short version:

- My own code (the GUI, the Python wrappers, the .NET package tool around LibUltraPkg, tests and build scripts) is **GPL-3.0-or-later**, see [`LICENSE`](LICENSE). Additional terms under section 7 of the GPL apply, see [`NOTICE`](NOTICE): forks are welcome, but they have to keep my copyright notices and the attribution on the About page, and say that they are a modified version of PS5 UltraPack. Versions up to and including 2.4.1 were MIT and stay MIT.
- trongio's Linux build, RAM for temp and backport fix (#9, #10) came in under **MIT**, see `NOTICE`.
- MkPFS 1.1.0 is **GPL-3.0-or-later** ([`backend/mkpfs/LICENSE`](backend/mkpfs/LICENSE)).
- LibProsperoPkg is **GPL-3.0-or-later** ([`backend/native/LICENSE.LibProsperoPkg`](backend/native/LICENSE.LibProsperoPkg)), and so is LibUltraPkg, my fork of it in `backend/native/src/LibUltraPkg/`.
- The UnRAR sources are under the **UnRAR license**: free for extraction, but they may not be used to build a RAR-compatible compressor ([`backend/unrar/license.txt`](backend/unrar/license.txt)).
- ampr-emu-ng's runtime `libSceAmpr.sprx` for LZ4 and zstd packs is **GPL-3.0-or-later** (quer3q). It is fetched by `FETCH_AMPR_EMU.sh` with a pinned SHA-256, and its source archive is attached to every release.
- `make_fself.py` is **BSD-3-Clause**, attribution in the file header.
- Bizkut's ps5-ffpfs-cli has no license file. `backend/cli.py` started from it and has been mostly rewritten. I don't claim a license for what's left of the original code; the GPL covers my changes. See `NOTICES.md`.

The compiled app is distributed under **GPL-3.0-or-later**. For my own code, `NOTICE` grants an additional permission to combine it with UnRAR, whose license isn't GPL-compatible. Everything needed to rebuild them is in this repo, including the source of LibUltraPkg, the fork of LibProsperoPkg the app uses, with its provenance and every change (`backend/native/src/LibUltraPkg/README.md` and `CHANGES.md`).

Not affiliated with Sony Interactive Entertainment. "PlayStation" and "PS5" are their trademarks and are only used to name the console and formats this tool works with. The app processes files you provide. It doesn't decrypt or distribute any Sony content, firmware, keys or executables, and it's your responsibility to only use it with content you have the right to use (your own game dumps, homebrew you're allowed to redistribute).

---

### If you like what I do, you can buy me a coffee*:

<p align="center">
  <a href="https://ko-fi.com/knutwurst"><img src="https://img.shields.io/badge/%E2%98%95%20Buy%20me%20a%20coffee-on%20Ko--fi-00BFA5?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Support me on Ko-fi" height="56"></a>
</p>

<sub>*It doesn't have to be a big donation. A few cents show me who uses the tool and cares about where it goes next. That keeps me motivated, and I know I'm not coding for the bin ;)</sub>
