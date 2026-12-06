# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""For the diagnostic report: what the last job read and wrote, so a bug report shows how the
package differs from its source. File names and sizes for everything; checksums and the first
64 bytes for the files a build changes (executables, libraries, sce_sys, AMPR indexes).
Reads only, never writes next to the source or the output."""
import hashlib
import json
import subprocess
import tempfile
from pathlib import Path

import fpkg

MAX_LISTED = 200_000


def is_key(rel: str) -> bool:
    r = rel.lower()
    return (r == "eboot.bin" or r.startswith(("sce_module/", "sce_modules/", "fakelib", "sce_sys/", "ampr_"))
            or r.endswith((".prx", ".sprx", ".elf", ".self")))


def _row(rel: str, path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        head = f.read(64)
        h.update(head)
        for b in iter(lambda: f.read(4 << 20), b""):
            h.update(b)
    return f"{rel}\t{path.stat().st_size}\t{h.hexdigest()}\t{head.hex()}"


def _folder(zf, tag: str, root: Path) -> None:
    files = sorted((p for p in root.rglob("*") if p.is_file()), key=lambda p: p.relative_to(root).as_posix())
    rows = [f"{p.relative_to(root).as_posix()}\t{p.stat().st_size}" for p in files[:MAX_LISTED]]
    if len(files) > MAX_LISTED:
        rows.append(f"... {len(files) - MAX_LISTED} more")
    zf.writestr(f"job/{tag}_files.tsv", "\n".join(rows) + "\n")
    keys = [_row(p.relative_to(root).as_posix(), p) for p in files if is_key(p.relative_to(root).as_posix())]
    zf.writestr(f"job/{tag}_key_files.tsv", "\n".join(keys) + "\n")
    pj = root / "sce_sys" / "param.json"
    if pj.is_file():
        zf.write(pj, f"job/{tag}_param.json")


def _package(zf, tag: str, pkg: Path) -> None:
    try:
        zf.writestr(f"job/{tag}_inspect.json", json.dumps(fpkg.inspect_json(pkg), indent=1))
    except Exception as e:
        zf.writestr(f"job/{tag}_inspect.json", json.dumps({"error": str(e)}))
    if fpkg.is_ps4(pkg):
        return
    try:
        listing = fpkg.list_inner(pkg)
    except Exception as e:
        zf.writestr(f"job/{tag}_files.json", json.dumps({"error": str(e)}))
        return
    zf.writestr(f"job/{tag}_files.json", json.dumps(listing, indent=1))
    r = subprocess.run([str(fpkg.tool_path()), "constant-spans", str(pkg)], capture_output=True, text=True,
                       encoding="utf-8", errors="replace", timeout=3600)
    zf.writestr(f"job/{tag}_constant_spans.json", (r.stdout or r.stderr).strip() + "\n")
    want = [e["path"] for e in listing.get("entries") or [] if e.get("type") == "file" and is_key(e["path"])]
    with tempfile.TemporaryDirectory(prefix="ultrapack_diag_") as td:
        td = Path(td)
        (td / "m.txt").write_text("\n".join(want) + "\n", encoding="utf-8")
        fpkg.extract_members(pkg, td / "x", td / "m.txt", on_line=lambda _l: None)
        rows = [_row(p, td / "x" / p) if (td / "x" / p).is_file() else f"{p}\tmissing" for p in want]
        zf.writestr(f"job/{tag}_key_files.tsv", "\n".join(rows) + "\n")
        pj = td / "x" / "sce_sys" / "param.json"
        if pj.is_file():
            zf.write(pj, f"job/{tag}_param.json")


def collect(zf, source, output) -> list[str]:
    """adds job/source_* and job/output_* to the open zip; returns notes for session_info"""
    notes = []
    for tag, p in (("source", source), ("output", output)):
        if not p:
            notes.append(f"{tag}: none")
            continue
        p = Path(str(p).strip('"'))
        try:
            if p.is_dir():
                _folder(zf, tag, p)
                notes.append(f"{tag}: folder {p}")
            elif p.is_file() and p.suffix.lower() == ".pkg":
                _package(zf, tag, p)
                notes.append(f"{tag}: package {p}")
            elif p.exists():
                notes.append(f"{tag}: {p} ({p.stat().st_size} bytes, not read)")
            else:
                notes.append(f"{tag}: {p} (gone)")
        except Exception as e:
            notes.append(f"{tag}: {p} could not be read: {e}")
    return notes
