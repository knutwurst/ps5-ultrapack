# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""LZ4 asset packs for AMPR games (ampr_emu's pack format), read at runtime by ampr-emu-ng in fakelib/"""
from __future__ import annotations

import os
import shutil
import stat
import sys
import time
from pathlib import Path, PurePosixPath

_HERE = Path(__file__).resolve().parent
if str(_HERE) not in sys.path:
    sys.path.insert(0, str(_HERE))

import ampr_index  # noqa: E402
import lz4_format  # noqa: E402

AMPR_LIBRARY = "libSceAmpr"
RUNTIME_NAME = "libSceAmpr.sprx"
INDEX_NAME = "ampr_emu.index"
ASSETS_INDEX = "ampr_assets.index"
# ampr-emu-ng reads ampr_emu's LZ4 packs as well (its "lz4" mode); one runtime for LZ4 and zstd
RUNTIME_VERSION = "0.5.2"
MIN_GAIN_PERCENT = 5

# loose: anything opened before AMPR runs. last rule wins, fnmatch * crosses /
_LOOSE_DIRS = ("sce_sys", "sce_module", "fakelib", "system", "save", "mods")
_LOOSE_EXT = ("prx", "sprx", "elf", "self", "pak", "utoc", "ucas", "rpkg",
              "ini", "json", "xml", "txt", "cfg", "toml", "yaml", "yml",
              "srt", "vtt", "ass", "ssa", "smi",
              "uproject", "uplugin", "upluginmanifest",
              "png", "jpg", "jpeg", "dds", "bmp", "gif", "at9",
              "bik", "bk2", "mp4", "mpg", "mpeg", "m2v", "webm", "usm",
              "wem", "bnk", "ogg", "opus", "mp3", "wav", "fsb", "awb")


def _glob_literal(name: str) -> str:
    return "".join(f"[{c}]" if c in "[]*?" else c for c in name)


def _toml_list(items) -> str:
    import json
    return "[\n" + "".join(f"  {json.dumps(i)},\n" for i in items) + "]"


def default_profile(root: Path) -> str:
    """subfolder data packed, everything else loose"""
    top = sorted(_glob_literal(p.name) for p in Path(root).iterdir() if not p.is_dir())
    loose = list(top)
    for d in _LOOSE_DIRS:
        loose += [f"{d}/**", f"{d.upper()}/**"]
    loose += ["**/eboot.bin", "**/ampr_*"]
    for ext in _LOOSE_EXT:
        loose += [f"**/*.{ext}", f"**/*.{ext.upper()}"]
    return (
        "[pack]\n"
        'default_action = "loose"\n'
        'default_block_size = "64KiB"\n'
        'io_page_size = "64KiB"\n'
        'payload_alignment = "64KiB"\n'
        'chunk_alignment = "64B"\n'
        'compression_mode = "hc"\n'
        "compression_level = 12\n"
        "deduplicate = true\n"
        'deduplicate_scope = "lane"\n'
        "auto_loose_large_files = true\n\n"
        "[groups.assets]\n"
        "pack_count = 4\n"
        'assignment = "balanced"\n'
        'max_pack_size = "8GiB"\n\n'
        "[[rule]]\n"
        'action = "compress"\n'
        'include = ["*/**"]\n'
        'block_size = "64KiB"\n'
        'group = "assets"\n'
        'layout = "mixed"\n\n'
        "[[rule]]\n"
        'action = "loose"\n'
        f"include = {_toml_list(loose)}\n"
    )


class Lz4Error(RuntimeError):
    pass


def runtime_path() -> Path:
    """the bundled libSceAmpr.sprx that can read packs (ampr-emu-ng, shared with the zstd packs)"""
    candidates = [_HERE / "native" / "ampr-ng" / RUNTIME_NAME]
    frozen = getattr(sys, "_MEIPASS", None)
    if frozen:
        candidates += [Path(frozen) / "backend" / "native" / "ampr-ng" / RUNTIME_NAME]
    for p in candidates:
        if p.is_file():
            return p
    raise Lz4Error(f"the ampr-emu-ng runtime ({RUNTIME_NAME} {RUNTIME_VERSION}) is missing from the app; "
                   "in a source checkout run ./FETCH_AMPR_EMU.sh")


def uses_ampr(root: Path) -> bool | None:
    """None when eboot.bin can't be read (missing, encrypted)"""
    import backport
    eboot = Path(root) / "eboot.bin"
    try:
        data = eboot.read_bytes()
    except OSError:
        return None
    imports, _exports = backport.read_symbols(data)
    if not imports:
        return None
    return any(i.library.startswith(AMPR_LIBRARY) or i.module.startswith(AMPR_LIBRARY) for i in imports)


