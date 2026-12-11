# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""checks a PS5 package in place; a repair is a rebuild job, the source stays untouched"""
from __future__ import annotations

import hashlib
import json
import os
import re
import struct
import tempfile
from pathlib import Path

import fpkg

FIX_REBUILD, FIX_PLAYGO, FIX_FIRMWARE, FIX_KEYSTONE = "rebuild", "playgo", "firmware", "keystone"
FIX_STANDALONE, FIX_TROPHY = "standalone", "trophy"
# patch markers left over from an update; LibProsperoPkg drops them on every build anyway
PATCH_MARKERS = ("originContentVersion", "targetContentVersion")
LEVELS = ("fail", "warn", "info", "pass")
# LibProsperoPkg's all-zero passcode keystone, bytes 0x20..0x40; breaks retail saves
DEFAULT_KEYSTONE_FINGERPRINT = "9320F0D8DF5B1D9539508DA1CE060D9D37E0F4AFA9957689F65DA2C23575AC7C"

_FW = re.compile(r"^(?:0x)?([0-9a-fA-F]{2})([0-9a-fA-F]{2})[0-9a-fA-F]{12}$")

# the checks a library scan can run one by one, roughly fastest first; None everywhere means all of them
CHECKS = ("firmware", "param", "keystone", "leftovers", "playgo", "ampr", "trophies", "complete", "structure",
          "ps4", "thorough")
# the builder makes at most this many PlayGo chunks (the format's limit; library patch 12)
MAX_BUILD_CHUNKS = 1000
# Unreal Engine pak files: pakchunkN goes with PlayGo chunk N
_PAKCHUNK = re.compile(r"(?:^|/)pakchunk(\d+)[^/]*\.(?:pak|utoc|ucas)$", re.IGNORECASE)


def _wants(checks, key: str) -> bool:
    return checks is None or key in checks


def playgo_chunk_count(data: bytes | None) -> int | None:
    """chunk count of a playgo-chunk.dat: 'plgx' at 0, u16 chunk count at 0x0A"""
    if not data or len(data) < 12 or data[:4] != b"plgx":
        return None
    return struct.unpack_from("<H", data, 0x0A)[0]


def playgo_chunks_without_extent(data: bytes | None) -> list[int]:
    """chunks of a playgo-chunk.dat that own no data range (u16 mchunk count at +4 of each 32-byte attribute)"""
    n = playgo_chunk_count(data)
    if not n or len(data) < 0xC8:
        return []
    first = struct.unpack_from("<I", data, 0xC0)[0]
    if first + 32 * n > len(data):
        return []
    return [i for i in range(n) if not struct.unpack_from("<H", data, first + 32 * i + 4)[0]]


def playgo_format_rules(chunk_dat: bytes | None, ficm: bytes | None = None, hash_table: bytes | None = None,
                        need: int | None = None, own: bool = False) -> dict:
    """playgo-chunk.dat (and the file map) against the rules of the PlayGo format: {'errors', 'warnings', 'info'};
    need: the chunks the game's CustomChunkMapping asks for; own: the game's own set as shipped, whose
    fragmented chunks are only info (official packages have them too)"""
    errors, warnings, info = [], [], []
    d = chunk_dat or b""
    if len(d) < 0x100 or d[:4] != b"plgx":
        return {"errors": ["not a playgo-chunk.dat"], "warnings": [], "info": []}
    u16 = lambda o: struct.unpack_from("<H", d, o)[0]
    u32 = lambda o: struct.unpack_from("<I", d, o)[0]
    u64 = lambda o: struct.unpack_from("<Q", d, o)[0]
    n, scen, n_m, mask = u16(0x0A), u16(0x0E), u32(0x20), u64(0x38)
    if need and n < need:
        errors.append(f"{n} chunks, the game's CustomChunkMapping asks for {need}")
    if u32(0x10) != len(d):
        errors.append(f"file size field {u32(0x10)} is not the file size {len(d)}")
    if not 1 <= n <= 1000:
        errors.append(f"{n} chunks, the format allows 1..1000")
    if not 1 <= n_m <= 0xFFFF:
        errors.append(f"{n_m} ranges, the format allows 1..65535")
    if not 1 <= scen <= 5:
        errors.append(f"{scen} scenarios, the format allows 1..5")
    sec = [(u32(0xC0 + 8 * i), u32(0xC4 + 8 * i)) for i in range(7)]
    if any(o + z > len(d) for o, z in sec):
        return {"errors": errors + ["a section runs past the end of the file"], "warnings": warnings, "info": info}
    (o1, z1), (o2, z2), (o3, z3), (o4, z4), (o5, z5), (o6, z6), (o7, z7) = sec
    if z1 != 32 * n or z4 != 16 * n_m or z5 != 32 * scen:
        errors.append("section sizes do not match the chunk, range or scenario count")
        return {"errors": errors, "warnings": warnings, "info": info}
    ranges = [(u64(o4 + 16 * i) & 0xFFFFFFFFFFFF, u64(o4 + 16 * i + 8) & 0xFFFFFFFFFFFF) for i in range(n_m)]
    owned = [0] * n_m
    label_at = 0
    for c in range(n):
        a = o1 + 32 * c
        flag, locus, cnt, attr8, cmask, lst, lab = d[a], d[a + 2], u32(a + 4), u16(a + 8), u64(a + 0x10), u32(a + 0x18), u32(a + 0x1C)
        if not flag & 0x80:
            errors.append(f"chunk {c}: flag bit 7 is not set")
        if cmask & ~mask:
            errors.append(f"chunk {c}: languages outside the package's languages")
        if cmask == 0 and cnt:
            errors.append(f"chunk {c} is never installed: it has data but no language")
        if cmask == 0 and not cnt and (locus != 3 or attr8 != 0):
            errors.append(f"chunk {c}: an unused chunk needs req_locus 3 and attribute 0")
        if cnt > 2:
            (info if own else warnings).append(f"chunk {c} lies in {cnt} ranges (more than 2 counts as fragmented)")
        if lst + 4 * cnt > z2:
            errors.append(f"chunk {c}: its range list runs past section 2")
            continue
        for k in range(cnt):
            i = u32(o2 + lst + 4 * k)
            if i >= n_m:
                errors.append(f"chunk {c}: range {i} does not exist")
            else:
                owned[i] += 1
        if lab != label_at or o3 + lab >= o3 + z3 + 1:
            errors.append(f"chunk {c}: label offset {lab} is not contiguous")
        else:
            end = d.find(b"\0", o3 + lab, o3 + z3)
            if end < 0:
                errors.append(f"chunk {c}: label has no NUL in its section")
            else:
                label_at = end - o3 + 1
    if label_at != z3:
        errors.append("the chunk labels do not fill their section exactly")
    if any(x == 0 for x in owned):
        errors.append(f"{owned.count(0)} range(s) belong to no chunk")
    pos = 0
    for i, (st, sz) in enumerate(ranges):
        if sz == 0:
            errors.append(f"range {i} is empty")
        if i == 0 and st != 0:
            errors.append("the first range does not start at 0")
        if st > pos:
            errors.append(f"gap before range {i}")
        if st % 0x10000 or (i + 1 < n_m and (st + sz) % 0x10000):
            warnings.append(f"range {i} is not 64 KiB aligned")
        pos = max(pos, st + sz)
    first_lists = []
    for s_ in range(scen):
        a = o5 + 32 * s_
        typ, ini, ln, lst = d[a], u16(a + 0x14), u16(a + 0x16), u32(a + 0x18)
        if typ != 0x21:
            errors.append(f"scenario {s_}: type {typ:#x}, the format requires 0x21")
        ids = [u16(o6 + lst + 2 * k) for k in range(ln)] if lst + 2 * ln <= z6 else []
        if not ids or ids[0] != 0:
            errors.append(f"scenario {s_}: its chunk list does not start with chunk 0")
        if len(set(ids)) != len(ids):
            errors.append(f"scenario {s_}: a chunk is listed twice")
        if any(x >= n for x in ids):
            errors.append(f"scenario {s_}: lists a chunk that does not exist")
        if ini > ln:
            errors.append(f"scenario {s_}: more initial chunks than listed")
        first_lists.append(ids)
    if ficm is not None and hash_table is not None:
        h32 = lambda o: struct.unpack_from("<I", hash_table, o)[0]
        cnt = h32(0x24) if len(hash_table) >= 0x38 else 0
        if (len(hash_table) < 0x38 or hash_table[0x18:0x1C] != b"\x7fFLT" or h32(0) != 1 or h32(8) != 0x38
                or h32(12) != 8 * cnt or len(hash_table) != 0x38 + 8 * cnt):
            errors.append("playgo-hash-table.dat is not readable")
        elif len(ficm) < 0x10 or struct.unpack_from("<IIII", ficm, 0) != (1, 0, 0x10, 2 * cnt) or len(ficm) != 0x10 + 2 * cnt:
            errors.append("playgo-ficm.dat does not have one entry per file hash")
        else:
            hs = [struct.unpack_from("<Q", hash_table, 0x38 + 8 * i)[0] for i in range(cnt)]
            if hs != sorted(hs) or len(set(hs)) != len(hs):
                errors.append("the file hashes are not sorted and unique")
            used = {struct.unpack_from("<H", ficm, 0x10 + 2 * i)[0] for i in range(cnt)}
            if any(c >= n for c in used):
                errors.append("a file is in a chunk that does not exist")
            no_data = sorted(c for c in used if c < n and not u32(o1 + 32 * c + 4))
            if no_data:
                errors.append(f"{len(no_data)} chunk(s) hold files but own no range (first: chunk {no_data[0]})")
    return {"errors": errors, "warnings": warnings, "info": info}


