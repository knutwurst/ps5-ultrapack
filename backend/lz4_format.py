# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""LZ4 asset packs: writer and reader for ampr_emu's pack format, which ampr-emu-ng reads.

ampr_assets.index (AMPRPAK4 v4) lists every file of ampr_emu.index in the same order, loose or
packed; packed files point to chunks in ampr_assets-NNN.pak volumes (AMPRDAT3 v3), each chunk one
raw LZ4 block or stored raw. ampr_assets.index.crc (AMPRCRC1) holds the CRC of every decoded
chunk, ampr_assets.index.runtime (AMPRCFG1) optional runtime settings.

Written from ps5-dump-forge's LZ4 reader and docs and ampr-emu-ng's manifest code. The packing
choices (placement, raw or LZ4, lanes, auto-loose, build id) follow ampr_emu's ampr_pack.py 4.0,
so a game packed here has the same bytes as one packed by it with the same profile.
"""
from __future__ import annotations

import fnmatch
import hashlib
import json
import math
import os
import struct
import tomllib
import zlib
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field, replace
from pathlib import Path, PurePosixPath
from string import Formatter

import ampr_index

try:
    import lz4.block as _lz4
except ImportError:                     # pragma: no cover - the app ships lz4
    _lz4 = None

INDEX_NAME = "ampr_assets.index"
PACK_PATTERN = "ampr_assets-{id:03d}.pak"
CRC_SUFFIX, RUNTIME_SUFFIX = ".crc", ".runtime"

PAK_MAGIC, DAT_MAGIC, CRC_MAGIC, CFG_MAGIC = b"AMPRPAK4", b"AMPRDAT3", b"AMPRCRC1", b"AMPRCFG1"
ENDIAN_MARKER = 0x01020304
PAK_HEADER = struct.Struct("<8sIIII16sQQIIIIQQQQQIIQ")
FILE_REC = struct.Struct("<QQqIIIIIBBH")
CHUNK_REC = struct.Struct("<QI")
PACK_REC = struct.Struct("<QQIIII")
DAT_HEADER = struct.Struct("<8sIIII16sQQII")
CRC_HEADER = struct.Struct("<8sII16sQII")
CFG = struct.Struct("<8sII16sQQIIII")

F_PACKED, F_STORE_ONLY, F_STREAMING, F_HOT, F_RANDOM = 1, 2, 4, 8, 16
F_KNOWN = 0x1F
C_SHARED, C_STREAMING, C_CONTAINED, C_ALIGNED = 1, 2, 4, 8
C_KNOWN = 0x0F
CODEC_RAW, CODEC_LZ4 = 0, 1
P_STRIPED, P_PAGE_LAYOUT = 1, 2
MIN_SHIFT, MAX_SHIFT = 14, 20
MIN_PAGE, MAX_PAGE = 1 << 12, 1 << 20
ALIGN = 64
OFFSET_MASK = (1 << 48) - 1
# runtime limits ps5-dump-forge checks at open
MAX_MANIFEST, MAX_FILES, MAX_CHUNKS, MAX_PACKS = 512 << 20, 2_000_000, 16_000_000, 1024
PATH_MAX, NAME_MAX = 1023, 255
# part of the build id recipe: ampr_pack 4.0 hashes this config description
_BUILD_ID_TOOL = "4.0"


class Lz4FormatError(RuntimeError):
    pass


def crc32(data, seed: int = 0) -> int:
    return zlib.crc32(data, seed) & 0xFFFFFFFF


def _crc_zeroed(head: bytes, at: int) -> int:
    return crc32(bytes(head[:at]) + bytes(4) + bytes(head[at + 4:]))


def _up(value: int, align: int) -> int:
    return (value + align - 1) & ~(align - 1)


def _pow2(v: int) -> bool:
    return v > 0 and not v & (v - 1)


def fnv1a64(data: bytes) -> int:
    h = 0xCBF29CE484222325
    for b in data:
        h = ((h ^ b) * 0x100000001B3) & 0xFFFFFFFFFFFFFFFF
    return h or 1


def path_hash(path: str) -> int:
    """manifest path hash of a full /app0 path"""
    return fnv1a64(ampr_index.fold(path))


def canonical(path: str) -> str:
    """'/app0/...' with slashes, empty and '.' parts dropped; '..' that leaves /app0 is an error"""
    parts: list[str] = []
    for part in path.replace("\\", "/").split("/"):
        if part in ("", "."):
            continue
        if "\0" in part:
            raise Lz4FormatError("a path holds a NUL byte")
        if part == "..":
            if not parts:
                raise Lz4FormatError(f"{path} leaves the game folder")
            parts.pop()
        else:
            parts.append(part)
    full = "/" + "/".join(parts)
    if full.lower() == "/app0":
        return "/app0"
    if not full.lower().startswith("/app0/"):
        raise Lz4FormatError(f"{path} is outside /app0")
    return full


def relative(path: str) -> str:
    full = canonical(path)
    return "" if full.lower() == "/app0" else full[6:]


def safe_join(root: Path, rel: str) -> Path:
    """root/rel for a relative '/'-path that can't climb out of root"""
    if (not rel or "\\" in rel or rel.startswith("/") or rel.endswith("/")
            or any(p in ("", ".", "..") for p in rel.split("/"))):
        raise Lz4FormatError(f"unsafe path {rel!r}")
    target = Path(root).joinpath(*PurePosixPath(rel).parts)
    base = Path(root).resolve()
    parent = target.parent.resolve()
    if parent != base and base not in parent.parents:
        raise Lz4FormatError(f"{rel!r} leads out of {root}")
    return target


def glob_match(rel: str, patterns) -> bool:
    """fnmatchcase on '/'-paths without a leading slash; '*' crosses folders"""
    rel = rel.replace("\\", "/").lstrip("/")
    return any(fnmatch.fnmatchcase(rel, p.replace("\\", "/").lstrip("/")) for p in patterns)


# LZ4 blocks

def lz4_compress(raw: bytes, mode: str, level: int, acceleration: int) -> bytes:
    if _lz4 is None:
        raise Lz4FormatError("the lz4 module is missing (pip install lz4)")
    if mode == "hc":
        return _lz4.compress(raw, mode="high_compression", compression=max(1, min(level, 12)), store_size=False)
    return _lz4.compress(raw, mode="fast", acceleration=max(1, acceleration), store_size=False)


def lz4_decompress(stored: bytes, size: int) -> bytes:
    if _lz4 is None:
        raise Lz4FormatError("the lz4 module is missing (pip install lz4)")
    try:
        out = _lz4.decompress(stored, uncompressed_size=size)
    except Exception as e:      # lz4.block.LZ4BlockError
        raise Lz4FormatError(f"an LZ4 block is damaged: {e}") from e
    if len(out) != size:
        raise Lz4FormatError(f"an LZ4 block decodes to {len(out)} bytes, {size} expected")
    return out


# profile (ampr_pack's TOML)

_UNITS = {"b": 1, "k": 1000, "kb": 1000, "kib": 1024, "m": 1000 ** 2, "mb": 1000 ** 2, "mib": 1024 ** 2,
          "g": 1000 ** 3, "gb": 1000 ** 3, "gib": 1024 ** 3, "t": 1000 ** 4, "tb": 1000 ** 4, "tib": 1024 ** 4}


def parse_size(value) -> int:
    """bytes from 65536, "64KiB", "1_000k" ..."""
    if isinstance(value, int):
        if value < 0:
            raise Lz4FormatError("a size can't be negative")
        return value
    if not isinstance(value, str):
        raise Lz4FormatError(f"{value!r} is not a size")
    text = value.strip().replace("_", "")
    cut = len(text)
    while cut and text[cut - 1].isalpha():
        cut -= 1
    unit = text[cut:].lower() or "b"
    if not text or unit not in _UNITS:
        raise Lz4FormatError(f"{value!r} is not a size")
    try:
        number = float(text[:cut])
    except ValueError:
        raise Lz4FormatError(f"{value!r} is not a size") from None
    if not math.isfinite(number) or number * _UNITS[unit] < 0:
        raise Lz4FormatError(f"{value!r} is not a size")
    return int(number * _UNITS[unit])


def block_shift(value) -> int:
    size = parse_size(value)
    if not _pow2(size) or not MIN_SHIFT <= size.bit_length() - 1 <= MAX_SHIFT:
        raise Lz4FormatError(f"block size {size} is not a power of two from 16 KiB to 1 MiB")
    return size.bit_length() - 1


