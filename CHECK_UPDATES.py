#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""Every pinned upstream dependency against its newest release. Reads the pins from the repo, asks GitHub
(through `gh`), PyPI, NuGet, 7-zip.org and rarlab.com, prints one line per dependency. Read-only."""
import json
import re
import subprocess
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent
UA = {"User-Agent": "Mozilla/5.0 (Macintosh) dependency-check"}


def read(rel: str) -> str:
    return (ROOT / rel).read_text(encoding="utf-8", errors="replace")


def pin(rel: str, pattern: str) -> str:
    m = re.search(pattern, read(rel), re.M)
    return m.group(1) if m else "?"


def gh(path: str):
    r = subprocess.run(["gh", "api", path], capture_output=True, text=True)
    return json.loads(r.stdout) if r.returncode == 0 and r.stdout.strip() else None


def http(url: str) -> str:
    with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=30) as resp:
        return resp.read().decode("utf-8", "replace")


def gh_release(repo: str) -> str:
    rel = gh(f"repos/{repo}/releases/latest")
    if rel:
        return rel["tag_name"].lstrip("v")
    tags = gh(f"repos/{repo}/tags?per_page=1")
    return tags[0]["name"].lstrip("v") if tags else "?"


def gh_head(repo: str) -> str:
    c = gh(f"repos/{repo}/commits?per_page=1")
    return f"{c[0]['sha'][:7]} ({c[0]['commit']['committer']['date'][:10]})" if c else "?"


def norm(v: str) -> tuple:
    return tuple(int(x) for x in re.findall(r"\d+", v))


rows = []


def add(name: str, pinned: str, latest: str, note: str = "", newer=None):
    if newer is None:
        newer = latest not in ("?", "") and pinned != "?" and norm(latest) > norm(pinned)
    rows.append((name, pinned, latest, "UPDATE" if newer else "ok", note))


def check(name, fn):
    try:
        fn()
    except Exception as e:  # one unreachable source must not stop the rest
        rows.append((name, "?", "?", "error", str(e)[:80]))


check("ampr_emu", lambda: add("ampr_emu (LZ4 pack format reference)", "-", gh_release("drakmor/ampr_emu"),
                              "check tools/ampr_pack*.py if the LZ4 pack format changed", newer=False))
check("ampr-emu-ng", lambda: add("ampr-emu-ng (LZ4 and zstd runtime)", pin("FETCH_AMPR_EMU.sh", r"^NG_VER=(\S+)"),
                                 gh_release("quer3q/ampr-emu-ng")))
check("ps5-dump-forge", lambda: add("ps5-dump-forge (zstd and LZ4 format reference)", "-",
                                    gh_release("quer3q/ps5-dump-forge"),
                                    "check docs/zstd.md and docs/LZ4.md if a format changed", newer=False))
check("OpenSSL", lambda: add("OpenSSL 3.5 LTS", pin("BUILD_OPENSSL.sh", r"^VER=(\S+)"),
                             max((t["name"].replace("openssl-", "") for t in gh("repos/openssl/openssl/tags?per_page=100") or []
                                  if re.fullmatch(r"openssl-3\.5\.\d+", t["name"])), key=norm, default="?")))
check("7-Zip", lambda: add("7-Zip", pin("FETCH_7ZIP.sh", r"^VER=(\S+)"),
                           max((m.replace(".", "") for m in re.findall(r"7-Zip (\d+\.\d+)", http("https://www.7-zip.org/download.html"))),
                               key=norm, default="?")))
@__import__("functools").cache
def unrar_latest() -> tuple[str, str]:
    # rarlab's file names count up (unrarsrc-7.3.2 holds 7.30 beta 2); the version is in version.hpp
    import io, tarfile
    name = re.search(r"unrarsrc-[\d.]+?\.tar\.gz", http("https://www.rarlab.com/rar_add.htm")).group(0)
    with urllib.request.urlopen(urllib.request.Request("https://www.rarlab.com/rar/" + name, headers=UA), timeout=60) as r:
        with tarfile.open(fileobj=io.BytesIO(r.read()), mode="r:gz") as t:
            hpp = t.extractfile("unrar/version.hpp").read().decode()
    v = {k: int(n) for k, n in re.findall(r"RARVER_(\w+)\s+(\d+)", hpp)}
    beta = f" beta {v['BETA']}" if v.get("BETA") else ""
    return f"{v['MAJOR']}.{v['MINOR']:02d}{beta}", "" if not beta else f"{name} is a beta; take a release only"


check("UnRAR", lambda: add("UnRAR source",
                           pin("backend/unrar/src/version.hpp", r"RARVER_MAJOR\s+(\d+)") + "."
                           + pin("backend/unrar/src/version.hpp", r"RARVER_MINOR\s+(\d+)"),
                           *unrar_latest(), newer=None if "beta" not in unrar_latest()[0] else False))
check("MkPFS", lambda: add("MkPFS (vendored)", pin("backend/mkpfs/__init__.py", r'__version__: str = "([^"]+)"'),
                           gh_release("PSBrew/MkPFS")))
check("LibProsperoPkg", lambda: add("LibProsperoPkg (drakmor fork)", "1.2.0+a3ee4c1a", gh_head("drakmor/LibProsperoPkg"),
                                    "new build comes with fpkg-gui on drakmor's Discord", newer=False))
check("LibProsperoPkg SvenGDK", lambda: add("LibProsperoPkg (SvenGDK)", "-", gh_head("SvenGDK/LibProsperoPKG"), newer=False))
check("LibOrbisPkg", lambda: add("LibOrbisPkg", pin("backend/native/NOTICE.LibOrbisPkg", r"commit ([0-9a-f]{7})"),
                                 gh_head("maxton/LibOrbisPkg"), newer=False))
check("make_fself", lambda: add("make_fself (drakmor)", "-", gh_head("drakmor/make_fself"), newer=False))

for line in read("requirements-build.txt").splitlines():
    m = re.match(r"([A-Za-z0-9_.\-]+)==([^\s;]+)", line)
    if m:
        name, ver = m.groups()
        check(name, lambda n=name, v=ver: add(f"pip {n}", v, json.loads(http(f"https://pypi.org/pypi/{n}/json"))["info"]["version"]))
for name, ver in re.findall(r'PackageReference Include="([^"]+)" Version="([^"]+)"',
                            read("backend/native/src/ultrapkg-tool/PkgTool.csproj")):
    check(name, lambda n=name, v=ver: add(f"NuGet {n}", v,
                                          json.loads(http(f"https://api.nuget.org/v3-flatcontainer/{n.lower()}/index.json"))["versions"][-1],
                                          "pinned to what LibProsperoPkg was built against" if n in (
                                              "BCnEncoder.Net", "CommunityToolkit.HighPerformance", "Magick.NET-Q8-AnyCPU") else ""))

w = max(len(r[0]) for r in rows)
for name, pinned, latest, state, note in rows:
    print(f"{state:7} {name:<{w}}  {pinned:<16} -> {latest:<24} {note}")
sys.exit(0)