def pak_chunk_need(entries) -> dict | None:
    """the highest PlayGo chunk the game's pakchunkN files go with, and the empty ones among them"""
    best = None
    empty = []
    for e in entries:
        if e.get("type") != "file":
            continue
        m = _PAKCHUNK.search(str(e.get("path", "")))
        if not m:
            continue
        if not int(e.get("size") or 0):
            empty.append(str(e["path"]))
        if best is None or int(m.group(1)) > best["chunk"]:
            best = {"chunk": int(m.group(1)), "path": str(e["path"])}
    if best is not None:
        best["empty"] = sorted(empty)
    return best


# UCP: SHA-1 at 0x1C over the file (field zeroed); console checks it, LibProsperoPkg leaves it stale
UCP_MAGIC = 0xB228C60A
UCP_DIRS = ("sce_sys/trophy2/", "sce_sys/uds/")


def ucp_problem(data: bytes) -> str:
    """why data is no UCP archive, empty when it is one; the digest is not checked"""
    if len(data) < 0x60 or struct.unpack_from(">I", data, 0)[0] != UCP_MAGIC:
        return "not a UCP archive"
    version, total = struct.unpack_from(">IQ", data, 4)
    count, rec = struct.unpack_from(">II", data, 0x10)
    if version != 1 or rec != 0x40:
        return "an unknown UCP layout"
    if total != len(data):
        return f"its size field says {total} bytes, the file has {len(data)}"
    table_end = 0x60 + count * 0x40
    if table_end > len(data):
        return "its entry table runs past the end"
    for i in range(count):
        off, size = struct.unpack_from(">QQ", data, 0x60 + i * 0x40 + 0x20)
        if off < table_end or off + size > total:
            return f"entry {i} lies outside the file"
    return ""


def ucp_digest(data: bytes) -> bytes:
    buf = bytearray(data)
    buf[0x1C:0x30] = bytes(20)
    return hashlib.sha1(bytes(buf)).digest()


def ucp_digest_ok(data: bytes) -> bool:
    return len(data) >= 0x60 and data[0x1C:0x30] == ucp_digest(data)


def ampr_index_rows(data: bytes) -> dict:
    """{'/app0/<path>' lowercased: size} of an AMPRIDX3 index; ValueError when it is none."""
    if len(data) < 48 or data[:8] != b"AMPRIDX3":
        raise ValueError("not an AMPRIDX3 index")
    _m, version, rec, count, blob_len, _ht, _ss, _sc = struct.unpack_from("<8sIIQQQII", data, 0)
    blob = 48 + count * rec
    if version != 3 or rec != 24 or blob + blob_len > len(data):
        raise ValueError("an AMPR index this check does not know")
    out = {}
    for i in range(count):
        off, plen, size, _mtime = struct.unpack_from("<IIQq", data, 48 + i * rec)
        out[data[blob + off:blob + off + plen].decode("utf-8", "replace").lower()] = size
    return out


# the index skips these besides sce_sys: itself and the emulator's own files
AMPR_UNINDEXED = ("ampr_emu.index", "ampr_commands.bin", "apr_emu.log")


def _with_zstd_packed(sizes: dict, zindex: bytes | None) -> dict:
    """the files in zstd packs count as present with their logical size; the packs themselves aren't indexed"""
    import zstd_packs
    if zindex is None:
        raise ValueError("ampr_zstd.index cannot be read")
    try:
        idx = zstd_packs.parse_index(zindex)
    except zstd_packs.ZstdPackError as e:
        raise ValueError(str(e)) from e
    out = {p: n for p, n in sizes.items() if not zstd_packs.is_pack_name(p)}
    for rec in idx.files:
        out[rec.path.lower()] = rec.size
    return out