@dataclass(frozen=True)
class Group:
    name: str
    pack_count: int = 1
    assignment: str = "balanced"
    max_pack_size: int = 0
    stripe_large_files: bool = False
    stripe_threshold: int = 256 << 20
    stripe_group_blocks: int = 8
    io_page_size: int = 0

    def describe(self) -> dict:
        return {"name": self.name, "pack_count": self.pack_count, "assignment": self.assignment,
                "max_pack_size": self.max_pack_size, "stripe_large_files": self.stripe_large_files,
                "stripe_threshold": self.stripe_threshold, "stripe_group_blocks": self.stripe_group_blocks,
                "io_page_size": self.io_page_size}


@dataclass(frozen=True)
class Rule:
    action: str                     # compress, store, loose
    include: tuple = ("**",)
    exclude: tuple = ()
    block_shift: int = 16
    group: str = "default"
    mode: str = "hc"
    level: int = 12
    acceleration: int = 1
    min_savings_bytes: int = 64
    min_savings_ratio: float = 0.01
    io_neutral_min_savings_bytes: int = 8192
    io_neutral_min_savings_ratio: float = 0.125
    layout: str = "auto"            # auto, random, mixed, streaming
    streaming: bool = False
    hot: bool = False
    force_pack: bool = False

    def matches(self, rel: str) -> bool:
        return glob_match(rel, self.include) and not glob_match(rel, self.exclude)

    @property
    def placement(self) -> str:
        if self.layout != "auto":
            return self.layout
        return "streaming" if self.streaming else "random" if self.hot else "mixed"

    def describe(self) -> dict:
        return {"action": self.action, "include": list(self.include), "exclude": list(self.exclude),
                "block_shift": self.block_shift, "group": self.group, "mode": self.mode, "level": self.level,
                "acceleration": self.acceleration, "min_savings_bytes": self.min_savings_bytes,
                "min_savings_ratio": self.min_savings_ratio,
                "io_neutral_min_savings_bytes": self.io_neutral_min_savings_bytes,
                "io_neutral_min_savings_ratio": self.io_neutral_min_savings_ratio, "layout": self.layout,
                "streaming": self.streaming, "hot": self.hot, "force_pack": self.force_pack}


@dataclass(frozen=True)
class RuntimeSettings:
    decoded_cache_bytes: int
    physical_cache_bytes: int
    workers: int
    latency_reserve_workers: int

    def check(self) -> None:
        vals = (self.decoded_cache_bytes, self.physical_cache_bytes, self.workers, self.latency_reserve_workers)
        if any(type(v) is not int for v in vals):
            raise Lz4FormatError("[runtime] values must be integers")
        if not 1 <= self.workers <= 16 or not 0 <= self.latency_reserve_workers < self.workers:
            raise Lz4FormatError("[runtime] workers must be 1 to 16, latency_reserve_workers below that")
        for v in vals[:2]:
            if not 0 <= v < 1 << 64 or v % 16384:
                raise Lz4FormatError("[runtime] cache sizes must be multiples of 16 KiB")

    def to_bytes(self, build_id: bytes) -> bytes:
        self.check()
        head = bytearray(CFG.pack(CFG_MAGIC, 1, CFG.size, build_id, self.decoded_cache_bytes,
                                  self.physical_cache_bytes, self.workers, self.latency_reserve_workers, 0, 0))
        struct.pack_into("<I", head, 56, crc32(head))
        return bytes(head)

    @classmethod
    def from_bytes(cls, data: bytes, build_id: bytes) -> "RuntimeSettings":
        if len(data) != CFG.size:
            raise Lz4FormatError(f"{INDEX_NAME}{RUNTIME_SUFFIX} has the wrong size")
        magic, ver, size, bid, dec, phys, workers, reserve, crc, flags = CFG.unpack(data)
        if (magic != CFG_MAGIC or ver != 1 or size != CFG.size or bid != build_id or flags
                or _crc_zeroed(data, 56) != crc):
            raise Lz4FormatError(f"{INDEX_NAME}{RUNTIME_SUFFIX} does not belong to these packs or is damaged")
        s = cls(dec, phys, workers, reserve)
        s.check()
        return s


@dataclass
class Profile:
    runtime: RuntimeSettings | None = None
    index_name: str = INDEX_NAME
    pack_pattern: str = PACK_PATTERN
    default_action: str = "loose"
    default_block_shift: int = 16
    io_page_size: int = 64 << 10
    payload_alignment: int = 64 << 10
    chunk_alignment: int = ALIGN
    workers: int = max(1, min(8, os.cpu_count() or 1))
    compression_mode: str = "hc"
    compression_level: int = 12
    acceleration: int = 1
    min_savings_bytes: int = 64
    min_savings_ratio: float = 0.01
    io_neutral_min_savings_bytes: int = 8 << 10
    io_neutral_min_savings_ratio: float = 0.125
    deduplicate: bool = True
    deduplicate_scope: str = "lane"
    deduplicate_streaming: bool = False
    preserve_mtime: bool = True
    validate_index_metadata: bool = True
    self_contained: bool = False         # auto-loose may not drop a file the rules pack
    required_packed: tuple = ()
    auto_loose_large_files: bool = True
    auto_loose_hot_files: bool = False
    auto_loose_min_file_size: int = 64 << 20
    auto_loose_sample_blocks: int = 32
    auto_loose_sample_bytes: int = 16 << 20
    auto_loose_min_savings_ratio: float = 0.05
    auto_loose_max_raw_ratio: float = 0.90
    groups: dict = field(default_factory=lambda: {"default": Group("default")})
    rules: list = field(default_factory=list)

    def default_rule(self) -> Rule:
        return Rule(self.default_action, block_shift=self.default_block_shift, mode=self.compression_mode,
                    level=self.compression_level, acceleration=self.acceleration,
                    min_savings_bytes=self.min_savings_bytes, min_savings_ratio=self.min_savings_ratio,
                    io_neutral_min_savings_bytes=self.io_neutral_min_savings_bytes,
                    io_neutral_min_savings_ratio=self.io_neutral_min_savings_ratio)

    def rule_for(self, rel: str) -> Rule:
        """the last matching rule wins"""
        chosen = self.default_rule()
        for r in self.rules:
            if r.matches(rel):
                chosen = r
        return chosen

    def page_of(self, group: str) -> int:
        return self.groups[group].io_page_size or self.io_page_size

    def describe(self) -> bytes:
        """the build id's config part, as ampr_pack 4.0 writes it"""
        d = {"tool_version": _BUILD_ID_TOOL, "index_name": self.index_name, "pack_pattern": self.pack_pattern,
             "default_action": self.default_action, "default_block_shift": self.default_block_shift,
             "io_page_size": self.io_page_size, "payload_alignment": self.payload_alignment,
             "chunk_alignment": self.chunk_alignment, "compression_mode": self.compression_mode,
             "compression_level": self.compression_level, "acceleration": self.acceleration,
             "min_savings_bytes": self.min_savings_bytes, "min_savings_ratio": self.min_savings_ratio,
             "io_neutral_min_savings_bytes": self.io_neutral_min_savings_bytes,
             "io_neutral_min_savings_ratio": self.io_neutral_min_savings_ratio, "deduplicate": self.deduplicate,
             "deduplicate_scope": self.deduplicate_scope, "deduplicate_streaming": self.deduplicate_streaming,
             "auto_loose_large_files": self.auto_loose_large_files,
             "auto_loose_hot_files": self.auto_loose_hot_files,
             "auto_loose_min_file_size": self.auto_loose_min_file_size,
             "auto_loose_sample_blocks": self.auto_loose_sample_blocks,
             "auto_loose_sample_bytes": self.auto_loose_sample_bytes,
             "auto_loose_min_savings_ratio": self.auto_loose_min_savings_ratio,
             "auto_loose_max_raw_ratio": self.auto_loose_max_raw_ratio,
             "groups": [self.groups[n].describe() for n in sorted(self.groups)],
             "rules": [r.describe() for r in self.rules]}
        return json.dumps(d, sort_keys=True, separators=(",", ":")).encode("utf-8")


def _strings(value, key: str) -> tuple:
    if value is None:
        return ()
    if isinstance(value, str):
        return (value,)
    if isinstance(value, list) and all(isinstance(v, str) for v in value):
        return tuple(value)
    raise Lz4FormatError(f"{key} must be a string or a list of strings")


def _choice(value, allowed: tuple, key: str) -> str:
    v = str(value).lower()
    if v not in allowed:
        raise Lz4FormatError(f"{key} must be one of {', '.join(allowed)}, not {v!r}")
    return v


