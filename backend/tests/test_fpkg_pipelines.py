# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
from __future__ import annotations

import argparse
import zipfile
import binascii
import hashlib
import json
import os
import platform
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request
import zlib
from dataclasses import dataclass, field
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parent.parent
BACKEND = REPO / "backend"
CLI = BACKEND / "cli.py"
# FFPFSC_PKG_TOOL points the harness, and fpkg.py, at a candidate build
TOOL = (Path(os.environ["FFPFSC_PKG_TOOL"]) if os.environ.get("FFPFSC_PKG_TOOL")
        else BACKEND / "native" / ("ultrapkg-tool.exe" if os.name == "nt" else "ultrapkg-tool"))
MAGICK = ("Magick.Native-Q8-x64.dll" if os.name == "nt"
          else f"Magick.Native-Q8-{'arm64' if platform.machine() == 'arm64' else 'x64'}.dll.dylib"
          if sys.platform == "darwin" else "Magick.Native-Q8-x64.dll.so")

# Backend cli.py wants to import fpkg / mkpfs as if run from backend/
sys.path.insert(0, str(BACKEND))

# HomebrewTest sample from SvenGDK/LibProsperoPKG at c28be59, about 1 MB
HBT_URLS = {
    "README.md":           "https://raw.githubusercontent.com/SvenGDK/LibProsperoPKG/c28be59/src/HomebrewTest/README.md",
    "eboot.bin":           "https://raw.githubusercontent.com/SvenGDK/LibProsperoPKG/c28be59/src/HomebrewTest/eboot.bin",
    "sce_sys/param.json":  "https://raw.githubusercontent.com/SvenGDK/LibProsperoPKG/c28be59/src/HomebrewTest/sce_sys/param.json",
    "sce_sys/icon0.png":   "https://raw.githubusercontent.com/SvenGDK/LibProsperoPKG/c28be59/src/HomebrewTest/sce_sys/icon0.png",
}


@dataclass
class TestResult:
    name: str
    ok: bool
    reason: str = ""
    details: list[str] = field(default_factory=list)


class Runner:
    def __init__(self, work: Path, keep: bool):
        self.work = work.resolve()        # child processes run in other folders
        self.keep = keep
        self.work.mkdir(parents=True, exist_ok=True)
        self.results: list[TestResult] = []

    def check(self, name: str, cond: bool, ok_msg: str = "", fail_msg: str = "") -> bool:
        if cond:
            self.results.append(TestResult(name, True, ok_msg))
        else:
            self.results.append(TestResult(name, False, fail_msg))
        return cond

    def run(self, name: str, fn) -> None:
        print(f"\n─── {name} ───")
        try:
            fn(self)
        except Exception as e:
            self.results.append(TestResult(name, False, f"exception: {e}"))
            print(f"  ✗ {name}: exception {e}")

    def run_cli(self, args: list[str], label: str = "", env: dict | None = None) -> tuple[int, str]:
        argv = [sys.executable, "-u", str(CLI), *args]
        try:
            proc = subprocess.run(argv, capture_output=True, text=True, timeout=300,
                                  env={**os.environ, **env} if env else None)
        except subprocess.TimeoutExpired:
            return -1, "timeout"
        out = (proc.stdout or "") + (proc.stderr or "")
        return proc.returncode, out

    def run_tool(self, args: list[str]) -> tuple[int, str]:
        argv = [str(TOOL), *args]
        try:
            proc = subprocess.run(argv, capture_output=True, text=True, timeout=300)
        except subprocess.TimeoutExpired:
            return -1, "timeout"
        return proc.returncode, (proc.stdout or "") + (proc.stderr or "")

    def summary(self) -> int:
        fails = [r for r in self.results if not r.ok]
        print("\n" + "═" * 72)
        for r in self.results:
            tag = "PASS" if r.ok else "FAIL"
            colour = "\033[32m" if r.ok else "\033[31m"
            reset = "\033[0m"
            print(f"  {colour}[{tag}]{reset}  {r.name:<50s} {r.reason}")
        print("═" * 72)
        print(f"  {len(self.results) - len(fails)} passed, {len(fails)} failed")
        return 0 if not fails else 1


def fetch_hbt(dst: Path) -> Path:
    dst.mkdir(parents=True, exist_ok=True)
    for rel, url in HBT_URLS.items():
        out = dst / rel
        out.parent.mkdir(parents=True, exist_ok=True)
        if out.exists() and out.stat().st_size > 0:
            continue
        with urllib.request.urlopen(url, timeout=30) as f, open(out, "wb") as g:
            g.write(f.read())
    return dst


def make_png_1x1_rgb() -> bytes:
    """must really decode: a PNG the DDS step chokes on drops the build back to the raw source"""
    def chunk(tag: bytes, data: bytes) -> bytes:
        return (struct.pack(">I", len(data)) + tag + data
                + struct.pack(">I", binascii.crc32(tag + data) & 0xFFFFFFFF))
    ihdr = struct.pack(">IIBBBBB", 1, 1, 8, 2, 0, 0, 0)     # 1x1, 8 bits/channel, colour type 2 = RGB
    idat = zlib.compress(b"\x00" + b"\xff\xff\xff")          # filter byte 0 + one white pixel
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def make_synth_folder(dst: Path, *,
                     with_icon: bool = True,
                     with_param: bool = True,
                     with_eboot: bool = True,
                     data_files: list[tuple[str, bytes]] | None = None) -> Path:
    dst.mkdir(parents=True, exist_ok=True)
    if with_param:
        (dst / "sce_sys").mkdir(exist_ok=True)
        (dst / "sce_sys" / "param.json").write_text(json.dumps({
            "contentId": "UP9000-PPSA99099_00-PROSPERO00000000",
            "titleId":   "PPSA99099",
            "titleName": "Synth Test",
            "masterVersion": "01.00",
            "contentVersion": "01.000.000",
            "applicationDrmType": "free",
        }))
    if with_icon:
        (dst / "sce_sys").mkdir(exist_ok=True)
        (dst / "sce_sys" / "icon0.png").write_bytes(make_png_1x1_rgb())
    if with_eboot:
        (dst / "eboot.bin").write_bytes(b"\x7FELF" + b"\x00" * 60)
    for rel, blob in (data_files or []):
        p = dst / rel; p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(blob)
    return dst


def sha(p: Path) -> str:
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def test_environment(r: Runner):
    r.check("tool.present", TOOL.exists(), f"{TOOL}", f"missing: {TOOL} (build it: ./BUILD_PKG_TOOL.sh)")
    magick = TOOL.parent / MAGICK
    r.check("tool.magick-native", magick.is_file(), f"{magick.name} next to the tool",
            f"missing: {magick} - icon conversion would fail (build it: ./BUILD_PKG_TOOL.sh)")
    if TOOL.exists():
        rc, out = r.run_tool(["version"])
        r.check("tool.runs", rc == 0, out.strip().splitlines()[0] if out else "", out)