def ampr_mismatch(index: dict, sizes: dict) -> list[str]:
    """game files the index sizes wrong or misses, plus indexed files that are gone"""
    try:
        from ultra_core import is_fs_junk_name
    except ImportError:                             # the backend on its own
        def is_fs_junk_name(name: str) -> bool:
            return name.startswith("._") or name.lower() in (".ds_store", "thumbs.db", "desktop.ini")
    bad = []
    data = {p: n for p, n in sizes.items() if not p.startswith("sce_sys/") and p not in AMPR_UNINDEXED
            and not is_fs_junk_name(p.rsplit("/", 1)[-1])}
    for p, n in data.items():
        if index.get("/app0/" + p) != n:
            bad.append(p)
    for k in index:
        p = k[len("/app0/"):]
        if not p.startswith("sce_sys/") and p not in data:
            bad.append(p)
    return sorted(set(bad))


def fw_text(v) -> str:
    """param.json "0x0450000000000000" -> "4.50"; "" when absent or malformed."""
    m = _FW.match(str(v or ""))
    return f"{int(m.group(1), 16):X}.{m.group(2)}" if m else ""


def fw_tuple(text: str) -> tuple[int, int] | None:
    """"4.50" -> (4, 50); "10.xx" -> (10, 0): a console of that line is at least x.00."""
    m = re.match(r"^(\d+)\.(\d\d|xx)$", str(text or "").strip())
    return (int(m.group(1)), 0 if m.group(2) == "xx" else int(m.group(2))) if m else None


def _group(check: str) -> str:
    for prefix, name in (("cnt.playgo", "PlayGo"), ("image.", "Images"), ("license.", "Licence"),
                         ("np.", "Trophies"), ("sound.", "Sound"), ("param.", "param.json"),
                         ("eboot.", "Executable"), ("inner.", "Image"), ("fih.", "Package"), ("cnt.", "Package")):
        if check.startswith(prefix):
            return name
    return "Package"


# the kernel block builds before 2.7.6 added to every game without one (one other game's values)
ADDED_KERNEL = {"cpuPageTableSize": 67108864, "flexibleMemorySize": 272629760, "gpuPageTableSize": 67108864}


def is_added_kernel(kernel) -> bool:
    return isinstance(kernel, dict) and kernel == ADDED_KERNEL


def fix_for(check: str, level: str, message: str) -> str | None:
    if level == "pass":
        return None
    if check.startswith("cnt.playgo"):
        return FIX_PLAYGO
    if check.startswith(("image.", "license.")) or check == "finalized":
        return FIX_REBUILD
    if check == "magic" and "CNT" in message:
        return FIX_REBUILD
    if check == "eboot.magic" and "raw ELF" in message:
        return FIX_REBUILD
    if check == "inner.junk":              # the rebuild never reads OS junk (library patch 8)
        return FIX_REBUILD
    if check == "cnt.wrap":                # the fPKG key is public: the rebuild signs the same content anew
        return FIX_REBUILD
    return None


def keystone_problem(data: bytes) -> str:
    """PS5 keystones are format 3; the checksum needs keys that aren't public"""
    if len(data) != 96:
        return "not a keystone: a keystone file has exactly 96 bytes"
    if data[:8] != b"keystone":
        return "not a keystone: the file does not start like one"
    if data[8] == 2:
        return "a PS4 keystone (format 2); a PS5 package needs a PS5 one (format 3)"
    if data[8] != 3:
        return f"an unknown keystone format ({data[8]})"
    if data[0x20:0x40].hex().upper() == DEFAULT_KEYSTONE_FINGERPRINT:
        return "this is the default keystone itself; take the one from the game's own dump"
    return ""


def _pkg_member(pkg: Path, member_lower: str, entries, td: Path) -> bytes | None:
    names = {str(e.get("path", "")).lower(): e["path"] for e in entries}
    if member_lower not in names:
        return None
    mf = td / ("m-" + member_lower.replace("/", "_"))
    mf.write_text(names[member_lower] + "\n", encoding="utf-8")
    if fpkg.extract_members(pkg, td / "x", mf, on_line=lambda _l: None) != 0:
        return None
    try:
        return (td / "x" / names[member_lower]).read_bytes()
    except OSError:
        return None


def keystone_from(source: str, scratch=None, image_member=None) -> tuple[bytes | None, str]:
    """takes a keystone file, its 192 hex digits, a game folder, a PS5 package or an image"""
    raw = str(source or "").strip()
    if re.fullmatch(r"[0-9A-Fa-f]{192}", raw):
        data = bytes.fromhex(raw)
    else:
        p = Path(raw)
        data = None
        if p.is_dir():
            ks = p / "sce_sys" / "keystone"
            if not ks.is_file():
                return None, "the folder has no sce_sys/keystone"
            data = ks.read_bytes()
        elif p.suffix.lower() == ".pkg" and p.is_file():
            if fpkg.is_ps4(p):
                return None, "a PS4 package; a PS5 package needs a PS5 keystone"
            with tempfile.TemporaryDirectory(prefix="ultrapack_ps5ks_", dir=scratch) as td:
                data = _pkg_member(p, "sce_sys/keystone", fpkg.list_inner(p).get("entries") or [], Path(td))
            if data is None:
                return None, "the package has no sce_sys/keystone"
        elif p.suffix.lower() in (".ffpfsc", ".ffpfs") and p.is_file():
            if image_member is None:
                return None, "cannot read inside this image here"
            with tempfile.TemporaryDirectory(prefix="ultrapack_ps5ks_", dir=scratch) as td:
                got = image_member(p, "sce_sys/keystone", Path(td))
                data = Path(got).read_bytes() if got and Path(got).is_file() else None
            if data is None:
                return None, "the image has no sce_sys/keystone"
        elif p.is_file():
            data = p.read_bytes()[:4096]
        else:
            return None, "not a keystone file, a game folder, a package or 192 hex digits"
    why = keystone_problem(data)
    return (None, why) if why else (data, "")


def standalone_changes(param: dict) -> list[str]:
    out = [k for k in PATCH_MARKERS if k in param]
    if str(param.get("versionFileUri") or "").strip():
        out.append("versionFileUri")
    add = param.get("addcont")
    if isinstance(add, dict) and add.get("serviceIdForSharing"):
        out.append("addcont.serviceIdForSharing")
    return out