def pack_name_glob(pattern: str) -> str:
    """pack_pattern as a glob over its outputs; checks the fields and that it stays relative"""
    out = []
    try:
        parsed = list(Formatter().parse(pattern))
    except ValueError:
        raise Lz4FormatError(f"pack_pattern {pattern!r} is not a valid pattern") from None
    for literal, name, _spec, _conv in parsed:
        out.append(literal)
        if name is not None:
            if name not in ("group", "lane", "volume", "id"):
                raise Lz4FormatError(f"pack_pattern may use group, lane, volume and id, not {name!r}")
            out.append("*")
    glob = "".join(out).replace("\\", "/").lstrip("/")
    if not glob:
        raise Lz4FormatError("pack_pattern is empty")
    try:
        safe_join(Path("."), pattern.format(group="g", lane=0, volume=0, id=0).replace("\\", "/"))
    except (KeyError, ValueError, Lz4FormatError):
        raise Lz4FormatError(f"pack_pattern {pattern!r} is not a safe relative name") from None
    return glob


def load_profile(path: Path | None = None, *, text: str | None = None, base_dir: Path | None = None) -> Profile:
    """a TOML profile in ampr_pack's format; without one the defaults (everything loose)"""
    raw: dict = {}
    base = Path(base_dir) if base_dir else Path.cwd()
    try:
        if path is not None:
            path = Path(path).resolve()
            base = path.parent
            with open(path, "rb") as f:
                raw = tomllib.load(f)
        elif text is not None:
            raw = tomllib.loads(text)
    except tomllib.TOMLDecodeError as e:
        raise Lz4FormatError(f"the profile is not valid TOML: {e}") from e
    base = base.resolve()
    try:
        return _profile(raw, base)
    except (ValueError, TypeError) as e:
        raise Lz4FormatError(f"profile: {e}") from e


def _pattern_files(value, key: str, base: Path) -> tuple:
    out: list[str] = []
    for name in _strings(value, key):
        if Path(name).is_absolute():
            raise Lz4FormatError(f"{key} names must be relative to the profile: {name}")
        p = (base / name).resolve()
        if p != base and base not in p.parents:
            raise Lz4FormatError(f"{key} {name} leads out of the profile's folder")
        try:
            lines = p.read_text(encoding="utf-8").splitlines()
        except OSError as e:
            raise Lz4FormatError(f"cannot read {key} file {name}: {e}") from e
        out += [s.strip() for s in lines if s.strip() and not s.strip().startswith("#")]
    return tuple(out)


def _profile(raw: dict, base: Path) -> Profile:
    pack = raw.get("pack", {})
    if not isinstance(pack, dict):
        raise Lz4FormatError("[pack] must be a table")
    runtime = None
    if raw.get("runtime") is not None:
        rt = raw["runtime"]
        keys = {"decoded_cache_bytes", "physical_cache_bytes", "workers", "latency_reserve_workers"}
        if not isinstance(rt, dict) or set(rt) != keys:
            raise Lz4FormatError("[runtime] needs exactly " + ", ".join(sorted(keys)))
        runtime = RuntimeSettings(parse_size(rt["decoded_cache_bytes"]), parse_size(rt["physical_cache_bytes"]),
                                  rt["workers"], rt["latency_reserve_workers"])
        runtime.check()
    page = parse_size(pack.get("io_page_size", "64KiB"))
    p = Profile(
        runtime=runtime,
        index_name=str(pack.get("index_name", INDEX_NAME)),
        pack_pattern=str(pack.get("pack_pattern", PACK_PATTERN)),
        default_action=_choice(pack.get("default_action", "loose"), ("compress", "store", "loose"), "action"),
        default_block_shift=block_shift(pack.get("default_block_size", "64KiB")),
        io_page_size=page,
        payload_alignment=parse_size(pack.get("payload_alignment", page)),
        chunk_alignment=parse_size(pack.get("chunk_alignment", "64B")),
        workers=int(pack.get("workers", max(1, min(8, os.cpu_count() or 1)))),
        compression_mode=str(pack.get("compression_mode", "hc")).lower(),
        compression_level=int(pack.get("compression_level", 12)),
        acceleration=int(pack.get("acceleration", 1)),
        min_savings_bytes=parse_size(pack.get("min_savings_bytes", 64)),
        min_savings_ratio=float(pack.get("min_savings_ratio", 0.01)),
        io_neutral_min_savings_bytes=parse_size(pack.get("io_neutral_min_savings_bytes", "8KiB")),
        io_neutral_min_savings_ratio=float(pack.get("io_neutral_min_savings_ratio", 0.125)),
        deduplicate=bool(pack.get("deduplicate", True)),
        deduplicate_scope=str(pack.get("deduplicate_scope", "lane")).lower(),
        deduplicate_streaming=bool(pack.get("deduplicate_streaming", False)),
        preserve_mtime=bool(pack.get("preserve_mtime", True)),
        validate_index_metadata=bool(pack.get("validate_index_metadata", True)),
        self_contained=bool(pack.get("self_contained", False)),
        required_packed=_strings(pack.get("required_packed", []), "pack.required_packed"),
        auto_loose_large_files=bool(pack.get("auto_loose_large_files", True)),
        auto_loose_hot_files=bool(pack.get("auto_loose_hot_files", False)),
        auto_loose_min_file_size=parse_size(pack.get("auto_loose_min_file_size", "64MiB")),
        auto_loose_sample_blocks=int(pack.get("auto_loose_sample_blocks", 32)),
        auto_loose_sample_bytes=parse_size(pack.get("auto_loose_sample_bytes", "16MiB")),
        auto_loose_min_savings_ratio=float(pack.get("auto_loose_min_savings_ratio", 0.05)),
        auto_loose_max_raw_ratio=float(pack.get("auto_loose_max_raw_ratio", 0.90)),
    )
    if not 1 <= p.workers <= 256:
        raise Lz4FormatError("workers must be 1 to 256")
    if not _pow2(p.io_page_size) or not MIN_PAGE <= p.io_page_size <= MAX_PAGE:
        raise Lz4FormatError("io_page_size must be a power of two from 4 KiB to 1 MiB")
    if not _pow2(p.payload_alignment) or not 64 <= p.payload_alignment <= 1 << MAX_SHIFT:
        raise Lz4FormatError("payload_alignment must be a power of two from 64 B to 1 MiB")
    if (not _pow2(p.chunk_alignment) or not ALIGN <= p.chunk_alignment <= p.io_page_size
            or p.io_page_size % p.chunk_alignment):
        raise Lz4FormatError("chunk_alignment must be a power of two from 64 B to io_page_size")
    if p.compression_mode not in ("fast", "hc"):
        raise Lz4FormatError("compression_mode must be fast or hc")
    if p.deduplicate_scope not in ("lane", "group"):
        raise Lz4FormatError("deduplicate_scope must be lane or group")
    if not 1 <= p.compression_level <= 12 or p.acceleration < 1:
        raise Lz4FormatError("compression_level must be 1 to 12 and acceleration at least 1")
    for key in ("min_savings_ratio", "io_neutral_min_savings_ratio", "auto_loose_min_savings_ratio"):
        if not 0.0 <= getattr(p, key) < 1.0:
            raise Lz4FormatError(f"{key} must be at least 0 and below 1")
    if not 0.0 <= p.auto_loose_max_raw_ratio <= 1.0:
        raise Lz4FormatError("auto_loose_max_raw_ratio must be 0 to 1")
    if not 1 <= p.auto_loose_sample_blocks <= 4096 or p.auto_loose_sample_bytes < 1:
        raise Lz4FormatError("auto_loose_sample_blocks must be 1 to 4096 and auto_loose_sample_bytes at least 1")
    safe_join(Path("."), p.index_name.replace("\\", "/"))
    pack_name_glob(p.pack_pattern)

    groups_raw = raw.get("groups", {})
    if groups_raw and not isinstance(groups_raw, dict):
        raise Lz4FormatError("[groups] must be a table")
    groups: dict[str, Group] = {}
    for name, g in (groups_raw or {}).items():
        if not isinstance(g, dict):
            raise Lz4FormatError(f"[groups.{name}] must be a table")
        grp = Group(name, int(g.get("pack_count", 1)),
                    _choice(g.get("assignment", "balanced"), ("balanced", "hash", "round_robin"), "assignment"),
                    parse_size(g.get("max_pack_size", 0)), bool(g.get("stripe_large_files", False)),
                    parse_size(g.get("stripe_threshold", "256MiB")), int(g.get("stripe_group_blocks", 8)),
                    parse_size(g.get("io_page_size", 0)))
        if not 1 <= grp.pack_count <= 0xFFFF:
            raise Lz4FormatError(f"groups.{name}.pack_count must be 1 to 65535")
        gpage = grp.io_page_size or p.io_page_size
        if not _pow2(gpage) or not MIN_PAGE <= gpage <= MAX_PAGE or gpage % p.chunk_alignment:
            raise Lz4FormatError(f"groups.{name}.io_page_size must be a power of two from 4 KiB to 1 MiB")
        smallest = _up(64, max(p.payload_alignment, gpage)) + gpage
        if grp.max_pack_size and grp.max_pack_size < smallest:
            raise Lz4FormatError(f"groups.{name}.max_pack_size must be at least {smallest} bytes")
        if grp.stripe_group_blocks < 1:
            raise Lz4FormatError(f"groups.{name}.stripe_group_blocks must be at least 1")
        groups[name] = grp
    groups.setdefault("default", Group("default"))
    if len(groups) > 256:
        raise Lz4FormatError("at most 256 groups")
    p.groups = groups

    rules_raw = raw.get("rule", [])
    if not isinstance(rules_raw, list):
        raise Lz4FormatError("rules must be [[rule]] tables")
    for i, r in enumerate(rules_raw):
        if not isinstance(r, dict):
            raise Lz4FormatError(f"rule {i} must be a table")
        group = str(r.get("group", "default"))
        if group not in groups:
            raise Lz4FormatError(f"rule {i} names the unknown group {group!r}")
        inc_from = _pattern_files(r.get("include_from", []), "include_from", base)
        exc_from = _pattern_files(r.get("exclude_from", []), "exclude_from", base)
        include = _strings(r.get("include", [] if inc_from else ["**"]), "include") + inc_from
        exclude = _strings(r.get("exclude", []), "exclude") + exc_from
        rule = Rule(
            action=_choice(r.get("action", "compress"), ("compress", "store", "loose"), "action"),
            include=include, exclude=exclude,
            block_shift=block_shift(r.get("block_size", 1 << p.default_block_shift)),
            group=group,
            mode=str(r.get("compression_mode", p.compression_mode)).lower(),
            level=int(r.get("compression_level", p.compression_level)),
            acceleration=int(r.get("acceleration", p.acceleration)),
            min_savings_bytes=parse_size(r.get("min_savings_bytes", p.min_savings_bytes)),
            min_savings_ratio=float(r.get("min_savings_ratio", p.min_savings_ratio)),
            io_neutral_min_savings_bytes=parse_size(r.get("io_neutral_min_savings_bytes",
                                                          p.io_neutral_min_savings_bytes)),
            io_neutral_min_savings_ratio=float(r.get("io_neutral_min_savings_ratio",
                                                     p.io_neutral_min_savings_ratio)),
            layout=_choice(r.get("layout", "auto"), ("auto", "random", "mixed", "streaming"), "layout"),
            streaming=bool(r.get("streaming", False)), hot=bool(r.get("hot", False)),
            force_pack=bool(r.get("force_pack", False)))
        if not rule.include:
            raise Lz4FormatError(f"rule {i} has no include pattern")
        if rule.mode not in ("fast", "hc") or not 1 <= rule.level <= 12 or rule.acceleration < 1:
            raise Lz4FormatError(f"rule {i}: compression_mode fast or hc, level 1 to 12, acceleration >= 1")
        if not 0.0 <= rule.min_savings_ratio < 1.0 or not 0.0 <= rule.io_neutral_min_savings_ratio < 1.0:
            raise Lz4FormatError(f"rule {i}: savings ratios must be at least 0 and below 1")
        p.rules.append(rule)
    return p