def test_chain1_folder_pkg_folder(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    out_pkg = r.work / "c1_pkg"; out_ext = r.work / "c1_ext"
    for d in (out_pkg, out_ext):
        if d.exists(): shutil.rmtree(d)
        d.mkdir(parents=True)

    rc, log = r.run_cli([str(hbt), str(out_pkg),
                         "--fpkg-build", str(hbt),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099",
                         "--fpkg-title", "HomebrewTest",
                         "--fpkg-inner", "none",
                         "--fpkg-kraken-backend", "builtin"])
    r.check("chain1.build.rc", rc == 0, f"exit {rc}", log[-400:])
    pkgs = list(out_pkg.glob("*.pkg"))
    r.check("chain1.build.output", len(pkgs) == 1 and pkgs[0].stat().st_size > 10_000,
            f"{pkgs[0].name} {pkgs[0].stat().st_size:,} B" if pkgs else "",
            "no .pkg produced" if not pkgs else "empty .pkg")
    if not pkgs: return
    pkg = pkgs[0]

    rc, log = r.run_tool(["validate", str(pkg)])
    r.check("chain1.validate", rc == 0, "17/17 checks pass" if "0 failed" in log else "",
            log[-400:])
    r.check("chain1.validate.digests", re.search(r"\[ok\s*\]\s+cnt\.digests", log) is not None,
            "the header's digests match its entries", log[-400:])
    # a changed byte in a CNT entry (param.json sits last in the package) fails the digest check
    bent = out_pkg / "bent.pkg.bin"
    buf = bytearray(pkg.read_bytes())
    at, blog = buf.rfind(b'"titleId"'), ""
    if at > 0:
        buf[at + 1] ^= 0x20
        bent.write_bytes(bytes(buf))
        _, blog = r.run_tool(["validate", str(bent)])
        bent.unlink()
    r.check("chain1.validate.changed-entry", at > 0 and re.search(r"\[FAIL\]\s+cnt\.digests", blog) is not None,
            "a changed entry fails cnt.digests", (blog if at > 0 else "no param.json in the package")[-400:])

    # thorough check: every image block against imagedigs.dat, a foreign header signature or not
    def blocks(path):
        rc_, out = r.run_tool(["verify-blocks", str(path)])
        try:
            return rc_, json.loads(out[out.index("{"):]), out
        except ValueError:
            return rc_, {}, out
    rc, doc, blog = blocks(pkg)
    r.check("chain1.blocks.clean", rc == 0 and doc.get("bad") == 0 and doc.get("verified", 0) > 0,
            f"{doc.get('verified')} blocks match", blog[-400:])
    # one changed byte inside eboot.bin's data: exactly that block fails, the header stays valid
    probe = (hbt / "eboot.bin").read_bytes()[:64]
    buf = bytearray(pkg.read_bytes())
    at = buf.find(probe)
    doc = {}
    if at > 0:
        buf[at + 10] ^= 0xFF
        bent.write_bytes(bytes(buf))
        rc, doc, blog = blocks(bent)
        bent.unlink()
    r.check("chain1.blocks.damaged", at > 0 and doc.get("bad") == 1 and len(doc.get("ranges") or []) == 1,
            f"one damaged block found, range {doc.get('ranges')}",
            (f"{doc} " + blog if at > 0 else "eboot.bin not found in the package")[-400:])

    rc, log = r.run_cli(["placeholder", str(out_ext), "--fpkg-extract", str(pkg)])
    r.check("chain1.extract.rc", rc == 0, f"exit {rc}", log[-400:])
    got = {p.relative_to(out_ext).as_posix(): sha(p) for p in out_ext.rglob("*") if p.is_file()}

    src = {p.relative_to(hbt).as_posix(): sha(p) for p in hbt.rglob("*") if p.is_file()}
    missing = [k for k in src if k not in got]
    r.check("chain1.roundtrip.no-missing", not missing,
            "all source files present in extract",
            f"missing: {missing}")

    # icon0 must be 8-bit RGB; the upstream sample is RGBA, so the builder flattens it
    icon = "sce_sys/icon0.png"
    src_icon_ok = png_colour(hbt / icon) == 2
    got_icon = png_colour(out_ext / icon) if (out_ext / icon).is_file() else None
    r.check("chain1.icon0.rgb", got_icon == 2,
            "icon0.png is 8-bit RGB" + ("" if src_icon_ok else " (source RGBA, flattened)"),
            f"icon0.png colour type {got_icon}")
    allowed = ("eboot.bin", "param.json") + (() if src_icon_ok else (icon,))
    identical = [k for k in src if k in got and src[k] == got[k]]
    r.check("chain1.roundtrip.preserved-data",
            all(k in identical for k in src if not k.endswith(allowed)),
            "README/other files byte-identical",
            f"unexpected diffs: {[k for k in src if k not in identical and not k.endswith(allowed)]}")

    if "eboot.bin" in src:
        r.check("chain1.eboot.transformed",
                got.get("eboot.bin") != src["eboot.bin"],
                "eboot.bin fake-signed (magic transformed)",
                "eboot.bin came through unchanged - fake-sign step missed")


def png_colour(p: Path) -> int | None:
    """2 RGB, 6 RGBA; None unless an 8-bit PNG"""
    h = p.read_bytes()[:26]
    if len(h) == 26 and h[:8] == b"\x89PNG\r\n\x1a\n" and h[12:16] == b"IHDR" and h[24] == 8:
        return h[25]
    return None


def test_chain2_folder_ffpfsc_folder_pkg(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    ff = r.work / "c2_ffpfsc"; up = r.work / "c2_unpack"; pkgd = r.work / "c2_pkg"
    for d in (ff, up, pkgd):
        if d.exists(): shutil.rmtree(d)
        d.mkdir(parents=True)
    rc, log = r.run_cli([str(hbt), str(ff), "--pack", "--overwrite"])
    r.check("chain2.pack.rc", rc == 0, "mkpfs pack ok", log[-400:])
    ffs = list(ff.glob("*.ffpfsc"))
    if not r.check("chain2.pack.output", ffs, f"{ffs[0].name}" if ffs else "", "no .ffpfsc"):
        return
    ffpath = ffs[0]

    rc, log = r.run_cli([str(ffpath), str(up), "--unpack", "--overwrite"])
    r.check("chain2.unpack.rc", rc == 0, "mkpfs unpack ok", log[-400:])
    # mkpfs unpacks into a subdir
    candidates = [p for p in up.rglob("sce_sys") if p.is_dir()]
    if not r.check("chain2.unpack.app0", candidates, "sce_sys/ present", "no sce_sys/ found"):
        return
    app0 = candidates[0].parent

    rc, log = r.run_cli([str(app0), str(pkgd),
                         "--fpkg-build", str(app0),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099",
                         "--fpkg-title", "HomebrewTest",
                         "--fpkg-inner", "none",
                         "--fpkg-kraken-backend", "builtin"])
    r.check("chain2.fpkg.build.rc", rc == 0, "fpkg-build ok", log[-400:])
    pkgs = list(pkgd.glob("*.pkg"))
    if not r.check("chain2.fpkg.output", pkgs, f"{pkgs[0].name}" if pkgs else "", "no .pkg"):
        return
    rc, log = r.run_tool(["validate", str(pkgs[0])])
    r.check("chain2.fpkg.validate", rc == 0, "validate ok",
            "\n".join(x for x in log.splitlines() if "[FAIL]" in x))


def test_chain3_pkg_folder_ffpfsc(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    seed_pkg = r.work / "c3_seed"; ext = r.work / "c3_ext"; ff = r.work / "c3_ffpfsc"
    for d in (seed_pkg, ext, ff):
        if d.exists(): shutil.rmtree(d)
        d.mkdir(parents=True)

    # no .pkg in the repo, so build a seed first
    rc, log = r.run_cli([str(hbt), str(seed_pkg),
                         "--fpkg-build", str(hbt),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099",
                         "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    r.check("chain3.seed.pkg", rc == 0, "seed .pkg built", log[-400:])
    pkgs = list(seed_pkg.glob("*.pkg"))
    if not pkgs: return

    rc, log = r.run_cli(["placeholder", str(ext), "--fpkg-extract", str(pkgs[0])])
    r.check("chain3.extract.rc", rc == 0, "extract ok", log[-400:])
    # mkpfs pack requires sce_sys/param.json
    r.check("chain3.extract.param",
            (ext / "sce_sys" / "param.json").is_file(),
            "sce_sys/param.json present (CNT merged in)",
            "MISSING: mkpfs would refuse")
    r.check("chain3.extract.icon0",
            (ext / "sce_sys" / "icon0.png").is_file(),
            "sce_sys/icon0.png present",
            "MISSING")

    rc, log = r.run_cli([str(ext), str(ff), "--pack", "--overwrite"])
    r.check("chain3.repack.rc", rc == 0,
            "mkpfs accepted the fPKG-extracted folder",
            log[-400:])


def test_negative_missing_param_json(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    src = make_synth_folder(r.work / "neg_no_param", with_param=False, with_eboot=False)
    shutil.copy2(hbt / "eboot.bin", src / "eboot.bin")
    out = r.work / "neg_no_param_out"; out.mkdir(exist_ok=True)
    rc, log = r.run_cli([str(src), str(out),
                         "--fpkg-build", str(src),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099",
                         "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    r.check("negative.missing-param.exit",
            rc == 0 and pkg is not None,
            f"rc=0, {pkg.name if pkg else ''} built from a generated param.json",
            f"rc={rc}, pkg={pkg}; last log: " + log[-300:])
    r.check("negative.missing-param.generated",
            "param.json not found - generating a minimal one" in log,
            "tool reported the generated param.json",
            "no 'generating a minimal one' line: " + log[-300:])
    r.check("negative.missing-param.validate",
            "[FAIL]" not in log and re.search(r"summary: \d+ passed, \d+ warned, 0 failed", log) is not None,
            "auto-validate green on the generated identity",
            "auto-validate not green: " + "\n".join(x for x in log.splitlines() if "[FAIL]" in x or "summary:" in x))


def test_negative_missing_eboot(r: Runner):
    src = make_synth_folder(r.work / "neg_no_eboot", with_eboot=False)
    out = r.work / "neg_no_eboot_out"; out.mkdir(exist_ok=True)
    rc, log = r.run_cli([str(src), str(out),
                         "--fpkg-build", str(src),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099",
                         "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    r.check("negative.missing-eboot.refused",
            rc != 0 and pkg is None and "no eboot.bin" in log and "[SUCCESS]" not in log,
            "refused before anything was built", f"rc={rc}, pkg={pkg}; last log: " + log[-300:])


def test_upgradable_gets_license(r: Runner):
    # the library licenses only standard apps; an upgradable one went out without a license (padlock)
    # a demo is the same case: built as standard with a license
    for mode, want, kind in (("", "standard", "upgradable"), ("keep", "upgradable", "upgradable"),
                             ("", "standard", "demo")):
        tag = (mode or "default") + ("" if kind == "upgradable" else f"-{kind}")
        src = r.work / f"upg_{tag}"
        shutil.copytree(fetch_hbt(r.work / "hbt"), src)
        pj = src / "sce_sys" / "param.json"
        pj.write_text(json.dumps({**json.loads(pj.read_text()), "applicationDrmType": kind}))
        out = r.work / f"upg_{tag}_out"; out.mkdir(exist_ok=True)
        rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src),
                             "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                             "--title-id", "PPSA99099",
                             "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"],
                            env={"ULTRAPACK_UPGRADABLE_DRM": mode} if mode else None)
        lic = [x for x in log.splitlines() if "license.license." in x]
        drm = re.search(r"param\.applicationDrmType\s+(\w+)", log)
        r.check(f"upgradable.{tag}.license",
                rc == 0 and len(lic) == 2 and all("[ok" in x for x in lic),
                "license.dat and license.info in the package",
                f"rc={rc}; " + ("\n".join(lic) or log[-300:]))
        r.check(f"upgradable.{tag}.drm", drm is not None and drm.group(1) == want,
                f"applicationDrmType {want}", f"got {drm.group(1) if drm else None}")
        for d in (src, out):
            shutil.rmtree(d, ignore_errors=True)


def test_short_tail_segment(r: Runner):
    # dump tools often leave out a module's trailing version/comment block; the signer drops it and the
    # console never loads it, so that builds with a warning. A cut code or data segment still fails
    for tag, idx, fatal in (("version-block", 11, False), ("load-segment", 9, True)):
        src = r.work / f"tail_{tag}"; shutil.rmtree(src, ignore_errors=True)
        shutil.copytree(fetch_hbt(r.work / "hbt"), src)
        (src / "sce_module").mkdir()
        b = bytearray((src / "eboot.bin").read_bytes())
        ph = struct.unpack_from("<Q", b, 0x20)[0] + idx * 56
        struct.pack_into("<Q", b, ph + 0x08, len(b) - 10)          # starts 10 bytes before the end
        (src / "sce_module" / "libtail.prx").write_bytes(bytes(b))
        out = r.work / f"tail_{tag}_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
        rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src),
                             "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
                             "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
        if fatal:
            r.check(f"tail.{tag}", rc != 0 and "libtail.prx is cut short" in log and "(LOAD)" in log,
                    "a cut code segment stops the build", f"rc={rc}; {log[-300:]}")
        else:
            r.check(f"tail.{tag}", rc == 0 and "libtail.prx ends before its segment 11 (SCE_VERSION)" in log,
                    "built, with a warning naming the block", f"rc={rc}; {log[-300:]}")
        for d in (src, out):
            shutil.rmtree(d, ignore_errors=True)


def test_dump_leftovers_left_out(r: Runner):
    # a dump tool's decrypted/ never goes into a .ffpfsc unless Settings keep it; a .pkg never holds it
    for keep in (False, True):
        tag = "kept" if keep else "dropped"
        src = r.work / f"lo_{tag}"; shutil.rmtree(src, ignore_errors=True)
        shutil.copytree(fetch_hbt(r.work / "hbt"), src)
        (src / "decrypted" / "sce_module").mkdir(parents=True)
        (src / "decrypted" / "sce_module" / "libA.prx").write_bytes(b"x" * 5000)
        out = r.work / f"lo_{tag}_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
        rc, log = r.run_cli([str(src), str(out), "--pack", "--overwrite"],
                            env={"ULTRAPACK_KEEP_DUMP_LEFTOVERS": "1"} if keep else None)
        img = next(out.glob("*.ffpfsc"), None)
        rc2, listing = r.run_tool(["list-inner", str(img)]) if img else (1, "")
        names = []
        if img is not None:
            sys.path.insert(0, str(BACKEND))
            import cli as _cli
            names = [e.get("path", "") for e in _cli.list_pfs_image(img).get("entries", [])]
        has = any(str(n).strip("/").lower().startswith("decrypted") for n in names)
        r.check(f"leftovers.{tag}", rc == 0 and img is not None and has == keep
                and (keep or "Left out decrypted/" in log),
                "kept on request" if keep else "left out, and the log says so", f"rc={rc} has={has} {log[-300:]}")
        for d in (src, out):
            shutil.rmtree(d, ignore_errors=True)


def test_ampr_index_without_leftovers(r: Runner):
    # the package library drops decrypted/; ampr_emu.index listed it anyway and the library check
    # called such packages broken (63 files in one real game)
    src = r.work / "ampr_lo"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    pj = src / "sce_sys" / "param.json"
    pj.write_text(json.dumps({**json.loads(pj.read_text()), "applicationDrmType": "standard"}))
    (src / "fakelib").mkdir(); shutil.copyfile(src / "eboot.bin", src / "fakelib" / "libSceAmpr.sprx")
    (src / "ampr_emu.index").write_bytes(b"old")
    (src / "decrypted").mkdir(); shutil.copyfile(src / "eboot.bin", src / "decrypted" / "eboot.bin")
    out = r.work / "ampr_lo_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
    rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099", "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    ampr = _pr.examine(pkg).get("ampr") if pkg else None
    r.check("ampr.no-decrypted-in-index", rc == 0 and ampr is not None and ampr.get("emu") and ampr.get("bad") == [],
            "the index lists only what the package holds", f"rc={rc} ampr={ampr} {log[-300:]}")
    for d in (src, out):
        shutil.rmtree(d, ignore_errors=True)


def test_ampr_index_matches_the_package(r: Runner):
    # the index listed the root entitlement files the library drops, and gave a loose ELF in fakelib/
    # with another extension its unsigned size although the library packs it signed
    src = r.work / "ampr_gap"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    pj = src / "sce_sys" / "param.json"
    pj.write_text(json.dumps({**json.loads(pj.read_text()), "applicationDrmType": "standard"}))
    (src / "fakelib").mkdir(); shutil.copyfile(src / "eboot.bin", src / "fakelib" / "libSceAmpr.sprx")
    shutil.copyfile(src / "eboot.bin", src / "fakelib" / "libOther.so")
    (src / "entitlements.txt").write_text("x"); (src / "entitlement_key.dat").write_bytes(b"k" * 16)
    out = r.work / "ampr_gap_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
    rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099", "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    ampr = _pr.examine(pkg).get("ampr") if pkg else None
    r.check("ampr.index-matches-package", rc == 0 and ampr is not None and ampr.get("bad") == [],
            "every indexed file is in the package with its size", f"rc={rc} bad={ampr and ampr.get('bad')} {log[-300:]}")
    for d in (src, out):
        shutil.rmtree(d, ignore_errors=True)


def test_ampr_index_kept_for_lz4_packs(r: Runner):
    # a source already packed with LZ4 asset packs: the index lists the packed files, which are no
    # loose files any more; rebuilding it from the folder dropped them, so the game lost its data
    sys.path.insert(0, str(BACKEND))
    import lz4_packs, ps5_repair as _pr
    src = r.work / "ampr_lz4"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    pj = src / "sce_sys" / "param.json"
    pj.write_text(json.dumps({**json.loads(pj.read_text()), "applicationDrmType": "standard"}))
    (src / "data").mkdir()
    for i in range(4):
        (src / "data" / f"asset{i}.bin").write_bytes((b"texture block %d " % i) * 200_000)
    _uses = lz4_packs.uses_ampr
    lz4_packs.uses_ampr = lambda _root: None      # the homebrew eboot imports no AMPR; the packs are what matters
    try:
        lz4_packs.pack_game(src, log=lambda *_a: None)
    finally:
        lz4_packs.uses_ampr = _uses
    want = _pr.ampr_index_rows((src / "ampr_emu.index").read_bytes())
    out = r.work / "ampr_lz4_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
    rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099", "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    got = {}
    if pkg:
        x = r.work / "ampr_lz4_x"; shutil.rmtree(x, ignore_errors=True)
        mf = r.work / "ampr_lz4.txt"; mf.write_text("ampr_emu.index\n")
        r.run_tool(["extract-inner", str(pkg), str(x), "--members", str(mf)])
        got = _pr.ampr_index_rows((x / "ampr_emu.index").read_bytes())
        shutil.rmtree(x, ignore_errors=True)
    packed = [k for k in want if "/data/" in k]
    r.check("ampr.lz4-index-kept", rc == 0 and packed and all(k in got for k in packed),
            f"the {len(packed)} packed files stay in the index", f"rc={rc} lost {[k for k in packed if k not in got][:4]} {log[-300:]}")
    for d in (src, out):
        shutil.rmtree(d, ignore_errors=True)


def test_ampr_index_after_self_normalising(r: Runner):
    # a SELF from a dump whose version trailer starts a few bytes before the header says: the package
    # library moves it while packing and the file grows (4-12 bytes in real games); the index must say so
    base = r.work / "ampr_self_base"; shutil.rmtree(base, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), base)
    out0 = r.work / "ampr_self_o0"; shutil.rmtree(out0, ignore_errors=True); out0.mkdir()
    r.run_cli([str(base), str(out0), "--fpkg-build", str(base), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
               "--title-id", "PPSA99099", "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    x = r.work / "ampr_self_x"; shutil.rmtree(x, ignore_errors=True)
    pkg0 = next(out0.glob("*.pkg"), None)
    if not r.check("ampr.self-fixture", pkg0 is not None, "a signed eboot to start from", ""):
        return
    r.run_tool(["extract-inner", str(pkg0), str(x)])
    self_ = bytearray((x / "eboot.bin").read_bytes())
    struct.pack_into("<Q", self_, 16, struct.unpack_from("<Q", self_, 16)[0] + 4)     # trailer 4 bytes off
    src = r.work / "ampr_self_src"; shutil.rmtree(src, ignore_errors=True); shutil.copytree(base, src)
    pj = src / "sce_sys" / "param.json"
    pj.write_text(json.dumps({**json.loads(pj.read_text()), "applicationDrmType": "standard"}))
    (src / "fakelib").mkdir(); (src / "sce_module").mkdir()
    for rel in ("eboot.bin", "fakelib/libSceAmpr.sprx", "sce_module/libA.prx"):
        (src / rel).write_bytes(bytes(self_))
    (src / "ampr_emu.index").write_bytes(b"old")
    out = r.work / "ampr_self_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
    rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099", "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    ampr = _pr.examine(pkg).get("ampr") if pkg else None
    r.check("ampr.self-normalised-sizes", rc == 0 and ampr is not None and ampr.get("emu") and ampr.get("bad") == [],
            "the index holds the size the package does", f"rc={rc} ampr={ampr} {log[-300:]}")
    # the same game as an .ffpfsc that still holds a dump's decrypted/, built straight from the image
    (src / "decrypted").mkdir(); (src / "decrypted" / "eboot.bin").write_bytes(bytes(self_))
    ff = r.work / "ampr_self_ff"; shutil.rmtree(ff, ignore_errors=True); ff.mkdir()
    os.environ["ULTRAPACK_KEEP_DUMP_LEFTOVERS"] = "1"
    try:
        r.run_cli([str(src), str(ff), "--pack", "--overwrite"])
    finally:
        os.environ.pop("ULTRAPACK_KEEP_DUMP_LEFTOVERS", None)
    img = next(ff.glob("*.ffpfsc"), None)
    out2 = r.work / "ampr_self_out2"; shutil.rmtree(out2, ignore_errors=True); out2.mkdir()
    rc2, log2 = r.run_cli([str(img), str(out2), "--to", "pkg", "--fpkg-inner", "none", "--fpkg-kraken-backend",
                           "builtin", "--overwrite"]) if img else (1, "no image")
    pkg2 = next(out2.glob("*.pkg"), None)
    ampr2 = _pr.examine(pkg2).get("ampr") if pkg2 else None
    r.check("ampr.self-normalised-from-image", rc2 == 0 and ampr2 is not None and ampr2.get("bad") == [],
            "from an .ffpfsc too, decrypted/ left out of the index", f"rc={rc2} ampr={ampr2} {log2[-300:]}")
    for d in (ff, out2):
        shutil.rmtree(d, ignore_errors=True)
    for d in (base, out0, x, src, out):
        shutil.rmtree(d, ignore_errors=True)


def test_fakelib_keeps_its_header_on_rebuild(r: Runner):
    src = r.work / "fakelib_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    pj = src / "sce_sys" / "param.json"
    pj.write_text(json.dumps({**json.loads(pj.read_text()), "applicationDrmType": "standard"}))
    made = [src]
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099", "--deterministic"]
    base = r.work / "fakelib_base"; made.append(base)
    shutil.rmtree(base, ignore_errors=True); base.mkdir()
    r.run_tool(["build", str(fetch_hbt(r.work / "hbt")), str(base), *ids])
    signed = r.work / "fakelib_signed"; made.append(signed)
    shutil.rmtree(signed, ignore_errors=True)
    pkg0 = next(base.glob("*.pkg"), None)
    if pkg0: r.run_tool(["extract-inner", str(pkg0), str(signed)])
    if not r.check("fakelib.fixture", (signed / "eboot.bin").is_file(), "a signed module to start from", ""):
        return
    module = bytearray((signed / "eboot.bin").read_bytes()); module[0x0B] = 0
    (src / "fakelib").mkdir()
    (src / "fakelib" / "libSceAmpr.sprx").write_bytes(bytes(module))

    def byte0b(pkg: Path, tag: str) -> tuple[int, int]:
        x = r.work / f"fakelib_x_{tag}"; made.append(x)
        shutil.rmtree(x, ignore_errors=True)
        r.run_tool(["extract-inner", str(pkg), str(x)])
        get = lambda rel: (x / rel).read_bytes()[0x0B] if (x / rel).is_file() else -1
        return get("eboot.bin"), get("fakelib/libSceAmpr.sprx")

    try:
        pkgs = []
        for step in range(2):
            out = r.work / f"fakelib_out{step}"; made.append(out)
            shutil.rmtree(out, ignore_errors=True); out.mkdir()
            rc, log = r.run_tool(["build", str(src if step == 0 else pkgs[-1]), str(out), *ids])
            pkg = next(out.glob("*.pkg"), None)
            if not r.check(f"fakelib.build{step}", rc == 0 and pkg is not None, "built", log[-300:]):
                return
            pkgs.append(pkg)
        first, again = byte0b(pkgs[0], "a"), byte0b(pkgs[1], "b")
        r.check("fakelib.retail-bit", first == (0x10, 0) and again == first,
                "eboot gets the retail bit, the fakelib module never; a rebuild keeps both as the first build",
                f"first eboot/fakelib 0x0B = {first}, rebuild = {again}")
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_pfs_version_from_param(r: Runner):
    src = r.work / "pfsver_src"; out = r.work / "pfsver_out"; x = r.work / "pfsver_x"
    for d in (src, out, x):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    pj = src / "sce_sys" / "param.json"
    pj.write_text(json.dumps({**json.loads(pj.read_text()), "contentVersion": "01.230.000"}))
    (src / "sce_sys" / "pfs-version.dat").write_bytes(b"09.999.999")
    try:
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("pfsver.build", rc == 0 and pkg is not None, "built", log[-300:]):
            return
        r.run_tool(["extract-inner", str(pkg), str(x)])
        got = (x / "sce_sys" / "pfs-version.dat").read_bytes() if (x / "sce_sys" / "pfs-version.dat").is_file() else b""
        r.check("pfsver.from-param", got == b"01.230.000", "pfs-version.dat comes from contentVersion, not the source file",
                f"got {got!r}")
    finally:
        for d in (src, out, x):
            shutil.rmtree(d, ignore_errors=True)


def test_scenario_images_get_dds(r: Runner):
    src = r.work / "scen_src"; out = r.work / "scen_out"; x = r.work / "scen_x"
    for d in (src, out, x):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    shutil.copyfile(src / "sce_sys" / "icon0.png", src / "sce_sys" / "playgo-scenario00.png")
    try:
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("scenario-dds.build", rc == 0 and pkg is not None, "built", log[-300:]):
            return
        r.run_tool(["extract-inner", str(pkg), str(x)])
        dds = (x / "sce_sys" / "playgo-scenario00.dds").read_bytes() if (x / "sce_sys" / "playgo-scenario00.dds").is_file() else b""
        r.check("scenario-dds.bc7", len(dds) > 148 and dds[:4] == b"DDS " and struct.unpack_from("<I", dds, 128)[0] == 98,
                "playgo-scenario00.png gets a BC7 playgo-scenario00.dds, like the icons", f"{len(dds)} bytes")
    finally:
        for d in (src, out, x):
            shutil.rmtree(d, ignore_errors=True)


def test_completeness_against_the_original_list(r: Runner):
    # a dump against the file list of the package it came from (playgo-hash-table.dat): files missing
    # are counted, files that are not in it are named; a .pkg build logs the same
    src = r.work / "cpl_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    (src / "data").mkdir(); (src / "data" / "a.bin").write_bytes(b"a" * 3000); (src / "data" / "b.bin").write_bytes(b"b" * 4000)
    out = r.work / "cpl_pkg"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
    r.run_cli([str(src), str(out), "--fpkg-build", str(src), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
               "--title-id", "PPSA99099", "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    dump = r.work / "cpl_dump"; shutil.rmtree(dump, ignore_errors=True)
    if not r.check("complete.fixture", pkg is not None, "package built", ""):
        return
    r.run_tool(["extract-inner", str(pkg), str(dump)])
    def cpl(path):
        rc, outp = r.run_tool(["completeness", str(path)])
        try:
            return json.loads(outp[outp.index("{"):outp.rindex("}") + 1])
        except ValueError:
            return {"rc": rc, "out": outp[-300:]}
    whole = cpl(dump)
    # a retail list also names sce_sys files the package keeps as entries: not missing
    ht = dump / "sce_sys" / "playgo-hash-table.dat"
    orig_ht = ht.read_bytes()
    _, hout = r.run_tool(["path-hash", "/sce_sys/nptitle.dat", "/sce_sys/param.json", "/data/gone.bin"])
    extra_h = [int(l.split()[0], 16) for l in hout.splitlines() if re.match(r"^[0-9a-f]{16} /", l)]
    n = struct.unpack_from("<I", orig_ht, 36)[0] + len(extra_h)
    grown = bytearray(orig_ht) + b"".join(struct.pack("<Q", h) for h in extra_h)
    struct.pack_into("<I", grown, 12, n * 8); struct.pack_into("<I", grown, 36, n)
    ht.write_bytes(bytes(grown))
    retail = cpl(dump)
    ht.write_bytes(orig_ht)
    r.check("complete.entries-not-missing", len(extra_h) == 3 and retail.get("missing") == 1,
            "sce_sys entries in the list are not counted, a real gap is", str(retail))
    (dump / "data" / "b.bin").unlink()
    (dump / "decrypted" / "sce_module").mkdir(parents=True)
    (dump / "decrypted" / "sce_module" / "libA.prx").write_bytes(b"x" * 1000)
    holes = cpl(dump)
    r.check("complete.whole-dump", whole.get("checkable") and whole.get("missing") == 0 and whole.get("extra_count") == 0,
            f"{whole.get('listed')} files, all there", str(whole))
    r.check("complete.missing-and-extra", holes.get("missing") == 1 and holes.get("extra") == ["decrypted/sce_module/libA.prx"],
            "1 missing counted, the stray file named", str(holes))
    ofp = cpl(pkg)
    ff = r.work / "cpl_ff"; shutil.rmtree(ff, ignore_errors=True); ff.mkdir()
    os.environ["ULTRAPACK_KEEP_DUMP_LEFTOVERS"] = "1"          # the stray folder stays in the image for this check
    try:
        r.run_cli([str(dump), str(ff), "--pack", "--overwrite"])
    finally:
        os.environ.pop("ULTRAPACK_KEEP_DUMP_LEFTOVERS", None)
    img = next(ff.glob("*.ffpfsc"), None)
    ofi = cpl(img) if img else {}
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    _found = _pr.library_images(ff) if img else []
    _v = _pr.verdict(_pr.examine_image(img)) if img else {}
    r.check("complete.library-check", _found == [img] and _v.get("state") == "problem"
            and any(x["check"] == "inner.complete" and x["level"] == "fail" for x in _v.get("rows", [])),
            "the library check finds the .ffpfsc and calls it incomplete", str(_v)[:300])
    r.check("complete.pkg-and-ffpfsc", ofp.get("checkable") and ofp.get("missing") == 0
            and ofi.get("missing") == 1 and ofi.get("extra") == ["decrypted/sce_module/libA.prx"],
            "same answer from a .pkg and from an .ffpfsc", f"pkg={ofp} ffpfsc={ofi}")
    shutil.rmtree(ff, ignore_errors=True)
    nolist = r.work / "cpl_nolist"; shutil.rmtree(nolist, ignore_errors=True); shutil.copytree(fetch_hbt(r.work / "hbt"), nolist)
    r.check("complete.no-list", cpl(nolist).get("checkable") is False, "a dump without the list is not judged", "")
    out2 = r.work / "cpl_pkg2"; shutil.rmtree(out2, ignore_errors=True); out2.mkdir()
    rc, log = r.run_cli([str(dump), str(out2), "--fpkg-build", str(dump), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099", "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    r.check("complete.build-warns", "1 of the" in log and "files of the original package are missing" in log
            and "not in the original package: decrypted/sce_module/libA.prx" in log,
            "the build says so in its log", log[-400:])
    for d in (src, out, dump, nolist, out2):
        shutil.rmtree(d, ignore_errors=True)


def test_big_folder_image_to_pkg(r: Runner):
    # a folder over one 64 KiB block: entries stay inside their block, so the package builder reads the
    # image directly; an image packed the old way (entries across blocks) is unpacked first
    src = r.work / "bigdir_src"
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    many = src / "data" / "many"; many.mkdir(parents=True)
    for i in range(3000):
        (many / f"asset_texture_variant_{i:05d}.bin").write_bytes(b"x" * (i % 7 + 1))
    # the packer runs in child processes: a sitecustomize puts the old layout into every one of them
    hook = r.work / "old_packer"; hook.mkdir(exist_ok=True)
    (hook / "sitecustomize.py").write_text(
        "import sys\nsys.path.insert(0, %r)\nimport mkpfs.pfs as p\n"
        "p.directory_blob = lambda d, bs: b''.join(e.to_bytes() for e in d)\n" % str(BACKEND))
    sys.path.insert(0, str(BACKEND))
    import cli as _cli
    for tag, old in (("new", False), ("old", True)):
        ff = r.work / f"bigdir_{tag}_ff"; pk = r.work / f"bigdir_{tag}_pkg"
        for d in (ff, pk):
            shutil.rmtree(d, ignore_errors=True); d.mkdir(parents=True)
        args = [str(src), str(ff), "--pack", "--overwrite"]
        if old:
            env = {**os.environ, "PYTHONPATH": os.pathsep.join([str(hook), os.environ.get("PYTHONPATH", "")])}
            proc = subprocess.run([sys.executable, "-u", str(CLI), *args], capture_output=True, text=True,
                                  timeout=300, env=env)
            rc, log = proc.returncode, (proc.stdout or "") + (proc.stderr or "")
        else:
            rc, log = r.run_cli(args)
        img = next(ff.glob("*.ffpfsc"), None)
        if not r.check(f"bigdir.{tag}.pack", rc == 0 and img is not None, img.name if img else "", log[-300:]):
            continue
        crosses = _cli._image_dirs_cross_blocks(img)
        r.check(f"bigdir.{tag}.layout", crosses == old,
                "entries across blocks (old packer)" if old else "every entry inside its block", f"crosses={crosses}")
        rc, log = r.run_cli([str(img), str(pk), "--fpkg-build", str(img),
                             "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
                             "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
        route = "packed before 2.7.0" in log and "Unwrapping" in log if old else "Building straight from" in log
        r.check(f"bigdir.{tag}.pkg", rc == 0 and route and next(pk.glob("*.pkg"), None) is not None,
                "unpacked first, package built" if old else "read directly, package built",
                f"rc={rc}; " + log[-400:])
        if not old and img is not None:
            # the library's file list must match ours: one file off stops the tool before it builds,
            # and the build starts again from an unpacked copy
            wrap = r.work / "miscount_tool.py"
            wrap.write_text("import os, sys\nargs = sys.argv[1:]\n"
                            "if '--expect-files' in args:\n    i = args.index('--expect-files')\n"
                            "    args[i + 1] = str(int(args[i + 1]) + 1)\n"
                            "os.execv(%r, [%r] + args)\n" % (str(TOOL), str(TOOL)))
            shim = r.work / "miscount_tool"
            shim.write_text(f"#!/bin/sh\nexec {sys.executable!s} {wrap!s} \"$@\"\n"); shim.chmod(0o755)
            pk5 = r.work / "bigdir_stop_pkg"; shutil.rmtree(pk5, ignore_errors=True); pk5.mkdir()
            rc5, log5 = r.run_tool(["build", str(img), str(pk5), "--expect-files", "1",
                                    "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"])
            r.check("bigdir.count-mismatch-stops", rc5 == 5 and "nothing was built" in log5
                    and not any(pk5.iterdir()), "tool exit 5, nothing written", f"rc={rc5}; {log5[-300:]}")
            shutil.rmtree(pk5, ignore_errors=True)
            if os.name != "nt":
                pk2 = r.work / "bigdir_miscount_pkg"; shutil.rmtree(pk2, ignore_errors=True); pk2.mkdir()
                proc = subprocess.run([sys.executable, "-u", str(CLI), str(img), str(pk2), "--fpkg-build", str(img),
                                       "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
                                       "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"],
                                      capture_output=True, text=True, timeout=300,
                                      env={**os.environ, "FFPFSC_PKG_TOOL": str(shim)})
                log6 = (proc.stdout or "") + (proc.stderr or "")
                r.check("bigdir.count-mismatch-unpacks", proc.returncode == 0 and "building again from an unpacked copy"
                        in log6 and "Unwrapping" in log6 and next(pk2.glob("*.pkg"), None) is not None,
                        "rebuilt from an unpacked copy", f"rc={proc.returncode}; {log6[-400:]}")
                shutil.rmtree(pk2, ignore_errors=True)
        for d in (ff, pk):
            shutil.rmtree(d, ignore_errors=True)
    shutil.rmtree(src, ignore_errors=True)


def test_title_id_mismatch_warns(r: Runner):
    # an upgrade edition carries another title id in its content id: kept, but the check warns
    src = r.work / "tid_src"; out = r.work / "tid_out"
    shutil.rmtree(src, ignore_errors=True); shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    out.mkdir(exist_ok=True)
    pj = src / "sce_sys" / "param.json"
    pj.write_text(json.dumps({**json.loads(pj.read_text()), "titleId": "PPSA99098",
                              "contentId": "UP9000-PPSA99099_00-PROSPERO00000000"}))
    rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
                         "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    warn = [x for x in log.splitlines() if "[WARN]" in x and "param.titleId" in x]
    r.check("title-id.mismatch-warns", rc == 0 and len(warn) == 1 and "PPSA99098" in warn[0] and "PPSA99099" in warn[0],
            warn[0].strip() if warn else "", f"rc={rc}; " + "\n".join(x for x in log.splitlines() if "titleId" in x)[-400:])
    shutil.rmtree(src, ignore_errors=True); shutil.rmtree(out, ignore_errors=True)


def test_sidecars_never_in_the_package(r: Runner):
    # on exFAT macOS leaves ._ files next to everything the tool writes in its stage; the library
    # reads the stage itself, so they went into the package (seen in a real build)
    src = r.work / "sidecar_src"; out = r.work / "sidecar_out"
    shutil.rmtree(src, ignore_errors=True); shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    shutil.rmtree(out, ignore_errors=True); out.mkdir()
    for rel in ("._eboot.bin", "sce_sys/._param.json", "sce_sys/._icon0.png", ".DS_Store", "Thumbs.db"):
        (src / rel).write_bytes(b"\x00\x05\x16\x07" + b"\x00" * 60)
    rc, log = r.run_tool(["build", str(src), str(out), "--stage-in-place",
                          "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
                          "--mode", "none", "--kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    if not r.check("sidecars.build", rc == 0 and pkg is not None, "built", f"rc={rc}; {log[-300:]}"):
        return
    rc, listing = r.run_tool(["list-inner", str(pkg)])
    names = [e["path"] for e in json.loads(listing).get("entries", [])] if rc == 0 else []
    junk = [n for n in names if n.rsplit("/", 1)[-1].startswith("._") or n.endswith(".DS_Store")]
    r.check("sidecars.not-in-package", rc == 0 and names and not junk, f"{len(names)} entries, no junk", str(junk))
    r.check("sidecars.reported", "[junk] left out 5 OS file(s)" in log, "the build names what it leaves out",
            "\n".join(l for l in log.splitlines() if "junk" in l.lower())[:300])
    shutil.rmtree(src, ignore_errors=True); shutil.rmtree(out, ignore_errors=True)


JUNK_PLANTED = ("._eboot.bin", "sce_sys/._param.json", "data/._f000.bin", "data/.DS_Store", "data/Thumbs.db",
                "data/desktop.ini", "._data")


def _junk_in(names):
    import ultra_core as _uc
    return [n for n in names if any(_uc.is_fs_junk_name(part) for part in n.split("/"))]


def test_pkg_route_counts_image_files(r: Runner):
    # a retail package keeps some sce_sys files in the image and the CNT; list-inner shows such a file once,
    # as "cnt", so counting "pfs" entries came up short and every rebuild fell back to the slow unpack
    src = fetch_hbt(r.work / "hbt")
    out = r.work / "count_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
    rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                          "--title-id", "PPSA99099", "--mode", "none", "--kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    if not r.check("count.build", rc == 0 and pkg is not None, "built", f"rc={rc}; {log[-300:]}"):
        return
    rc, listing = r.run_tool(["list-inner", str(pkg)])
    doc = json.loads(listing) if rc == 0 else {}
    tagged = sum(1 for e in doc.get("entries", []) if e.get("type") == "file" and e.get("source") == "pfs")
    r.check("count.tool-reports-image-files", doc.get("pfs_file_count") == tagged > 0,
            f"pfs_file_count {doc.get('pfs_file_count')} = {tagged} image files", listing[-300:])
    import cli as _cli
    import fpkg as _fpkg
    entries = [{"path": "eboot.bin", "type": "file", "source": "pfs"},
               {"path": "sce_sys/param.json", "type": "file", "source": "cnt"},
               {"path": "sce_sys/icon0.png", "type": "file", "source": "cnt"}]
    fake = {"entries": entries, "pfs_file_count": 3, "errors": []}
    args = type("A", (), {"fpkg_passcode": None, "backport_target": None})()
    saved = (_fpkg.list_inner, _fpkg.is_ps4)
    _fpkg.list_inner, _fpkg.is_ps4 = (lambda *a, **k: fake), (lambda *a, **k: False)
    try:
        _cli._pkg_rebuilds_in_place(pkg, args)
    finally:
        _fpkg.list_inner, _fpkg.is_ps4 = saved
    r.check("count.overlap-counted", getattr(args, "_image_files", None) == 3,
            "files in image and CNT count as image files", str(getattr(args, "_image_files", None)))
    shutil.rmtree(out, ignore_errors=True)


def test_rebuild_replaces_source_only_when_checked(r: Runner):
    # the library scan rebuilds a package in place: the new one takes the old one's name only after
    # validate passed; a failed check leaves the old package byte for byte as it was
    src = fetch_hbt(r.work / "hbt")
    lib = r.work / "replace_lib"; shutil.rmtree(lib, ignore_errors=True); lib.mkdir()
    rc, log = r.run_cli([str(src), str(lib), "--fpkg-build", str(src), "--content-id",
                         "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
                         "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    old = next(lib.glob("*.pkg"), None)
    if not r.check("replace.setup", rc == 0 and old is not None, "package built", log[-300:]):
        return
    stop = r.work / "replace_stop"; shutil.rmtree(stop, ignore_errors=True); stop.mkdir()
    rc5, log5 = r.run_tool(["build", str(old), str(stop), "--expect-files", "1",
                            "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"])
    r.check("replace.pkg-route-count-stops", rc5 == 5 and "nothing was built" in log5 and not any(stop.iterdir()),
            "a .pkg source with a wrong file count builds nothing", f"rc={rc5}; {log5[-300:]}")
    shutil.rmtree(stop, ignore_errors=True)
    named = old.with_name("My Game.pkg"); old.rename(named)     # a name of the user's own choosing stays
    decoy = old                         # another file of the user's under the name the new package gets
    decoy.write_bytes(b"users own file")
    args = [str(named), str(lib), "--to", "pkg", "--rebuild", "--replace-source", "--copy-mode", "keep",
            "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"]
    before = sha(named)
    if os.name != "nt":
        wrap = r.work / "failing_validate.sh"
        wrap.write_text(f'#!/bin/sh\nif [ "$1" = validate ]; then echo "  [FAIL]  inner.junk  forced"; exit 1; fi\n'
                        f'exec "{TOOL}" "$@"\n')
        wrap.chmod(0o755)
        proc = subprocess.run([sys.executable, "-u", str(CLI), *args], capture_output=True, text=True, timeout=300,
                              env={**os.environ, "FFPFSC_PKG_TOOL": str(wrap)})
        log = (proc.stdout or "") + (proc.stderr or "")
        others = sorted(p.name for p in lib.glob("*.pkg") if p not in (named, decoy))
        r.check("replace.failed-check-keeps-the-old", sha(named) == before and "stays as it was" in log
                and proc.returncode != 0 and decoy.read_bytes() == b"users own file",
                f"old and the same-named file untouched, new beside it: {others}", f"rc={proc.returncode}; {log[-400:]}")
        for p in lib.glob("*.pkg"):
            if p not in (named, decoy):
                p.unlink()
    rc, log = r.run_cli(args)
    left = sorted(p.name for p in lib.glob("*.pkg") if p != decoy)
    r.check("replace.checked-then-replaced", rc == 0 and left == ["My Game.pkg"] and "replaced My Game.pkg" in log
            and decoy.read_bytes() == b"users own file",
            "same name, one package", f"rc={rc}; {left}; {log[-400:]}")
    rc2, vlog = r.run_tool(["validate", str(named)])
    r.check("replace.result-valid", rc2 == 0, "validate 0 failed", vlog[-300:])
    shutil.rmtree(lib, ignore_errors=True)


def test_pkg_rebuild_with_packed_small_files(r: Runner):
    # the library packs tiny files into shared blocks (continuations): the in-place reader of the .pkg
    # route must read those too, not fall back to unpacking, and every file must come out the same
    import random as _random
    src = r.work / "packed_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    rnd = _random.Random(1)
    (src / "small").mkdir()
    for i in range(300):
        (src / "small" / f"s{i:03d}.bin").write_bytes(bytes(rnd.getrandbits(8) for _ in range(64)) * 64)
    (src / "big.bin").write_bytes(os.urandom(1 << 20) * 3)
    a = r.work / "packed_a"; b = r.work / "packed_b"
    for d in (a, b):
        shutil.rmtree(d, ignore_errors=True); d.mkdir()
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"]
    rc, log = r.run_tool(["build", str(src), str(a), *ids, "--mode", "kraken", "--kraken-backend", "builtin"])
    old = next(a.glob("*.pkg"), None)
    if not r.check("packed.build", rc == 0 and old is not None, "built", log[-300:]):
        return
    rc, log = r.run_cli([str(old), str(b), "--to", "pkg", "--rebuild", "--copy-mode", "keep",
                         "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin"])
    new = next(b.glob("*.pkg"), None)
    r.check("packed.read-in-place", rc == 0 and new is not None and "Rebuilding straight" in log
            and "unpacking it and building the normal way" not in log, "no fallback to unpacking", log[-400:])
    if new is None:
        return
    xa, xb = r.work / "packed_xa", r.work / "packed_xb"
    for pkg, d in ((old, xa), (new, xb)):
        shutil.rmtree(d, ignore_errors=True)
        r.run_tool(["extract-inner", str(pkg), str(d)])
    def tree(d):
        return {p.relative_to(d).as_posix(): sha(p) for p in d.rglob("*")
                if p.is_file() and not p.relative_to(d).as_posix().startswith("sce_sys/")}
    ta, tb = tree(xa), tree(xb)
    r.check("packed.same-contents", ta == tb and len(ta) > 300, f"{len(ta)} files, every byte the same",
            f"{len(ta)} vs {len(tb)}; differ: {[k for k in ta if ta.get(k) != tb.get(k)][:5]}")
    for d in (src, a, b, xa, xb):
        shutil.rmtree(d, ignore_errors=True)


def test_constant_blocks_read_back(r: Runner):
    # the encoder stores a run of one byte value as an 8-byte single-symbol half; the library's reader
    # took every such half for zeros, so extracts and rebuilds turned 0xFF runs into 0x00
    src = r.work / "const_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    (src / "c").mkdir()
    want = {}
    for b in (0x00, 0x01, 0x20, 0xAA, 0xFF):
        for n in (1000, 1 << 16, (1 << 18) + 7):
            want[f"c/b{b:02X}_{n}.bin"] = bytes([b]) * n
    want["c/mixed.bin"] = os.urandom(1 << 18) + b"\xff" * (1 << 18) + b"\x00" * (1 << 18) + b"\x20" * 100
    for rel, data in want.items():
        (src / rel).write_bytes(data)
    a, b, xa, xb = (r.work / n for n in ("const_a", "const_b", "const_xa", "const_xb"))
    for d in (a, b, xa, xb):
        shutil.rmtree(d, ignore_errors=True)
    a.mkdir(); b.mkdir()
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"]
    rc, log = r.run_tool(["build", str(src), str(a), *ids, "--mode", "kraken", "--kraken-backend", "builtin"])
    old = next(a.glob("*.pkg"), None)
    if not r.check("const.build", rc == 0 and old is not None, "built", log[-300:]):
        return
    rc, log = r.run_cli([str(old), str(b), "--to", "pkg", "--rebuild", "--copy-mode", "keep",
                         "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin"])
    new = next(b.glob("*.pkg"), None)
    r.check("const.rebuild", rc == 0 and new is not None, "rebuilt", log[-400:])
    for label, pkg, d in (("extract", old, xa), ("rebuild", new, xb)):
        if pkg is None:
            continue
        r.run_tool(["extract-inner", str(pkg), str(d)])
        bad = [k for k, v in want.items() if not (d / k).is_file() or (d / k).read_bytes() != v]
        r.check(f"const.{label}-same-bytes", not bad, f"{len(want)} files, every byte the same",
                f"{len(bad)} differ: {bad[:6]}")
    for d in (src, a, b, xa, xb):
        shutil.rmtree(d, ignore_errors=True)


def test_retail_keeps_kernel_as_the_source_has_it(r: Runner):
    # a param.json without a kernel block runs with the console's defaults; the retail fixes used to add
    # fixed values from another title (260 MiB flexible memory, 64 MiB page tables), which broke a game
    added = {"cpuPageTableSize": 64 << 20, "flexibleMemorySize": 260 << 20, "gpuPageTableSize": 64 << 20}
    for label, kernel, want in (("none", None, None), ("own", {"flexibleMemorySize": 123 << 20}, {"flexibleMemorySize": 123 << 20}),
                                ("added", added, None)):     # the block older builds added comes out again
        src = r.work / f"kern_{label}"; shutil.rmtree(src, ignore_errors=True)
        shutil.copytree(fetch_hbt(r.work / "hbt"), src)
        pj = src / "sce_sys" / "param.json"
        doc = json.loads(pj.read_text(encoding="utf-8"))
        doc["applicationDrmType"] = "standard"          # the retail fixes only run for a standard app
        doc.pop("kernel", None)
        if kernel:
            doc["kernel"] = kernel
        pj.write_text(json.dumps(doc), encoding="utf-8")
        out = r.work / f"kern_{label}_out"; x = r.work / f"kern_{label}_x"
        for d in (out, x):
            shutil.rmtree(d, ignore_errors=True)
        out.mkdir()
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--mode", "kraken", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check(f"kernel.{label}.build", rc == 0 and pkg is not None, "built", log[-300:]):
            continue
        mf = r.work / f"kern_{label}.txt"; mf.write_text("sce_sys/param.json\n", encoding="utf-8")
        r.run_tool(["extract-inner", str(pkg), str(x), "--members", str(mf)])
        got = json.loads((x / "sce_sys" / "param.json").read_text(encoding="utf-8"))
        r.check(f"kernel.{label}.as-source", got.get("kernel") == want and "added kernel" not in log,
                f"kernel {'absent' if want is None else 'kept'}", f"got {got.get('kernel')}")
        for d in (src, out, x):
            shutil.rmtree(d, ignore_errors=True)


def test_rebuild_drops_the_added_kernel(r: Runner):
    # a package an older UltraPack built still carries the kernel block it added: a rebuild takes it out,
    # Verify PKGs flags it and offers that rebuild
    src = r.work / "kern_pkg_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    pj = src / "sce_sys" / "param.json"
    doc = json.loads(pj.read_text(encoding="utf-8"))
    doc["applicationDrmType"] = "standard"
    doc["kernel"] = {"cpuPageTableSize": 64 << 20, "flexibleMemorySize": 260 << 20, "gpuPageTableSize": 64 << 20}
    pj.write_text(json.dumps(doc), encoding="utf-8")
    a, b = r.work / "kern_pkg_a", r.work / "kern_pkg_b"
    for d in (a, b):
        shutil.rmtree(d, ignore_errors=True); d.mkdir()
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"]
    # an old package: built without the retail fixes, so the block stays in, as older versions left it
    rc, log = r.run_tool(["build", str(src), str(a), *ids, "--mode", "kraken", "--kraken-backend", "builtin",
                          "--no-retail-normalize"])
    old = next(a.glob("*.pkg"), None)
    if not r.check("kernel.rebuild.old-package", rc == 0 and old is not None, "built", log[-300:]):
        return
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    v = _pr.verdict(_pr.examine(old))
    r.check("kernel.rebuild.flagged", any(x["check"] == "param.kernel" and x["fix"] == _pr.FIX_REBUILD for x in v["rows"]),
            "Verify PKGs offers the rebuild", str([x["check"] for x in v["rows"] if x["level"] == "fail"]))
    rc, log = r.run_cli([str(old), str(b), "--to", "pkg", "--rebuild", "--copy-mode", "keep",
                         "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin"])
    new = next(b.rglob("*.pkg"), None)
    got = {}
    if new:
        x = r.work / "kern_pkg_x"; shutil.rmtree(x, ignore_errors=True)
        mf = r.work / "kern_pkg.txt"; mf.write_text("sce_sys/param.json\n", encoding="utf-8")
        r.run_tool(["extract-inner", str(new), str(x), "--members", str(mf)])
        got = json.loads((x / "sce_sys" / "param.json").read_text(encoding="utf-8"))
        shutil.rmtree(x, ignore_errors=True)
    r.check("kernel.rebuild.removed", rc == 0 and new is not None and "kernel" not in got
            and "removed the kernel block" in log, "the rebuild took the added block out", f"rc={rc} kernel={got.get('kernel')}")
    if new:
        v2 = _pr.verdict(_pr.examine(new))
        r.check("kernel.rebuild.clean", not any(x["check"] == "param.kernel" for x in v2["rows"]), "no finding after it", "")
    for d in (src, a, b):
        shutil.rmtree(d, ignore_errors=True)


def make_ue_pak(path: Path, files: dict) -> None:
    """a minimal Unreal pak (version 11, stored entries, full directory index)"""
    def fstr(t: str) -> bytes:
        b = t.encode("utf-8") + b"\0"
        return struct.pack("<i", len(b)) + b
    body, enc, dirs = bytearray(), bytearray(), {}
    for name, data in files.items():
        off = len(body)
        body += struct.pack("<QQQI", 0, len(data), len(data), 0) + hashlib.sha1(data).digest() + b"\0" + bytes(4)
        body += data
        d, _, fn = name.rpartition("/")
        dirs.setdefault(d + "/", []).append((fn, len(enc)))
        enc += struct.pack("<III", (1 << 31) | (1 << 30), off, len(data))
    fdi = struct.pack("<i", len(dirs))
    for d, fs in dirs.items():
        fdi += fstr(d) + struct.pack("<i", len(fs)) + b"".join(fstr(fn) + struct.pack("<i", eo) for fn, eo in fs)
    fdi_off = len(body)
    body += fdi
    idx_off = len(body)
    idx = (fstr("../../../") + struct.pack("<iQ", len(files), 0) + struct.pack("<i", 0) + struct.pack("<i", 1)
           + struct.pack("<qq", fdi_off, len(fdi)) + hashlib.sha1(fdi).digest() + struct.pack("<i", len(enc))
           + bytes(enc) + struct.pack("<i", 0))
    body += idx
    body += bytes(16) + b"\0" + struct.pack("<IiqQ", 0x5A6F12E1, 11, idx_off, len(idx)) + hashlib.sha1(idx).digest()
    body += bytes(32 * 5)
    path.write_bytes(bytes(body))


def test_unreal_paks_get_playgo_chunks(r: Runner):
    # an Unreal game can tie paks to PlayGo chunks (CustomChunkMapping); a dump without PlayGo files got one
    # chunk and the engine never loaded pakchunk1; an empty pakchunk2 crashed the game once every chunk
    # counted as installed (console-verified). A game without such a mapping is built as before
    ini = ("[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
           + "".join(f'+CustomChunkMapping=(Pattern="game/content/paks/pakchunk{n}-ps5.pak",ChunkId={n},Type=Main)\n'
                     for n in range(3))).encode()
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
           "--mode", "kraken", "--kraken-backend", "builtin"]
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    made = []
    for label, cfg in (("mapped", ini), ("plain", b"[Core.Log]\n")):
        src = r.work / f"ue_{label}_src"; shutil.rmtree(src, ignore_errors=True)
        shutil.copytree(fetch_hbt(r.work / "hbt"), src)
        paks = src / "game" / "content" / "paks"; paks.mkdir(parents=True)
        make_ue_pak(paks / "pakchunk0-ps5.pak", {"Game/Platforms/PS5/Config/PS5Engine.ini": cfg,
                                                  "Game/Content/data.bin": os.urandom(70000)})
        for name, size in (("pakchunk1-ps5.pak", 339), ("pakchunk1-ps5.ucas", 90000), ("pakchunk1-ps5.utoc", 3000),
                           ("pakchunk2-ps5.pak", 0), ("pakchunk2-ps5.ucas", 0), ("pakchunk2-ps5.utoc", 0)):
            (paks / name).write_bytes(os.urandom(size))
        for f in (src / "sce_sys").glob("playgo-*"):
            f.unlink()
        made.append(src)
        rc, listing = r.run_tool(["ue-chunks", str(src)])
        got = json.loads(listing) if rc == 0 else {}
        r.check(f"ue.{label}.read", got.get("chunks") == (3 if label == "mapped" else 0),
                "the tool reads the mapping from the pak", str(got))
        out = r.work / f"ue_{label}_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir(); made.append(out)
        rc, log = r.run_tool(["build", str(src), str(out), *ids])
        pkg = next(out.glob("*.pkg"), None)
        if label == "mapped":
            r.check("ue.mapped.build", rc == 0 and pkg is not None and "asks for chunk 2; building 3 chunks" in log
                    and "left out 3 empty pak file(s)" in log, "3 chunks, empty paks left out", log[-400:])
        else:
            r.check("ue.plain.build", rc == 0 and pkg is not None and "asks for chunk" not in log
                    and "left out" not in log, "one chunk and every file kept, as before", log[-400:])
        if pkg is None:
            continue
        rc, listing = r.run_tool(["list-inner", str(pkg)])
        names = [e["path"] for e in json.loads(listing).get("entries", [])] if rc == 0 else []
        if label == "mapped":
            # every generated chunk carries the package's whole language mask (library patch 11): a console
            # installs only chunks that hold its own language
            x = r.work / "ue_pg_x"; shutil.rmtree(x, ignore_errors=True); made.append(x)
            mf = r.work / "ue_pg.txt"; mf.write_text("sce_sys/playgo-chunk.dat\n", encoding="utf-8")
            r.run_tool(["extract-inner", str(pkg), str(x), "--members", str(mf)])
            dat = (x / "sce_sys" / "playgo-chunk.dat").read_bytes() if (x / "sce_sys" / "playgo-chunk.dat").exists() else b""
            n = struct.unpack_from("<H", dat, 0x0A)[0] if len(dat) > 0x100 else 0
            head_mask = struct.unpack_from("<Q", dat, 0x38)[0] if n else 0
            first = struct.unpack_from("<I", dat, 0xC0)[0] if n else 0
            masks = [struct.unpack_from("<Q", dat, first + 32 * i + 0x10)[0] for i in range(n)]
            r.check("ue.mapped.languages", n == 3 and masks == [head_mask] * 3,
                    "every chunk has every language", f"header {head_mask:#x} chunks {[hex(m) for m in masks]}")
        v = _pr.verdict(_pr.examine(pkg))
        pg = next((x for x in v["rows"] if x["check"] == "playgo.chunks"), {})
        r.check(f"ue.{label}.package", "game/content/paks/pakchunk1-ps5.ucas" in names
                and (not any("pakchunk2" in n for n in names)) == (label == "mapped")
                and pg.get("level") == "pass" and v["state"] == "ok",
                "the package passes Verify PKGs", f"{pg} {v['state']}")
    # a mapped game built the old way, one chunk: Verify PKGs offers the rebuild that regenerates PlayGo
    old = r.work / "ue_old"; fixed = r.work / "ue_rebuilt"
    for d in (old, fixed):
        shutil.rmtree(d, ignore_errors=True); d.mkdir(); made.append(d)
    rc, log = r.run_tool(["build", str(made[0]), str(old), *ids, "--playgo-chunks", "1"])
    oldpkg = next(old.glob("*.pkg"), None)
    if r.check("ue.old-package", rc == 0 and oldpkg is not None, "built with one chunk", log[-300:]):
        v = _pr.verdict(_pr.examine(oldpkg))
        pg = next((x for x in v["rows"] if x["check"] == "playgo.chunks"), {})
        r.check("ue.old-flagged", v["state"] == "rebuild" and pg.get("fix") == _pr.FIX_PLAYGO,
                "one chunk for a mapping that asks for three: rebuild", f"{v['state']} {pg}")
        rc, out = r.run_tool(["validate", str(oldpkg), "--json"])
        got = {c["Check"]: c for c in json.loads(out).get("results", [])} if out.strip().startswith("{") else {}
        ue = got.get("cnt.playgo-ue-chunks", {})
        r.check("ue.old-validate", rc != 0 and ue.get("Level") == "fail" and "asks for chunk 2" in ue.get("Message", "")
                and "the package has 1 chunk" in ue.get("Message", ""),
                "validate fails a package with fewer chunks than the mapping", str(ue) or out[-300:])
        r.check("ue.old-one-row", sum(1 for x in v["rows"] if x["check"] in ("playgo.chunks", "cnt.playgo-ue-chunks")) == 1,
                "Verify PKGs reports it once", str([x["check"] for x in v["rows"] if "playgo" in x["check"]]))
        rc, log = r.run_cli([str(oldpkg), str(fixed), "--to", "pkg", "--rebuild", "--copy-mode", "keep",
                             "--fpkg-regen-playgo", "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin"])
        new = next(fixed.rglob("*.pkg"), None)
        v2 = _pr.verdict(_pr.examine(new)) if new else {"state": "missing", "rows": []}
        r.check("ue.rebuild-fixes-it", rc == 0 and v2["state"] == "ok"
                and any(x["check"] == "playgo.chunks" and x["level"] == "pass" for x in v2["rows"]),
                "the rebuilt package passes", f"rc={rc} {v2['state']} {log[-300:]}")
    for d in made:
        shutil.rmtree(d, ignore_errors=True)


def test_unreal_paks_beyond_255_chunks(r: Runner):
    # a game can map paks to chunk 530; LibProsperoPkg stopped at 255 chunks, the format allows 1000
    # (library patch 12). Every chunk needs an extent, also past the 31 languages
    ini = ("[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
           + "".join(f'+CustomChunkMapping=(Pattern="game/content/paks/pakchunk{n}-ps5.pak",ChunkId={n},Type=Main)\n'
                     for n in (0, 1, 310, 530))).encode()
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
           "--mode", "kraken", "--kraken-backend", "builtin"]
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    src = r.work / "ue_many_src"; out = r.work / "ue_many_out"; x = r.work / "ue_many_x"
    for d in (src, out, x):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    paks = src / "game" / "content" / "paks"; paks.mkdir(parents=True)
    make_ue_pak(paks / "pakchunk0-ps5.pak", {"Game/Platforms/PS5/Config/PS5Engine.ini": ini,
                                              "Game/Content/data.bin": os.urandom(70000)})
    for n in (1, 310, 530):
        (paks / f"pakchunk{n}-ps5.pak").write_bytes(os.urandom(339))
        (paks / f"pakchunk{n}-ps5.ucas").write_bytes(os.urandom(90000))
    for f in (src / "sce_sys").glob("playgo-*"):
        f.unlink()
    try:
        rc, log = r.run_tool(["build", str(src), str(out), *ids])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("ue.many.build", rc == 0 and pkg is not None and "building 531 chunks" in log
                       and "capped" not in log, "531 chunks for a mapping up to chunk 530", log[-400:]):
            return
        mf = r.work / "ue_many.txt"
        mf.write_text("sce_sys/playgo-chunk.dat\nsce_sys/playgo-ficm.dat\nsce_sys/playgo-hash-table.dat\n", encoding="utf-8")
        r.run_tool(["extract-inner", str(pkg), str(x), "--members", str(mf)])
        def pgf(name):
            f = x / "sce_sys" / name
            return f.read_bytes() if f.exists() else b""
        dat = pgf("playgo-chunk.dat")
        n = struct.unpack_from("<H", dat, 0x0A)[0] if len(dat) > 0x100 else 0
        head_mask = struct.unpack_from("<Q", dat, 0x38)[0] if n else 0
        first = struct.unpack_from("<I", dat, 0xC0)[0] if n else 0
        extents = [struct.unpack_from("<H", dat, first + 32 * i + 4)[0] for i in range(n)]
        masks = {struct.unpack_from("<Q", dat, first + 32 * i + 0x10)[0] for i in range(n)}
        # official layout: the chunks the mapping names own ranges, the others are used chunks without any
        rules = _pr.playgo_format_rules(dat, pgf("playgo-ficm.dat"), pgf("playgo-hash-table.dat"), need=531)
        short = _pr.playgo_format_rules(dat, pgf("playgo-ficm.dat"), pgf("playgo-hash-table.dat"), need=532)
        r.check("ue.many.need", short["errors"][:1] == ["531 chunks, the game's CustomChunkMapping asks for 532"],
                "fewer chunks than the mapping asks for break the rules", str(short))
        r.check("ue.many.chunks", n == 531 and all(extents[c] >= 1 for c in (0, 1, 310, 530)) and masks == {head_mask}
                and sum(1 for e in extents if e) == 4 and not rules["errors"],
                "531 chunks, the four with files own ranges, every language, the format's rules hold",
                f"n={n} with-extent={[c for c, e in enumerate(extents) if e]} masks={[hex(m) for m in masks]} {rules}")
        v = _pr.verdict(_pr.examine(pkg))
        pg = next((y for y in v["rows"] if y["check"] == "playgo.chunks"), {})
        r.check("ue.many.package", pg.get("level") == "pass" and v["state"] == "ok",
                "the package passes Verify PKGs", f"{pg} {v['state']}")
    finally:
        for d in (src, out, x):
            shutil.rmtree(d, ignore_errors=True)


def test_unreal_chunk_rules(r: Runner):
    # which chunk a file goes to: the last matching config line wins (configs put narrow lines after broad
    # ones), .ucas/.utoc follow their .pak's line, pakchunkN without a line stays at N, the rest is chunk 0
    ini = ("[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
           '+CustomChunkMapping=(Pattern="game/content/movies/*",ChunkId=3,Type=Main)\n'
           '+CustomChunkMapping=(Pattern="game/content/movies/intro.*",ChunkId=0,Type=Main)\n'
           '+CustomChunkMapping=(Pattern="game/content/paks/pakchunk1-ps5.pak",ChunkId=7,Type=Main)\n').encode()
    src = r.work / "ue_rules"; shutil.rmtree(src, ignore_errors=True)
    paks = src / "game" / "content" / "paks"; paks.mkdir(parents=True)
    movies = src / "game" / "content" / "movies"; movies.mkdir(parents=True)
    make_ue_pak(paks / "pakchunk0-ps5.pak", {"Game/Platforms/PS5/Config/PS5Engine.ini": ini})
    for name in ("pakchunk1-ps5.pak", "pakchunk1-ps5.ucas", "pakchunk1-ps5.utoc", "pakchunk5-ps5.pak", "pakchunk5-ps5.ucas"):
        (paks / name).write_bytes(os.urandom(100))
    for name in ("intro.bk2", "late.bk2"):
        (movies / name).write_bytes(os.urandom(100))
    (src / "eboot.bin").write_bytes(os.urandom(100))
    try:
        rc, out = r.run_tool(["ue-chunks", str(src)])
        got = {a["path"]: a["chunk"] for a in json.loads(out).get("assign", [])} if rc == 0 else {}
        want = {"game/content/movies/late.bk2": 3, "game/content/paks/pakchunk1-ps5.pak": 7,
                "game/content/paks/pakchunk1-ps5.ucas": 7, "game/content/paks/pakchunk1-ps5.utoc": 7,
                "game/content/paks/pakchunk5-ps5.pak": 5, "game/content/paks/pakchunk5-ps5.ucas": 5}
        r.check("ue.rules.assign", got == want and json.loads(out).get("chunks") == 8,
                "last line wins, companions follow their .pak, pakchunkN stays at N", f"{got} {out[:200]}")
    finally:
        shutil.rmtree(src, ignore_errors=True)


def test_unreal_config_syntax(r: Runner):
    ini = ("[/Script/Engine.Engine]\n"
           '+CustomChunkMapping=(Pattern="game/content/paks/pakchunk1-ps5.pak",ChunkId=40,Type=Main)\n'
           "[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
           '+CustomChunkMapping=(Pattern="game/content/paks/pakchunk2-ps5.pak",ChunkId=30,Type=Main)\n'
           '!CustomChunkMapping=ClearArray\n'
           '+CustomChunkMapping=(Pattern="game/content/paks/pakchunk1-ps5.pak",ChunkId=1,Type=Main)\n'
           '; +CustomChunkMapping=(Pattern="game/content/paks/pakchunk1-ps5.pak",ChunkId=9,Type=Main)\n'
           '# +CustomChunkMapping=(Pattern="game/content/paks/pakchunk1-ps5.pak",ChunkId=11,Type=Main)\n'
           '+CustomChunkMapping=(Pattern="game/content/paks/pakchunk3-ps5.pak",ChunkId=20,Type=Main)\n'
           '-CustomChunkMapping=(Pattern="game/content/paks/pakchunk3-ps5.pak",ChunkId=20,Type=Main)\n').encode()
    src = r.work / "ue_syntax"; shutil.rmtree(src, ignore_errors=True)
    paks = src / "game" / "content" / "paks"; paks.mkdir(parents=True)
    make_ue_pak(paks / "pakchunk0-ps5.pak", {"Game/Platforms/PS5/Config/PS5Engine.ini": ini})
    for n in (1, 2, 3):
        (paks / f"pakchunk{n}-ps5.pak").write_bytes(os.urandom(100))
    try:
        rc, out = r.run_tool(["ue-chunks", str(src)])
        res = json.loads(out) if rc == 0 else {}
        got = {a["path"]: a["chunk"] for a in res.get("assign", [])}
        want = {"game/content/paks/pakchunk1-ps5.pak": 1, "game/content/paks/pakchunk2-ps5.pak": 2,
                "game/content/paks/pakchunk3-ps5.pak": 3}
        r.check("ue.syntax.assign", got == want and res.get("chunks") == 4 and len(res.get("mappings", [])) == 1,
                "comments, removals, a cleared list and other sections leave one mapping", f"{got} {out[:300]}")
    finally:
        shutil.rmtree(src, ignore_errors=True)


def _ue_game(r: Runner, name: str, ini: str, paks: dict, extra_inis: dict | None = None) -> Path:
    src = r.work / name
    shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    d = src / "game" / "content" / "paks"; d.mkdir(parents=True)
    inis = {"Game/Platforms/PS5/Config/PS5Engine.ini": ini.encode(), **(extra_inis or {})}
    make_ue_pak(d / "pakchunk0-ps5.pak", {**inis, "Game/Content/data.bin": os.urandom(70000)})
    for fn, size in paks.items():
        (d / fn).write_bytes(os.urandom(size) if size else b"")
    return src


def _ue_build(r: Runner, src: Path, *extra: str) -> tuple[int, str, Path]:
    out = src.with_name(src.name + "_out")
    shutil.rmtree(out, ignore_errors=True); out.mkdir()
    rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                          "--title-id", "PPSA99099", "--mode", "kraken", "--kraken-backend", "builtin", *extra])
    return rc, log, out


def test_rebuild_matches_first_build(r: Runner):
    sec = "[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
    rule = lambda n: f'+CustomChunkMapping=(Pattern="game/content/paks/pakchunk{n}-ps5.pak",ChunkId={n},Type=Main)\n'
    made = []
    try:
        for n in (1, 3, 100):
            src = _ue_game(r, f"ue_rb{n}", sec + "".join(rule(k) for k in range(1, n)),
                           {f"pakchunk{k}-ps5.pak": 300 + k for k in range(1, n)}); made.append(src)
            pkgs = []
            for step in range(3):
                rc, log, out = _ue_build(r, src if step == 0 else pkgs[-1], "--deterministic")
                made.append(out.with_name(f"{out.name}{step}"))
                shutil.rmtree(made[-1], ignore_errors=True); out.rename(made[-1])
                pkg = next(made[-1].glob("*.pkg"), None)
                if rc != 0 or pkg is None:
                    break
                pkgs.append(pkg)
            same = len(pkgs) == 3 and pkgs[0].read_bytes() == pkgs[1].read_bytes() == pkgs[2].read_bytes()
            r.check(f"rebuild.same.{n}", same, f"{n} chunk(s): two rebuilds equal the first build byte for byte",
                    f"built {len(pkgs)}; sizes {[p.stat().st_size for p in pkgs]} {log[-300:]}")
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_playgo_own_set(r: Runner):
    sec = "[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
    rule = lambda n: f'+CustomChunkMapping=(Pattern="game/content/paks/pakchunk{n}-ps5.pak",ChunkId={n},Type=Main)\n'
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    made = []
    pg_names = ("playgo-chunk.dat", "playgo-ficm.dat", "playgo-hash-table.dat")

    def unpack(pkg: Path, tag: str) -> Path:
        x = r.work / f"own_{tag}_x"; made.append(x)
        shutil.rmtree(x, ignore_errors=True)
        r.run_tool(["extract-inner", str(pkg), str(x)])
        return x

    def build(src: Path, tag: str, *extra: str) -> tuple[int, str, Path | None]:
        rc, log, out = _ue_build(r, src, "--deterministic", *extra)
        made.append(out.with_name(out.name + tag)); shutil.rmtree(made[-1], ignore_errors=True); out.rename(made[-1])
        return rc, log, next(made[-1].glob("*.pkg"), None)

    def chunks(x: Path) -> int:
        d = (x / "sce_sys" / "playgo-chunk.dat").read_bytes() if (x / "sce_sys" / "playgo-chunk.dat").is_file() else b""
        return struct.unpack_from("<H", d, 0x0A)[0] if len(d) > 0x10 else 0

    try:
        game = _ue_game(r, "own_game", sec + rule(1) + rule(2), {"pakchunk1-ps5.pak": 300, "pakchunk2-ps5.pak": 400})
        made.append(game)
        rc, log, a = build(game, "a")
        if not r.check("own.official.build", rc == 0 and a is not None, "built", log[-300:]):
            return
        own_a = json.loads(r.run_tool(["playgo-own", str(a)])[1] or "{}")
        rc, log, a2 = build(a, "a2")
        r.check("own.official", own_a.get("own") is False and own_a.get("official") is True
                and not _pr.playgo_generated(a) and a2 is not None
                and a2.read_bytes() == a.read_bytes(),
                "our official layout is not the game's own set and is laid out anew, byte for byte the same",
                f"{own_a} rebuild={a2 is not None and a2.read_bytes() == a.read_bytes()}")

        rc, log, lib = build(game, "lib", "--playgo-layout", "library", "--playgo-chunks", "1")
        x1 = unpack(lib, "one") if lib else None
        rc, log, p1 = build(x1, "one") if x1 else (1, "", None)
        r.check("own.one-chunk-real-map", p1 is not None and chunks(unpack(p1, "one_b")) == 3
                and "not the game's own" in log,
                "a 1-chunk set with a real file map gets the 3 chunks the mapping needs", log[-300:])

        if x1:
            ht = bytearray((x1 / "sce_sys" / "playgo-hash-table.dat").read_bytes()[:56])
            struct.pack_into("<I", ht, 12, 0); struct.pack_into("<I", ht, 36, 0)
            (x1 / "sce_sys" / "playgo-hash-table.dat").write_bytes(bytes(ht))
            (x1 / "sce_sys" / "playgo-ficm.dat").write_bytes(struct.pack("<IIII", 1, 0, 0x10, 0))
        rc, log, p2 = build(x1, "empty") if x1 else (1, "", None)
        r.check("own.empty-hash-table", p2 is not None and chunks(unpack(p2, "empty_b")) == 3 and "no file map" in log,
                "a set with an empty hash table is laid out anew with the mapping's chunks", log[-300:])

        rc, log, lib3 = build(game, "lib3", "--playgo-layout", "library", "--playgo-chunks", "3")
        x3 = unpack(lib3, "three") if lib3 else None
        rc, log, p3 = build(x3, "three") if x3 else (1, "", None)
        r.check("own.library-three-chunks", p3 is not None and "every file in chunk 0" in log and a is not None
                and (unpack(p3, "three_b") / "sce_sys" / "playgo-ficm.dat").read_bytes()
                == (unpack(a, "three_a") / "sce_sys" / "playgo-ficm.dat").read_bytes(),
                "a 3-chunk set with every file in chunk 0 is laid out anew in the official layout", log[-300:])

        xa = unpack(a, "real")
        f = bytearray((xa / "sce_sys" / "playgo-ficm.dat").read_bytes())
        ids = [struct.unpack_from("<H", f, 16 + 2 * i)[0] for i in range((len(f) - 16) // 2)]
        swap = {1: 2, 2: 1}
        for i, v in enumerate(ids):
            struct.pack_into("<H", f, 16 + 2 * i, swap.get(v, v))
        (xa / "sce_sys" / "playgo-ficm.dat").write_bytes(bytes(f))
        rc, log, p4 = build(xa, "real")
        x4 = unpack(p4, "real_b") if p4 else None
        r.check("own.real-set-kept", p4 is not None and x4 is not None and (x4 / "sce_sys" / "playgo-ficm.dat").read_bytes() == bytes(f)
                and "the game's own PlayGo set" in log and not _pr.playgo_generated(p4),
                "a real set with its own assignment is kept", log[-300:])

        xb = unpack(a, "stale")
        (xb / "extra.bin").write_bytes(os.urandom(1000))
        rc, log, p5 = build(xb, "stale")
        r.check("own.stale-file-list", p5 is not None and "no file map for this image" in log and chunks(unpack(p5, "stale_b")) == 3,
                "a set whose file list no longer fits the image is laid out anew", log[-300:])
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_playgo_chunk_order(r: Runner):
    # official layout: file data stable-sorted by chunk, so chunk 0 is head + tail and every other chunk one range
    sec = "[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
    rules = "".join(f'+CustomChunkMapping=(Pattern="game/content/paks/pakchunk{n}-ps5.pak",ChunkId={n},Type=Main)\n'
                    for n in (1, 2, 3)) + ('+CustomChunkMapping=(Pattern="game/movies/*",ChunkId=2,Type=Main)\n'
                                           '+CustomChunkMapping=(Pattern="game/lang/*",ChunkId=4,Type=Main)\n')
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    made = []

    def ranges_per_chunk(pkg: Path, tag: str) -> tuple[list[int], dict]:
        x = r.work / f"order_{tag}_x"; made.append(x); shutil.rmtree(x, ignore_errors=True)
        mf = r.work / f"order_{tag}.txt"; made.append(mf)
        mf.write_text("sce_sys/playgo-chunk.dat\nsce_sys/playgo-ficm.dat\nsce_sys/playgo-hash-table.dat\n", encoding="utf-8")
        r.run_tool(["extract-inner", str(pkg), str(x), "--members", str(mf)])
        rd = lambda n: (x / "sce_sys" / n).read_bytes() if (x / "sce_sys" / n).is_file() else b""
        d = rd("playgo-chunk.dat")
        if len(d) < 0x100:
            return [], {"errors": ["no playgo-chunk.dat"], "warnings": []}
        n, first = struct.unpack_from("<H", d, 0x0A)[0], struct.unpack_from("<I", d, 0xC0)[0]
        return ([struct.unpack_from("<I", d, first + 32 * c + 4)[0] for c in range(n)],
                _pr.playgo_format_rules(d, rd("playgo-ficm.dat"), rd("playgo-hash-table.dat")))

    def build(src: Path, tag: str, *extra: str) -> tuple[int, str, Path | None]:
        rc, log, out = _ue_build(r, src, "--deterministic", *extra)
        made.append(out.with_name(out.name + tag)); shutil.rmtree(made[-1], ignore_errors=True); out.rename(made[-1])
        return rc, log, next(made[-1].glob("*.pkg"), None)

    try:
        src = _ue_game(r, "order_game", sec + rules, {"pakchunk1-ps5.pak": 90000, "pakchunk2-ps5.pak": 80000,
                                                      "pakchunk3-ps5.pak": 70000, "pakchunk1-ps5.ucas": 60000})
        made.append(src)
        (src / "game" / "movies").mkdir(); (src / "game" / "movies" / "intro.mp4").write_bytes(os.urandom(120000))
        (src / "sce_module").mkdir(exist_ok=True)
        shutil.copy2(src / "eboot.bin", src / "sce_module" / "libextra.prx")
        (src / "zz").mkdir(); (src / "zz" / "late.bin").write_bytes(os.urandom(50000))
        (src / "game" / "lang").mkdir(); shutil.copy2(src / "zz" / "late.bin", src / "game" / "lang" / "same_as_late.bin")
        rc, log, a = build(src, "a")
        if not r.check("order.build", rc == 0 and a is not None, "built", log[-300:]):
            return
        counts, rules_ok = ranges_per_chunk(a, "a")
        r.check("order.ranges", counts == [2, 1, 1, 1, 1] and not rules_ok["errors"] and not rules_ok["warnings"]
                and "stays in PlayGo chunk order" in log,
                "chunk 0 = head + tail, chunks 1..4 one range each (chunk 4 holds only a copy of a chunk-0 file), no rule errors", f"{counts} {rules_ok} {log[-300:]}")
        rc, log2, b = build(src, "b")
        r.check("order.deterministic", b is not None and a.read_bytes() == b.read_bytes(), "two builds byte for byte the same")
        x = r.work / "order_full_x"; made.append(x); shutil.rmtree(x, ignore_errors=True)
        r.run_tool(["extract-inner", str(a), str(x)])
        files = [p.relative_to(src) for p in src.rglob("*") if p.is_file() and p.parts[len(src.parts)] != "sce_sys"]
        bad = [str(f) for f in files if not ((x / f).is_file() and (x / f).read_bytes() == (src / f).read_bytes())]
        r.check("order.content", set(bad) <= {"eboot.bin", str(Path("sce_module") / "libextra.prx")},
                "every file comes back byte for byte (the executables get signed)", f"{len(files)} files, differ: {bad}")
        rc, log3, c = build(a, "c")
        counts_c, _ = ranges_per_chunk(c, "c") if c else ([], {})
        r.check("order.pkg-source", c is not None and counts_c == [2, 1, 1, 1, 1] and c.read_bytes() == a.read_bytes(),
                "a rebuild from the package keeps the order, byte for byte", log3[-300:])
        ff = r.work / "order_img"; made.append(ff); shutil.rmtree(ff, ignore_errors=True); ff.mkdir()
        rc_img, _ = r.run_cli([str(src), str(ff), "--pack", "--overwrite"])
        img = next(ff.glob("*.ffpfsc"), None)
        rc, log4, d = build(img, "d") if img else (1, "no .ffpfsc", None)
        counts_d, _ = ranges_per_chunk(d, "d") if d else ([], {})
        r.check("order.image-source", d is not None and counts_d == [2, 1, 1, 1, 1],
                "a build from an .ffpfsc image keeps the order", log4[-300:])
        rc, log5, e = build(src, "e", "--playgo-layout", "library", "--playgo-chunks", "4")
        r.check("order.library-untouched", e is not None and "stays in PlayGo chunk order" not in log5,
                "the library layout keeps its order", log5[-300:])
        xe = r.work / "order_lib_x"; made.append(xe); shutil.rmtree(xe, ignore_errors=True)
        if e:
            r.run_tool(["extract-inner", str(e), str(xe)])
        tree = lambda root: {str(p.relative_to(root)): p.read_bytes() for p in root.rglob("*")
                             if p.is_file() and not p.relative_to(root).parts[0] == "sce_sys"}
        r.check("order.only-positions", e is not None and tree(x) == tree(xe),
                "the official and the library layout hold the same files, byte for byte")
        plain = r.work / "order_plain"; made.append(plain); shutil.rmtree(plain, ignore_errors=True)
        shutil.copytree(fetch_hbt(r.work / "hbt"), plain)
        rc, log6, f1 = build(plain, "f")
        r.check("order.single-chunk-untouched", f1 is not None and "stays in PlayGo chunk order" not in log6,
                "a one-chunk game is laid out as before", log6[-300:])
    finally:
        for d_ in made:
            if d_.is_dir():
                shutil.rmtree(d_, ignore_errors=True)
            else:
                d_.unlink(missing_ok=True)


def test_playgo_coverage_shapes(r: Runner):
    # ranges that cover more than the image start on a console (an original package had 82 MiB more): a warning;
    # ranges that cover less stay an error
    src = r.work / "cover_src"; out = r.work / "cover_out"
    for d in (src, out):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    try:
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("cover.build", rc == 0 and pkg is not None, "built", log[-300:]):
            return
        good = pkg.read_bytes()
        at = good.find(b"plgx")
        o4 = struct.unpack_from("<I", good, at + 0xC0 + 3 * 8)[0]
        n_m = struct.unpack_from("<I", good, at + 0x20)[0]
        last = at + o4 + 16 * (n_m - 1) + 8
        size = struct.unpack_from("<Q", good, last)[0]
        rows = {}
        for tag, new_size in (("more", size + 0x50000), ("less", size - 0x10000)):
            data = bytearray(good)
            struct.pack_into("<Q", data, last, new_size)
            pkg.write_bytes(bytes(data))
            rc, outj = r.run_tool(["validate", str(pkg), "--json"])
            got = {c["Check"]: c for c in json.loads(outj).get("results", [])} if outj.strip().startswith("{") else {}
            rows[tag] = got.get("cnt.playgo-layout", {})
        pkg.write_bytes(good)
        r.check("cover.more-is-warn", rows["more"].get("Level") == "warn" and "more than the image" in rows["more"].get("Message", ""),
                "ranges past the image are a warning", str(rows["more"]))
        r.check("cover.less-is-fail", rows["less"].get("Level") == "fail" and "less than the image" in rows["less"].get("Message", ""),
                "ranges short of the image stay an error", str(rows["less"]))
    finally:
        for d in (src, out):
            shutil.rmtree(d, ignore_errors=True)


def test_dedup_switch(r: Runner):
    # many small shared blocks push a ublock past 32 block entries; the default build inserts 256 KiB pads,
    # --no-dedup (or PKGTOOL_NO_DEDUP=1) stores the blocks again
    import random
    rnd = random.Random(7)
    src = r.work / "dedup_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    (src / "data").mkdir()
    same_block = rnd.randbytes(4096)
    names = []
    for i in range(300):
        for kind, data in (("a", same_block), ("b", rnd.randbytes(4096))):
            n = f"f{i:03d}{kind}.bin"
            (src / "data" / n).write_bytes(data)
            names.append(n)
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099", "--kraken-backend", "builtin",
           "--deterministic"]
    made = [src]
    try:
        results = {}
        for tag, extra, env in (("default", [], None), ("flag", ["--no-dedup"], None), ("env", [], "1")):
            out = r.work / f"dedup_{tag}"; shutil.rmtree(out, ignore_errors=True); out.mkdir(); made.append(out)
            old = os.environ.pop("PKGTOOL_NO_DEDUP", None)
            if env:
                os.environ["PKGTOOL_NO_DEDUP"] = env
            try:
                rc, log = r.run_tool(["build", str(src), str(out), *ids, *extra])
            finally:
                os.environ.pop("PKGTOOL_NO_DEDUP", None)
                if old is not None:
                    os.environ["PKGTOOL_NO_DEDUP"] = old
            pkg = next(out.glob("*.pkg"), None)
            rcv, vout = r.run_tool(["validate", str(pkg)]) if pkg else (1, "")
            rcb, bout = r.run_tool(["verify-blocks", str(pkg)]) if pkg else (1, "")
            x = r.work / f"dedup_{tag}_x"; shutil.rmtree(x, ignore_errors=True); made.append(x)
            if pkg:
                r.run_tool(["extract-inner", str(pkg), str(x)])
            same = all((x / "data" / n).is_file() and (x / "data" / n).read_bytes() == (src / "data" / n).read_bytes()
                       for n in names)
            results[tag] = (rc, pkg, log, rcv, '"bad":0' in bout.replace(" ", ""), same)
        rc, pkg, log, rcv, blocks_ok, same = results["default"]
        rcn, nout = r.run_tool(["naps-check", str(pkg)]) if pkg else (1, "")
        naps = json.loads(nout) if nout.strip().startswith("{") else {}
        r.check("dedup.pads", rc == 0 and pkg is not None and "256 KiB pad(s) keep a ublock at 32" in log
                and "Inner block deduplication: reused" in log and "[WARN] Inner layout" not in log
                and naps.get("MaxEntries", 99) <= 32 and naps.get("OutOfOrder") == 0 and rcv == 0 and blocks_ok and same,
                "sharing stays on, pads keep every ublock at 32 entries or fewer, the package checks out",
                f"{naps} {log[-300:]}")
        if pkg is not None and results["flag"][1] is not None:
            r.check("dedup.pads-smaller", pkg.stat().st_size < results["flag"][1].stat().st_size,
                    "the padded package with sharing is smaller than the one without",
                    f"{pkg.stat().st_size} vs {results['flag'][1].stat().st_size}")
        for tag in ("flag", "env"):
            rc, pkg, log, rcv, blocks_ok, same = results[tag]
            r.check(f"dedup.off-{tag}", rc == 0 and pkg is not None and "--no-dedup: identical blocks are stored again" in log
                    and "selected original" in log and "[WARN] Inner layout" not in log and "Inner block deduplication: reused" not in log
                    and rcv == 0 and blocks_ok and same,
                    "no shared blocks, the original plan, valid and byte for byte the same files", log[-400:])
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_kept_set_guard(r: Runner):
    # a game's own set whose files alternate between chunks would be split into many ranges by our data order:
    # it is laid out anew with every file in chunk 0
    sec = "[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
    rule = lambda n: f'+CustomChunkMapping=(Pattern="game/content/paks/pakchunk{n}-ps5.pak",ChunkId={n},Type=Main)\n'
    made = []
    try:
        game = _ue_game(r, "guard_game", sec + rule(1) + rule(2), {"pakchunk1-ps5.pak": 300, "pakchunk2-ps5.pak": 400})
        made.append(game)
        for i in range(40):
            (game / "game" / f"extra{i:02d}.bin").write_bytes(os.urandom(70000))
        rc, log, out = _ue_build(r, game, "--deterministic"); made.append(out)
        a = next(out.glob("*.pkg"), None)
        x = r.work / "guard_x"; made.append(x); shutil.rmtree(x, ignore_errors=True)
        if a:
            r.run_tool(["extract-inner", str(a), str(x)])
        fp = x / "sce_sys" / "playgo-ficm.dat"
        if not r.check("guard.source", a is not None and fp.is_file(), "built and unpacked", log[-300:]):
            return
        f = bytearray(fp.read_bytes())
        for i in range((len(f) - 16) // 2):
            struct.pack_into("<H", f, 16 + 2 * i, 1 + i % 2)
        fp.write_bytes(bytes(f))
        rc, log, out2 = _ue_build(r, x, "--deterministic"); made.append(out2)
        b = next(out2.glob("*.pkg"), None)
        y = r.work / "guard_y"; made.append(y); shutil.rmtree(y, ignore_errors=True)
        mf = r.work / "guard_pg.txt"; made.append(mf)
        mf.write_text("sce_sys/playgo-chunk.dat\nsce_sys/playgo-ficm.dat\nsce_sys/playgo-hash-table.dat\n", encoding="utf-8")
        if b:
            r.run_tool(["extract-inner", str(b), str(y), "--members", str(mf)])
        rd = lambda n: (y / "sce_sys" / n).read_bytes() if (y / "sce_sys" / n).is_file() else b""
        d = rd("playgo-chunk.dat")
        sys.path.insert(0, str(BACKEND))
        import ps5_repair as _pr
        n = struct.unpack_from("<H", d, 0x0A)[0] if len(d) > 0x100 else 0
        first = struct.unpack_from("<I", d, 0xC0)[0] if n else 0
        ranges = [struct.unpack_from("<I", d, first + 32 * i + 4)[0] for i in range(n)]
        rules = _pr.playgo_format_rules(d, rd("playgo-ficm.dat"), rd("playgo-hash-table.dat"), own=True) if d else {"errors": ["none"], "warnings": []}
        rcv, _ = r.run_tool(["validate", str(b)]) if b else (1, "")
        r.check("guard.own-order", b is not None and "the game's own PlayGo set" in log and "order of the game's own chunks, laid out by the official writer" in log
                and sorted(rd("playgo-ficm.dat")[16:][i:i + 2] for i in range(0, len(f) - 16, 2)) == sorted(bytes(f)[16:][i:i + 2] for i in range(0, len(f) - 16, 2))
                and sum(ranges) <= n + 1 and not rules["errors"] and not rules["info"] and rcv == 0,
                "the own set is kept, its files lie in chunk order, at most one range per chunk plus the tail",
                f"ranges {ranges} {rules} {log[-300:]}")
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_unreal_layout_guards(r: Runner):
    sec = "[/Script/PS5PlatformEditor.PS5TargetSettings]\n"
    rule = lambda pak, n: f'+CustomChunkMapping=(Pattern="game/content/paks/{pak}",ChunkId={n},Type=Main)\n'
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    made = []
    try:
        src = _ue_game(r, "ue_empty", sec + rule("pakchunk0-ps5.pak", 0),
                       {"pakchunk2-ps5.pak": 0, "pakchunk2-ps5.ucas": 0, "pakchunk2-ps5.utoc": 0})
        made.append(src)
        rc, log, out = _ue_build(r, src); made.append(out)
        pkg = next(out.glob("*.pkg"), None)
        x = r.work / "ue_empty_x"; made.append(x)
        mf = r.work / "ue_empty.txt"
        mf.write_text("sce_sys/playgo-chunk.dat\nsce_sys/playgo-ficm.dat\nsce_sys/playgo-hash-table.dat\n", encoding="utf-8")
        if pkg: r.run_tool(["extract-inner", str(pkg), str(x), "--members", str(mf)])
        dat = (x / "sce_sys" / "playgo-chunk.dat").read_bytes() if (x / "sce_sys" / "playgo-chunk.dat").exists() else b""
        n = struct.unpack_from("<H", dat, 0x0A)[0] if len(dat) > 0x10 else 0
        r.check("ue.guard.empty-paks", rc == 0 and "left out 3 empty pak file(s)" in log and n == 1,
                "3 empty pak files left out, 1 chunk from the files with data", f"rc={rc} chunks={n} {log[-300:]}")
        src = _ue_game(r, "ue_explicit", sec + rule("pakchunk1-ps5.pak", 5), {"pakchunk1-ps5.pak": 400}); made.append(src)
        rc, log, out = _ue_build(r, src, "--playgo-layout", "official", "--playgo-chunks", "3"); made.append(out)
        r.check("ue.guard.explicit-count", rc != 0 and "--playgo-chunks 3 is too few" in log and "[inner]" not in log
                and not any(out.glob("*.pkg")), "refused before the image", log[-300:])
        src = _ue_game(r, "ue_big", sec + rule("pakchunk1-ps5.pak", 1000), {"pakchunk1-ps5.pak": 400}); made.append(src)
        rc, log, out = _ue_build(r, src); made.append(out)
        r.check("ue.guard.chunk-1000", rc != 0 and "the format allows 0..999" in log and "[inner]" not in log,
                "ChunkId 1000 refused early", log[-300:])
        src = _ue_game(r, "ue_huge", sec + rule("pakchunk1-ps5.pak", 1), {"pakchunk1-ps5.pak": 400,
                       "pakchunk99999999999-ps5.pak": 400}); made.append(src)
        rc, log, out = _ue_build(r, src); made.append(out)
        r.check("ue.guard.huge-pak-name", rc != 0 and "the format allows 0..999" in log and "[inner]" not in log
                and "OverflowException" not in log, "an overflowing pak number refused early", log[-300:])
        src = _ue_game(r, "ue_layers", sec + rule("pakchunk1-ps5.pak", 1), {"pakchunk1-ps5.pak": 400},
                       extra_inis={"Game/Config/DefaultEngine.ini": (sec + rule("pakchunk1-ps5.pak", 7)).encode()}); made.append(src)
        rc, out_txt = r.run_tool(["ue-chunks", str(src)])
        got = {a["path"]: a["chunk"] for a in json.loads(out_txt).get("assign", [])} if rc == 0 else {}
        r.check("ue.guard.config-layers", got.get("game/content/paks/pakchunk1-ps5.pak") == 1,
                "game platform config after game default", out_txt[:300])
        src = _ue_game(r, "ue_repack", sec + rule("pakchunk1-ps5.pak", 1) + rule("pakchunk2-ps5.pak", 2),
                       {"pakchunk1-ps5.pak": 400, "pakchunk2-ps5.pak": 400}); made.append(src)
        rc, log, out = _ue_build(r, src); made.append(out)
        pkg = next(out.glob("*.pkg"), None)
        x = r.work / "ue_repack_x"; made.append(x)
        if pkg: r.run_tool(["extract-inner", str(pkg), str(x)])
        rc2, log2, out2 = _ue_build(r, x); made.append(out2)
        r.check("ue.guard.repack-official", rc == 0 and rc2 == 0 and "official layout: every file" in log2
                and "the game's own PlayGo set" not in log2, "repack keeps the official layout", log2[-300:])
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_unpackable_names(r: Runner):
    made = []
    try:
        src = r.work / "names_case"; shutil.rmtree(src, ignore_errors=True)
        shutil.copytree(fetch_hbt(r.work / "hbt"), src); made.append(src)
        (src / "data").mkdir()
        (src / "data" / "Readme.txt").write_bytes(b"a")
        (src / "data" / "README.TXT").write_bytes(b"b")
        if len(list((src / "data").iterdir())) == 2:
            rc, log, out = _ue_build(r, src); made.append(out)
            r.check("names.case-clash", rc != 0 and "differ only in letter case" in log and "[inner]" not in log,
                    "case-only clash refused early", log[-300:])
        else:
            print("  [skip]  names.case-clash: the work folder's file system ignores case")
        if os.name != "nt":
            src = r.work / "names_backslash"; shutil.rmtree(src, ignore_errors=True)
            shutil.copytree(fetch_hbt(r.work / "hbt"), src); made.append(src)
            (src / "a\\b.txt").write_bytes(b"x")
            rc, log, out = _ue_build(r, src); made.append(out)
            r.check("names.backslash", rc != 0 and "backslash" in log and "[inner]" not in log,
                    "a backslash in a name refused early", log[-300:])
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_non_ascii_names(r: Runner):
    import unicodedata
    names = {"data/café.txt": b"nfc", unicodedata.normalize("NFD", "data/thé.txt"): b"nfd",
             "data/ä.txt": b"A", "data/ö.txt": b"O", "data/日本/語.bin": os.urandom(70000),
             "data/\U0001F600 smile.dat": b"emoji", "data/ lead.txt": b"lead"}
    if os.name != "nt":
        names["data/trail.txt "] = b"trail"
    src = r.work / "names_utf8"; out = r.work / "names_utf8_out"; x = r.work / "names_utf8_x"
    for d in (src, out, x):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    for rel, data in names.items():
        (src / rel).parent.mkdir(parents=True, exist_ok=True)
        (src / rel).write_bytes(data)
    try:
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--mode", "kraken", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("names.utf8.build", rc == 0 and pkg is not None, "built", log[-300:]):
            return
        rc, lst = r.run_tool(["list-inner", str(pkg)])
        listed = {e["path"] for e in json.loads(lst).get("entries", [])} if rc == 0 else set()
        want = {os.fsdecode(os.fsencode(str((src / rel).relative_to(src)))).replace(os.sep, "/") for rel in names}
        r.check("names.utf8.listed", want <= listed, "every name listed as written", f"missing {sorted(want - listed)}")
        r.check("names.utf8.warned", "[warn]" in log and "outside printable ASCII" in log and "kept as given" in log,
                "the build warns about names outside the official set and keeps them", log[-400:])
        rc, out = r.run_tool(["validate", str(pkg), "--json"])
        rows = {c["Check"]: c["Level"] for c in json.loads(out).get("results", [])} if out.strip().startswith("{") else {}
        r.check("names.utf8.validate", rows.get("inner.name-chars") == "warn"
                and rows.get("inner.name-form") == ("warn" if os.name != "nt" else None)
                and not any(k.startswith("inner.name") and v == "fail" for k, v in rows.items()),
                "validate warns about the names, no error", str({k: v for k, v in rows.items() if k.startswith("inner.")}))
        rc, _ = r.run_tool(["extract-inner", str(pkg), str(x)])
        same = rc == 0 and all((x / rel).is_file() and (x / rel).read_bytes() == data for rel, data in names.items())
        r.check("names.utf8.extract", same, "every file back under its own name with its own bytes", f"rc={rc}")
        spaced = [rel for rel in names if rel.rsplit("/", 1)[-1] != rel.rsplit("/", 1)[-1].strip()]
        members = r.work / "names_utf8_members.txt"
        members.write_text("".join(f"{rel}\n" for rel in spaced), encoding="utf-8")
        shutil.rmtree(x, ignore_errors=True)
        rc, _ = r.run_tool(["extract-inner", str(pkg), str(x), "--members", str(members)])
        same = rc == 0 and all((x / rel).is_file() and (x / rel).read_bytes() == names[rel] for rel in spaced)
        r.check("names.spaces.members", same, "names with outer spaces extract by --members", f"rc={rc}")
        members.unlink(missing_ok=True)
    finally:
        for d in (src, out, x):
            shutil.rmtree(d, ignore_errors=True)


def test_name_limits(r: Runner):
    # the format's name rules: over 255 bytes and names that differ only in A-Z case are errors, the rest warnings
    cjk = "\u3042"
    deep = lambda tag, n: "/".join(f"{tag}{i}" for i in range(n))
    p999 = "/".join(["x" * 99] * 10)[:999]
    lines = [f"ok/{cjk * 85}", f"ok/{cjk * 85}b", "Data/Foo.bin", "Data/foo.bin", "Data/bar.bin", "w/a:b", "w/end.",
             "w/end ", "w/...", "w/\u00e4", p999, p999 + "z", deep("d", 32) + "/", deep("e", 33) + "/", deep("f", 32) + "/file"]
    lst = r.work / "name_rules.txt"
    lst.write_text("\n".join(lines) + "\n", encoding="utf-8")
    rc, out = r.run_tool(["name-rules", str(lst)])
    got = sorted((f["level"], f["rule"], f["path"]) for f in json.loads(out)) if out.strip().startswith("[") else []
    want = sorted([("warn", "name-chars", f"ok/{cjk * 85}"), ("fail", "name-length", f"ok/{cjk * 85}b"),
                   ("warn", "name-chars", f"ok/{cjk * 85}b"), ("fail", "name-case", "Data/Foo.bin"),
                   ("warn", "name-chars", "w/a:b"), ("warn", "name-form", "w/end."), ("warn", "name-form", "w/end "),
                   ("warn", "name-form", "w/..."), ("warn", "name-chars", "w/\u00e4"), ("warn", "path-length", p999 + "z"),
                   ("warn", "path-depth", deep("e", 33))])
    r.check("names.rules", rc == 1 and got == want, "255 bytes and 999 path bytes pass, 256 and 1000 do not",
            f"rc={rc} extra={sorted(set(got) - set(want))} missing={sorted(set(want) - set(got))}")
    lst.unlink(missing_ok=True)
    src = r.work / "names_bad"; out_dir = r.work / "names_bad_out"
    for d in (src, out_dir):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out_dir.mkdir()
    made = []
    for rel in (f"data/{cjk * 86}.bin", "data/Twin.bin", "data/twin.bin"):
        try:
            (src / rel).parent.mkdir(parents=True, exist_ok=True)
            (src / rel).write_bytes(rel.encode())
            made.append(rel)
        except OSError:
            pass
    on_disk = {p.name for p in (src / "data").iterdir()} if (src / "data").is_dir() else set()
    long_ok = f"{cjk * 86}.bin" in on_disk
    twins_ok = {"Twin.bin", "twin.bin"} <= on_disk
    try:
        if not (long_ok or twins_ok):
            print("  (this file system holds neither a 262-byte name nor case-only twins; the build refusal is not run here)")
            return
        rc, log = r.run_tool(["build", str(src), str(out_dir), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--kraken-backend", "builtin"])
        r.check("names.build-refused", rc == 5 and not any(out_dir.glob("*.pkg")) and "nothing was built" in log
                and (("262 bytes" in log) if long_ok else True) and (("differ only in letter case" in log) if twins_ok else True),
                "the build stops before any work and names the path", log[-400:])
    finally:
        for d in (src, out_dir):
            shutil.rmtree(d, ignore_errors=True)


def test_extract_outer_default(r: Runner):
    src = r.work / "outer_src"; out = r.work / "outer_out"; x = r.work / "outer_x"
    for d in (src, out, x):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    try:
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("outer.build", rc == 0 and pkg is not None, "built", log[-300:]):
            return
        rc, log = r.run_tool(["extract-outer", str(pkg), str(x)])
        files = [p for p in x.rglob("*") if p.is_file()]
        r.check("outer.extract.default", rc == 0 and any(p.name == "pfs_image.dat" and p.stat().st_size > 0 for p in files),
                "extract-outer without flags writes the outer files", f"rc={rc} files={[p.name for p in files]} {log[-200:]}")
    finally:
        for d in (src, out, x):
            shutil.rmtree(d, ignore_errors=True)


def test_header_and_tail_damage(r: Runner):
    src = r.work / "hdr_src"; out = r.work / "hdr_out"
    for d in (src, out):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    try:
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("hdr.build", rc == 0 and pkg is not None, "built", log[-300:]):
            return
        good = pkg.read_bytes()
        rc, _ = r.run_tool(["validate", str(pkg)])
        r.check("hdr.clean", rc == 0, "the undamaged package validates", f"rc={rc}")
        cnt = struct.unpack_from("<Q", good, 0x58)[0]
        tail = good.rfind(b"PK\x03\x04", cnt)
        spots = {"fih.0x4": 0x4, "fih.0x20": 0x20, "fih.0x40": 0x40, "fih.0x77": 0x77, "fih.0x100": 0x100,
                 "si.data": tail + 30 + sum(struct.unpack_from("<HH", good, tail + 26)) + 2}
        bad = out / "flipped.pkg"
        for name, off in spots.items():
            data = bytearray(good); data[off] ^= 0x01
            bad.write_bytes(data)
            rc, log = r.run_tool(["validate", str(bad)])
            rc2, log2 = r.run_tool(["verify-blocks", str(bad)])
            r.check(f"hdr.{name}", rc != 0 and rc2 != 0 and "damaged" in log and "damaged" in log2,
                    f"a flip at 0x{off:X} fails validate and verify-blocks",
                    f"validate rc={rc} verify-blocks rc={rc2} {log2[-200:]}")
        bad.unlink(missing_ok=True)
    finally:
        for d in (src, out):
            shutil.rmtree(d, ignore_errors=True)


def test_damaged_blocks_refused(r: Runner):
    src = r.work / "damage_src"; out = r.work / "damage_out"
    for d in (src, out):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    (src / "data").mkdir()
    (src / "data" / "rand.bin").write_bytes(os.urandom(3 << 20))
    made = [src, out]
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"]
    try:
        rc, log = r.run_tool(["build", str(src), str(out), *ids, "--mode", "kraken", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("damage.build", rc == 0 and pkg is not None, "built", log[-300:]):
            return
        bad = out / "damaged.pkg"
        data = bytearray(pkg.read_bytes())
        data[0x10000 + 0x100000 + 0x1234] ^= 0x08
        bad.write_bytes(bytes(data))
        rc, vb = r.run_tool(["verify-blocks", str(bad)])
        r.check("damage.verify-blocks", rc != 0 and '"bad":1' in vb, "verify-blocks finds the block", vb[-200:])
        msg = "does not match its checksum"
        x = r.work / "damage_x"; made.append(x)
        rc, log = r.run_tool(["extract-inner", str(bad), str(x)])
        r.check("damage.extract", rc != 0 and msg in log, "a full extract stops at the damaged block", log[-300:])
        mf = r.work / "damage_members.txt"; mf.write_text("data/rand.bin\n", encoding="utf-8")
        x2 = r.work / "damage_x2"; made.append(x2)
        rc, log = r.run_tool(["extract-inner", str(bad), str(x2), "--members", str(mf)])
        r.check("damage.extract-members", rc != 0 and msg in log, "extracting the file stops", log[-300:])
        rc, info = r.run_tool(["inspect", str(pkg), "--json"])
        doc = json.loads(info) if rc == 0 else {}
        cnt = doc.get("fih", {}).get("embedded_cnt_off", 0)
        icon_id = next((e["id"] for e in doc.get("entries", []) if e.get("name") == "icon0.dds"), None)
        cnt_bad = out / "cnt_damaged.pkg"
        d2 = bytearray(pkg.read_bytes())
        count, table = struct.unpack_from(">I", d2, cnt + 0x10)[0], struct.unpack_from(">I", d2, cnt + 0x18)[0]
        for k in range(count):
            eid, _, _, _, off, size = struct.unpack_from(">6I", d2, cnt + table + 32 * k)
            if icon_id is not None and eid == int(str(icon_id), 0) if isinstance(icon_id, str) else eid == icon_id:
                d2[cnt + off + size // 2] ^= 0x10
                break
        cnt_bad.write_bytes(bytes(d2))
        x3 = r.work / "damage_x3"; made.append(x3)
        rc, log = r.run_tool(["extract-inner", str(cnt_bad), str(x3)])
        r.check("damage.cnt-entry", rc != 0 and "icon0.dds" in log and "do not match the digests" in log,
                "a damaged CNT entry stops the extract, named", log[-300:])
        for label, extra in (("reuse", []), ("no-reuse", ["--no-block-reuse"]), ("deterministic", ["--deterministic"])):
            o = r.work / f"damage_rb_{label}"; shutil.rmtree(o, ignore_errors=True); o.mkdir(); made.append(o)
            rc, log = r.run_tool(["build", str(bad), str(o), *ids, "--mode", "kraken", *extra])
            r.check(f"damage.rebuild-{label}", rc != 0 and msg in log and not any(o.glob("*.pkg")),
                    "a rebuild from the damaged package stops, no package", log[-300:])
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_cut_package_refused(r: Runner):
    src = r.work / "cut_src"; out = r.work / "cut_out"
    for d in (src, out):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    made = [src, out]
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"]
    try:
        rc, log = r.run_tool(["build", str(src), str(out), *ids, "--mode", "kraken", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        if not r.check("cut.build", rc == 0 and pkg is not None, "built", log[-300:]):
            return
        rc, v = r.run_tool(["validate", str(pkg), "--json"])
        r.check("cut.whole-passes", rc == 0 and '"package.tail"' in v, "an untouched package passes the tail check", v[-300:])
        data = pkg.read_bytes()
        for cut in (1, 4096):
            bad = out / f"cut{cut}.pkg"
            bad.write_bytes(data[:-cut])
            rc_v, v = r.run_tool(["validate", str(bad)])
            rc_b, b = r.run_tool(["verify-blocks", str(bad)])
            x = r.work / f"cut_x{cut}"; made.append(x)
            rc_x, xl = r.run_tool(["extract-inner", str(bad), str(x)])
            o = r.work / f"cut_rb{cut}"; shutil.rmtree(o, ignore_errors=True); o.mkdir(); made.append(o)
            rc_r, rl = r.run_tool(["build", str(bad), str(o), *ids])
            r.check(f"cut.minus-{cut}", rc_v != 0 and "package.tail" in v and rc_b != 0 and rc_x != 0 and "ends early" in xl
                    and rc_r != 0 and not any(o.glob("*.pkg")),
                    "validate, verify-blocks, extract and rebuild refuse it", f"{rc_v} {rc_b} {rc_x} {rc_r} {xl[-200:]}")
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_empty_folders_extracted(r: Runner):
    src = r.work / "emptydirs_src"; out = r.work / "emptydirs_out"; x = r.work / "emptydirs_x"
    for d in (src, out, x):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    for d in ("data/empty_dir", "data/nested/empty_too"):
        (src / d).mkdir(parents=True)
    try:
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--mode", "kraken", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        rc2, _ = r.run_tool(["extract-inner", str(pkg), str(x)]) if pkg else (1, "")
        r.check("emptydirs.extract", rc == 0 and rc2 == 0 and (x / "data" / "empty_dir").is_dir()
                and (x / "data" / "nested" / "empty_too").is_dir(), "a full extract recreates empty folders", log[-200:])
    finally:
        for d in (src, out, x):
            shutil.rmtree(d, ignore_errors=True)


def test_build_refuses_invalid_games(r: Runner):
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"]
    cases = [
        ("no-eboot", dict(with_eboot=False), [], "no eboot.bin"),
        ("no-sce_sys", dict(with_icon=False, with_param=False), [], "no sce_sys/icon0.png"),
        ("empty", dict(with_icon=False, with_param=False, with_eboot=False), [], "no eboot.bin"),
        ("param-empty", dict(), [], "has no contentId"),
        ("content-id", dict(), ["--content-id", "EP1234-PPSA12345_00-OTHERGAME0000000"], "differs from param.json"),
        ("title-id", dict(), ["--title-id", "PPSA11111"], "differs from param.json"),
        ("version", dict(), ["--version", "02.500.000"], "differs from param.json"),
        ("title-id-format", dict(), ["--title-id", "PPSA9909X"], "is not four capital letters"),
        ("level", dict(), ["--level", "99"], "from 0 to 13"),
    ]
    made = []
    try:
        for name, synth, extra, want in cases:
            src = make_synth_folder(r.work / f"refuse_{name}", **synth); made.append(src)
            if name == "param-empty":
                (src / "sce_sys" / "param.json").write_text("{}")
            out = r.work / f"refuse_{name}_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir(); made.append(out)
            argv = ["build", str(src), str(out), *ids, "--mode", "kraken"]
            for k in range(0, len(extra), 2):
                if extra[k] in argv:
                    argv[argv.index(extra[k]) + 1] = extra[k + 1]
                else:
                    argv += extra[k:k + 2]
            rc, log = r.run_tool(argv)
            r.check(f"refuse.{name}", rc != 0 and want in log and not any(out.glob("*.pkg")) and "[inner]" not in log,
                    f"refused early: {want}", f"rc={rc} {log[-250:]}")
        src = r.work / "refuse_gen_param"; shutil.rmtree(src, ignore_errors=True)
        shutil.copytree(fetch_hbt(r.work / "hbt"), src); made.append(src)
        (src / "sce_sys" / "param.json").unlink()
        out = r.work / "refuse_gen_param_out"; shutil.rmtree(out, ignore_errors=True); out.mkdir(); made.append(out)
        rc, log = r.run_tool(["build", str(src), str(out), *ids, "--mode", "kraken"])
        pkg = next(out.glob("*.pkg"), None)
        rc2, v = r.run_tool(["validate", str(pkg)]) if pkg else (1, "")
        r.check("refuse.generated-param-validates", rc == 0 and rc2 == 0 and "param.firmware" in v and "is not 0x" not in v,
                "a generated param.json passes validate without the firmware warning", v[-300:])
    finally:
        for d in made:
            shutil.rmtree(d, ignore_errors=True)


def test_unreal_tiny_chunks(r: Runner):
    # small files of several chunks inside one 64 KiB block: the 64 KiB rounding gives every such chunk change a
    # range that lies inside its neighbours; the build's own check and Verify PKGs must accept that layout
    ini = ("[/Script/PS5PlatformEditor.PS5TargetSettings]\n" + "".join(
        f'+CustomChunkMapping=(Pattern="game/content/paks/pakchunk{n}-ps5.pak",ChunkId={n},Type=Main)\n'
        for n in range(7))).encode()
    sys.path.insert(0, str(BACKEND))
    import ps5_repair as _pr
    src = r.work / "ue_tiny_src"; out = r.work / "ue_tiny_out"
    for d in (src, out):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src); out.mkdir()
    paks = src / "game" / "content" / "paks"; paks.mkdir(parents=True)
    make_ue_pak(paks / "pakchunk0-ps5.pak", {"Game/Platforms/PS5/Config/PS5Engine.ini": ini,
                                              "Game/Content/data.bin": os.urandom(70000)})
    for n in range(1, 7):
        (paks / f"pakchunk{n}-ps5.pak").write_bytes(os.urandom(300))
        (paks / f"pakchunk{n}-ps5.ucas").write_bytes(os.urandom(3000))
    for f in (src / "sce_sys").glob("playgo-*"):
        f.unlink()
    try:
        rc, log = r.run_tool(["build", str(src), str(out), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--mode", "kraken", "--kraken-backend", "builtin"])
        pkg = next(out.glob("*.pkg"), None)
        r.check("ue.tiny.build", rc == 0 and pkg is not None and "[FAIL]" not in log and "official layout" in log,
                "tiny chunks build and pass the build's own check", log[-600:])
        if pkg is not None:
            v = _pr.verdict(_pr.examine(pkg))
            bad = [x for x in v["rows"] if x["level"] == "fail"]
            r.check("ue.tiny.package", v["state"] == "ok" and not bad, "the package passes Verify PKGs", f"{v['state']} {bad}")
    finally:
        for d in (src, out):
            shutil.rmtree(d, ignore_errors=True)


def test_source_never_lost(r: Runner):
    # the user's original must stay byte for byte until a checked package is in its place: every way a
    # rebuild or a build can go wrong is forced here and the source compared afterwards
    if os.name == "nt":
        r.check("safety.skipped", True, "POSIX shell wrappers"); return
    src = fetch_hbt(r.work / "hbt")
    lib = r.work / "safety_lib"; shutil.rmtree(lib, ignore_errors=True); lib.mkdir()
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
           "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"]
    rc, log = r.run_cli([str(src), str(lib), "--fpkg-build", str(src), *ids])
    built = next(lib.glob("*.pkg"), None)
    if not r.check("safety.setup", rc == 0 and built is not None, "package built", log[-300:]):
        return
    game = built.with_name("Game.pkg"); built.rename(game)
    before = sha(game)
    hooks = r.work / "safety_hooks"; hooks.mkdir(exist_ok=True)
    (hooks / "sitecustomize.py").write_text(
        "import os, sys\nsys.path.insert(0, %r)\n"
        "if os.environ.get('SAFETY_VALIDATE_RAISES'):\n"
        "    import fpkg\n"
        "    def _boom(*a, **k): raise RuntimeError('validator crashed (test)')\n"
        "    fpkg.validate = _boom\n"
        "if os.environ.get('SAFETY_VERDICT_BAD'):\n"
        "    import ps5_repair\n"
        "    ps5_repair.verdict = lambda *a, **k: {'state': 'problem', 'reasons': ['forced (test)']}\n" % str(BACKEND))
    fail_build = r.work / "failing_build.sh"
    fail_build.write_text(f'#!/bin/sh\nif [ "$1" = build ]; then echo "[error] build died (test)"; exit 1; fi\n'
                          f'exec "{TOOL}" "$@"\n')
    fail_build.chmod(0o755)
    rebuild = [str(game), str(lib), "--to", "pkg", "--rebuild", "--replace-source", "--copy-mode", "keep",
               "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"]
    cases = [("validator-crashes", {"SAFETY_VALIDATE_RAISES": "1"}),
             ("library-check-says-no", {"SAFETY_VERDICT_BAD": "1"}),
             ("build-dies", {"FFPFSC_PKG_TOOL": str(fail_build)})]
    for tag, env in cases:
        e = {**os.environ, **env, "PYTHONPATH": os.pathsep.join([str(hooks), os.environ.get("PYTHONPATH", "")])}
        proc = subprocess.run([sys.executable, "-u", str(CLI), *rebuild], capture_output=True, text=True,
                              timeout=300, env=e)
        out = (proc.stdout or "") + (proc.stderr or "")
        r.check(f"safety.{tag}.original-kept", game.is_file() and sha(game) == before and proc.returncode != 0,
                f"rc={proc.returncode}, Game.pkg unchanged", f"rc={proc.returncode}; {out[-400:]}")
        for p in lib.glob("*.pkg"):
            if p != game:
                p.unlink()
    # a plain build whose check cannot run must fail, so no after-job Delete ever runs on its source
    out2 = r.work / "safety_out"; shutil.rmtree(out2, ignore_errors=True); out2.mkdir()
    e = {**os.environ, "SAFETY_VALIDATE_RAISES": "1",
         "PYTHONPATH": os.pathsep.join([str(hooks), os.environ.get("PYTHONPATH", "")])}
    proc = subprocess.run([sys.executable, "-u", str(CLI), str(src), str(out2), "--fpkg-build", str(src), *ids],
                          capture_output=True, text=True, timeout=300, env=e)
    r.check("safety.unchecked-build-fails", proc.returncode != 0, f"rc={proc.returncode}: the job counts as failed",
            ((proc.stdout or "") + (proc.stderr or ""))[-300:])
    # an older package of the same name in the output stays until the new one passed its check
    older = next(out2.glob("*.pkg"), None)
    if older is not None and "(failed check)" in older.name:
        older.unlink(); older = None
    if older is None:
        r.run_cli([str(src), str(out2), "--fpkg-build", str(src), *ids])
        older = next(out2.glob("*.pkg"), None)
    if r.check("safety.older-output.setup", older is not None, "an older output is there", ""):
        old_sha = sha(older)
        proc = subprocess.run([sys.executable, "-u", str(CLI), str(src), str(out2), "--fpkg-build", str(src), *ids],
                              capture_output=True, text=True, timeout=300, env=e)
        out = (proc.stdout or "") + (proc.stderr or "")
        r.check("safety.older-output-kept", proc.returncode != 0 and older.is_file() and sha(older) == old_sha
                and "stays as it was" in out, f"rc={proc.returncode}, {older.name} unchanged", out[-400:])
        for p in out2.glob("*(failed check)*.pkg"):
            p.unlink()
        rc, log = r.run_cli([str(src), str(out2), "--fpkg-build", str(src), *ids])
        r.check("safety.older-output-replaced-when-checked",
                rc == 0 and sorted(p.name for p in out2.glob("*.pkg")) == [older.name] and "passed every check" in log,
                "a checked package replaces it", f"rc={rc}; {log[-300:]}")
    shutil.rmtree(lib, ignore_errors=True); shutil.rmtree(out2, ignore_errors=True)


def test_roundtrip_byte_for_byte(r: Runner):
    # the conversions must never change a game file: folder -> .ffpfsc -> folder, .ffpfsc -> .pkg -> folder and
    # .pkg -> .pkg -> folder give back every byte outside sce_sys; packing twice gives the same image
    import random as _random
    rnd = _random.Random(11)
    src = r.work / "rt_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    d = src / "data"; d.mkdir()
    (d / "empty.bin").write_bytes(b"")
    for n in (1, 65535, 65536, 65537, 262143, 262144, 262145, 1048575, 1048576, 1048577):
        (d / f"rand_{n}.bin").write_bytes(rnd.randbytes(n))
        (d / f"zero_{n}.bin").write_bytes(bytes(n))
    (d / "mixed.bin").write_bytes((rnd.randbytes(4096) + bytes(4096)) * 600)
    deep = src.joinpath(*[f"level{i}" for i in range(8)]); deep.mkdir(parents=True)
    (deep / ("n" * 200 + ".dat")).write_bytes(rnd.randbytes(5000))
    (src / "empty_dir" / "nested_empty").mkdir(parents=True)        # folders a game ships empty stay
    many = src / "many"; many.mkdir()
    for i in range(2500):
        (many / f"asset_{i:05d}_{'q' * (i % 37)}.bin").write_bytes(rnd.randbytes(rnd.randint(0, 3000)))

    def tree(root, skip_sys=True):
        out = {}
        for p in root.rglob("*"):
            rel = p.relative_to(root).as_posix()
            if p.is_file() and not (skip_sys and rel.startswith("sce_sys/")):
                out[rel] = sha(p)
        return out
    want = tree(src)
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
           "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin", "--fpkg-deterministic"]
    imgs = []
    for tag in ("a", "b"):
        ff = r.work / f"rt_ff_{tag}"; shutil.rmtree(ff, ignore_errors=True); ff.mkdir()
        rc, log = r.run_cli([str(src), str(ff), "--pack", "--overwrite"], env={"SOURCE_DATE_EPOCH": "1700000000"})
        imgs.append(next(ff.glob("*.ffpfsc"), None))
    if not r.check("roundtrip.pack", all(imgs), "packed twice", log[-300:]):
        return
    r.check("roundtrip.pack-deterministic", sha(imgs[0]) == sha(imgs[1]), "the same image both times",
            f"{sha(imgs[0])[:16]} vs {sha(imgs[1])[:16]}")
    up = r.work / "rt_up"; shutil.rmtree(up, ignore_errors=True); up.mkdir()
    r.run_cli([str(imgs[0]), str(up), "--unpack", "--overwrite"])
    roots = [p.parent for p in up.rglob("sce_sys") if p.is_dir()]
    got = tree(roots[0]) if roots else {}
    r.check("roundtrip.empty-folders", bool(roots) and (roots[0] / "empty_dir" / "nested_empty").is_dir(),
            "empty folders packed and unpacked", "empty_dir/nested_empty missing")
    r.check("roundtrip.ffpfsc-unpack", got == want, f"{len(got)} files, every byte the same",
            f"missing {sorted(set(want) - set(got))[:3]} extra {sorted(set(got) - set(want))[:3]} "
            f"differ {[k for k in want if k in got and got[k] != want[k]][:3]}")

    # a raw ELF is fake-signed on purpose (the console runs only a SELF): that one file may change, into a SELF
    raw_elf = {rel for rel in want if (src / rel).read_bytes()[:4] == b"\x7fELF"}

    def pkg_tree(pkg):
        x = r.work / f"rt_x_{pkg.stem}"; shutil.rmtree(x, ignore_errors=True)
        r.run_tool(["extract-inner", str(pkg), str(x)])
        t = tree(x)
        for rel in raw_elf:
            if rel in t and (x / rel).read_bytes()[:4] == b"\x54\x14\xf5\xee":
                t[rel] = want[rel]          # signed as intended
        shutil.rmtree(x, ignore_errors=True)
        return t
    pkgs = []
    for tag in ("a", "b"):
        o = r.work / f"rt_pkg_{tag}"; shutil.rmtree(o, ignore_errors=True); o.mkdir()
        rc, log = r.run_cli([str(imgs[0]), str(o), "--fpkg-build", str(imgs[0]), *ids])
        pkgs.append(next(o.glob("*.pkg"), None))
    if not r.check("roundtrip.pkg-built", all(pkgs), "built twice from the image", log[-300:]):
        return
    r.check("roundtrip.pkg-deterministic", sha(pkgs[0]) == sha(pkgs[1]), "the same package both times",
            f"{sha(pkgs[0])[:16]} vs {sha(pkgs[1])[:16]}")
    got = pkg_tree(pkgs[0])
    r.check("roundtrip.pkg-contents", got == want, f"{len(got)} files, every byte the same",
            f"missing {sorted(set(want) - set(got))[:3]} differ {[k for k in want if k in got and got[k] != want[k]][:3]}")
    # an image whose files are compressed one by one (mkpfs without --no-compress, other tools): the package
    # builder would take the stored bytes, so the app unpacks it first
    pf = r.work / "rt_perfile"; shutil.rmtree(pf, ignore_errors=True); pf.mkdir()
    pfimg = pf / "perfile.ffpfs"
    subprocess.run([sys.executable, "-m", "mkpfs", "pack", "folder", "--raw", "--no-ampr-index",
                    "--no-adjust-output-file-extension", "--version", "PS5", "--inode-bits", "32",
                    "--block-size", "65536", str(src), str(pfimg)], cwd=str(BACKEND), capture_output=True, timeout=600)
    if r.check("roundtrip.perfile-image", pfimg.is_file(), "per-file compressed image made", ""):
        rc5, log5 = r.run_tool(["build", str(pfimg), str(pf),
                                "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099"])
        r.check("roundtrip.perfile-tool-stops", rc5 == 5 and "compressed one by one" in log5
                and not list(pf.glob("*.pkg")), "the tool builds nothing from it", f"rc={rc5}; {log5[-300:]}")
        po = pf / "out"; po.mkdir()
        rc, log = r.run_cli([str(pfimg), str(po), "--fpkg-build", str(pfimg), *ids])
        pp = next(po.glob("*.pkg"), None)
        got = pkg_tree(pp) if pp else {}
        r.check("roundtrip.perfile-unpacked-first", rc == 0 and "cannot take" in log and got == want,
                f"unpacked first, {len(got)} files, every byte the same",
                f"rc={rc} differ {[k for k in want if got.get(k) != want[k]][:3]}; {log[-300:]}")
    shutil.rmtree(pf, ignore_errors=True)
    re_out = r.work / "rt_re"; shutil.rmtree(re_out, ignore_errors=True); re_out.mkdir()
    rc, log = r.run_cli([str(pkgs[0]), str(re_out), "--to", "pkg", "--rebuild", "--copy-mode", "keep", *ids[4:-1]])
    rebuilt = next(re_out.glob("*.pkg"), None)
    got = pkg_tree(rebuilt) if rebuilt else {}
    r.check("roundtrip.pkg-rebuild-contents", "Rebuilding straight" in log and got == want,
            f"{len(got)} files after the in-place rebuild, every byte the same",
            f"rc={rc} missing {sorted(set(want) - set(got))[:3]} differ {[k for k in want if k in got and got[k] != want[k]][:3]}")
    for p in [src, up, re_out] + [r.work / f"rt_ff_{t}" for t in "ab"] + [r.work / f"rt_pkg_{t}" for t in "ab"]:
        shutil.rmtree(p, ignore_errors=True)


def test_planted_junk_never_reaches_an_output(r: Runner):
    # any drive, any OS: OS junk planted in the source must not show up in any result of any route
    sys.path.insert(0, str(REPO))
    src = r.work / "planted_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    (src / "data").mkdir(exist_ok=True)
    (src / "data" / "f000.bin").write_bytes(b"x" * 100)
    for rel in JUNK_PLANTED:
        (src / rel).write_bytes(b"\x00\x05\x16\x07" + b"\x00" * 60)
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
           "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"]

    def pkg_names(pkg):
        rc, listing = r.run_tool(["list-inner", str(pkg)])
        return [e["path"] for e in json.loads(listing).get("entries", [])] if rc == 0 else None

    out = r.work / "planted_pkg"; shutil.rmtree(out, ignore_errors=True); out.mkdir()
    rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src), *ids])
    pkg = next(out.glob("*.pkg"), None); names = pkg_names(pkg) if pkg else None
    r.check("planted.folder-to-pkg", rc == 0 and names and not _junk_in(names), f"{len(names or [])} entries, no junk",
            f"rc={rc}; junk={_junk_in(names or [])}")
    ff = r.work / "planted_ff"; shutil.rmtree(ff, ignore_errors=True); ff.mkdir()
    rc, log = r.run_cli([str(src), str(ff), "--pack", "--overwrite"])
    img = next(ff.glob("*.ffpfsc"), None)
    import cli as _cli
    inner = [e["path"] for e in _cli.list_pfs_image(img)["entries"] if e.get("type") == "file"] if img else None
    r.check("planted.folder-to-ffpfsc", rc == 0 and inner and not _junk_in(inner), f"{len(inner or [])} files, no junk",
            f"rc={rc}; junk={_junk_in(inner or [])}")
    if img is not None:
        out2 = r.work / "planted_img_pkg"; shutil.rmtree(out2, ignore_errors=True); out2.mkdir()
        rc, log = r.run_cli([str(img), str(out2), "--fpkg-build", str(img), *ids])
        p2 = next(out2.glob("*.pkg"), None); n2 = pkg_names(p2) if p2 else None
        r.check("planted.ffpfsc-to-pkg", rc == 0 and n2 and not _junk_in(n2), f"{len(n2 or [])} entries, no junk",
                f"rc={rc}; junk={_junk_in(n2 or [])}")
    if pkg is not None:
        out3 = r.work / "planted_rebuild"; shutil.rmtree(out3, ignore_errors=True); out3.mkdir()
        rc, log = r.run_cli([str(pkg), str(out3), "--to", "pkg", "--rebuild", "--copy-mode", "keep",
                             "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
        p3 = next(out3.glob("*.pkg"), None); n3 = pkg_names(p3) if p3 else None
        r.check("planted.pkg-to-pkg", rc == 0 and n3 and not _junk_in(n3), f"{len(n3 or [])} entries, no junk",
                f"rc={rc}; junk={_junk_in(n3 or [])}; {log[-300:]}")
    for d in (src, out, ff, r.work / "planted_img_pkg", r.work / "planted_rebuild"):
        shutil.rmtree(d, ignore_errors=True)


def test_exfat_stage_builds_clean(r: Runner):
    # the user's temp and game drives are exFAT: macOS writes a ._ file next to everything there.
    # Every build route runs on a real exFAT volume and the package must hold no OS junk
    if sys.platform != "darwin":
        r.check("exfat.skipped", True, "macOS only (hdiutil)"); return
    vol = r.work / "exfat_vol"; dmg = r.work / "exfat.dmg"
    shutil.rmtree(vol, ignore_errors=True); dmg.unlink(missing_ok=True)
    made = subprocess.run(["hdiutil", "create", "-size", "300m", "-fs", "ExFAT", "-volname", "UPTEST", "-quiet",
                           "-o", str(dmg)], capture_output=True, text=True)
    vol.mkdir()
    att = subprocess.run(["hdiutil", "attach", str(dmg), "-nobrowse", "-mountpoint", str(vol), "-quiet"],
                         capture_output=True, text=True)
    if not r.check("exfat.volume", made.returncode == 0 and att.returncode == 0, "exFAT image mounted",
                   (made.stderr or "") + (att.stderr or "")):
        return
    try:
        src = vol / "game"; temp = vol / "temp"; ff = vol / "ff"; temp.mkdir(); ff.mkdir()
        shutil.copytree(fetch_hbt(r.work / "hbt"), src)
        for i in range(40):
            (src / "data" / f"f{i:03d}.bin").parent.mkdir(exist_ok=True)
            (src / "data" / f"f{i:03d}.bin").write_bytes(b"x" * (i + 1))
        subprocess.run(["xattr", "-w", "com.ultrapack.test", "1", str(src / "eboot.bin")], capture_output=True)
        r.check("exfat.sidecars-appear", any(p.name.startswith("._") for p in src.rglob("*")),
                "macOS wrote ._ files on the volume", "no ._ files: the test would prove nothing")
        rc, log = r.run_cli([str(src), str(ff), "--pack", "--overwrite", "--temp-dir", str(temp)])
        img = next((p for p in ff.glob("*.ffpfsc") if not p.name.startswith("._")), None)
        r.check("exfat.pack", rc == 0 and img is not None, img.name if img else "", log[-300:])
        routes = [("folder", src)] + ([("image", img)] if img else [])
        for tag, source in routes:
            out = vol / f"pkg_{tag}"; out.mkdir()
            rc, log = r.run_cli([str(source), str(out), "--fpkg-build", str(source), "--temp-dir", str(temp),
                                 "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
                                 "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
            pkg = next((p for p in out.glob("*.pkg") if not p.name.startswith("._")), None)
            lrc, listing = r.run_tool(["list-inner", str(pkg)]) if pkg else (1, "")
            names = [e["path"] for e in json.loads(listing).get("entries", [])] if lrc == 0 else []
            junk = [n for n in names if n.rsplit("/", 1)[-1].startswith("._") or n.endswith(".DS_Store")]
            r.check(f"exfat.{tag}.clean", rc == 0 and names and not junk and "inner.junk" in log,
                    f"{len(names)} entries, no OS junk, checked by validate", f"rc={rc}; junk={junk[:5]}; {log[-300:]}")
        # retail steps on an exFAT stage: macOS writes ._x.prx beside each module and may drop it
        # when the module is renamed; reading it failed whole builds, junk is never read
        rsrc = vol / "retail"; shutil.copytree(fetch_hbt(r.work / "hbt"), rsrc)
        pj = rsrc / "sce_sys" / "param.json"
        d = json.loads(pj.read_text()); d["applicationDrmType"] = "standard"; pj.write_text(json.dumps(d, indent=2))
        (rsrc / "sce_module").mkdir()
        shutil.copyfile(rsrc / "eboot.bin", rsrc / "sce_module" / "libraw.prx")
        for n in ("libdebug_a.prx", "libdebug_b.sprx"):
            (rsrc / "sce_module" / n).write_bytes(bytes([0x54, 0x14, 0xF5, 0xEE]) + bytes(60))
        for f in [*(rsrc / "sce_module").iterdir(), pj]:      # CI files carry no xattr, so no sidecar on their own
            subprocess.run(["xattr", "-w", "com.ultrapack.test", "1", str(f)], capture_output=True)
        rff = vol / "rff"; rff.mkdir()
        rc, log = r.run_cli([str(rsrc), str(rff), "--pack", "--overwrite", "--temp-dir", str(temp)])
        rimg = next((p for p in rff.glob("*.ffpfsc") if not p.name.startswith("._")), None)
        r.check("exfat.retail.sidecars", any(p.name.startswith("._") for p in (rsrc / "sce_module").iterdir()),
                "macOS wrote ._ files beside the modules", "no ._ files: the test would prove nothing")
        for tag, source in [("folder", rsrc)] + ([("image", rimg)] if rimg else []):
            out = vol / f"rpkg_{tag}"; out.mkdir()
            rc, log = r.run_cli([str(source), str(out), "--to", "pkg", "--temp-dir", str(temp), "--overwrite",
                                 "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin", "--compression-level", "4"])
            m = re.search(r"\[self-hdr\] set retail bit \(byte 0x0B: 0x10\) on (\d+) eboot\.bin/\*\.prx; left (\d+)", log)
            seen = (int(m.group(1)) + int(m.group(2))) if m else -1
            r.check(f"exfat.retail.{tag}", rc == 0 and seen == 4 and "mislabeled non-JSON" not in log,
                    "4 modules checked, no ._ file read", f"rc={rc}; modules seen={seen}; {log[-400:]}")
    finally:
        subprocess.run(["hdiutil", "detach", str(vol), "-force", "-quiet"], capture_output=True)
        dmg.unlink(missing_ok=True); shutil.rmtree(vol, ignore_errors=True)


def test_negative_bad_content_id(r: Runner):
    src = make_synth_folder(r.work / "neg_bad_cid")
    out = r.work / "neg_bad_cid_out"; out.mkdir(exist_ok=True)
    rc, log = r.run_cli([str(src), str(out),
                         "--fpkg-build", str(src),
                         "--content-id", "totally-invalid",
                         "--title-id", "PPSA99099",
                         "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    r.check("negative.bad-content-id.reject",
            rc != 0 and "Content ID" in log,
            "builder rejected the bad content id",
            f"rc={rc}; got: {log[-300:]}")


def test_identity_from_param_json(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")

    out = r.work / "ident_mismatch"
    if out.exists(): shutil.rmtree(out)
    out.mkdir(parents=True)
    rc, log = r.run_cli([str(hbt), str(out), "--fpkg-build", str(hbt),
                         "--content-id", "UP9000-PPSA99099_00-MISMATCHMISMATCH",
                         "--title-id", "PPSA99099",
                         "--fpkg-version", "02.000.000",
                         "--fpkg-title", "Wrong Title"])
    r.check("identity.mismatch.rc", rc == 0, f"exit {rc}", log[-400:])
    pkg = next(out.glob("*.pkg"), None)
    r.check("identity.mismatch.header-from-param",
            pkg is not None and "PROSPERO00000000" in pkg.name and "V0100" in pkg.name,
            pkg.name if pkg else "", f"got {pkg.name if pkg else 'no .pkg'} - header did not follow param.json")
    r.check("identity.mismatch.warned",
            "differs from param.json" in log,
            "log warns about the disagreeing --content-id",
            "no warning in the log")
    if pkg:
        rc, vlog = r.run_tool(["validate", str(pkg)])
        r.check("identity.mismatch.validate", rc == 0 and "0 failed" in vlog,
                "validate green (header == param.json)", vlog[-400:])

    out2 = r.work / "ident_omitted"
    if out2.exists(): shutil.rmtree(out2)
    out2.mkdir(parents=True)
    rc, log = r.run_cli([str(hbt), str(out2), "--fpkg-build", str(hbt)])
    pkg2 = next(out2.glob("*.pkg"), None)
    r.check("identity.omitted.builds",
            rc == 0 and pkg2 is not None and "UP9000-PPSA99099_00-PROSPERO00000000" in pkg2.name,
            pkg2.name if pkg2 else "", f"rc={rc}; {log[-300:]}")

    src = make_synth_folder(r.work / "ident_noparam", with_param=False)
    out3 = r.work / "ident_noparam_out"; out3.mkdir(exist_ok=True)
    rc, log = r.run_cli([str(src), str(out3), "--fpkg-build", str(src)])
    r.check("identity.none.reject",
            rc != 0 and "content id" in log.lower() and "Traceback" not in log,
            "refused with a readable message", f"rc={rc}; {log[-300:]}")


def test_kraken_fast_preset(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    out = r.work / "fast_preset"
    if out.exists(): shutil.rmtree(out)
    out.mkdir(parents=True)
    rc, log = r.run_cli([str(hbt), str(out), "--fpkg-build", str(hbt), "--compression-level", "0"])
    r.check("fast.rc", rc == 0, f"exit {rc}", log[-300:])
    r.check("fast.level-reaches-tool", "level=0 (library -4)" in log and "Kraken level=-4" in log,
            "level 0 reached the tool, the library got -4", "configuration lines do not show level 0 / library -4")
    pkg = next(out.glob("*.pkg"), None)
    if pkg:
        rc, vlog = r.run_tool(["validate", str(pkg)])
        r.check("fast.validate", rc == 0 and "0 failed" in vlog, "validate green", vlog[-300:])


def test_validate_catches_untouched_ffpfsc(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    ff = r.work / "v_ff"; ff.mkdir(exist_ok=True)
    rc, log = r.run_cli([str(hbt), str(ff), "--pack", "--overwrite"])
    if rc != 0:
        r.results.append(TestResult("validate.on-ffpfsc.skip", True, "pack failed; skipping"))
        return
    ffpath = next(ff.glob("*.ffpfsc"), None)
    if not ffpath:
        r.results.append(TestResult("validate.on-ffpfsc.skip", True, "no ffpfsc produced"))
        return
    rc, log = r.run_tool(["validate", str(ffpath)])
    r.check("validate.on-ffpfsc.rejects",
            rc != 0 and ("UNKNOWN" in log or "not" in log.lower()),
            "validator flagged the .ffpfsc as non-fPKG",
            f"rc={rc}; log: {log[-300:]}")


def test_inner_modes(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    for mode in ("none", "zlib", "kraken"):
        out = r.work / f"mode_{mode}"
        if out.exists(): shutil.rmtree(out)
        out.mkdir(parents=True)
        rc, log = r.run_cli([str(hbt), str(out),
                             "--fpkg-build", str(hbt),
                             "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                             "--title-id", "PPSA99099",
                             "--fpkg-title", "HomebrewTest",
                             "--fpkg-inner", mode,
                             "--fpkg-kraken-backend", "builtin"])
        r.check(f"mode.{mode}.build",
                rc == 0,
                f"inner={mode} built ok",
                f"rc={rc}; {log[-300:]}")
        pkg = next(out.glob("*.pkg"), None)
        if not pkg:
            r.check(f"mode.{mode}.output", False, "", "no .pkg produced"); continue
        rc, log = r.run_tool(["validate", str(pkg)])
        r.check(f"mode.{mode}.validate",
                rc == 0,
                "validator green",
                "\n".join(x for x in log.splitlines() if "[FAIL]" in x))
        ext = out / "_ext"; ext.mkdir(exist_ok=True)
        rc, log = r.run_cli(["placeholder", str(ext), "--fpkg-extract", str(pkg)])
        r.check(f"mode.{mode}.extract",
                rc == 0 and (ext / "sce_sys" / "param.json").is_file(),
                "extract-inner + CNT merge ok",
                log[-300:])


def test_no_eboot_caught_by_validate(r: Runner):
    src = make_synth_folder(r.work / "vne_src", with_eboot=False)
    out = r.work / "vne_out"; out.mkdir(exist_ok=True)
    rc, log = r.run_cli([str(src), str(out),
                         "--fpkg-build", str(src),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099",
                         "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
    pkg = next(out.glob("*.pkg"), None)
    if pkg is None:
        r.check("no-eboot.builder-rejected", rc != 0, "builder refused the folder",
                f"rc={rc}; log: {log[-300:]}")
        return
    rc, log = r.run_tool(["validate", str(pkg)])
    r.check("no-eboot.validate-fails",
            rc != 0 and "eboot" in log.lower(),
            "validator caught the missing eboot",
            f"rc={rc}, log: {log[-300:]}")


def test_tool_path_resolution(r: Runner):
    import importlib
    fpkg = importlib.import_module("fpkg")
    native = BACKEND / "native" / fpkg._TOOL_NAME
    r.check("path.native-exists",
            fpkg.is_available() and TOOL.samefile(fpkg.tool_path()),
            f"{fpkg.tool_path()}",
            "backend/fpkg.py couldn't locate the native tool")
    prev = os.environ.get("FFPFSC_PKG_TOOL")  # restored below, variant runs rely on it
    bogus = str(r.work / "does-not-exist" / fpkg._TOOL_NAME)
    try:
        os.environ["FFPFSC_PKG_TOOL"] = bogus
        try:
            resolved, err = fpkg.tool_path(), ""
        except FileNotFoundError as e:
            resolved, err = None, str(e)
        r.check("path.env-fallback",
                resolved is not None and resolved.samefile(native),
                f"missing override ignored, resolved {resolved}",
                f"expected {native}, got {resolved if resolved is not None else err[:200]!r}")
        os.environ["FFPFSC_PKG_TOOL"] = sys.executable
        r.check("path.env-override-wins",
                fpkg.tool_path().samefile(Path(sys.executable)),
                "existing override returned first",
                f"got {fpkg.tool_path()}")
        os.environ["FFPFSC_PKG_TOOL"] = bogus
        real_name = fpkg._TOOL_NAME
        fpkg._TOOL_NAME = "ultrapkg-tool-that-does-not-exist"
        try:
            try:
                fpkg.tool_path(); raised = ""
            except FileNotFoundError as e:
                raised = str(e)
            r.check("path.none-found",
                    "FFPFSC_PKG_TOOL" in raised and not fpkg.is_available(),
                    "FileNotFoundError raised, is_available() False",
                    f"no FileNotFoundError ({raised[:120]!r}) or is_available() still True")
        finally:
            fpkg._TOOL_NAME = real_name
    finally:
        if prev is None:
            os.environ.pop("FFPFSC_PKG_TOOL", None)
        else:
            os.environ["FFPFSC_PKG_TOOL"] = prev


def test_chain4_image_to_fpkg_oneclick(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    ff = r.work / "c4_ffpfsc"; pkgd = r.work / "c4_pkg"; tmp = r.work / "c4_tmp"; ext = r.work / "c4_ext"
    for d in (ff, pkgd, tmp, ext):
        if d.exists(): shutil.rmtree(d)
        d.mkdir(parents=True)
    # one file above the 1 MiB line, so the image build reads it through a stand-in
    game = r.work / "c4_game"
    if game.exists(): shutil.rmtree(game)
    shutil.copytree(hbt, game)
    (game / "data").mkdir(exist_ok=True)
    (game / "data" / "big.bin").write_bytes(hashlib.sha256(b"seed").digest() * (3 * 32768))
    rc, log = r.run_cli([str(game), str(ff), "--pack", "--overwrite"])
    ffpath = next(ff.glob("*.ffpfsc"), None)
    if not r.check("chain4.pack", rc == 0 and ffpath is not None, "seed .ffpfsc built", log[-300:]):
        return
    common = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
              "--title-id", "PPSA99099", "--fpkg-title", "HomebrewTest",
              "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin", "--fpkg-deterministic",
              "--compression-level", "5", "--temp-dir", str(tmp)]
    rc, log = r.run_cli([str(ffpath), str(pkgd), "--fpkg-build", str(ffpath), *common])
    r.check("chain4.image-to-fpkg.rc", rc == 0, "fPKG built straight from the image in one job", log[-400:])
    r.check("chain4.read-in-place", "Building straight from" in log and "[source]" in log
            and "1 (0.00 GB) read from the image" in log and "in one pass" not in log,
            "only small files were written out, the rest read from the image",
            "\n".join(x for x in log.splitlines() if "Unpacking" in x or "[source]" in x or "straight" in x))
    # the same package as unpacking first, byte for byte
    pkgu = r.work / "c4_pkg_unpacked"
    if pkgu.exists(): shutil.rmtree(pkgu)
    env_prev = os.environ.get("PS5_ULTRAPACK_UNPACK_IMAGES")
    os.environ["PS5_ULTRAPACK_UNPACK_IMAGES"] = "1"
    try:
        rcu, logu = r.run_cli([str(ffpath), str(pkgu), "--fpkg-build", str(ffpath), *common])
    finally:
        if env_prev is None: os.environ.pop("PS5_ULTRAPACK_UNPACK_IMAGES", None)
        else: os.environ["PS5_ULTRAPACK_UNPACK_IMAGES"] = env_prev
    a, b = next(pkgd.glob("*.pkg"), None), next(pkgu.glob("*.pkg"), None)
    same = a is not None and b is not None and hashlib.sha256(a.read_bytes()).digest() == hashlib.sha256(b.read_bytes()).digest()
    r.check("chain4.read-in-place-same-package", rcu == 0 and "in one pass" in logu and same,
            "reading in place and unpacking first give the same package",
            f"rc={rcu} a={a and a.stat().st_size} b={b and b.stat().st_size}\n{logu[-300:]}")
    # the app's setting: the package's image built in temp, the package written afterwards; same bytes
    pkgt = r.work / "c4_pkg_image_in_temp"
    if pkgt.exists(): shutil.rmtree(pkgt)
    rct, logt = r.run_cli([str(ffpath), str(pkgt), "--fpkg-build", str(ffpath), "--fpkg-image-in-temp", *common])
    pt = next(pkgt.glob("*.pkg"), None)
    r.check("chain4.image-in-temp", rct == 0 and pt is not None and "already in place in the package" not in logt
            and "already in place in the package" in log and a is not None
            and hashlib.sha256(pt.read_bytes()).digest() == hashlib.sha256(a.read_bytes()).digest(),
            "image built in temp, package written afterwards, same bytes", f"rc={rct}\n{logt[-300:]}")
    # both ways show the same stages and bars in the app, and every stage's bar reaches 100 %
    def _stages(text):
        seq, cur, top = [], None, {}
        for ln in text.splitlines():
            if ln.startswith("[PHASE] "):
                cur = ln[8:].strip()
                if not seq or seq[-1] != cur:
                    seq.append(cur)
            else:
                mm = re.match(r"\[[#-]{20}\] (\d+)%", ln)
                if mm and cur:
                    top[cur] = max(top.get(cur, 0), int(mm.group(1)))
        return seq, top
    _s_pkg, _t_pkg = _stages(log)
    _s_tmp, _t_tmp = _stages(logt)
    _want = ["Reading Game", "Creating Temp PFS", "Compressing", "Writing Final Image"]
    r.check("chain4.progress-same-both-ways",
            _s_pkg == _s_tmp and all(st in _s_pkg for st in _want)
            and all(_t_pkg.get(st) == 100 and _t_tmp.get(st) == 100 for st in _want),
            "same stages in the same order, every bar up to 100 %, image in the package or in temp",
            f"in package {_s_pkg} {_t_pkg}\nin temp {_s_tmp} {_t_tmp}")
    # the inner image written into the package (default) or in temp and copied: same bytes, also when the
    # layout pass re-orders blocks; nothing of ours is left in the output folder
    builds = []
    for tag, extra in (("in-package", []), ("copied", ["--no-inner-in-package"])):
        od = r.work / f"c4_inner_{tag}"
        if od.exists(): shutil.rmtree(od)
        rcx, logx = r.run_tool(["build", str(ffpath), str(od), "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                                "--title-id", "PPSA99099", "--mode", "kraken", "--kraken-backend", "builtin",
                                "--deterministic", "--layout-min-savings", "0", "--temp", str(tmp), *extra])
        p = next(od.glob("*.pkg"), None)
        builds.append((rcx, logx, p, [x.name for x in od.iterdir() if x.suffix != ".pkg"]))
    (rc1, log1, p1, left1), (rc2, _l2, p2, _left2) = builds
    r.check("chain4.inner-in-package", rc1 == 0 and rc2 == 0 and p1 and p2 and "already in place in the package" in log1
            and not left1 and hashlib.sha256(p1.read_bytes()).digest() == hashlib.sha256(p2.read_bytes()).digest(),
            "the inner image went straight into the package, same bytes as the copy",
            f"rc={rc1}/{rc2} left={left1}\n" + "\n".join(x for x in log1.splitlines() if "[inner]" in x)[-600:])
    r.check("chain4.level-passthrough", "level=5" in log, "--compression-level reached the builder (level=5)",
            "level not visible in builder banner")
    # the builder sees the resolved path (Windows: the long name, not PARALL~1)
    r.check("chain4.temp-passthrough", str(tmp) in log or str(tmp.resolve()) in log, "--temp-dir reached the builder",
            "temp dir not in banner")
    r.check("chain4.scratch-cleaned", not any(tmp.iterdir()), "unwrap scratch removed after build",
            f"leftovers: {[x.name for x in tmp.iterdir()]}")
    r.check("chain4.complete-marker", "[OK] fPKG complete:" in log, "output marker for the GUI emitted",
            "no '[OK] fPKG complete:' line")
    pkg = next(pkgd.glob("*.pkg"), None)
    if not r.check("chain4.output", pkg is not None, f"{pkg.name}" if pkg else "", "no .pkg"):
        return
    rc, log = r.run_tool(["validate", str(pkg)])
    r.check("chain4.validate", rc == 0, "validator green", "\n".join(x for x in log.splitlines() if "[FAIL]" in x))
    rc, log = r.run_cli(["placeholder", str(ext), "--fpkg-extract", str(pkg)])
    r.check("chain4.extract-back", rc == 0 and (ext / "README.md").is_file()
            and sha(ext / "README.md") == sha(hbt / "README.md")
            and (ext / "data" / "big.bin").is_file() and sha(ext / "data" / "big.bin") == sha(game / "data" / "big.bin"),
            "content survived ffpfsc → fPKG → folder byte-identical", log[-300:])
    r.check("chain4.extract-complete-marker", "[OK] Extraction complete:" in log,
            "GUI output marker for extract emitted", "missing marker")


def test_gui_progress_translation(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    out = r.work / "gui_prog"; out.mkdir(exist_ok=True)
    rc, log = r.run_cli([str(hbt), str(out),
                         "--fpkg-build", str(hbt),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                         "--title-id", "PPSA99099", "--fpkg-inner", "kraken",
                         "--fpkg-kraken-backend", "builtin"])
    phases = [ln for ln in log.splitlines() if ln.startswith("[PHASE] ")]
    bars = [ln for ln in log.splitlines() if ln.startswith("[") and "% " in ln and ("#" in ln[:22] or "-" in ln[:22])]
    r.check("gui.phases", {"[PHASE] Scanning Files", "[PHASE] Creating Temp PFS", "[PHASE] Compressing",
                           "[PHASE] Writing Final Image", "[PHASE] Verifying Output"} <= set(phases),
            f"{len(phases)} phase markers", f"got: {sorted(set(phases))}")
    r.check("gui.bars", len(bars) >= 4, f"{len(bars)} progress bars", f"only {len(bars)} bars: {bars[:3]}")


def test_ps5_repair_rebuild(r: Runner):
    sys.path.insert(0, str(BACKEND))
    import ps5_repair
    src = r.work / "p5_src"; built = r.work / "p5_built"; fixed = r.work / "p5_fixed"; tmp = r.work / "p5_tmp"
    for d in (src, built, fixed, tmp):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    pj = src / "sce_sys" / "param.json"
    param = json.loads(pj.read_text(encoding="utf-8"))
    param.update({"originContentVersion": "01.000.000", "targetContentVersion": "01.010.000",
                  "versionFileUri": "http://example.invalid/version.xml"})
    pj.write_text(json.dumps(param, indent=2), encoding="utf-8")
    (src / "sce_sys" / "param.sfo").write_bytes(b"\0PSF" + bytes(60))
    rc, log = r.run_cli([str(src), str(built), "--fpkg-build", str(src)])
    pkgs = list(built.glob("*.pkg"))
    if not r.check("ps5repair.build", rc == 0 and len(pkgs) == 1, "built", log[-400:]):
        return
    rows = ps5_repair.findings(ps5_repair.examine(pkgs[0]), "7.61")
    found = {x["check"]: x for x in rows if x["level"] != "pass"}
    r.check("ps5repair.finds-default-keystone", found.get("image.keystone", {}).get("fix") == "keystone",
            "default keystone found", str(found.get("image.keystone")))
    r.check("ps5repair.finds-update-url", found.get("param.versionFileUri", {}).get("fix") == "standalone",
            "update URL found", str(sorted(found)))
    r.check("ps5repair.builder-drops-markers-and-sfo", "param.patch" not in found and "image.param.sfo" not in found,
            "dropped by the build", str(sorted(found)))
    ks = r.work / "p5.keystone"
    fp = bytes(range(64, 96))
    ks.write_bytes(b"keystone" + bytes([3, 0, 1, 0]) + bytes(20) + fp + bytes(32))
    rc, log = r.run_cli([str(pkgs[0]), str(fixed), "--to", "pkg", "--rebuild", "--ps5-standalone",
                         "--fpkg-regen-playgo", "--fpkg-keystone", str(ks), "--temp-dir", str(tmp), "--overwrite"])
    out = list(fixed.glob("*.pkg"))
    if not r.check("ps5repair.rebuild", rc == 0 and len(out) == 1, "rebuilt", log[-600:]):
        return
    info = ps5_repair.examine(out[0])
    after = {x["check"]: x for x in ps5_repair.findings(info, "7.61") if x["level"] != "pass"}
    p2 = info.get("param") or {}
    r.check("ps5repair.keystone-replaced", info.get("keystone_fp") == fp.hex().upper(), "keystone in",
            info.get("keystone_fp", ""))
    r.check("ps5repair.standalone", not any(k in p2 for k in ("originContentVersion", "targetContentVersion"))
            and not str(p2.get("versionFileUri") or "").strip(), "markers and URL gone",
            str({k: p2.get(k) for k in ("originContentVersion", "targetContentVersion", "versionFileUri")}))
    r.check("ps5repair.clean", not after and info.get("sfo") is False, "no problem left", str(after))
    r.check("ps5repair.source-kept", pkgs[0].is_file() and (src / "sce_sys" / "param.sfo").is_file(),
            "source untouched", "source changed")


def test_ps5_repair_trophies_and_ampr(r: Runner):
    sys.path.insert(0, str(BACKEND)); sys.path.insert(0, str(HERE))
    import ps5_repair
    from test_ps5_repair import _ucp
    src = r.work / "p6_src"; built = r.work / "p6_built"; fixed = r.work / "p6_fixed"; tmp = r.work / "p6_tmp"
    for d in (src, built, fixed, tmp):
        shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    (src / "sce_sys" / "trophy2").mkdir()
    (src / "sce_sys" / "trophy2" / "trophy00.ucp").write_bytes(_ucp([("trophy.json", b"{}")], good=False))
    (src / "fakelib").mkdir()
    (src / "fakelib" / "libSceAmpr.sprx").write_bytes(b"x")
    rc, log = r.run_cli([str(src), str(built), "--fpkg-build", str(src), "--fpkg-no-ampr-index"])
    pkgs = list(built.glob("*.pkg"))
    if not r.check("ps5repair2.build", rc == 0 and len(pkgs) == 1, "built", log[-400:]):
        return
    found = {x["check"]: x for x in ps5_repair.findings(ps5_repair.examine(pkgs[0])) if x["level"] != "pass"}
    r.check("ps5repair2.finds-trophy-checksum", found.get("ucp.trophy00.ucp", {}).get("fix") == "trophy",
            "wrong checksum found", str(sorted(found)))
    r.check("ps5repair2.finds-missing-ampr-index", found.get("ampr.index", {}).get("fix") == "rebuild",
            "missing index found", str(sorted(found)))
    rc, log = r.run_cli([str(pkgs[0]), str(fixed), "--to", "pkg", "--rebuild", "--ps5-trophies",
                         "--temp-dir", str(tmp), "--overwrite"])
    out = list(fixed.glob("*.pkg"))
    if not r.check("ps5repair2.rebuild", rc == 0 and len(out) == 1, "rebuilt", log[-600:]):
        return
    after = {x["check"]: x for x in ps5_repair.findings(ps5_repair.examine(out[0]))}
    r.check("ps5repair2.trophy-checksum-written", after.get("ucp.trophy00.ucp", {}).get("level") == "pass",
            "checksum matches", str(after.get("ucp.trophy00.ucp")))
    r.check("ps5repair2.ampr-index-written", after.get("ampr.index", {}).get("level") == "pass",
            "index matches", str(after.get("ampr.index")))


def test_build_temp_is_contained(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    temp = r.work / "tmpcheck_temp"; out = r.work / "tmpcheck_out"
    for d in (temp, out):
        if d.exists(): shutil.rmtree(d)
        d.mkdir(parents=True)
    (temp / "user-file.txt").write_text("the user's own file")
    argv = [sys.executable, "-u", str(CLI), str(hbt), str(out), "--fpkg-build", str(hbt),
            "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
            "--fpkg-inner", "kraken", "--fpkg-kraken-backend", "builtin", "--temp-dir", str(temp)]
    proc = subprocess.Popen(argv, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                            encoding="utf-8", errors="replace")
    # drained while polling: a full pipe (4 KB on Windows) would stop the build
    chunks: list[str] = []
    reader = threading.Thread(target=lambda: chunks.extend(proc.stdout), daemon=True)
    reader.start()
    loose, inside = set(), set()
    while proc.poll() is None:
        try:
            for e in os.scandir(temp):
                if e.name.startswith("libprospero-") or e.name.startswith("ffpfsc-stage-"):
                    loose.add(e.name)
                elif e.is_dir() and re.fullmatch(r"tmp[a-z0-9_]{8}", e.name):
                    try:
                        inside.update(x.name for x in os.scandir(e.path) if x.name.startswith("libprospero-"))
                    except OSError:
                        pass
        except OSError:
            pass
        time.sleep(0.02)
    reader.join(timeout=10)
    log = "".join(chunks)
    r.check("temp.build.rc", proc.returncode == 0, "exit 0", log[-400:])
    r.check("temp.no-loose-intermediates", not loose,
            "nothing loose in the temp root while building" + (f" (seen inside a tmp folder: {len(inside)})" if inside else ""),
            f"loose in temp root: {sorted(loose)}")
    left = sorted(p.name for p in temp.iterdir())
    r.check("temp.cleaned-after-build", left == ["user-file.txt"], "only the user's own file remains", f"left: {left}")


def test_deterministic_build(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    a = r.work / "det_a"; b = r.work / "det_b"; c = r.work / "det_par4"
    for d in (a, b, c):
        if d.exists(): shutil.rmtree(d); d.mkdir(parents=True)
        else: d.mkdir(parents=True)
    def build(dst, *extra):
        return r.run_cli([str(hbt), str(dst),
                          "--fpkg-build", str(hbt),
                          "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                          "--title-id", "PPSA99099",
                          "--fpkg-title", "HomebrewTest",
                          "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin",
                          "--fpkg-passcode", "0" * 32,
                          "--fpkg-deterministic", *extra])
    build(a); build(b)
    pa = next(a.glob("*.pkg"), None); pb = next(b.glob("*.pkg"), None)
    if not (pa and pb):
        r.check("determinism.build", False, "", "at least one deterministic build didn't produce a .pkg")
        return
    r.check("determinism.byte-identical",
            sha(pa) == sha(pb),
            "two builds produced the same .pkg bytes",
            f"drift: {sha(pa)[:16]} vs {sha(pb)[:16]}")
    _rc_c, out_c = build(c, "--cpu-count", "4")
    pc = next(c.glob("*.pkg"), None)
    r.check("determinism.four-workers",
            pc is not None and sha(pc) == sha(pa) and "workers=4" in (out_c or ""),
            "a build on four workers gives the same .pkg bytes as one worker",
            f"pkg={pc is not None} same={pc is not None and sha(pc) == sha(pa)} "
            f"workers-line={'workers=4' in (out_c or '')}")


def test_pkg_rebuild_reuses_blocks(r: Runner):
    # a .pkg rebuild reads the old package in place and hands its Kraken blocks back to the encoder:
    # every file comes out the same; a --deterministic one reuses nothing and is the unpack route's package
    import random
    rnd = random.Random(7)
    words = [bytes(rnd.choice(b"abcdefghijklmnopqrstuvwxyz") for _ in range(rnd.randint(2, 9))) for _ in range(800)]
    text = b" ".join(rnd.choice(words) for _ in range(700_000))
    src = r.work / "reuse_src"; shutil.rmtree(src, ignore_errors=True)
    shutil.copytree(fetch_hbt(r.work / "hbt"), src)
    for rel, blob in (("data/text.bin", text[:3_000_123]), ("data/random.bin", os.urandom(2_500_017)),
                      ("data/zeros.bin", bytes(1 << 20)), ("data/sub/mixed.bin", os.urandom(700_000) + text[:900_001]),
                      ("data/text_copy.bin", text[:3_000_123]), ("data/small.bin", text[:200_000])):
        (src / rel).parent.mkdir(parents=True, exist_ok=True); (src / rel).write_bytes(blob)
    ids = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
           "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin", "--fpkg-deterministic"]
    old = r.work / "reuse_old"; shutil.rmtree(old, ignore_errors=True); old.mkdir()
    rc, log = r.run_cli([str(src), str(old), "--fpkg-build", str(src), *ids])
    pkg = next(old.glob("*.pkg"), None)
    if not r.check("reuse.old-package", rc == 0 and pkg is not None, "built", log[-300:]):
        return

    def rebuild(name, env=None, det=True):
        out = r.work / name; shutil.rmtree(out, ignore_errors=True); out.mkdir()
        rc, log = r.run_cli([str(pkg), str(out), "--to", "pkg", "--rebuild", "--copy-mode", "keep",
                             "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"]
                            + (["--fpkg-deterministic"] if det else []), env=env)
        return rc, log, next(out.glob("*.pkg"), None)

    def data_files(p):
        x = r.work / "reuse_x"; shutil.rmtree(x, ignore_errors=True)
        r.run_tool(["extract-inner", str(p), str(x)])
        got = {q.relative_to(x).as_posix(): sha(q) for q in (x / "data").rglob("*") if q.is_file()}
        shutil.rmtree(x, ignore_errors=True)
        return got

    def names(p):
        # the builder regenerates the PlayGo ranges for each image, so only their names count
        rc, listing = r.run_tool(["list-inner", str(p)])
        return sorted((e["path"], None if e["path"].startswith("sce_sys/playgo-") else e.get("size"))
                      for e in json.loads(listing).get("entries", [])) if rc == 0 else None

    rc_r, log_r, p_reuse = rebuild("reuse_direct", det=False)
    rc_d, log_d, p_det = rebuild("reuse_det")
    rc_n, log_n, p_normal = rebuild("reuse_normal", {"PS5_ULTRAPACK_UNPACK_PKG": "1"})
    if not r.check("reuse.both-routes", rc_r == 0 and rc_n == 0 and p_reuse and p_normal, "both rebuilt",
                   f"rc={rc_r}/{rc_n}; {(log_r + log_n)[-400:]}"):
        return
    m = re.search(r"\[reuse\] (\d+) Kraken block\(s\) taken from the old package, (\d+) kept stored, (\d+) compressed again", log_r)
    r.check("reuse.direct-route", "[INFO] Rebuilding straight from" in log_r and m is not None and int(m.group(1)) > 0
            and int(m.group(2)) > 0 and "Unpacking" not in log_r,
            f"read in place: {m.group(1)} blocks taken over, {m.group(2)} kept stored, {m.group(3)} compressed" if m else "",
            "\n".join(x for x in log_r.splitlines() if "[reuse]" in x or "[INFO]" in x)[:500])
    r.check("reuse.normal-route", "Rebuilding straight" not in log_n and "[reuse]" not in log_n,
            "the unpack route ran", log_n[-300:])
    want = {q.relative_to(src).as_posix(): sha(q) for q in (src / "data").rglob("*") if q.is_file()}
    got = data_files(p_reuse)
    r.check("reuse.same-files", got == want, f"{len(got)} files, every byte the same after reuse",
            f"differ {[k for k in want if got.get(k) != want[k]]}")
    r.check("reuse.deterministic-reuses-nothing", rc_d == 0 and p_det is not None and "no Kraken blocks reused" in log_d
            and sha(p_det) == sha(p_normal), "read in place, every block compressed: the unpack route's bytes",
            f"rc={rc_d}; {sha(p_det)[:16] if p_det else None} vs {sha(p_normal)[:16]}")
    rc, out = r.run_tool(["validate", str(p_reuse), "--json"])
    rep = json.loads(out[out.index("{"):]) if "{" in out else {}
    r.check("reuse.validates", rep.get("fail") == 0 and rep.get("pass", 0) > 0, f"{rep.get('pass')} passed, 0 failed",
            out[-300:])
    r.check("reuse.same-tree", names(p_reuse) == names(pkg), "the same files and sizes as the old package",
            f"{names(p_reuse)} vs {names(pkg)}")
    # any error on the direct route: the app unpacks and builds the normal way
    rc_f, log_f, p_fall = rebuild("reuse_fallback", {"ULTRAPACK_TEST_PKG_SOURCE_FAIL": "1"})
    r.check("reuse.falls-back", rc_f == 0 and p_fall is not None and "unpacking it and building the normal way" in log_f
            and sha(p_fall) == sha(p_normal), "failed in place, rebuilt from the unpacked copy",
            f"rc={rc_f}; {log_f[-400:]}")
    for d in (src, old, r.work / "reuse_direct", r.work / "reuse_det", r.work / "reuse_normal", r.work / "reuse_fallback"):
        shutil.rmtree(d, ignore_errors=True)


def test_stage_in_place_matches_copy(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    src_a, src_b = r.work / "sip_src_a", r.work / "sip_src_b"
    out_a, out_b = r.work / "sip_out_a", r.work / "sip_out_b"
    for d in (src_a, src_b, out_a, out_b):
        if d.exists(): shutil.rmtree(d)
    shutil.copytree(hbt, src_a); shutil.copytree(hbt, src_b); out_a.mkdir(); out_b.mkdir()
    before = sorted((str(p.relative_to(src_a)), p.stat().st_size) for p in src_a.rglob("*") if p.is_file())
    common = ["--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
              "--fpkg-title", "HomebrewTest", "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin",
              "--fpkg-passcode", "0" * 32, "--fpkg-deterministic"]
    rc_a, log_a = r.run_cli([str(src_a), str(out_a), "--fpkg-build", str(src_a), *common])
    rc_b, log_b = r.run_cli([str(src_b), str(out_b), "--fpkg-build", str(src_b), *common, "--stage-in-place"])
    pa, pb = next(out_a.glob("*.pkg"), None), next(out_b.glob("*.pkg"), None)
    if not r.check("stage.builds", rc_a == 0 and rc_b == 0 and pa and pb, "both builds wrote a .pkg",
                   f"rc={rc_a}/{rc_b} " + (log_a + log_b)[-300:]):
        return
    after = sorted((str(p.relative_to(src_a)), p.stat().st_size) for p in src_a.rglob("*") if p.is_file())
    r.check("stage.copy-mode-leaves-source", before == after and "[stage] copy " in log_a and "mirrored source into" in log_a,
            "the copy-mode build copied the folder with progress lines and changed nothing in it",
            "\n".join(x for x in log_a.splitlines() if "[stage]" in x)[:400])
    r.check("stage.in-place-says-so", "staged in place" in log_b and "mirrored source into" not in log_b and src_b.is_dir(),
            "the in-place build staged in the source folder itself", "\n".join(x for x in log_b.splitlines() if "[stage]" in x)[:400])
    r.check("stage.identical-package", sha(pa) == sha(pb), "copy mode and in place give the same bytes",
            f"{sha(pa)[:16]} vs {sha(pb)[:16]}")


def test_ampr_index_rebuilt(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    src = r.work / "ampr_src"; out = r.work / "ampr_out"; ext = r.work / "ampr_ext"
    for d in (src, out, ext):
        if d.exists(): shutil.rmtree(d)
    shutil.copytree(hbt, src); out.mkdir(parents=True)
    (src / "fakelib").mkdir(exist_ok=True)
    (src / "fakelib" / "libSceAmpr.sprx").write_bytes(b"\x00" * 2048)
    (src / "ampr_emu.index").write_bytes(b"stale")
    rc = subprocess.run([str(TOOL), "build", str(src), str(out),
                         "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000", "--title-id", "PPSA99099",
                         "--mode", "kraken", "--temp", str(r.work / "ampr_tmp")],
                        capture_output=True, text=True, timeout=600)
    log = (rc.stdout or "") + (rc.stderr or "")
    r.check("ampr.build", rc.returncode == 0, "build succeeded", log[-400:])
    r.check("ampr.rebuilt-logged", "[ampr] rebuilt ampr_emu.index" in log, "index rebuild reported", log[-400:])
    r.check("ampr.source-untouched", (src / "ampr_emu.index").read_bytes() == b"stale",
            "the source's own index is unchanged", "the source index was modified")
    pkg = next(out.glob("*.pkg"), None)
    if not pkg:
        return
    members = r.work / "ampr_members.txt"; members.write_text("ampr_emu.index\n")
    subprocess.run([str(TOOL), "extract-inner", str(pkg), str(ext), "--members", str(members)],
                   capture_output=True, text=True, timeout=300)
    idx = ext / "ampr_emu.index"
    r.check("ampr.index-in-package", idx.is_file() and idx.read_bytes()[:8] == b"AMPRIDX3",
            "the package carries a fresh AMPRIDX3 index", "no valid index inside the package")


def test_list_and_selective_extract(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")

    # real eboot.bin from HomebrewTest: the synth ELF stub can't be fake-signed
    synth = make_synth_folder(r.work / "lsx_src", with_param=False, with_icon=False, with_eboot=False,
                              data_files=[("data/blob1.bin", os.urandom(30_000_000)),
                                          ("data/sub/blob2.bin", os.urandom(20_000_000)),
                                          ("data/sub/deeper/text.txt", b"the quick brown fox\n" * 1_000_000),
                                          ("notes.txt", b"hello\n")])
    shutil.copy2(hbt / "eboot.bin", synth / "eboot.bin")
    shutil.copytree(hbt / "sce_sys", synth / "sce_sys", dirs_exist_ok=True)
    (synth / "data" / "empty_dir").mkdir(parents=True, exist_ok=True)

    bar_re = re.compile(r"\[#{2,}\]\s*(\d{1,3})%")      # the GUI's progress regex
    fixtures = [("hbt",   hbt,   "kraken", ["README.md", "eboot.bin", "sce_sys"]),
                ("synth", synth, "none",   ["data/blob1.bin", "sce_sys/param.json", "data/sub"])]
    for tag, src, mode, members in fixtures:
        pkgd = r.work / f"lsx_{tag}_pkg"; full = r.work / f"lsx_{tag}_full"; sel = r.work / f"lsx_{tag}_sel"
        for d in (pkgd, full, sel):
            if d.exists(): shutil.rmtree(d)
            d.mkdir(parents=True)
        rc, log = r.run_tool(["build", str(src), str(pkgd),
                              "--content-id", "UP9000-PPSA99099_00-PROSPERO00000000",
                              "--title-id", "PPSA99099", "--mode", mode, "--kraken-backend", "builtin"])
        pkg = next(pkgd.glob("*.pkg"), None)
        if not r.check(f"lsx.{tag}.build", rc == 0 and pkg is not None, f"inner={mode}", log[-300:]):
            continue

        rc, log = r.run_tool(["extract-inner", str(pkg), str(full)])
        if not r.check(f"lsx.{tag}.full-extract", rc == 0, "extract-inner ok", log[-300:]):
            continue
        full_files = {p.relative_to(full).as_posix(): p for p in full.rglob("*") if p.is_file()}

        # run_tool merges stderr in, so pick the JSON line
        rc, log = r.run_tool(["list-inner", str(pkg)])
        jline = next((ln for ln in log.splitlines() if ln.startswith("{")), "")
        try:
            doc = json.loads(jline)
        except Exception as e:
            r.check(f"lsx.{tag}.list.json", False, "", f"rc={rc}; stdout is not JSON ({e}): {log[-300:]}")
            continue
        r.check(f"lsx.{tag}.list.json", rc == 0 and doc.get("root") == pkg.name and doc.get("errors") == [],
                f"{doc.get('file_count')} files, {doc.get('dir_count')} dirs",
                f"rc={rc}; root={doc.get('root')!r} errors={doc.get('errors')}")
        entries = doc["entries"]
        files = {e["path"]: e for e in entries if e["type"] == "file"}
        dirs = {e["path"] for e in entries if e["type"] == "dir"}
        r.check(f"lsx.{tag}.list.fileset", set(files) == set(full_files),
                "file set == full extract-inner",
                f"only-in-list={sorted(set(files) - set(full_files))[:5]} "
                f"only-in-extract={sorted(set(full_files) - set(files))[:5]}")
        bad_sizes = [p for p, e in files.items() if p in full_files and e["size"] != full_files[p].stat().st_size]
        r.check(f"lsx.{tag}.list.sizes", not bad_sizes, "sizes == extracted sizes", f"mismatch: {bad_sizes[:5]}")
        parents = {p.rsplit("/", 1)[0] for p in list(files) + list(dirs) if "/" in p}
        r.check(f"lsx.{tag}.list.dirs", parents <= dirs, "every parent directory has its own dir entry",
                f"missing: {sorted(parents - dirs)[:5]}")
        r.check(f"lsx.{tag}.list.cnt",
                files.get("sce_sys/param.json", {}).get("source") == "cnt"
                and files.get("sce_sys/icon0.png", {}).get("source") == "cnt",
                "param.json/icon0.png tagged source=cnt",
                f"{files.get('sce_sys/param.json')} {files.get('sce_sys/icon0.png')}")
        r.check(f"lsx.{tag}.list.sorted", [e["path"] for e in entries] == sorted(e["path"] for e in entries),
                "entries sorted by path", "not sorted")
        r.check(f"lsx.{tag}.list.counts", doc["file_count"] == len(files) and doc["dir_count"] == len(dirs),
                "file_count/dir_count match", "counts differ from entries")
        if tag == "synth":
            r.check("lsx.synth.list.empty-dir", "data/empty_dir" in dirs, "empty directory listed",
                    f"dirs={sorted(dirs)}")

        mf = r.work / f"lsx_{tag}_members.txt"
        mf.write_text("\n".join(members) + "\n", encoding="utf-8")
        rc, log = r.run_tool(["extract-inner", str(pkg), str(sel), "--members", str(mf)])
        r.check(f"lsx.{tag}.sel.rc", rc == 0, f"exit {rc}", log[-300:])
        expected = {p for p in full_files if any(p == m or p.startswith(m + "/") for m in members)}
        got = {p.relative_to(sel).as_posix(): p for p in sel.rglob("*") if p.is_file()}
        r.check(f"lsx.{tag}.sel.exact-set", set(got) == expected, f"{len(expected)} file(s), nothing else",
                f"extra={sorted(set(got) - expected)[:5]} missing={sorted(expected - set(got))[:5]}")
        diff = [p for p in expected if p in got and sha(got[p]) != sha(full_files[p])]
        r.check(f"lsx.{tag}.sel.identical", not diff, "byte-identical to the full extract", f"differs: {diff[:5]}")
        r.check(f"lsx.{tag}.sel.cnt-file", (sel / "sce_sys" / "param.json").is_file(),
                "CNT sce_sys/param.json selectable", "sce_sys/param.json missing")
        pcts = [int(m.group(1)) for m in (bar_re.search(ln) for ln in log.splitlines()) if m]
        r.check(f"lsx.{tag}.sel.progress", bool(pcts) and pcts[-1] == 100 and pcts == sorted(pcts),
                f"{len(pcts)} progress lines, monotone, ends at 100%", f"pcts={pcts[:10]}")
        if tag == "hbt":
            # a trimmed build loses reflection-based System.Text.Json, so check that --json parses
            jd = r.work / "lsx_hbt_json_ext"; jd.mkdir(exist_ok=True)
            verdicts = []
            for label, argv, keys in (
                    ("inspect",       ["inspect", str(pkg), "--json"],            {"path", "content_id", "finalized", "fih"}),
                    ("validate",      ["validate", str(pkg), "--json"],           {"pass", "warn", "fail", "results"}),
                    ("extract-inner", ["extract-inner", str(pkg), str(jd), "--json"], {"extracted", "cnt_merged", "output", "files"})):
                rc, out = r.run_tool(argv)                 # stdout first, then stderr
                try:
                    obj, _ = json.JSONDecoder().raw_decode(out.lstrip())
                    good = rc == 0 and isinstance(obj, dict) and keys <= set(obj)
                except Exception:
                    good = False
                verdicts.append((label, good, rc, out[:120].replace("\n", " ")))
            r.check("lsx.json.legacy-docs", all(v[1] for v in verdicts),
                    "inspect/validate/extract-inner --json exit 0 and parse",
                    "; ".join(f"{l}: rc={rc} {o!r}" for l, g, rc, o in verdicts if not g))

        if tag == "hbt":
            # the backport check pulls just the executables before a job unpacks the whole game
            import cli as _cli
            exd = r.work / "lsx_hbt_exec"
            if exd.exists(): shutil.rmtree(exd)
            try:
                pulled = _cli._pull_executables(pkg, exd)
                err = ""
            except Exception as e:
                pulled, err = False, str(e)
            got = sorted(q.relative_to(exd).as_posix() for q in exd.rglob("*") if q.is_file()) if exd.exists() else []
            r.check("lsx.hbt.executables-only",
                    pulled and "eboot.bin" in got and all(_cli._is_executable_name(g) for g in got)
                    and sha(exd / "eboot.bin") == sha(full / "eboot.bin"),
                    f"{len(got)} executable(s) pulled, eboot.bin identical", f"{err} {got[:6]}")

        if tag == "synth":
            # empty dir members are recreated too, same as mkpfs
            sel2 = r.work / "lsx_synth_sel2"; sel2.mkdir(exist_ok=True)
            mf2 = r.work / "lsx_synth_members2.txt"; mf2.write_text("data/empty_dir\n")
            rc, log = r.run_tool(["extract-inner", str(pkg), str(sel2), "--members", str(mf2)])
            ed = sel2 / "data" / "empty_dir"
            r.check("lsx.synth.sel.empty-dir", rc == 0 and ed.is_dir() and not any(ed.iterdir()),
                    "an empty directory member is recreated", f"rc={rc}; {log[-200:]}")
            sel3 = r.work / "lsx_synth_sel3"; sel3.mkdir(exist_ok=True)
            mf3 = r.work / "lsx_synth_members3.txt"; mf3.write_text("does/not/exist\n")
            rc, log = r.run_tool(["extract-inner", str(pkg), str(sel3), "--members", str(mf3)])
            r.check("lsx.synth.sel.unknown-member", rc == 1 and "None of the requested" in log,
                    "refused with rc=1", f"rc={rc}; {log[-200:]}")


def make_png_1x1(colour: int, interlace: int = 0) -> bytes:
    """colour 2 RGB or 6 RGBA; for one pixel Adam7 data equals the plain data"""
    def chunk(tag: bytes, data: bytes) -> bytes:
        return (struct.pack(">I", len(data)) + tag + data
                + struct.pack(">I", binascii.crc32(tag + data) & 0xFFFFFFFF))
    ihdr = struct.pack(">IIBBBBB", 1, 1, 8, colour, 0, 0, interlace)
    idat = zlib.compress(b"\x00" + (b"\x10\x20\x30" if colour == 2 else b"\x10\x20\x30\x80"))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def make_bc7_dds(width: int, height: int) -> bytes:
    """DX10/BC7 header plus zeroed blocks, one mip"""
    head = bytearray(148)
    head[0:4] = b"DDS "
    struct.pack_into("<IIII", head, 4, 124, 0x1007, height, width)
    struct.pack_into("<I", head, 76, 32)             # pixel-format size
    struct.pack_into("<I", head, 80, 0x4)            # DDPF_FOURCC
    head[84:88] = b"DX10"
    struct.pack_into("<IIIII", head, 128, 98, 3, 0, 1, 0)
    return bytes(head) + bytes(((width + 3) // 4) * ((height + 3) // 4) * 16)


def test_publishing_rules(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    cid, tid = "UP9000-PPSA99099_00-PROSPERO00000000", "PPSA99099"

    def base(name: str) -> Path:
        d = r.work / name
        if d.exists(): shutil.rmtree(d)
        shutil.copytree(hbt, d)
        return d

    def build(src: Path, out_name: str):
        out = r.work / out_name
        if out.exists(): shutil.rmtree(out)
        out.mkdir()
        rc, log = r.run_cli([str(src), str(out), "--fpkg-build", str(src), "--content-id", cid,
                             "--title-id", tid, "--fpkg-inner", "none", "--fpkg-kraken-backend", "builtin"])
        return rc, log, next(out.glob("*.pkg"), None)

    src = base("rules_icon")
    bad_png = make_png_1x1(6, interlace=1)
    (src / "sce_sys" / "icon0.png").write_bytes(bad_png)
    (src / "sce_sys" / "icon0.dds").write_bytes(make_bc7_dds(256, 256))
    rc, log, pkg = build(src, "rules_icon_out")
    r.check("rules.icon0.converted",
            "[media] converted sce_sys/icon0.png to 8-bit RGB" in log and "interlaced" in log and "needs 512x512" in log,
            "icon0.png: RGBA, interlaced, 1x1 → 8-bit RGB 512x512",
            "\n".join(l for l in log.splitlines() if "[media]" in l or "[warn]" in l) or log[-300:])
    r.check("rules.icon0.stale-dds-regenerated",
            "the shipped one: 256x256, the PNG is 512x512" in log,
            "a DDS of the wrong size is generated again from the PNG",
            "\n".join(l for l in log.splitlines() if "[icon]" in l) or log[-300:])
    r.check("rules.icon0.validate", rc == 0 and pkg is not None and "image.icon0.dds" in log
            and re.search(r"summary: \d+ passed, \d+ warned, 0 failed", log) is not None,
            "validate checks icon0.png and icon0.dds and passes",
            "\n".join(l for l in log.splitlines() if "[FAIL]" in l or "summary:" in l) or log[-300:])
    r.check("rules.icon0.source-untouched", (src / "sce_sys" / "icon0.png").read_bytes() == bad_png,
            "source icon0.png unchanged", "the source was modified")

    # localized icons: the library used to drop every icon0_NN.dds from the CNT (#12)
    loc = base("rules_icon_loc")
    for n in ("icon0_10.png", "icon0_11.png"):
        (loc / "sce_sys" / n).write_bytes(make_png_1x1_rgb())
    (loc / "sce_sys" / "icon0_11.dds").write_bytes(make_bc7_dds(256, 256))
    rc_l, log_l, pkg_l = build(loc, "rules_icon_loc_out")
    r.check("rules.icon0-localized.validate",
            rc_l == 0 and pkg_l is not None and "image.icon0_10.dds" in log_l and "image.icon0_11.dds" in log_l
            and re.search(r"summary: \d+ passed, \d+ warned, 0 failed", log_l) is not None,
            "icon0_10.dds (generated) and icon0_11.dds (regenerated) are in the package",
            "\n".join(l for l in log_l.splitlines() if "[FAIL]" in l or "summary:" in l or "icon0_1" in l) or log_l[-300:])
    if pkg_l is not None:
        xl = r.work / "rules_icon_loc_x"
        if xl.exists(): shutil.rmtree(xl)
        rc_xl, _ = r.run_tool(["extract-inner", str(pkg_l), str(xl)])
        got = [n for n in ("icon0_10.dds", "icon0_11.dds")
               if (xl / "sce_sys" / n).is_file() and struct.unpack("<I", (xl / "sce_sys" / n).read_bytes()[128:132])[0] == 98]
        r.check("rules.icon0-localized.extract", rc_xl == 0 and len(got) == 2,
                "both localized BC7 icons come back out of the package", f"rc={rc_xl} found={got}")
        shutil.rmtree(xl, ignore_errors=True)
    if pkg is None:
        return
    x = r.work / "rules_pg_x"
    if x.exists(): shutil.rmtree(x)
    rc_x, _ = r.run_tool(["extract-inner", str(pkg), str(x)])
    ic = (x / "sce_sys" / "icon0.png").read_bytes()[:29] if (x / "sce_sys" / "icon0.png").is_file() else b""
    dd = (x / "sce_sys" / "icon0.dds").read_bytes()[:148] if (x / "sce_sys" / "icon0.dds").is_file() else b""
    r.check("rules.icon0.packed-form",
            rc_x == 0 and len(ic) == 29 and struct.unpack(">II", ic[16:24]) == (512, 512) and ic[24:26] == b"\x08\x02" and ic[28] == 0
            and len(dd) == 148 and struct.unpack("<II", dd[12:20]) == (512, 512) and struct.unpack("<I", dd[128:132])[0] == 98,
            "package: icon0.png 512x512 8-bit RGB non-interlaced, icon0.dds 512x512 BC7",
            f"icon0.png IHDR {ic[16:29].hex()} icon0.dds {dd[12:20].hex()}")

    rc, log, _ = build(x, "rules_pg_same")
    r.check("rules.playgo.one-chunk-made-anew", rc == 0 and "puts every file in chunk 0" in log,
            "a 1-chunk set with every file in chunk 0 is laid out anew, so a rebuild equals the first build",
            "\n".join(l for l in log.splitlines() if "[playgo]" in l) or log[-300:])
    (x / "extra-data.bin").write_bytes(b"x" * 100)
    rc, log, _ = build(x, "rules_pg_changed")
    r.check("rules.playgo.stale-set-regenerated",
            rc == 0 and "1 packed file(s) missing from its hash table" in log,
            "a set made for another tree is regenerated",
            "\n".join(l for l in log.splitlines() if "[playgo]" in l) or log[-300:])

    # a non-JSON param.json is refused: a generic one would lose the settings
    src = base("rules_badparam")
    (src / "sce_sys" / "param.json").write_bytes(b"\x89PNG\r\n\x1a\n not json")
    rc, log, pkg = build(src, "rules_badparam_out")
    r.check("rules.param-not-json.refused", rc != 0 and pkg is None and "param.json is not valid JSON" in log,
            "build refused with a clear message", f"rc={rc} pkg={pkg}: " + log[-300:])

    src = base("rules_empty_eboot")
    (src / "eboot.bin").write_bytes(b"")
    rc, log, pkg = build(src, "rules_empty_eboot_out")
    r.check("rules.eboot-empty.refused", rc != 0 and pkg is None and "truncated or empty" in log,
            "build refused with a clear message", f"rc={rc} pkg={pkg}: " + log[-300:])


def test_ps4_archive_to_library(r: Runner):
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from ps4_fixture import make_pkg
    src = r.work / "ps4_src"; out = r.work / "ps4_out"; zp = r.work / "ps4_set.zip"; ext = r.work / "ps4_ext"
    for d in (src, out, ext):
        shutil.rmtree(d, ignore_errors=True); d.mkdir(parents=True)
    cid = "UP0000-CUSA00001_00-SAMPLEGAME000000"
    make_pkg(src / "g.pkg", content_id=cid, content_type=0x1A, sfo={"TITLE": "Sample Game", "CATEGORY": "gd", "APP_VER": "01.00"})
    make_pkg(src / "u.pkg", content_id=cid, content_type=0x1A, sfo={"TITLE": "Sample Game", "CATEGORY": "gp", "APP_VER": "01.07"})
    for i in range(5):
        make_pkg(src / f"d{i}.pkg", content_id=cid, content_type=0x1B,
                 sfo={"TITLE": f"Sample Game - Item {i}", "CATEGORY": "ac", "VERSION": "01.00"})
    with zipfile.ZipFile(zp, "w") as z:
        for f in sorted(src.iterdir()):
            z.write(f, f"Sample.Set/{f.name}")
    zipfile.ZipFile(zp).extractall(ext)
    rc, log = r.run_cli(["placeholder", str(out), "--ps4-sort", str(ext), "--copy-mode", "keep"])
    top = out / "Sample Game [CUSA00001] [v01.07]"
    r.check("ps4.sort.rc", rc == 0, "sorted", log[-400:])
    r.check("ps4.sort.tree", (top / "Sample Game [CUSA00001] [v01.00].pkg").is_file()
            and (top / "Sample Game [CUSA00001] UPDATE [v01.07].pkg").is_file()
            and sorted(x.name for x in (top / "DLC Pack").iterdir())
                == [f"Sample Game DLC Item {i} [CUSA00001] [v01.07].pkg" for i in range(5)],
            "game, update and five DLCs in DLC Pack, named by the set's version",
            str(sorted(x.relative_to(out).as_posix() for x in out.rglob("*.pkg"))))
    lone = r.work / "ps4_lone"; shutil.rmtree(lone, ignore_errors=True); lone.mkdir()
    make_pkg(lone / "late.pkg", content_id=cid, content_type=0x1B, sfo={"TITLE": "Sample Game - Late", "CATEGORY": "ac", "VERSION": "01.00"})
    rc, log = r.run_cli(["placeholder", str(out), "--ps4-sort", str(lone)])
    r.check("ps4.sort.joins-library", rc == 0 and (top / "DLC Pack" / "Sample Game DLC Late [CUSA00001] [v01.07].pkg").is_file()
            and len([d for d in out.iterdir() if d.is_dir()]) == 1,
            "a later DLC joins the title folder and its DLC Pack", log[-300:])


def test_organize_real(r: Runner):
    hbt = fetch_hbt(r.work / "hbt")
    lib = r.work / "org_lib"; shutil.rmtree(lib, ignore_errors=True); lib.mkdir()
    (lib / "Rel.A").mkdir(); (lib / "Rel.B").mkdir()
    rc1, _ = r.run_cli([str(hbt), str(lib / "Rel.A"), "--pack", "--overwrite"])
    rc2, _ = r.run_cli([str(hbt), str(lib / "Rel.B"), "--fpkg-build", str(hbt), "--fpkg-inner", "none"])
    shutil.copytree(hbt, lib / "loose unpacked")
    (lib / "dl").mkdir()
    with zipfile.ZipFile(lib / "dl" / "set.zip", "w") as z:
        for f in hbt.rglob("*"):
            if f.is_file():
                z.write(f, f"Set/{f.relative_to(hbt)}")
    (lib / "dl" / "set.nfo").write_text("notes")
    for junk in ("._x.pkg", "Rel.A/._y.ffpfsc", ".DS_Store"):
        (lib / junk).write_bytes(b"\0")
    if not r.check("organize.fixture", rc1 == 0 and rc2 == 0, "image and package built", f"rc={rc1},{rc2}"):
        return
    before = sorted(str(p.relative_to(lib)) for p in lib.rglob("*") if not p.name.startswith("._") and p.name != ".DS_Store")
    planf, journal = r.work / "org_plan.json", r.work / "org_journal.json"
    rc, log = r.run_cli(["--organize-scan", str(lib), "--organize-plan", str(planf)])
    plan = json.loads(planf.read_text()) if planf.is_file() else {"moves": [], "stays": []}
    listed = [m["src"] for m in plan["moves"]] + [s["path"] for s in plan["stays"]]
    r.check("organize.scan", rc == 0 and "ORGANIZE_PROGRESS: 4/4" in log and not any("/._" in x for x in listed),
            f"{len(plan['moves'])} moves, no clutter listed", log[-400:])
    rc, log = r.run_cli(["--organize-apply", "--organize-plan", str(planf), "--organize-journal", str(journal)])
    tops = sorted(p.name for p in lib.iterdir() if not p.name.startswith("."))
    title = [t for t in tops if "[PPSA" in t]
    inside = sorted(p.name for p in (lib / title[0]).iterdir()) if title else []
    r.check("organize.apply", rc == 0 and len(title) == 1 and len([t for t in tops if t not in title]) == 0
            and any(n.endswith(".ffpfsc") for n in inside) and any(n.endswith(".pkg") for n in inside)
            and "set.zip" in inside and "set.nfo" in inside and not any(n.startswith("._") for n in inside),
            f"one title folder: {inside}", f"{tops} {inside} {log[-300:]}")
    rc, log = r.run_cli(["--organize-undo", "--organize-journal", str(journal)])
    after = sorted(str(p.relative_to(lib)) for p in lib.rglob("*") if not p.name.startswith("._") and p.name != ".DS_Store")
    r.check("organize.undo", rc == 0 and after == before, "the tree is back as it was", log[-300:])
    empty = r.work / "org_into"; shutil.rmtree(empty, ignore_errors=True)
    img = next((lib / "Rel.A").glob("*.ffpfsc"))
    rc, log = r.run_cli(["placeholder", str(empty), "--organize-into", str(img), "--copy-mode", "keep"])
    got = [p.relative_to(empty).as_posix() for p in empty.rglob("*.ffpfsc")]
    r.check("organize.into", rc == 0 and len(got) == 1 and "/" in got[0] and img.exists(),
            f"{got}", log[-400:])


def main():
    ap = argparse.ArgumentParser(description="fPKG pipeline end-to-end tests")
    ap.add_argument("--work", type=Path, default=Path(tempfile.gettempdir()) / "ffpfsc-fpkg-tests",
                    help="Working directory for fixtures and outputs (default: system temp).")
    ap.add_argument("--keep", action="store_true", help="Keep the working directory after the run")
    ap.add_argument("--only", type=str, default="",
                    help="Run only the tests whose name contains this substring (case-insensitive).")
    args = ap.parse_args()

    if args.work.exists():
        shutil.rmtree(args.work)
    args.work.mkdir(parents=True)
    print(f"[i] work dir: {args.work}")
    print(f"[i] ultrapkg-tool: {TOOL} ({'present' if TOOL.exists() else 'MISSING'})")

    r = Runner(args.work, args.keep)
    t0 = time.monotonic()
    for name, fn in [
        ("environment",                     test_environment),
        ("chain-1: folder → fPKG → folder", test_chain1_folder_pkg_folder),
        ("chain-2: folder → ffpfsc → fPKG", test_chain2_folder_ffpfsc_folder_pkg),
        ("chain-3: fPKG → folder → ffpfsc", test_chain3_pkg_folder_ffpfsc),
        ("inner modes (none/zlib/kraken)",  test_inner_modes),
        ("negative: no param.json",         test_negative_missing_param_json),
        ("negative: no eboot.bin",          test_negative_missing_eboot),
        ("negative: no-eboot pkg fails validate", test_no_eboot_caught_by_validate),
        ("negative: bad content id",        test_negative_bad_content_id),
        ("upgradable app gets a license",   test_upgradable_gets_license),
        ("short tail segment",              test_short_tail_segment),
        ("dump leftovers left out",         test_dump_leftovers_left_out),
        ("completeness against the list",  test_completeness_against_the_original_list),
        ("ampr index without leftovers",    test_ampr_index_without_leftovers),
        ("ampr index matches the package",  test_ampr_index_matches_the_package),
        ("ampr index kept for LZ4 packs",   test_ampr_index_kept_for_lz4_packs),
        ("ampr index after SELF fixes",     test_ampr_index_after_self_normalising),
        ("big folder: image to .pkg",       test_big_folder_image_to_pkg),
        ("title id mismatch warns",         test_title_id_mismatch_warns),
        ("sidecars never in the package",   test_sidecars_never_in_the_package),
        ("pkg route counts image files", test_pkg_route_counts_image_files),
        ("rebuild replaces only when checked", test_rebuild_replaces_source_only_when_checked),
        ("pkg rebuild, packed small files", test_pkg_rebuild_with_packed_small_files),
        ("constant blocks read back",       test_constant_blocks_read_back),
        ("retail keeps the source kernel",  test_retail_keeps_kernel_as_the_source_has_it),
        ("rebuild drops the added kernel",  test_rebuild_drops_the_added_kernel),
        ("unreal paks get PlayGo chunks",   test_unreal_paks_get_playgo_chunks),
        ("unreal paks beyond 255 chunks",   test_unreal_paks_beyond_255_chunks),
        ("unreal chunk rules",              test_unreal_chunk_rules),
        ("unreal config syntax",            test_unreal_config_syntax),
        ("unreal layout guards",            test_unreal_layout_guards),
        ("unpackable names refused",        test_unpackable_names),
        ("header and tail damage",          test_header_and_tail_damage),
        ("fakelib header on rebuild",       test_fakelib_keeps_its_header_on_rebuild),
        ("pfs-version.dat from param.json", test_pfs_version_from_param),
        ("scenario images get DDS",         test_scenario_images_get_dds),
        ("playgo own set",                  test_playgo_own_set),
        ("rebuild matches first build",     test_rebuild_matches_first_build),
        ("extract-outer default",            test_extract_outer_default),
        ("non-ASCII names round trip",      test_non_ascii_names),
        ("name limits",                     test_name_limits),
        ("PlayGo chunk order",              test_playgo_chunk_order),
        ("dedup switch",                    test_dedup_switch),
        ("kept set guard",                  test_kept_set_guard),
        ("PlayGo coverage shapes",          test_playgo_coverage_shapes),
        ("damaged blocks refused",          test_damaged_blocks_refused),
        ("cut packages refused",            test_cut_package_refused),
        ("empty folders extracted",         test_empty_folders_extracted),
        ("build refuses invalid games",     test_build_refuses_invalid_games),
        ("unreal tiny chunks",              test_unreal_tiny_chunks),
        ("source never lost",               test_source_never_lost),
        ("roundtrip byte for byte",         test_roundtrip_byte_for_byte),
        ("planted junk never in an output", test_planted_junk_never_reaches_an_output),
        ("exFAT stage builds clean",        test_exfat_stage_builds_clean),
        ("identity: param.json wins",       test_identity_from_param_json),
        ("kraken fast preset (0)",          test_kraken_fast_preset),
        ("validate: reject .ffpfsc",        test_validate_catches_untouched_ffpfsc),
        ("tool-path resolution",            test_tool_path_resolution),
        ("chain-4: .ffpfsc → fPKG one-click", test_chain4_image_to_fpkg_oneclick),
        ("gui progress translation",        test_gui_progress_translation),
        ("determinism: byte-identical",     test_deterministic_build),
        ("ps4: archive to library",         test_ps4_archive_to_library),
        ("organize: real containers",       test_organize_real),
        ("stage in place = copy mode",      test_stage_in_place_matches_copy),
        ("pkg rebuild reuses Kraken blocks", test_pkg_rebuild_reuses_blocks),
        ("list-inner + selective extract",  test_list_and_selective_extract),
        ("ampr index rebuilt in staging",   test_ampr_index_rebuilt),
        ("publishing rules in staging",     test_publishing_rules),
        ("build temp contained",            test_build_temp_is_contained),
        ("ps5 repair: check and rebuild",   test_ps5_repair_rebuild),
        ("ps5 repair: trophies and AMPR",   test_ps5_repair_trophies_and_ampr),
    ]:
        if args.only and args.only.lower() not in name.lower():
            continue
        r.run(name, fn)

    exitcode = r.summary()
    print(f"[i] wall time: {time.monotonic()-t0:.1f}s")

    if not args.keep:
        shutil.rmtree(args.work, ignore_errors=True)
    sys.exit(exitcode)


if __name__ == "__main__":
    main()
