# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""ampr_emu.index (AMPRIDX3): the path index the AMPR runtimes resolve /app0 files through.

48 byte header, 24 byte records sorted by the folded path, a NUL-terminated "/app0/..." blob,
then an open-addressed slot table. Same bytes as ampr_emu's build_ampr_index.py for a folder.
"""
from __future__ import annotations

import os
import struct
import sys
from dataclasses import dataclass
from pathlib import Path

NAME = "ampr_emu.index"
MAGIC = b"AMPRIDX3"
VERSION = 3
HEADER = struct.Struct("<8sIIQQQII")
RECORD = struct.Struct("<IIQq")
SLOT = struct.Struct("<QII")
SLOT_SHARED = 1
# the slot hash basis is the FNV-1a 64 offset basis with its last digit dropped, as the runtime has it
SLOT_BASIS = 1469598103934665603
FNV_PRIME = 1099511628211
# emulator journal and log, never part of the game
_NOT_INDEXED = {"/app0/ampr_commands.bin", "/app0/apr_emu.log"}


class AmprIndexError(RuntimeError):
    pass


@dataclass(frozen=True)
class Entry:
    path: str       # "/app0/..."
    size: int
    mtime: int


def fold(path: str) -> bytes:
    """the runtime's key: UTF-8, backslash to slash, only ASCII A-Z lowered"""
    raw = path.replace("\\", "/").encode("utf-8")
    return raw.translate(_ASCII_LOWER)


_ASCII_LOWER = bytes(b + 32 if 65 <= b <= 90 else b for b in range(256))


def slot_hash(path: str) -> int:
    h = SLOT_BASIS
    for b in fold(path):
        h = ((h ^ b) * FNV_PRIME) & 0xFFFFFFFFFFFFFFFF
    return h or 1


def _slot_count(n: int) -> int:
    count = 2
    while count < n * 2:
        count <<= 1
    return count


def to_bytes(entries: list[Entry]) -> bytes:
    """the index for entries, which must be unique after folding"""
    if not entries or len(entries) > 0xFFFFFFFE:
        raise AmprIndexError("an AMPR index needs 1 to 4294967294 files")
    rows = sorted(entries, key=lambda e: fold(e.path))
    blob, records = bytearray(), bytearray()
    for e in rows:
        raw = e.path.encode("utf-8")
        if len(blob) > 0xFFFFFFFF or len(raw) > 0xFFFFFFFF:
            raise AmprIndexError("AMPR index path blob is too large")
        records += RECORD.pack(len(blob), len(raw), e.size, e.mtime)
        blob += raw + b"\0"
    slots = [(0, 0, 0)] * _slot_count(len(rows))
    mask = len(slots) - 1
    for number, e in enumerate(rows, 1):
        h = slot_hash(e.path)
        pos, shared = h & mask, 0
        while slots[pos][1]:
            if slots[pos][0] == h:
                # same 64-bit hash: both get the flag, the runtime then compares full paths
                slots[pos] = (h, slots[pos][1], slots[pos][2] | SLOT_SHARED)
                shared = SLOT_SHARED
            pos = (pos + 1) & mask
        slots[pos] = (h, number, shared)
    end = HEADER.size + len(records) + len(blob)
    slots_at = (end + SLOT.size - 1) & ~(SLOT.size - 1)
    out = bytearray(HEADER.pack(MAGIC, VERSION, RECORD.size, len(rows), len(blob), slots_at, SLOT.size,
                                len(slots)))
    out += records + blob + bytes(slots_at - end)
    for s in slots:
        out += SLOT.pack(*s)
    return bytes(out)


def scan(root: Path, output: Path | None = None, warn=None) -> list[Entry]:
    """every regular file under root as an /app0 entry; two paths equal after folding are an error"""
    root = Path(root).resolve()
    if not root.is_dir():
        raise AmprIndexError(f"not a folder: {root}")
    skip = set()
    if output is not None:
        output = Path(output).resolve()
        skip = {output, output.with_suffix(output.suffix + ".tmp")}
    warn = warn or (lambda m: print(f"warning: {m}", file=sys.stderr))
    seen: dict[bytes, str] = {}
    out: list[Entry] = []
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames.sort(key=fold)
        for name in sorted(filenames, key=fold):
            p = Path(dirpath) / name
            try:
                if p.resolve() in skip:
                    continue
            except OSError as e:
                warn(f"skipping {p}: {e}")
                continue
            path = "/app0/" + p.relative_to(root).as_posix()
            if path.lower() in _NOT_INDEXED:
                continue
            try:
                st = p.stat()
            except OSError as e:
                warn(f"skipping {path}: {e}")
                continue
            if not p.is_file():
                continue
            if any(c in path for c in "\t\n\r"):
                # the runtime's index can't hold them; the file stays loose and unindexed
                warn(f"skipping a path with a tab or line break: {path}")
                continue
            key = fold(path)
            if key in seen:
                raise AmprIndexError(f"two paths differ only in letter case: {seen[key]} and {path}")
            seen[key] = path
            out.append(Entry(path, st.st_size, int(st.st_mtime)))
    return out


def build(root: Path, output: Path | None = None, warn=None) -> int:
    """writes root/ampr_emu.index (or output) for the folder; returns the file count"""
    root = Path(root).resolve()
    output = Path(output).resolve() if output is not None else root / NAME
    entries = scan(root, output, warn)
    if not entries:
        raise AmprIndexError(f"no files to index in {root}")
    data = to_bytes(entries)
    output.parent.mkdir(parents=True, exist_ok=True)
    tmp = output.with_suffix(output.suffix + ".tmp")
    tmp.write_bytes(data)
    tmp.replace(output)
    return len(entries)


def parse(data: bytes) -> list[Entry]:
    """the records in their on-disk order (record n is file id n)"""
    if len(data) < HEADER.size:
        raise AmprIndexError(f"{NAME} is shorter than its header")
    magic, version, rec_size, count, blob_len, slots_at, slot_size, slot_count = HEADER.unpack_from(data)
    if magic != MAGIC or version != VERSION or rec_size != RECORD.size:
        raise AmprIndexError(f"{NAME} is not an AMPRIDX3 index")
    blob_at = HEADER.size + count * RECORD.size
    if blob_at + blob_len > len(data) or slots_at < blob_at + blob_len or slots_at > len(data):
        raise AmprIndexError(f"{NAME} tables lie outside the file")
    if slot_count and slot_size == 0:
        raise AmprIndexError(f"{NAME} slot table is invalid")
    out = []
    for i in range(count):
        off, n, size, mtime = RECORD.unpack_from(data, HEADER.size + i * RECORD.size)
        if off + n >= blob_len or data[blob_at + off + n] != 0:
            raise AmprIndexError(f"{NAME}: record {i} path is out of range")
        try:
            path = data[blob_at + off:blob_at + off + n].decode("utf-8")
        except UnicodeDecodeError:
            raise AmprIndexError(f"{NAME}: record {i} path is not UTF-8") from None
        out.append(Entry(path, size, mtime))
    return out