def _bar(pct: int, label: str, started: float, done: int = 0) -> str:
    width = 32
    pct = max(0, min(99, pct))
    fill = width * pct // 100
    line = f"[{'#' * fill}{'-' * (width - fill)}] {pct:3d}% {label}"
    elapsed = time.monotonic() - started
    if elapsed > 0.5 and done > 0 and pct > 0:
        rate = done / elapsed
        line += f" @ {rate / 1024 ** 2:.2f} MB/s"
        left = elapsed * (100 - pct) / pct
        line += f" ETA {int(left // 60)}m{int(left % 60):02d}s"
    return line


class _Progress:
    """pack progress as the bar lines the GUI parses; a pass is one half of the job when halves=2"""

    def __init__(self, log, label: str, half: int = 0, halves: int = 1):
        self.log, self.label, self.half, self.halves = log, label, half, halves
        self.started, self.last = time.monotonic(), 0.0

    def __call__(self, done: int, total: int, files_done: int | None = None, files_total: int | None = None) -> None:
        now = time.monotonic()
        if now - self.last < 0.5 and done < total:
            return
        self.last = now
        part = done / total if total else 1.0
        pct = int((self.half + part) * 100 / self.halves)
        label = f"{self.label} {done / 1024 ** 3:.1f}/{total / 1024 ** 3:.1f} GB"
        if files_total is not None:
            label += f" ({files_done}/{files_total} files)"
        self.log(_bar(pct, label, self.started, done))


# never removed by a pack job, whatever a profile says: the console or the runtime read them as files
_PROTECTED_DIRS = {"mods", "save", "sce_module", "sce_sys", "system"}
_PROTECTED_NAMES = {"ampr_assets.index", "ampr_assets.index.crc", "ampr_assets.index.runtime", "ampr_emu.index",
                    "eboot.bin", "nptitle.dat", "param.sfo"}
_PROTECTED_SUFFIXES = {".elf", ".prx", ".self", ".sprx"}


def _protected(rel: str) -> bool:
    parts = [p.lower() for p in PurePosixPath(rel).parts]
    name = parts[-1] if parts else ""
    return ((bool(parts) and parts[0] in _PROTECTED_DIRS) or name in _PROTECTED_NAMES
            or PurePosixPath(name).suffix in _PROTECTED_SUFFIXES
            or (name.startswith("ampr_assets-") and name.endswith(".pak")))


def _remove_packed(arc, root: Path) -> None:
    """the packed originals, once the packs were checked against them; emptied folders go too"""
    root = root.resolve()
    doomed = []
    for rec in arc.packed:
        p = lz4_format.safe_join(root, rec.rel)
        st = p.lstat()
        if stat.S_ISLNK(st.st_mode) or not stat.S_ISREG(st.st_mode):
            raise Lz4Error(f"{rec.rel} is not a regular file, so it is not removed")
        if root not in p.resolve().parents or st.st_size != rec.size:
            raise Lz4Error(f"{rec.rel} changed or leads out of the game folder")
        doomed.append(p)
    dirs = set()
    for p in doomed:
        p.unlink()
        d = p.parent
        while d != root and root in d.parents:
            dirs.add(d)
            d = d.parent
    for d in sorted(dirs, key=lambda d: len(d.parts), reverse=True):
        try:
            d.rmdir()
        except OSError:
            pass