# records

@dataclass
class FileRecord:
    path: str               # '/app0/...'
    size: int
    mtime: int
    first_chunk: int = 0
    chunk_count: int = 0
    flags: int = 0
    block_shift: int = 0
    packing_class: int = 0
    path_offset: int = 0
    path_length: int = 0

    @property
    def packed(self) -> bool:
        return bool(self.flags & F_PACKED)

    @property
    def rel(self) -> str:
        return self.path[6:]

    def to_bytes(self) -> bytes:
        return FILE_REC.pack(path_hash(self.path), self.size, self.mtime, self.first_chunk, self.chunk_count,
                             self.path_offset, self.path_length, self.flags, self.block_shift,
                             self.packing_class, 0)


@dataclass
class Chunk:
    pack_id: int
    offset: int
    stored: int
    codec: int
    flags: int
    raw_size: int = 0       # from the owning file, not stored

    def to_bytes(self) -> bytes:
        if not 0 <= self.offset <= OFFSET_MASK or not 0 <= self.pack_id <= 0xFFFF:
            raise Lz4FormatError("chunk offset or pack id out of range")
        if not 1 <= self.stored <= 1 << MAX_SHIFT or self.codec not in (CODEC_RAW, CODEC_LZ4) or self.flags & ~C_KNOWN:
            raise Lz4FormatError("chunk size, codec or flags out of range")
        return CHUNK_REC.pack(self.offset | self.pack_id << 48,
                              (self.stored - 1) | self.codec << 20 | self.flags << 22)


@dataclass
class PackInfo:
    name: str
    payload_bytes: int
    file_size: int
    flags: int
    io_page_size: int
    name_offset: int = 0
    name_length: int = 0

    @property
    def payload_offset(self) -> int:
        return self.file_size - self.payload_bytes

    def to_bytes(self) -> bytes:
        return PACK_REC.pack(self.payload_bytes, self.file_size, self.name_offset, self.name_length,
                             self.flags, self.io_page_size)


class _StringTable:
    """NUL-terminated UTF-8 strings, each distinct string once"""

    def __init__(self):
        self.data = bytearray()
        self.at: dict[str, tuple[int, int]] = {}

    def add(self, s: str) -> tuple[int, int]:
        if s not in self.at:
            raw = s.encode("utf-8")
            if b"\0" in raw or len(self.data) + len(raw) + 1 > 1 << 32:
                raise Lz4FormatError("the string table can't hold a name")
            self.at[s] = (len(self.data), len(raw))
            self.data += raw + b"\0"
        return self.at[s]


def manifest_bytes(build_id: bytes, files: list[FileRecord], chunks: list[Chunk], packs: list[PackInfo],
                   strings: bytes) -> bytes:
    files_at = PAK_HEADER.size
    chunks_at = files_at + FILE_REC.size * len(files)
    packs_at = chunks_at + CHUNK_REC.size * len(chunks)
    strings_at = packs_at + PACK_REC.size * len(packs)
    body = (b"".join(f.to_bytes() for f in files) + b"".join(c.to_bytes() for c in chunks)
            + b"".join(p.to_bytes() for p in packs) + strings)
    head = bytearray(PAK_HEADER.pack(PAK_MAGIC, 4, PAK_HEADER.size, 0, ENDIAN_MARKER, build_id, len(files),
                                     len(chunks), len(packs), FILE_REC.size, CHUNK_REC.size, PACK_REC.size,
                                     files_at, chunks_at, packs_at, strings_at, len(strings), crc32(body), 0, 0))
    struct.pack_into("<I", head, 116, crc32(head))
    return bytes(head) + body


def volume_header(pack_id: int, build_id: bytes, payload_offset: int, payload_bytes: int, flags: int) -> bytes:
    head = bytearray(DAT_HEADER.pack(DAT_MAGIC, 3, DAT_HEADER.size, pack_id, flags, build_id, payload_offset,
                                     payload_bytes, 0, 0))
    struct.pack_into("<I", head, 56, crc32(head))
    return bytes(head)


def crc_sidecar(build_id: bytes, crcs: list[int]) -> bytes:
    body = struct.pack(f"<{len(crcs)}I", *crcs)
    head = bytearray(CRC_HEADER.pack(CRC_MAGIC, 1, CRC_HEADER.size, build_id, len(crcs), crc32(body), 0))
    struct.pack_into("<I", head, 44, crc32(head))
    return bytes(head) + body


# writer

@dataclass
class PackStats:
    files_total: int = 0
    files_packed: int = 0
    files_loose: int = 0
    files_auto_loose: int = 0
    auto_loose_bytes: int = 0
    chunks: int = 0
    chunks_lz4: int = 0
    chunks_raw: int = 0
    chunks_shared: int = 0
    logical_bytes: int = 0
    stored_bytes: int = 0
    padding_bytes: int = 0
    volumes: list = field(default_factory=list)