def make_standalone(param: dict) -> list[str]:
    """clears update URL, patch markers and sharing id, in place"""
    done = standalone_changes(param)
    for k in PATCH_MARKERS:
        param.pop(k, None)
    if "versionFileUri" in done:
        param["versionFileUri"] = ""
    if "addcont.serviceIdForSharing" in done:
        v = param["addcont"]["serviceIdForSharing"]
        param["addcont"]["serviceIdForSharing"] = [] if isinstance(v, list) else ""
    return done


def repair_folder(root, log=print, standalone: bool = True, trophies: bool = False) -> list[str]:
    """only on the app's own unpacked copy: standalone param.json, trophy SHA-1s"""
    root = Path(root)
    done = []
    pj = root / "sce_sys" / "param.json"
    if standalone and pj.is_file():
        param = json.loads(pj.read_text(encoding="utf-8-sig"))
        changed = make_standalone(param)
        if changed:
            pj.write_text(json.dumps(param, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
            log(f"[INFO] Standalone: {', '.join(changed)} cleared in param.json")
            done.append("standalone")
    if trophies:
        fixed = 0
        for d in UCP_DIRS:
            for f in sorted((root / d).glob("*.ucp")) if (root / d).is_dir() else ():
                data = f.read_bytes()
                if ucp_problem(data) or ucp_digest_ok(data):
                    continue
                buf = bytearray(data)
                buf[0x1C:0x30] = ucp_digest(data)
                f.write_bytes(bytes(buf))
                log(f"[INFO] Wrote the checksum of {d}{f.name}")
                fixed += 1
        if fixed:
            done.append("trophies")
    return done


def is_update(info: dict) -> bool:
    ident = info.get("ident") or {}
    if any(w in str(ident.get("package_type", "")).lower() for w in ("delta", "patch")):
        return True
    return any(str(e.get("name", "")).lower() in ("origin-deltainfo.dat", "target-deltainfo.dat")
               for e in ident.get("entries") or [])


def _version(v) -> tuple:
    return tuple(int(x) for x in re.findall(r"\d+", str(v or ""))) or (0,)


def peek(pkg, scratch=None, title_id: str = "") -> dict | None:
    """None when title_id is given and the header says another title"""
    pkg = Path(pkg)
    ident = fpkg.inspect_json(pkg)
    if title_id and str(ident.get("title_id") or "") != title_id:
        return None
    out = {"path": str(pkg), "name": pkg.name, "title_id": str(ident.get("title_id") or ""), "version": "",
           "origin": "", "update": is_update({"ident": ident})}
    with tempfile.TemporaryDirectory(prefix="ultrapack_ps5peek_", dir=scratch) as td:
        pj = _pkg_member(pkg, "sce_sys/param.json", fpkg.list_inner(pkg).get("entries") or [], Path(td))
    if pj:
        try:
            param = json.loads(pj.decode("utf-8", errors="replace"))
            out["version"] = str(param.get("contentVersion") or "")
            out["origin"] = str(param.get("originContentVersion") or "")
        except ValueError:
            pass
    return out


def related(pkg, title_id: str, scratch=None, limit: int = 30, max_read: int = 150) -> list[dict]:
    """same-title PS5 packages next to pkg, two levels deep; paths with the title id first"""
    import os
    pkg = Path(pkg)
    out = []
    if not title_id:
        return out
    near = []
    for d, dirs, files in os.walk(pkg.parent):
        if len(Path(d).relative_to(pkg.parent).parts) >= 2:
            dirs[:] = []
        near += [Path(d) / f for f in files if f.lower().endswith(".pkg") and not f.startswith("._")]
    tid = title_id.lower()
    near = sorted((p for p in near if p != pkg), key=lambda p: (tid not in str(p).lower(), str(p)))
    for n, x in enumerate(near):
        if len(out) >= limit or n >= max_read:
            break
        try:
            if fpkg.is_ps4(x):
                continue
            p = peek(x, scratch, title_id)
        except Exception:
            continue
        if p is not None:
            out.append(p)
    return out


# folders a dump tool leaves in the game: copies the game never loads. only ones seen in real dumps
LEFTOVER_DIRS = ("decrypted",)


LIH_MAGIC = b"\x7fLIH"


def is_lih(path) -> bool:
    """an LIH package (0x7F 'LIH'): the wrapper third-party backports and patch packages come in"""
    try:
        with open(path, "rb") as f:
            return f.read(4) == LIH_MAGIC
    except OSError:
        return False


def playgo_info(pkg, entries, td: Path) -> dict:
    """what the PlayGo check needs; the pak index and chunk file are read only for an Unreal game"""
    paks = pak_chunk_need(entries)
    if not paks:
        return {"chunks": None, "need": None, "empty": []}
    try:
        ue = fpkg.ue_chunks(Path(pkg))
    except Exception as e:
        ue = {"chunks": 0, "why": str(e), "mappings": []}
    need = int(ue.get("chunks") or 0)
    pg = _pkg_member(pkg, "sce_sys/playgo-chunk.dat", entries, td) if need > 1 or paks["empty"] else None
    ficm = _pkg_member(pkg, "sce_sys/playgo-ficm.dat", entries, td) if pg else None
    hasht = _pkg_member(pkg, "sce_sys/playgo-hash-table.dat", entries, td) if pg else None
    kind = playgo_kind(pkg) if pg else {}
    return {"chunks": playgo_chunk_count(pg), "need": need, "why": ue.get("why", ""),
            "mappings": (ue.get("mappings") or [])[:5], "empty": paks["empty"],
            "generated": not (kind.get("own") or kind.get("official")), "own": bool(kind.get("own")),
            "no_extent": playgo_chunks_without_extent(pg), "assigned": bool(ficm) and any(ficm[0x10:]),
            "rules": playgo_format_rules(pg, ficm, hasht, own=bool(kind.get("own"))) if pg else None}


def playgo_kind(pkg) -> dict:
    """{'own', 'official'} of a package's PlayGo set, as the tool decides with the rule the build uses"""
    try:
        return fpkg.playgo_own(Path(pkg))
    except Exception:
        return {}


def playgo_generated(pkg) -> bool:
    """made up by a packer: neither the game's own set nor the official layout of its chunk mapping"""
    r = playgo_kind(pkg)
    return not (r.get("own") or r.get("official"))


def _bytes_or_none(n) -> str:
    return "none" if n is None else f"{int(n):,} B"


def _magic_text(path) -> str:
    """what a file that is not a package starts with, so a report says what it is"""
    try:
        with open(path, "rb") as f:
            head = f.read(16)
    except OSError as e:
        return f"unreadable ({e})"
    known = ((b"PK\x03\x04", "a ZIP archive"), (b"7z\xbc\xaf\x27\x1c", "a 7z archive"), (b"Rar!", "a RAR archive"),
             (b"\x7fCNT", "a PS4/PS5 package"), (b"\x7fELF", "an ELF file"))
    for sig, what in known:
        if head.startswith(sig):
            return what
    if head[3:8] == b"EXFAT":
        return "an exFAT image"
    return "starts with " + head.hex(" ")


def _size_text(n: int) -> str:
    return f"{n / 1e9:.1f} GB" if n >= 1e9 else f"{max(1, round(n / 1e6))} MB" if n >= 1e6 else f"{n / 1e3:.0f} KB"


def leftover_total(verdicts) -> tuple[int, int]:
    """(packages with dump-tool leftovers, bytes they hold) over a library check"""
    n = total = 0
    for v in verdicts:
        got = [x["args"].get("bytes", 0) for x in v.get("rows") or []
               if str(x.get("check", "")).startswith("inner.leftover.") and x.get("args")]
        if got:
            n += 1
            total += sum(got)
    return n, total


def dump_leftovers(entries) -> list[dict]:
    """per leftover folder: files, bytes, and how many are copies of a file the game has elsewhere"""
    files = {str(e.get("path", "")).strip("/"): int(e.get("size") or 0)
             for e in entries if e.get("type") == "file" and e.get("source", "pfs") == "pfs"}
    lower = {p.lower() for p in files}
    out = []
    for name in LEFTOVER_DIRS:
        under = {p: n for p, n in files.items() if p.lower().startswith(name + "/")}
        if not under:
            continue
        dups = sum(1 for p in under if p[len(name) + 1:].lower() in lower)
        out.append({"name": next(p for p in under).split("/")[0], "files": len(under),
                    "bytes": sum(under.values()), "dups": dups})
    return out


def examine(pkg, scratch=None, neighbours: bool = False, full: bool = False, on_progress=None,
            should_stop=None, checks=None) -> dict:
    """reads the package in place; scratch only gets a few small files. full also checks every
    image block against its checksum, which reads the whole package. checks: the keys of CHECKS
    to run (None: all); a check that is left out reads nothing and reports nothing"""
    pkg = Path(pkg)
    want = lambda key: _wants(checks, key)
    out = {"ident": {}, "results": [], "param": None, "files": 0, "keystone": None, "keystone_fp": "",
           "sfo": False, "error": "", "checks": None if checks is None else sorted(checks)}
    if is_lih(pkg):
        # a third-party backport or patch wrapper: not a regular package, nothing here can read or rebuild it
        out["lih"] = True
        return out
    try:
        out["ident"] = fpkg.inspect_json(pkg)
    except Exception as e:
        out["error"] = f"not a readable PS5 package: {e}; the file is {_magic_text(pkg)}"
        return out
    with tempfile.TemporaryDirectory(prefix="ultrapack_ps5check_", dir=scratch) as td:
        if want("structure"):
            lines: list[str] = []
            fpkg.validate(pkg, json_out=True, temp_dir=td, on_line=lines.append)
            text = "\n".join(lines)
            try:
                out["results"] = json.loads(text[text.index("{"):])["results"]
            except (ValueError, KeyError):
                out["error"] = "the validate checklist did not run: " + (lines[-1] if lines else "no output")
        if not any(want(k) for k in ("firmware", "param", "keystone", "leftovers", "playgo", "ampr", "trophies")):
            entries = None
        else:
            try:
                entries = fpkg.list_inner(pkg).get("entries") or []
            except Exception as e:
                out["error"] = out["error"] or f"the image cannot be listed: {e}"
                return out
        if entries is not None:
            out["files"] = sum(1 for e in entries if e.get("type") == "file")
            # OS junk (._trophy00.ucp and the like) is never a game file: no check reads it
            from mkpfs.utils import is_ignored_name
            entries = [e for e in entries
                       if not any(is_ignored_name(part) for part in str(e.get("path", "")).split("/") if part)]
            lower = {str(e.get("path", "")).lower(): e for e in entries}
        else:
            lower = {}
        if entries is not None and want("leftovers"):
            out["leftovers"] = dump_leftovers(entries)
        if entries is not None and want("playgo"):
            out["playgo"] = playgo_info(pkg, entries, Path(td))
        out["ucp"] = []
        for path in sorted(p for p in lower if p.endswith(".ucp") and p.startswith(UCP_DIRS) and want("trophies")):
            data = _pkg_member(pkg, path, entries, Path(td))
            if data is not None:
                out["ucp"].append({"path": lower[path]["path"], "problem": ucp_problem(data),
                                   "digest_ok": ucp_digest_ok(data)})
        if want("ampr"):
            out["ampr"] = {"emu": "fakelib/libsceampr.sprx" in lower, "index": "ampr_emu.index" in lower,
                           "bad": []}
        if want("ampr") and out["ampr"]["index"]:
            data = _pkg_member(pkg, "ampr_emu.index", entries, Path(td))
            try:
                sizes = {p: int(e.get("size") or 0) for p, e in lower.items() if e.get("type") == "file"}
                if "ampr_zstd.index" in lower:
                    sizes = _with_zstd_packed(sizes, _pkg_member(pkg, "ampr_zstd.index", entries, Path(td)))
                rows_ = ampr_index_rows(data or b"")
                out["ampr"]["bad"] = ampr_mismatch(rows_, sizes)
                if out["ampr"]["bad"]:
                    first = out["ampr"]["bad"][0]
                    out["ampr"]["first_sizes"] = (rows_.get("/app0/" + first), sizes.get(first))
            except ValueError as e:
                out["ampr"]["error"] = str(e)
        if want("param"):
            out["sfo"] = "sce_sys/param.sfo" in lower
        if want("keystone"):
            ks = _pkg_member(pkg, "sce_sys/keystone", entries, Path(td))
            out["keystone"] = ks is not None
            if ks is not None and len(ks) == 96:
                out["keystone_fp"] = ks[0x20:0x40].hex().upper()
        pj = _pkg_member(pkg, "sce_sys/param.json", entries, Path(td)) \
            if entries is not None and (want("param") or want("firmware")) else None
        if pj is not None:
            try:
                out["param"] = json.loads(pj.decode("utf-8", errors="replace"))
            except ValueError:
                pass
    if want("complete"):
        try:
            out["complete"] = fpkg.completeness(pkg)
        except Exception as e:
            out["complete"] = {"checkable": False, "reason": str(e)}
    if full and want("thorough"):
        try:
            out["blocks"] = fpkg.verify_blocks(pkg, on_progress=on_progress, should_stop=should_stop) \
                or {"stopped": True}
        except Exception as e:
            out["blocks"] = {"error": str(e)}
    if neighbours:
        out["related"] = related(pkg, str(out["ident"].get("title_id") or ""), scratch)
    return out


# PS4 checksums that cover the game data and the package structure: a wrong one means damage.
# The other digests cover system files (param.sfo, npbind.dat, ...) that fPKG tools often change
# after packing without updating every digest; a working retail-sample PS4 fPKG fails three of them
PS4_DATA_CHECKS = ("PKG Size", "Game Digest", "PFS Signed Digest", "PFS Image Digest", "Body Digest",
                   "Digest Table Hash", "SC Entries Hash 1", "SC Entries Hash 2", "PKG Header Digest",
                   "ENTRY_KEYS digest", "IMAGE_KEY digest", "GENERAL_DIGESTS digest", "METAS digest",
                   "ENTRY_NAMES digest")


def examine_ps4(pkg, full: bool = False) -> dict:
    """a PS4 package checked against its own checksums; full reads the whole package"""
    out = {"ps4": True, "ident": {}, "results": [], "ps4_full": full}
    try:
        doc = fpkg.ps4_verify(Path(pkg), full=full)
    except Exception as e:
        out["error"] = f"not a readable PS4 package: {e}"
        return out
    ct = int(doc.get("content_type") or 0)
    out["ident"] = {"content_id": doc.get("content_id", ""), "ps4_content_type": ct,
                    "content_type": 32 if ct == 0x1A else ct}      # 0x1A: a PS4 game
    out["ps4_checks"] = doc.get("checks") or []
    return out


def library_images(root) -> list[Path]:
    """every .ffpfs/.ffpfsc below root: dumps that can still be checked against their original list"""
    from mkpfs.utils import is_ignored_name
    found = []
    for dp, dns, fns in os.walk(root):
        dns[:] = sorted(d for d in dns if not is_ignored_name(d) and d not in SCAN_SKIP_DIRS)
        found += [Path(dp) / f for f in sorted(fns)
                  if f.lower().endswith((".ffpfs", ".ffpfsc")) and not is_ignored_name(f)]
    return found


def examine_image(img) -> dict:
    """an .ffpfs/.ffpfsc in the library: only its completeness, the rest is checked when it becomes a .pkg"""
    out = {"image": True, "ident": {"content_type": 32}, "results": []}
    try:
        out["complete"] = fpkg.completeness(Path(img))
    except Exception as e:
        out["complete"] = {"checkable": False, "reason": str(e)}
    return out


def findings(info: dict, console_fw: str | None = None) -> list[dict]:
    """rows for the view, problems first; console_fw like 7.61 or 10.xx"""
    rows = []
    for r in info.get("results") or []:
        check, level, msg = str(r.get("Check", "")), str(r.get("Level", "")), str(r.get("Message", ""))
        if check == "cnt.playgo-ue-chunks" and info.get("playgo") is not None:
            continue
        rows.append({"check": check, "group": _group(check), "level": level if level in LEVELS else "info",
                     "text": msg, "fix": fix_for(check, level, msg)})
    param = info.get("param") or {}

    def own(check, group, level, fix, tmpl, **args):
        # own rows keep their English template so the UI can translate them
        rows.append({"check": check, "group": group, "level": level, "fix": fix,
                     "tmpl": tmpl, "args": args, "text": tmpl.format(**args)})
    wants = lambda key: _wants(info.get("checks"), key)
    if wants("param") and is_added_kernel(param.get("kernel")):
        own("param.kernel", "param.json", "fail", FIX_REBUILD,
            "memory settings (kernel) that an older UltraPack copied in from another game; "
            "the game has none of its own, a rebuild takes them out")
    need = fw_text(param.get("requiredSystemSoftwareVersion")) if wants("firmware") else ""
    need = "" if need == "0.00" else need          # no requirement
    have = fw_tuple(console_fw) if console_fw else None
    if need and have and (fw_tuple(need) or (0, 0)) > have:
        # a warning: reports differ on whether the console enforces it at install
        own("console.firmware", "Firmware", "warn", FIX_FIRMWARE,
            "needs system software {need}, the console runs {fw}", need=need, fw=console_fw)
    elif need and console_fw:
        own("console.firmware", "Firmware", "pass", None, "needs system software {need}, the console runs {fw}",
            need=need, fw=console_fw)
    elif need:
        own("console.firmware", "Firmware", "pass", None, "needs system software {need}", need=need)
    if info.get("lih"):
        own("package.lih", "Package", "info", None,
            "LIH package (a backport or patch wrapper): not a regular PS5 package, not checked; install it as its release says")
        return rows
    if info.get("ps4"):
        bad_data = [c["name"] for c in info.get("ps4_checks") or [] if c["name"] in PS4_DATA_CHECKS
                    and c["result"] in ("fail", "error")]
        changed = [c["name"] for c in info.get("ps4_checks") or [] if c["name"] not in PS4_DATA_CHECKS
                   and c.get("kind") == "hash" and c["result"] == "fail"]
        whole = next((c for c in info.get("ps4_checks") or [] if c["name"] == "PFS Image Digest"), None)
        if bad_data:
            own("ps4.data", "Package", "fail", None,
                "PS4 package damaged: {checks} do not match", checks=", ".join(bad_data))
        elif whole and whole["result"] == "ok":
            own("ps4.data", "Package", "pass", None, "PS4 package: every byte of the game data checked, all checksums match")
        else:
            own("ps4.data", "Package", "pass", None,
                "PS4 package: structure checksums match; the game data itself is read only in a thorough check")
        if changed:
            own("ps4.changed", "Package", "info", None,
                "system files changed after packing ({checks}); usual for fake packages",
                checks=", ".join(changed))
    b = info.get("blocks")
    if b:
        if b.get("error"):
            own("data.blocks", "Image", "warn", None, "the thorough check did not run: {error}", error=b["error"])
        elif b.get("stopped"):
            own("data.blocks", "Image", "info", None, "thorough check stopped before the end")
        elif b.get("bad"):
            # the header checksums are fine, the data is not: a rebuild would carry the damage along
            ranges = b.get("ranges") or []
            total = int(b.get("total") or 0)
            own("data.blocks", "Image", "fail", None,
                ("{bad} of {total} image blocks are damaged ({size} in one range, at {pct} % of the image): "
                 "the file is broken, get it again; a rebuild would keep the damage") if len(ranges) == 1 else
                ("{bad} of {total} image blocks are damaged ({size} in {n} ranges, the first at {pct} % of the "
                 "image): the file is broken, get it again; a rebuild would keep the damage"),
                bad=int(b["bad"]), total=total, size=_size_text(int(b["bad"]) * 0x10000), n=len(ranges),
                pct=(ranges[0][0] * 100 // total) if ranges and total else 0)
        elif b.get("other"):
            own("data.blocks", "Image", "fail", None, "the thorough check found a problem: {first}",
                first=b["other"][0])
        else:
            own("data.blocks", "Image", "pass", None,
                "every image block checked ({total}), all match their checksums", total=int(b.get("total") or 0))
    c = info.get("complete") or {}
    img = bool(info.get("image"))
    if c.get("checkable"):
        if c.get("missing"):
            # a rebuild cannot bring missing files back: the dump itself is incomplete
            own("inner.complete", "Image", "fail" if img else "warn", None,
                "{missing} of the {listed} files of the original package are missing: the game may be incomplete"
                if img else "{missing} of the {listed} files in its PlayGo list are missing: the game may be incomplete",
                missing=c["missing"], listed=c["listed"])
        else:
            own("inner.complete", "Image", "pass", None,
                "every file of the original package is there ({listed})" if img
                else "every file in its PlayGo list is there ({listed})", listed=c["listed"])
        if c.get("extra_count"):
            own("inner.extra", "Image", "info", None,
                "{n} file(s), {size}, are not in the original package, e.g. {first}" if img
                else "{n} file(s), {size}, are not in its PlayGo list, e.g. {first}",
                n=c["extra_count"], size=_size_text(int(c.get("extra_bytes") or 0)),
                first=", ".join((c.get("extra") or [])[:3]))
        if c.get("leftover_bytes") and img:
            own("inner.leftover.decrypted", "Image", "warn", None,
                "decrypted/: {size}, most likely left by the dump tool; a .pkg build leaves it out",
                size=_size_text(int(c["leftover_bytes"])), bytes=int(c["leftover_bytes"]))
    elif img:
        own("inner.complete", "Image", "info", None, "completeness not checkable: {why}",
            why=c.get("reason") or "unknown")
    for lo in info.get("leftovers") or []:
        # a hint only: nothing shows such a folder harms a game, so no rebuild is offered
        args = {"name": lo["name"], "files": lo["files"], "size": _size_text(lo["bytes"]), "bytes": lo["bytes"]}
        if lo.get("dups"):
            own("inner.leftover." + lo["name"].lower(), "Image", "warn", None,
                "{name}/: {files} file(s), {size}, most likely left by the dump tool; {dups} are copies of "
                "files the game has elsewhere", dups=lo["dups"], **args)
        else:
            own("inner.leftover." + lo["name"].lower(), "Image", "warn", None,
                "{name}/: {files} file(s), {size}, most likely left by the dump tool", **args)
    patch = is_update(info)
    for u in info.get("ucp") or []:
        name = u["path"].split("/")[-1]
        group = "Trophies" if "/trophy2/" in u["path"].lower() else "Activities"
        if u["problem"]:
            own("ucp." + name, group, "fail", None, "{name} is damaged: {why}", name=name, why=u["problem"])
        elif not u["digest_ok"]:
            own("ucp." + name, group, "fail", FIX_TROPHY,
                "{name}: its checksum does not match (the console checks it)", name=name)
        else:
            own("ucp." + name, group, "pass", None, "{name}: checksum matches", name=name)
    pg = info.get("playgo")
    if pg is not None:
        have, need, empty = pg.get("chunks"), int(pg.get("need") or 0), pg.get("empty") or []
        need = min(need, MAX_BUILD_CHUNKS)          # more than the builder can make is never asked of a rebuild
        made_up = pg.get("generated", True)
        if have is not None and not made_up and pg.get("assigned") and need <= have:
            # every file in its own chunk with the ranges it occupies (the official layout, or the game's own set)
            own("playgo.chunks", "PlayGo", "pass", None,
                "{have} PlayGo chunk(s), every file in the chunk the game's config names", have=have)
        elif have is not None and not made_up and (need > have or empty):
            # the game's own set from the dump: what the console expects, a rebuild keeps it as it is
            own("playgo.chunks", "PlayGo", "pass", None,
                "the game's own PlayGo set ({have} chunk(s)) is in the package and stays as it is", have=have)
        elif need <= 1 and not (empty and (have or 1) > 1):
            own("playgo.chunks", "PlayGo", "pass", None, "no pak files that depend on PlayGo chunks")
        elif have is None:
            own("playgo.chunks", "PlayGo", "warn", None, "no readable playgo-chunk.dat in the package")
        elif need > have:
            # console-verified: with too few chunks the engine never mounts what the mapping puts in the others
            own("playgo.chunks", "PlayGo", "fail", FIX_PLAYGO,
                "the game's config ties files to PlayGo chunk {chunk}, the package has {have} chunk(s): the game "
                "never loads them (raw text keys, missing graphics)", chunk=need - 1, have=have)
        elif made_up and [c for c in pg.get("no_extent") or [] if c < need]:
            # the library gave extents to one chunk per language at most (31); the chunks after had none
            gap = [c for c in pg["no_extent"] if c < need]
            own("playgo.chunks", "PlayGo", "fail", FIX_PLAYGO,
                "{n} of the {have} PlayGo chunks own no data (first: chunk {first}); the game's config ties files "
                "to them, so it may never load those files", n=len(gap), have=have, first=gap[0])
        elif empty and have > 1:
            # console-verified: every chunk counts as installed, the engine mounts the empty pak and crashes
            own("playgo.chunks", "PlayGo", "fail", FIX_PLAYGO,
                "{n} empty pak file(s), e.g. {first}, with {have} PlayGo chunks: the game loads them and crashes "
                "at start", n=len(empty), first=empty[0], have=have)
        else:
            own("playgo.chunks", "PlayGo", "pass", None,
                "{have} PlayGo chunk(s), as many as the game's config asks for ({need})", have=have, need=need)
        rules = pg.get("rules")
        if rules and rules["errors"]:
            own("playgo.rules", "PlayGo", "fail", FIX_PLAYGO,
                "the PlayGo set breaks a rule of the PlayGo format: {first}", first=rules["errors"][0])
        elif rules and rules.get("warnings"):
            own("playgo.rules", "PlayGo", "warn", None,
                "the PlayGo set follows the rules of the PlayGo format, with a warning: {first}", first=rules["warnings"][0])
        elif rules:
            own("playgo.rules", "PlayGo", "pass", None, "the PlayGo set follows the rules of the PlayGo format")
        if rules and rules.get("info") and not rules["errors"]:
            own("playgo.fragmented", "PlayGo", "info", None,
                "the game's own PlayGo set, as shipped: {first}; official packages have this too", first=rules["info"][0])
    ampr = info.get("ampr") or {}
    if ampr.get("emu") and not ampr.get("index"):
        own("ampr.index", "AMPR", "fail", FIX_REBUILD,
            "the AMPR emulator is in fakelib but ampr_emu.index is missing: the game exits at start")
    elif ampr.get("index") and ampr.get("error"):
        own("ampr.index", "AMPR", "warn", FIX_REBUILD if ampr.get("emu") else None,
            "ampr_emu.index cannot be read: {why}", why=ampr["error"])
    elif ampr.get("index") and ampr.get("bad"):
        own("ampr.index", "AMPR", "fail" if ampr.get("emu") else "warn", FIX_REBUILD if ampr.get("emu") else None,
            "ampr_emu.index does not match {n} game files (first: {first}, index {have}, package {real})",
            n=len(ampr["bad"]), first=ampr["bad"][0],
            have=_bytes_or_none((ampr.get("first_sizes") or (None, None))[0]),
            real=_bytes_or_none((ampr.get("first_sizes") or (None, None))[1]))
    elif ampr.get("index"):
        own("ampr.index", "AMPR", "pass", None, "ampr_emu.index matches the game files")
    mine = _version(param.get("contentVersion"))
    for r in info.get("related") or []:
        if patch and not r["update"]:
            if mine <= _version(r["version"]):
                own("update.version", "Updates", "fail", None,
                    "not newer than the game next to it (v{base}): the console does not install it over the game",
                    base=r["version"])
            else:
                own("update.version", "Updates", "pass", None, "newer than the game next to it (v{base})",
                    base=r["version"])
            origin = str(param.get("originContentVersion") or "")
            if origin and _version(origin) != _version(r["version"]):
                own("update.origin", "Updates", "warn", None,
                    "made for game version {origin}, the game next to it is v{base}", origin=origin,
                    base=r["version"])
        elif not patch and r["update"]:
            if _version(r["version"]) <= mine:
                own("update." + r["name"], "Updates", "fail", None,
                    "the update {name} next to it is not newer than this game", name=r["name"])
            elif r["origin"] and _version(r["origin"]) != mine:
                own("update." + r["name"], "Updates", "warn", None,
                    "the update {name} next to it was made for game version {origin}", name=r["name"],
                    origin=r["origin"])
            else:
                own("update." + r["name"], "Updates", "pass", None, "the update {name} next to it fits",
                    name=r["name"])
    if patch and info.get("related") is not None and not any(not r["update"] for r in info["related"]):
        own("update.base", "Updates", "info", None,
            "no game package of this title next to it; the update needs the game installed first")
    markers = [k for k in PATCH_MARKERS if k in param] if wants("param") else []
    if markers and not patch:
        own("param.patch", "Updates", "warn", FIX_REBUILD,
            "marked as a patch applied over a base ({keys}) although it is a full game", keys=", ".join(markers))
    if wants("param") and str(param.get("versionFileUri") or "").strip() and not patch:
        own("param.versionFileUri", "Updates", "info", FIX_STANDALONE, "the game asks Sony's update server at start")
    if info.get("sfo"):
        own("image.param.sfo", "Package", "fail", FIX_REBUILD,
            "has a param.sfo: the console takes the title for a PS4 one")
    fp = info.get("keystone_fp") or ""
    if info.get("keystone") is False:
        own("image.keystone", "Saves", "warn", FIX_KEYSTONE,
            "no keystone: a build makes a new one, so saves of the retail game will not load")
    elif fp == DEFAULT_KEYSTONE_FINGERPRINT:
        own("image.keystone", "Saves", "warn", FIX_KEYSTONE,
            "the default keystone: saves of the retail game will not load")
    elif info.get("keystone"):
        own("image.keystone", "Saves", "pass", None, "keystone {fp}…, not the default one; a rebuild keeps it",
            fp=fp[:16])
    if patch:
        for r in rows:
            r["fix"] = None                 # the repair builds full games, never an update
        own("update.kind", "Updates", "info", None, "an update package: it is checked only, the rebuild is for full games")
    order = {lv: i for i, lv in enumerate(LEVELS)}
    return sorted(rows, key=lambda r: order.get(r["level"], 2))


def summary(rows: list[dict]) -> dict:
    """{'fail': n, 'warn': n, 'pass': n, 'fixes': {fix, ...}, 'unfixable': n}"""
    out = {lv: sum(1 for r in rows if r["level"] == lv) for lv in LEVELS}
    bad = [r for r in rows if r["level"] in ("fail", "warn")]
    out["fixes"] = {r["fix"] for r in bad if r["fix"]}
    out["unfixable"] = sum(1 for r in bad if not r["fix"])
    return out


# a library scan: every package below a folder, checked in place, nothing written
SCAN_SKIP_DIRS = ("_ultrapack_temp", "_ultrapack_inner", "_ffpfsc_temp", "_ffpfsc_inner")


def library_packages(root) -> list[Path]:
    """every .pkg below root, OS junk and our own scratch folders left out"""
    from mkpfs.utils import is_ignored_name
    found = []
    for dp, dns, fns in os.walk(root):
        dns[:] = sorted(d for d in dns if not is_ignored_name(d) and d not in SCAN_SKIP_DIRS)
        found += [Path(dp) / f for f in sorted(fns) if f.lower().endswith(".pkg") and not is_ignored_name(f)]
    return found


def verdict(info: dict, console_fw: str | None = None) -> dict:
    """{'state': ok|rebuild|problem|error, 'game': bool, 'reasons': [...], 'rows': [...]} for one package"""
    if info.get("error"):                 # a check that did not run is no pass: never rated fine
        return {"state": "error", "game": False, "reasons": [info["error"]], "rows": []}
    rows = findings(info, console_fw)
    game = int((info.get("ident") or {}).get("content_type") or 0) == 32
    bad = [r for r in rows if r["level"] == "fail"]
    reasons = [f"{r['check']}: {r['text']}" for r in bad]
    if not bad:
        return {"state": "ok", "game": game, "reasons": [], "rows": rows}
    update = is_update(info)              # a patch package is checked only, never rebuilt as a game
    fixable = game and not update and all(r["fix"] in (FIX_REBUILD, FIX_PLAYGO, FIX_TROPHY) for r in bad)
    return {"state": "rebuild" if fixable else "problem", "game": game, "update": update, "reasons": reasons,
            "rows": rows}