def pack_game(root: Path, *, profile: Path | None = None, workers: int = 0, log=print) -> dict:
    """in place, deletes the packed originals: root must be a copy the app may change"""
    root = Path(root)
    if uses_ampr(root) is False:
        raise Lz4Error("this game does not load through AMPR (its eboot.bin does not import libSceAmpr), "
                       "so LZ4 asset packs cannot be used for it")
    for leftover in root.glob("ampr_assets*"):
        raise Lz4Error(f"the game already holds LZ4 packs ({leftover.name}); unpack it first")

    # runtime goes in first, the index has to list it too
    fakelib = root / "fakelib"
    fakelib.mkdir(exist_ok=True)
    old = fakelib / RUNTIME_NAME
    if old.exists():
        log(f"[INFO] Replacing the game's {RUNTIME_NAME} with ampr-emu-ng {RUNTIME_VERSION}, which reads LZ4 packs.")
    shutil.copyfile(runtime_path(), old)

    index = root / INDEX_NAME
    try:
        ampr_index.build(root, index, warn=lambda m: log(f"[WARN] AMPR index: {m}"))
    except ampr_index.AmprIndexError as e:
        raise Lz4Error(f"could not build ampr_emu.index for the game: {e}") from e

    work = root.parent / f".{root.name}.lz4-work"
    shutil.rmtree(work, ignore_errors=True)
    work.mkdir(parents=True)
    try:
        try:
            config = (lz4_format.load_profile(Path(profile)) if profile is not None
                      else lz4_format.load_profile(text=default_profile(root), base_dir=root))
        except (lz4_format.Lz4FormatError, OSError) as e:
            raise Lz4Error(f"the LZ4 profile can't be used: {e}") from e
        threads = max(1, min(256, workers or (os.cpu_count() or 4)))
        out = work / "packs"
        log(f"[INFO] LZ4: packing with {'profile ' + str(profile) if profile else 'the default profile'}, "
            f"LZ4 HC level {config.compression_level}, "
            f"{threads} worker(s).")
        try:
            stats, warnings = lz4_format.pack(root, index, out, config, workers=threads,
                                              progress=_Progress(log, "LZ4 pack", 0, 2))
        except (lz4_format.Lz4FormatError, ampr_index.AmprIndexError, OSError) as e:
            raise Lz4Error(f"LZ4 packing failed: {e}") from e
        for w in warnings:
            log(f"[WARN] LZ4: {w}")
        if not stats.logical_bytes:
            raise Lz4Error("the profile put no file of this game into a pack; nothing to gain")
        gain = stats.logical_bytes - stats.stored_bytes
        if gain * 100 < stats.logical_bytes * MIN_GAIN_PERCENT:
            raise Lz4Error(f"the packs would save only {gain / 1024 ** 2:.1f} MB of "
                           f"{stats.logical_bytes / 1024 ** 2:.1f} MB packed data; not worth it, "
                           "so the game stays as it is")

        log("[INFO] LZ4: checking every block and every packed file against the original…")
        try:
            with lz4_format.Archive(out / config.index_name) as arc:
                bad = [r.rel for r in arc.packed if _protected(r.rel)]
                if bad:
                    raise Lz4Error(f"the profile packs {bad[0]}, which the console or the runtime must find "
                                   "as a plain file")
                arc.verify()
                arc.compare_with(root, progress=_Progress(log, "LZ4 check", 1, 2))
                _remove_packed(arc, root)
        except (lz4_format.Lz4FormatError, OSError) as e:
            raise Lz4Error(f"the new LZ4 packs failed their check: {e}") from e

        for p in sorted(out.iterdir()):
            dest = root / p.name
            if dest.exists():
                raise Lz4Error(f"the game already has a file named {p.name}")
            shutil.move(str(p), str(dest))
    finally:
        shutil.rmtree(work, ignore_errors=True)

    saved = stats.logical_bytes - stats.stored_bytes
    log(f"[OK] LZ4: {stats.logical_bytes / 1024 ** 3:.2f} GB of game data packed into "
        f"{stats.stored_bytes / 1024 ** 3:.2f} GB ({saved / 1024 ** 3:.2f} GB smaller).")
    return {"logical_bytes": stats.logical_bytes, "stored_bytes": stats.stored_bytes}


def is_packed(root: Path) -> bool:
    return (Path(root) / ASSETS_INDEX).is_file()


def unpack_game(root: Path, *, log=print) -> dict:
    """in place, root must be a copy the app may change. runtime stays, it reads loose files too"""
    root = Path(root)
    index = root / ASSETS_INDEX
    if not index.is_file():
        raise Lz4Error(f"this game holds no LZ4 asset packs (no {ASSETS_INDEX})")
    try:
        with lz4_format.Archive(index) as arc:
            checked = arc.crcs is not None
            if checked:
                log("[INFO] LZ4: checking every block of the packs before unpacking…")
                try:
                    arc.verify(progress=_Progress(log, "LZ4 check", 0, 2))
                except lz4_format.Lz4FormatError as e:
                    raise Lz4Error(f"the LZ4 packs are damaged: {e}") from e
            else:
                log(f"[WARN] LZ4: {ASSETS_INDEX}.crc is missing, so the packs are not checked first; "
                    "every block is still decoded with its size checked.")
            volumes = arc.volume_names
            got = arc.extract_to(root, progress=_Progress(log, "LZ4 unpack", int(checked), 1 + int(checked)))
    except (lz4_format.Lz4FormatError, OSError) as e:
        raise Lz4Error(f"LZ4 unpacking failed: {e}") from e
    for name in volumes:
        vol = (index.parent / name).resolve()
        if vol.is_file() and root.resolve() in vol.parents:
            vol.unlink()
    for p in list(root.iterdir()):
        if p.is_file() and p.name.startswith(ASSETS_INDEX):
            p.unlink()
    try:
        ampr_index.build(root, root / INDEX_NAME, warn=lambda m: log(f"[WARN] AMPR index: {m}"))
    except ampr_index.AmprIndexError as e:
        raise Lz4Error(f"could not rebuild ampr_emu.index for the unpacked game: {e}") from e
    log(f"[OK] LZ4: unpacked {got['files']} file(s), {got['bytes'] / 1024 ** 3:.2f} GB, back to plain files.")
    return got