class _Volume:
    def __init__(self, pack_id: int, name: str, path: Path, page: int, payload_alignment: int, align: int,
                 limit: int, flags: int):
        self.pack_id, self.name, self.path, self.page, self.align, self.limit = pack_id, name, path, page, align, limit
        self.flags = flags | P_PAGE_LAYOUT
        self.payload_at = _up(DAT_HEADER.size, max(payload_alignment, page))
        path.parent.mkdir(parents=True, exist_ok=True)
        self.f = open(path, "wb")
        self.f.write(bytes(self.payload_at))
        self.pos = self.payload_at
        self.padding = self.payload_at - DAT_HEADER.size

    def place(self, stored: int, layout: str, extent_start: bool) -> tuple[int, int]:
        """where a chunk goes: streaming dense; else a page or more page-aligned, smaller never across a page"""
        pos = _up(self.pos, self.page) if extent_start else self.pos
        if layout == "streaming":
            off = _up(pos, self.align)
        elif stored >= self.page:
            off = _up(pos, self.page)
        else:
            off = _up(pos, self.align)
            if off + stored > _up(off + 1, self.page):
                off = _up(off, self.page)
        flags = 0
        if stored <= self.page and off // self.page == (off + stored - 1) // self.page:
            flags |= C_CONTAINED
        if off % self.page == 0:
            flags |= C_ALIGNED
        return off, flags

    def fits(self, stored: int, layout: str, extent_start: bool) -> bool:
        off, _ = self.place(stored, layout, extent_start)
        return self.limit <= 0 or _up(off + stored, self.page) <= self.limit

    def write(self, data: bytes, layout: str, extent_start: bool) -> tuple[int, int]:
        off, flags = self.place(len(data), layout, extent_start)
        if off > self.pos:
            self.f.write(bytes(off - self.pos))
            self.padding += off - self.pos
        self.f.write(data)
        self.pos = off + len(data)
        return off, flags

    @property
    def size(self) -> int:
        return _up(self.pos, self.page)

    def info(self) -> PackInfo:
        return PackInfo(self.name, self.size - self.payload_at, self.size, self.flags, self.page)

    def finish(self, build_id: bytes) -> None:
        end = self.size
        if end > self.pos:
            self.f.write(bytes(end - self.pos))
            self.padding += end - self.pos
            self.pos = end
        self.f.seek(0)
        self.f.write(volume_header(self.pack_id, build_id, self.payload_at, end - self.payload_at, self.flags))
        self.f.flush()
        os.fsync(self.f.fileno())
        self.f.close()
        if self.path.stat().st_size != end:
            raise Lz4FormatError(f"{self.name} came out at the wrong size")

    def close(self) -> None:
        if not self.f.closed:
            self.f.close()


class _Volumes:
    def __init__(self, profile: Profile, out_dir: Path):
        self.p, self.dir = profile, out_dir
        self.all: list[_Volume] = []
        self.current: dict[tuple[str, int], _Volume] = {}
        self.numbers: dict[tuple[str, int], int] = {}
        self.names: set[str] = set()

    def _new(self, group: Group, lane: int, flags: int) -> _Volume:
        pack_id = len(self.all)
        if pack_id > 0xFFFF:
            raise Lz4FormatError("more than 65536 pack volumes")
        key = (group.name, lane)
        number = self.numbers.get(key, 0)
        self.numbers[key] = number + 1
        try:
            name = self.p.pack_pattern.format(group=group.name, lane=lane, volume=number, id=pack_id)
        except (KeyError, ValueError):
            raise Lz4FormatError(f"pack_pattern {self.p.pack_pattern!r} is not a valid pattern") from None
        name = name.replace("\\", "/")
        if len(name.encode("utf-8")) > PATH_MAX - 6:
            raise Lz4FormatError(f"pack name {name} is too long for the console")
        if name in self.names:
            raise Lz4FormatError(f"pack_pattern gives two volumes the name {name}")
        self.names.add(name)
        page = group.io_page_size or self.p.io_page_size
        v = _Volume(pack_id, name, safe_join(self.dir, name), page, self.p.payload_alignment, self.p.chunk_alignment,
                    group.max_pack_size, flags)
        self.all.append(v)
        self.current[key] = v
        return v

    def volume_for(self, group: Group, lane: int, stored: int, striped: bool, layout: str,
                   extent_start: bool) -> _Volume:
        flags = P_PAGE_LAYOUT | (P_STRIPED if striped else 0)
        v = self.current.get((group.name, lane)) or self._new(group, lane, flags)
        if not v.fits(stored, layout, extent_start):
            v = self._new(group, lane, flags)
            if not v.fits(stored, layout, True):
                raise Lz4FormatError(f"a block of {stored} bytes is larger than max_pack_size of group {group.name}")
        if striped:
            v.flags |= P_STRIPED
        return v

    def close(self) -> None:
        for v in self.all:
            v.close()


@dataclass
class _Planned:
    file_id: int
    entry: ampr_index.Entry
    rel: str
    rule: Rule
    size: int
    mtime: int
    source: Path | None = None
    lane: int = 0


def _encode(raw: bytes, rule: Rule, page: int) -> tuple[int, bytes]:
    """(codec, stored): LZ4 only when it saves enough; a chunk that still needs as many pages must save more"""
    if rule.action == "store":
        return CODEC_RAW, raw
    packed = lz4_compress(raw, rule.mode, rule.level, rule.acceleration)
    saved = len(raw) - len(packed)
    need_bytes, need_ratio = rule.min_savings_bytes, rule.min_savings_ratio
    if rule.placement != "streaming" and -(-len(packed) // page) >= -(-len(raw) // page):
        need_bytes = max(need_bytes, rule.io_neutral_min_savings_bytes)
        need_ratio = max(need_ratio, rule.io_neutral_min_savings_ratio)
    if saved < need_bytes or (saved / len(raw) if raw else 0.0) < need_ratio:
        return CODEC_RAW, raw
    return CODEC_LZ4, packed


def sample_blocks(total: int, count: int) -> list[int]:
    """count block numbers spread evenly over total, first and last included"""
    if total <= 0 or count <= 0:
        return []
    if total <= count:
        return list(range(total))
    if count == 1:
        return [total // 2]
    return sorted({k * (total - 1) // (count - 1) for k in range(count)})


def _source_state(f):
    st = os.fstat(f.fileno())
    return st.st_size, st.st_mtime_ns, st.st_ino, st.st_dev


def _auto_loose(item: _Planned, p: Profile) -> tuple[bool, int, float, float]:
    """(loose?, sampled bytes, saving, raw share): a large file LZ4 hardly shrinks stays loose"""
    rule = item.rule
    if (not p.auto_loose_large_files or rule.action != "compress" or rule.force_pack
            or (rule.hot and not p.auto_loose_hot_files) or item.size < p.auto_loose_min_file_size or not item.size):
        return False, 0, 0.0, 0.0
    block = 1 << rule.block_shift
    picks = sample_blocks(-(-item.size // block), min(p.auto_loose_sample_blocks,
                                                      max(1, p.auto_loose_sample_bytes // block)))
    page = p.page_of(rule.group)
    sampled = stored = raw_blocks = 0
    with open(item.source, "rb") as f:
        before = _source_state(f)
        for n in picks:
            f.seek(n * block)
            want = min(block, item.size - n * block)
            raw = f.read(want)
            if len(raw) != want:
                raise Lz4FormatError(f"{item.rel} got shorter while it was sampled")
            codec, data = _encode(raw, rule, page)
            sampled += len(raw)
            stored += len(data)
            raw_blocks += codec == CODEC_RAW
        if _source_state(f) != before:
            raise Lz4FormatError(f"{item.rel} changed while it was sampled")
    saving = 1.0 - stored / sampled if sampled else 0.0
    raw_share = raw_blocks / len(picks) if picks else 0.0
    return (saving < p.auto_loose_min_savings_ratio or raw_share >= p.auto_loose_max_raw_ratio,
            sampled, saving, raw_share)


def _resolve_source(root: Path, rel: str) -> Path:
    p = safe_join(root, rel)
    real, base = p.resolve(strict=True), root.resolve()
    if base not in real.parents:
        raise Lz4FormatError(f"{rel} is a link that leads out of the game folder")
    return p


def _assign_lanes(items: list[_Planned], p: Profile) -> None:
    by_group: dict[str, list[_Planned]] = {}
    for it in items:
        if it.rule.action != "loose":
            by_group.setdefault(it.rule.group, []).append(it)
    for name, members in by_group.items():
        g = p.groups[name]
        if g.assignment == "balanced":
            load = [0] * g.pack_count
            # biggest first onto the emptiest lane
            for it in sorted(members, key=lambda i: (-i.size, i.rel.lower(), i.file_id)):
                it.lane = min(range(g.pack_count), key=lambda n: (load[n], n))
                load[it.lane] += it.size
        elif g.assignment == "hash":
            for it in members:
                it.lane = fnv1a64(ampr_index.fold(it.rel)) % g.pack_count
        else:
            for it in members:
                it.lane = (it.file_id - 1) % g.pack_count


def plan(root: Path, entries: list[ampr_index.Entry], p: Profile, stats: PackStats,
         warnings: list[str]) -> list[_Planned]:
    """the rule each indexed file gets, auto-loose applied, lanes assigned"""
    root = Path(root)
    index_rel = p.index_name.replace("\\", "/").lstrip("/")
    ours = (index_rel, index_rel + CRC_SUFFIX, index_rel + RUNTIME_SUFFIX)
    names = pack_name_glob(p.pack_pattern)
    items = []
    for file_id, e in enumerate(entries, 1):
        rel = relative(e.path)
        rule = p.rule_for(rel)
        if rel in ours or glob_match(rel, (names,)):
            rule = Rule("loose")        # never pack an older pack
        it = _Planned(file_id, e, rel, rule, e.size, e.mtime)
        items.append(it)
        if rule.action == "loose":
            continue
        try:
            it.source = _resolve_source(root, rel)
        except (OSError, Lz4FormatError) as exc:
            raise Lz4FormatError(f"{rel} is missing or unsafe: {exc}") from exc
        st = it.source.stat()
        if not it.source.is_file():
            raise Lz4FormatError(f"{rel} is not a regular file")
        if p.validate_index_metadata and st.st_size != e.size:
            raise Lz4FormatError(f"{rel} is {st.st_size} bytes, ampr_emu.index says {e.size}")
        it.size, it.mtime = st.st_size, int(st.st_mtime)
        loose, sampled, saving, raw_share = _auto_loose(it, p)
        if loose:
            note = f"{rel} size={it.size} sampled={sampled} saving={saving:.2%} rawBlocks={raw_share:.2%}"
            if p.self_contained:
                warnings.append(f"self-contained: {note} stays packed, its blocks that don't shrink stored raw")
            else:
                stats.files_auto_loose += 1
                stats.auto_loose_bytes += it.size
                warnings.append(f"auto-loose: {note}; force_pack=true or self_contained=true packs it")
                it.rule = replace(rule, action="loose", hot=False, streaming=False, layout="mixed")
    _assign_lanes(items, p)
    if p.required_packed:
        left = [i.rel for i in items if i.rule.action == "loose" and glob_match(i.rel, p.required_packed)]
        if left:
            more = f" (+{len(left) - 8} more)" if len(left) > 8 else ""
            raise Lz4FormatError(f"required_packed files would stay loose: {', '.join(left[:8])}{more}")
    return items


def _blocks(f, size: int, block: int, pool, encode, depth: int):
    """the file's blocks encoded on the pool, in order"""
    pending = []
    left = size
    while left or pending:
        while left and len(pending) < depth:
            raw = f.read(min(block, left))
            if not raw:
                raise Lz4FormatError("a file got shorter while it was packed")
            left -= len(raw)
            pending.append((raw, pool.submit(encode, raw)))
        raw, fut = pending.pop(0)
        codec, stored = fut.result()
        yield raw, codec, stored
    if f.read(1):
        raise Lz4FormatError("a file grew while it was packed")


def pack(root: Path, index_path: Path, out_dir: Path, profile: Profile, *, workers: int = 0, progress=None,
         cancel=None) -> tuple[PackStats, list[str]]:
    """writes the volumes, ampr_assets.index, .crc and (with [runtime]) .runtime into out_dir.
    progress(done_bytes, total_bytes, done_files, total_files)"""
    p = profile
    root, out_dir = Path(root).resolve(), Path(out_dir).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    entries = ampr_index.parse(Path(index_path).read_bytes())
    stats = PackStats(files_total=len(entries))
    warnings: list[str] = []
    items = plan(root, entries, p, stats, warnings)
    todo = [i for i in items if i.rule.action != "loose"]
    total_bytes, total_files = sum(i.size for i in todo), len(todo)
    done_bytes = done_files = 0
    workers = max(1, min(256, workers or p.workers))
    group_order = sorted(p.groups)
    strings = _StringTable()
    files: list[FileRecord] = []
    chunks: list[Chunk] = []
    crcs: list[int] = []
    seen: dict[tuple, Chunk] = {}
    vols = _Volumes(p, out_dir)
    if progress:
        progress(0, total_bytes, 0, total_files)
    try:
        with ThreadPoolExecutor(workers, thread_name_prefix="lz4-pack") as pool:
            for it in items:
                path = canonical(it.entry.path)
                rec = FileRecord(path, it.entry.size, it.entry.mtime)
                rec.path_offset, rec.path_length = strings.add(path)
                files.append(rec)
                if it.rule.action == "loose":
                    stats.files_loose += 1
                    continue
                rule, g = it.rule, p.groups[it.rule.group]
                layout = rule.placement
                page = g.io_page_size or p.io_page_size
                rec.size, rec.mtime = it.size, it.mtime if p.preserve_mtime else it.entry.mtime
                rec.flags = (F_PACKED | (F_STORE_ONLY if rule.action == "store" else 0)
                             | (F_STREAMING if layout == "streaming" else F_RANDOM if layout == "random" else 0)
                             | (F_HOT if rule.hot else 0))
                rec.block_shift, rec.packing_class = rule.block_shift, group_order.index(rule.group)
                rec.first_chunk = len(chunks)
                striped = g.stripe_large_files and g.pack_count > 1 and it.size >= g.stripe_threshold
                dedup_ok = p.deduplicate and (layout != "streaming" or p.deduplicate_streaming)
                with open(it.source, "rb") as f:
                    before = _source_state(f)
                    blocks = _blocks(f, it.size, 1 << rule.block_shift, pool,
                                     lambda raw, r=rule, pg=page: _encode(raw, r, pg), max(2, workers * 2))
                    for n, (raw, codec, stored) in enumerate(blocks):
                        if cancel is not None and cancel():
                            raise Lz4FormatError("cancelled")
                        lane = (it.lane + n // g.stripe_group_blocks) % g.pack_count if striped else it.lane
                        scope = rule.group if p.deduplicate_scope == "group" else f"{rule.group}:{lane}"
                        key = (scope, layout == "streaming", codec, hashlib.sha256(raw).digest())
                        prior = seen.get(key) if dedup_ok else None
                        if prior is not None:
                            c = Chunk(prior.pack_id, prior.offset, prior.stored, prior.codec,
                                      C_SHARED | (prior.flags & (C_CONTAINED | C_ALIGNED))
                                      | (C_STREAMING if layout == "streaming" else 0))
                            stats.chunks_shared += 1
                        else:
                            # a streaming extent starts on a page; random and mixed chunks share pages
                            start = layout == "streaming" and (n == 0 or (striped and n % g.stripe_group_blocks == 0))
                            v = vols.volume_for(g, lane, len(stored), striped, layout, start)
                            off, place = v.write(stored, layout, start)
                            safe = place & (C_CONTAINED if len(stored) <= v.page else C_ALIGNED)
                            if layout != "streaming" and not safe:
                                raise Lz4FormatError("a chunk could not be placed page-safe")
                            c = Chunk(v.pack_id, off, len(stored), codec,
                                      place | (C_STREAMING if layout == "streaming" else 0))
                            if dedup_ok:
                                seen[key] = c
                            stats.stored_bytes += len(stored)
                        chunks.append(c)
                        crcs.append(crc32(raw))
                        stats.chunks += 1
                        stats.logical_bytes += len(raw)
                        if c.codec == CODEC_LZ4:
                            stats.chunks_lz4 += 1
                        else:
                            stats.chunks_raw += 1
                        done_bytes += len(raw)
                        if progress:
                            progress(done_bytes, total_bytes, done_files, total_files)
                    if _source_state(f) != before:
                        raise Lz4FormatError(f"{it.rel} changed while it was packed")
                rec.chunk_count = len(chunks) - rec.first_chunk
                stats.files_packed += 1
                done_files += 1
        if len(chunks) > 0xFFFFFFFF:
            raise Lz4FormatError("too many chunks for the format")
        packs = []
        for v in vols.all:
            info = v.info()
            info.name_offset, info.name_length = strings.add(v.name)
            packs.append(info)
        crc_list = struct.pack(f"<{len(crcs)}I", *crcs)
        build_id = build_id_for(p, files, chunks, crc_list, packs, bytes(strings.data))
        for v in vols.all:
            v.finish(build_id)
            stats.padding_bytes += v.padding
        stats.volumes = [v.name for v in vols.all]
        index = safe_join(out_dir, p.index_name)
        index.parent.mkdir(parents=True, exist_ok=True)
        _write(Path(str(index) + CRC_SUFFIX), crc_sidecar(build_id, crcs))
        if p.runtime is not None:
            _write(Path(str(index) + RUNTIME_SUFFIX), p.runtime.to_bytes(build_id))
        _write(index, manifest_bytes(build_id, files, chunks, packs, bytes(strings.data)))
    finally:
        vols.close()
    return stats, warnings


def build_id_for(p: Profile, files, chunks, crc_list: bytes, packs, strings: bytes) -> bytes:
    """16 bytes tying the files of one build together, a hash of everything in it"""
    h = hashlib.sha256(b"AMPRPACK4\0")
    for part in (p.describe(), b"".join(f.to_bytes() for f in files), b"".join(c.to_bytes() for c in chunks),
                 crc_list, b"".join(x.to_bytes() for x in packs), strings):
        h.update(struct.pack("<Q", len(part)))
        h.update(part)
    return h.digest()[:16]


def _write(path: Path, data: bytes) -> None:
    tmp = path.with_name(path.name + ".part")
    with open(tmp, "wb") as f:
        f.write(data)
        f.flush()
        os.fsync(f.fileno())
    tmp.replace(path)


# reader

def _component_ok(rel: str) -> bool:
    return bool(rel) and "\\" not in rel and all(p not in ("", ".", "..") and len(p.encode("utf-8")) <= NAME_MAX
                                                  for p in rel.split("/"))


@dataclass
class Manifest:
    build_id: bytes
    files: list[FileRecord]
    chunks: list[Chunk]
    packs: list[PackInfo]

    @classmethod
    def parse(cls, data: bytes) -> "Manifest":
        """every check the runtime makes at open, and the placement rules per chunk"""
        if len(data) > MAX_MANIFEST:
            raise Lz4FormatError(f"{INDEX_NAME} is larger than the runtime accepts")
        if len(data) < PAK_HEADER.size or data[:8] != PAK_MAGIC:
            raise Lz4FormatError(f"{INDEX_NAME} is not an AMPRPAK4 manifest")
        (_m, ver, hsize, flags, endian, build_id, n_files, n_chunks, n_packs, fsize, csize, psize, files_at,
         chunks_at, packs_at, strings_at, strings_len, payload_crc, head_crc, res) = PAK_HEADER.unpack_from(data)
        if (ver, hsize, flags, endian, fsize, csize, psize, res) != (4, PAK_HEADER.size, 0, ENDIAN_MARKER,
                                                                     FILE_REC.size, CHUNK_REC.size, PACK_REC.size, 0):
            raise Lz4FormatError(f"{INDEX_NAME} header has unknown values")
        if _crc_zeroed(data[:PAK_HEADER.size], 116) != head_crc:
            raise Lz4FormatError(f"{INDEX_NAME} header CRC does not match")
        if crc32(data[PAK_HEADER.size:]) != payload_crc:
            raise Lz4FormatError(f"{INDEX_NAME} payload CRC does not match")
        if n_files > MAX_FILES or n_chunks > MAX_CHUNKS or n_packs > MAX_PACKS:
            raise Lz4FormatError(f"{INDEX_NAME} counts are over the runtime's limits")
        want = PAK_HEADER.size
        for got, n, size in ((files_at, n_files, FILE_REC.size), (chunks_at, n_chunks, CHUNK_REC.size),
                             (packs_at, n_packs, PACK_REC.size)):
            if got != want:
                raise Lz4FormatError(f"{INDEX_NAME} sections are not where the header says")
            want += n * size
        if strings_at != want or strings_at + strings_len != len(data):
            raise Lz4FormatError(f"{INDEX_NAME} string table is not where the header says")
        strings = data[strings_at:]

        def text(off: int, n: int) -> str:
            if off + n >= len(strings) or strings[off + n] != 0 or b"\0" in strings[off:off + n]:
                raise Lz4FormatError(f"{INDEX_NAME}: a name is not a NUL-terminated string")
            try:
                return strings[off:off + n].decode("utf-8")
            except UnicodeDecodeError:
                raise Lz4FormatError(f"{INDEX_NAME}: a name is not UTF-8") from None

        packs = []
        for i in range(n_packs):
            payload, size, noff, nlen, pflags, page = PACK_REC.unpack_from(data, packs_at + i * PACK_REC.size)
            name = text(noff, nlen)
            if len(name.encode("utf-8")) > PATH_MAX - 6 or not _component_ok(name):
                raise Lz4FormatError(f"pack {i} has the unsafe name {name!r}")
            pk = PackInfo(name, payload, size, pflags, page, noff, nlen)
            if not _pow2(page) or not MIN_PAGE <= page <= MAX_PAGE:
                raise Lz4FormatError(f"{name}: I/O page size {page} is invalid")
            if pflags & ~(P_STRIPED | P_PAGE_LAYOUT) or not pflags & P_PAGE_LAYOUT:
                raise Lz4FormatError(f"{name}: flags {pflags:#x} are invalid")
            if (payload > size or pk.payload_offset < DAT_HEADER.size or pk.payload_offset % page
                    or size % page):
                raise Lz4FormatError(f"{name}: size {size} and payload {payload} don't fit its pages")
            packs.append(pk)

        chunks = []
        for i in range(n_chunks):
            loc, desc = CHUNK_REC.unpack_from(data, chunks_at + i * CHUNK_REC.size)
            codec, cflags = (desc >> 20) & 3, (desc >> 22) & 0xFF
            if desc >> 30 or codec > CODEC_LZ4 or cflags & ~C_KNOWN:
                raise Lz4FormatError(f"{INDEX_NAME}: chunk {i} has an unknown codec or flags")
            chunks.append(Chunk(loc >> 48, loc & OFFSET_MASK, (desc & 0xFFFFF) + 1, codec, cflags))

        files, seen = [], set()
        for i in range(n_files):
            (h, size, mtime, first, count, poff, plen, fflags, shift, pclass,
             res16) = FILE_REC.unpack_from(data, files_at + i * FILE_REC.size)
            path = text(poff, plen)
            where = f"{INDEX_NAME}: file {i + 1} ({path})"
            try:
                if canonical(path) != path or path == "/app0":
                    raise Lz4FormatError("")
            except Lz4FormatError:
                raise Lz4FormatError(f"{where}: the path is not a canonical /app0 path") from None
            if len(path.encode("utf-8")) > PATH_MAX or not _component_ok(path[6:]):
                raise Lz4FormatError(f"{where}: the path is too long")
            if path_hash(path) != h:
                raise Lz4FormatError(f"{where}: path hash does not match")
            key = ampr_index.fold(path)
            if key in seen:
                raise Lz4FormatError(f"{where}: the path is listed twice")
            seen.add(key)
            if res16 or fflags & ~F_KNOWN:
                raise Lz4FormatError(f"{where}: unknown flags")
            rec = FileRecord(path, size, mtime, first, count, fflags, shift, pclass, poff, plen)
            files.append(rec)
            if not rec.packed:
                if fflags or first or count or shift or pclass:
                    raise Lz4FormatError(f"{where}: a loose file names chunks")
                continue
            if not MIN_SHIFT <= shift <= MAX_SHIFT:
                raise Lz4FormatError(f"{where}: block shift {shift} is invalid")
            if fflags & F_STREAMING and fflags & F_RANDOM:
                raise Lz4FormatError(f"{where}: streaming and random access at once")
            block = 1 << shift
            if count != -(-size // block) or first + count > n_chunks:
                raise Lz4FormatError(f"{where}: its chunk range does not fit its size")
            streaming = bool(fflags & F_STREAMING)
            for k in range(count):
                c = chunks[first + k]
                c.raw_size = min(block, size - k * block)
                _check_chunk(c, packs, block, streaming, bool(fflags & F_STORE_ONLY), f"{where} chunk {k}")
        return cls(build_id, files, chunks, packs)


def _check_chunk(c: Chunk, packs: list[PackInfo], block: int, streaming: bool, store_only: bool, where: str) -> None:
    if c.pack_id >= len(packs):
        raise Lz4FormatError(f"{where}: names pack {c.pack_id}, which does not exist")
    pk = packs[c.pack_id]
    page, end = pk.io_page_size, c.offset + c.stored
    contained, aligned = bool(c.flags & C_CONTAINED), bool(c.flags & C_ALIGNED)
    bad = (c.stored > block or (c.codec == CODEC_RAW and c.stored != c.raw_size)
           or (store_only and c.codec != CODEC_RAW) or streaming != bool(c.flags & C_STREAMING)
           or c.offset < pk.payload_offset or end > pk.file_size or c.offset % ALIGN
           or (contained and (c.stored > page or c.offset // page != (end - 1) // page))
           or (aligned and (c.offset % page or (c.stored <= page and not contained)))
           or (not streaming and not (contained if c.stored <= page else aligned))
           or (not streaming and c.codec == CODEC_RAW and c.stored >= page and not aligned))
    if bad:
        raise Lz4FormatError(f"{where}: breaks the placement rules")


class Archive:
    """the packs next to an ampr_assets.index, checked as the runtime checks them"""

    def __init__(self, index_path: Path):
        self.index_path = Path(index_path)
        self.dir = self.index_path.parent
        try:
            self.manifest = Manifest.parse(self.index_path.read_bytes())
        except OSError as e:
            raise Lz4FormatError(f"cannot read {self.index_path.name}: {e}") from e
        m = self.manifest
        crc_path = Path(str(self.index_path) + CRC_SUFFIX)
        self.crcs: list[int] | None = None
        if crc_path.is_file():
            self.crcs = _read_crcs(crc_path.read_bytes(), m.build_id, len(m.chunks))
        rt = Path(str(self.index_path) + RUNTIME_SUFFIX)
        self.runtime = RuntimeSettings.from_bytes(rt.read_bytes(), m.build_id) if rt.is_file() else None
        self._f: dict[int, object] = {}
        try:
            for pid, pk in enumerate(m.packs):
                p = safe_join(self.dir, pk.name)
                f = self._f[pid] = open(p, "rb")
                head = f.read(DAT_HEADER.size)
                _check_volume(head, pid, pk, m.build_id, p.stat().st_size)
        except BaseException:
            self.close()
            raise

    def close(self) -> None:
        for f in self._f.values():
            f.close()
        self._f.clear()

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    @property
    def volume_names(self) -> list[str]:
        return [p.name for p in self.manifest.packs]

    @property
    def packed(self) -> list[FileRecord]:
        return [f for f in self.manifest.files if f.packed]

    def read_chunk(self, n: int) -> bytes:
        c = self.manifest.chunks[n]
        f = self._f[c.pack_id]
        f.seek(c.offset)
        stored = f.read(c.stored)
        if len(stored) != c.stored:
            raise Lz4FormatError(f"{self.manifest.packs[c.pack_id].name} ends inside chunk {n}")
        raw = stored if c.codec == CODEC_RAW else lz4_decompress(stored, c.raw_size)
        if self.crcs is not None and crc32(raw) != self.crcs[n]:
            raise Lz4FormatError(f"chunk {n} does not match its CRC")
        return raw

    def file_chunks(self, rec: FileRecord):
        for n in range(rec.first_chunk, rec.first_chunk + rec.chunk_count):
            yield self.read_chunk(n)

    def verify(self, progress=None) -> dict:
        """every stored chunk decoded once (shared ones too) and checked"""
        m = self.manifest
        seen: dict[tuple, tuple] = {}
        total = sum(f.size for f in self.packed)
        done = chunks = 0
        for rec in self.packed:
            for n in range(rec.first_chunk, rec.first_chunk + rec.chunk_count):
                c = m.chunks[n]
                where, what = (c.pack_id, c.offset, c.stored), (c.codec, c.raw_size,
                                                                self.crcs[n] if self.crcs else None)
                if where in seen:
                    if seen[where] != what:
                        raise Lz4FormatError(f"chunk {n} shares its bytes with a chunk that says otherwise")
                else:
                    self.read_chunk(n)
                    seen[where] = what
                    chunks += 1
                done += c.raw_size
                if progress:
                    progress(done, total)
        return {"files": len(self.packed), "chunks": chunks, "bytes": total}

    def compare_with(self, root: Path, progress=None) -> None:
        """every packed file decoded and compared byte for byte with root/<path>"""
        total, done = sum(f.size for f in self.packed), 0
        for rec in self.packed:
            src = safe_join(Path(root), rec.rel)
            try:
                size = src.stat().st_size
            except OSError as e:
                raise Lz4FormatError(f"{rec.rel}: the original is gone ({e})") from e
            if size != rec.size:
                raise Lz4FormatError(f"{rec.rel}: the original is {size} bytes, the packs hold {rec.size}")
            with open(src, "rb") as f:
                for k, raw in enumerate(self.file_chunks(rec)):
                    if f.read(len(raw)) != raw:
                        raise Lz4FormatError(f"{rec.rel}: block {k} does not match the original")
                    done += len(raw)
                    if progress:
                        progress(done, total)
                if f.read(1):
                    raise Lz4FormatError(f"{rec.rel}: the original grew")

    def extract_to(self, dest: Path, *, overwrite: bool = False, keep_mtime: bool = True, progress=None) -> dict:
        dest = Path(dest)
        dest.mkdir(parents=True, exist_ok=True)
        total, done, count = sum(f.size for f in self.packed), 0, 0
        for rec in self.packed:
            target = safe_join(dest, rec.rel)
            if target.exists() and not overwrite:
                raise Lz4FormatError(f"{rec.rel} is packed and also exists as a loose file")
            target.parent.mkdir(parents=True, exist_ok=True)
            tmp = target.with_name(target.name + ".lz4-part")
            try:
                with open(tmp, "wb") as f:
                    for raw in self.file_chunks(rec):
                        f.write(raw)
                        done += len(raw)
                        if progress:
                            progress(done, total)
                    f.flush()
                    os.fsync(f.fileno())
                tmp.replace(target)
            finally:
                tmp.unlink(missing_ok=True)
            if keep_mtime:
                os.utime(target, (rec.mtime, rec.mtime))
            count += 1
        return {"files": count, "bytes": done}


def _read_crcs(data: bytes, build_id: bytes, count: int) -> list[int]:
    name = INDEX_NAME + CRC_SUFFIX
    if len(data) < CRC_HEADER.size:
        raise Lz4FormatError(f"{name} is shorter than its header")
    magic, ver, hsize, bid, n, body_crc, head_crc = CRC_HEADER.unpack_from(data)
    if magic != CRC_MAGIC or ver != 1 or hsize != CRC_HEADER.size:
        raise Lz4FormatError(f"{name} is not a chunk CRC list")
    if bid != build_id or n != count:
        raise Lz4FormatError(f"{name} belongs to other packs")
    if _crc_zeroed(data[:CRC_HEADER.size], 44) != head_crc:
        raise Lz4FormatError(f"{name} header CRC does not match")
    body = data[CRC_HEADER.size:]
    if len(body) != 4 * n or crc32(body) != body_crc:
        raise Lz4FormatError(f"{name} is damaged")
    return list(struct.unpack(f"<{n}I", body))


def _check_volume(head: bytes, pack_id: int, pk: PackInfo, build_id: bytes, actual: int) -> None:
    if len(head) < DAT_HEADER.size:
        raise Lz4FormatError(f"{pk.name} is shorter than its header")
    magic, ver, hsize, pid, flags, bid, payload_at, payload, crc, res = DAT_HEADER.unpack(head)
    if magic != DAT_MAGIC or ver != 3 or hsize != DAT_HEADER.size or res:
        raise Lz4FormatError(f"{pk.name} is not an AMPRDAT3 volume")
    if _crc_zeroed(head, 56) != crc:
        raise Lz4FormatError(f"{pk.name} header CRC does not match")
    if pid != pack_id or bid != build_id or flags != pk.flags:
        raise Lz4FormatError(f"{pk.name} belongs to other packs or another position")
    if payload != pk.payload_bytes or payload_at + payload != actual or actual != pk.file_size:
        raise Lz4FormatError(f"{pk.name} is {actual} bytes, the index says {pk.file_size}")
