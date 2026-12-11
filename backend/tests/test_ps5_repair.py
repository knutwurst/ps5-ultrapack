# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
import json
import sys
import tempfile
import struct
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))

import ps5_repair as r  # noqa: E402


def _keystone(fmt: int = 3, fp: bytes = bytes(range(64, 96))) -> bytes:
    return b"keystone" + bytes([fmt, 0, 1, 0]) + bytes(20) + fp + bytes(32)


class Firmware(unittest.TestCase):
    def test_param_words_and_targets(self):
        self.assertEqual(r.fw_text("0x0450000000000000"), "4.50")
        self.assertEqual(r.fw_text("0x1060000000000000"), "10.60")
        self.assertEqual(r.fw_text("rubbish"), "")
        self.assertEqual(r.fw_tuple("7.61"), (7, 61))
        self.assertEqual(r.fw_tuple("10.xx"), (10, 0))
        self.assertIsNone(r.fw_tuple("seven"))

    def test_newer_firmware_than_the_console_is_a_warning_with_a_fix(self):
        info = {"param": {"requiredSystemSoftwareVersion": "0x0900000000000000"}}
        row = next(x for x in r.findings(info, "7.61") if x["check"] == "console.firmware")
        self.assertEqual((row["level"], row["fix"]), ("warn", r.FIX_FIRMWARE))
        self.assertEqual(row["text"], "needs system software 9.00, the console runs 7.61")
        row = next(x for x in r.findings(info, "10.xx") if x["check"] == "console.firmware")
        self.assertEqual(row["level"], "pass")


class Keystone(unittest.TestCase):
    def test_formats(self):
        self.assertEqual(r.keystone_problem(_keystone()), "")
        self.assertIn("PS4 keystone", r.keystone_problem(_keystone(fmt=2)))
        self.assertIn("96 bytes", r.keystone_problem(_keystone()[:-1]))
        self.assertIn("does not start", r.keystone_problem(b"x" * 96))
        default = _keystone(fp=bytes.fromhex(r.DEFAULT_KEYSTONE_FINGERPRINT))
        self.assertIn("default keystone", r.keystone_problem(default))

    def test_sources(self):
        ks = _keystone()
        self.assertEqual(r.keystone_from(ks.hex())[0], ks)
        with tempfile.TemporaryDirectory() as d:
            f = Path(d) / "keystone"
            f.write_bytes(ks)
            self.assertEqual(r.keystone_from(str(f))[0], ks)
            game = Path(d) / "game"
            (game / "sce_sys").mkdir(parents=True)
            self.assertIn("no sce_sys/keystone", r.keystone_from(str(game))[1])
            (game / "sce_sys" / "keystone").write_bytes(ks)
            self.assertEqual(r.keystone_from(str(game))[0], ks)
            img = Path(d) / "game.ffpfsc"
            img.write_bytes(b"\0" * 16)
            self.assertIn("cannot read inside", r.keystone_from(str(img))[1])
            got = r.keystone_from(str(img), image_member=lambda p, m, dest: str(f))
            self.assertEqual(got[0], ks)
        self.assertIsNone(r.keystone_from("/no/such/thing")[0])

    def test_default_and_missing_keystone_are_flagged(self):
        rows = r.findings({"keystone": True, "keystone_fp": r.DEFAULT_KEYSTONE_FINGERPRINT})
        self.assertEqual([(x["level"], x["fix"]) for x in rows if x["check"] == "image.keystone"],
                         [("warn", r.FIX_KEYSTONE)])
        rows = r.findings({"keystone": False})
        self.assertEqual(rows[0]["fix"], r.FIX_KEYSTONE)
        rows = r.findings({"keystone": True, "keystone_fp": "AB" * 32})
        self.assertEqual(rows[0]["level"], "pass")


class ParamJson(unittest.TestCase):
    PARAM = {"titleId": "PPSA00001", "versionFileUri": "http://example.invalid/v.xml",
             "originContentVersion": "01.000.000", "targetContentVersion": "01.010.000",
             "addcont": {"serviceIdForSharing": ["UP0000-PPSA00001_00"]}}

    def test_standalone_clears_url_markers_and_sharing(self):
        p = json.loads(json.dumps(self.PARAM))
        self.assertEqual(sorted(r.make_standalone(p)), sorted(["originContentVersion", "targetContentVersion",
                                                                "versionFileUri", "addcont.serviceIdForSharing"]))
        self.assertEqual(p, {"titleId": "PPSA00001", "versionFileUri": "", "addcont": {"serviceIdForSharing": []}})
        self.assertEqual(r.make_standalone(p), [])

    def test_repair_folder_writes_only_when_something_changes(self):
        with tempfile.TemporaryDirectory() as d:
            pj = Path(d) / "sce_sys" / "param.json"
            pj.parent.mkdir()
            pj.write_text(json.dumps(self.PARAM), encoding="utf-8")
            self.assertEqual(r.repair_folder(d, log=lambda _l: None), ["standalone"])
            self.assertEqual(json.loads(pj.read_text())["versionFileUri"], "")
            self.assertEqual(r.repair_folder(d, log=lambda _l: None), [])

    def test_findings_for_a_full_game_and_a_patch(self):
        rows = {x["check"]: x for x in r.findings({"param": self.PARAM, "sfo": True})}
        self.assertEqual((rows["param.patch"]["level"], rows["param.patch"]["fix"]), ("warn", r.FIX_REBUILD))
        self.assertEqual((rows["param.versionFileUri"]["level"], rows["param.versionFileUri"]["fix"]),
                         ("info", r.FIX_STANDALONE))
        self.assertEqual(rows["image.param.sfo"]["level"], "fail")
        patch = {x["check"] for x in r.findings({"param": self.PARAM, "ident": {"package_type": "PatchDebug"}})}
        self.assertFalse({"param.patch", "param.versionFileUri"} & patch)

    def test_validate_rows_map_to_repairs_and_sort_by_level(self):
        info = {"results": [
            {"Check": "file", "Level": "pass", "Message": "1 bytes"},
            {"Check": "cnt.playgo-layout", "Level": "fail", "Message": "the set does not describe this image"},
            {"Check": "image.icon0.png", "Level": "warn", "Message": "interlaced"},
            {"Check": "eboot.magic", "Level": "fail", "Message": "raw ELF (0x7F454C46) - not fake-signed"},
            {"Check": "cnt.wrap", "Level": "fail", "Message": "did not verify"}]}
        rows = r.findings(info)
        self.assertEqual([x["level"] for x in rows], ["fail", "fail", "fail", "warn", "pass"])
        fix = {x["check"]: x["fix"] for x in rows}
        self.assertEqual(fix, {"file": None, "cnt.playgo-layout": r.FIX_PLAYGO, "image.icon0.png": r.FIX_REBUILD,
                               "eboot.magic": r.FIX_REBUILD, "cnt.wrap": r.FIX_REBUILD})
        s = r.summary(rows)
        self.assertEqual((s["fail"], s["warn"], s["unfixable"], s["fixes"]),
                         (3, 1, 0, {r.FIX_PLAYGO, r.FIX_REBUILD}))

    def test_chunk_count_row_once(self):
        ue = {"Check": "cnt.playgo-ue-chunks", "Level": "fail", "Message": "asks for chunk 2, the package has 1 chunk(s)"}
        alone = r.findings({"results": [ue]})
        self.assertEqual([(x["check"], x["fix"]) for x in alone], [("cnt.playgo-ue-chunks", r.FIX_PLAYGO)])
        both = r.findings({"results": [ue], "playgo": {"chunks": 1, "need": 3, "generated": True, "empty": []}})
        self.assertEqual([x["check"] for x in both if "playgo" in x["check"]], ["playgo.chunks"])

    def test_a_foreign_wrap_is_rebuilt_changed_entries_are_not(self):
        game = {"ident": {"content_type": 32}}
        wrap = {"Check": "cnt.wrap", "Level": "fail", "Message": "does not verify with the fPKG key"}
        ok = {"Check": "cnt.digests", "Level": "pass", "Message": "27 entries match"}
        bad = {"Check": "cnt.digests", "Level": "fail", "Message": "1 of 27 entries differ"}
        self.assertEqual(r.verdict({**game, "results": [wrap, ok]})["state"], "rebuild")
        self.assertEqual(r.verdict({**game, "results": [wrap, bad]})["state"], "problem")

    def test_the_kernel_block_an_older_build_added_is_rebuilt(self):
        game = {"ident": {"content_type": 32}, "results": [{"Check": "cnt.digests", "Level": "pass", "Message": "ok"}]}
        added = {"cpuPageTableSize": 67108864, "flexibleMemorySize": 272629760, "gpuPageTableSize": 67108864}
        v = r.verdict({**game, "param": {"kernel": added}})
        row = next((x for x in v["rows"] if x["check"] == "param.kernel"), None)
        self.assertEqual(v["state"], "rebuild")
        self.assertTrue(row and row["level"] == "fail" and row["fix"] == r.FIX_REBUILD, row)
        # a game's own kernel block, or none at all, is no finding
        for param in ({"kernel": {"flexibleMemorySize": 536870912}}, {"kernel": {**added, "extra": 1}}, {}):
            v = r.verdict({**game, "param": param})
            self.assertEqual(v["state"], "ok", param)
            self.assertFalse(any(x["check"] == "param.kernel" for x in v["rows"]), param)

    def test_damaged_blocks_are_never_rebuilt(self):
        game = {"ident": {"content_type": 32}}
        wrap = {"Check": "cnt.wrap", "Level": "fail", "Message": "does not verify with the fPKG key"}
        damaged = {"verified": 2611395, "bad": 684740, "total": 3296135,
                   "ranges": [[1101244, 1154320], [1217477, 1529157], [2202490, 2522471]], "other": []}
        v = r.verdict({**game, "results": [wrap], "blocks": damaged})
        self.assertEqual(v["state"], "problem")
        row = next(x for x in v["rows"] if x["check"] == "data.blocks")
        self.assertEqual((row["level"], row["fix"], row["args"]["pct"], row["args"]["n"]), ("fail", None, 33, 3))
        self.assertIn("44.9 GB", row["text"])
        one = {**damaged, "bad": 1, "ranges": [[3, 3]], "total": 12}
        row = next(x for x in r.findings({**game, "blocks": one}) if x["check"] == "data.blocks")
        self.assertIn("in one range", row["text"])
        clean = {"verified": 12, "bad": 0, "total": 12, "ranges": [], "other": []}
        self.assertEqual(r.verdict({**game, "results": [wrap], "blocks": clean})["state"], "rebuild")
        for b, level in (({"stopped": True}, "info"), ({"error": "gone"}, "warn"), (clean, "pass")):
            row = next(x for x in r.findings({**game, "blocks": b}) if x["check"] == "data.blocks")
            self.assertEqual(row["level"], level)
        self.assertFalse(any(x["check"] == "data.blocks" for x in r.findings(game)))


def _ucp(entries, good=True) -> bytes:
    import hashlib
    import struct
    entries = sorted(entries)
    table_end = 0x60 + 0x40 * len(entries)
    recs, blobs, off = b"", b"", table_end
    for name, data in entries:
        recs += name.encode().ljust(0x20, b"\0") + struct.pack(">QQ", off, len(data)) + bytes(16)
        pad = (len(data) // 16 + 1) * 16 - len(data)
        blobs += data + bytes(pad)
        off += len(data) + pad
    buf = bytearray(struct.pack(">IIQII", 0xB228C60A, 1, table_end + len(blobs), len(entries), 0x40)
                    + bytes(0x60 - 0x18) + recs + blobs)
    buf[0x1C:0x30] = hashlib.sha1(bytes(buf)).digest() if good else b"\1" * 20
    return bytes(buf)


def _ampr_index(rows: dict) -> bytes:
    """records and blob only, the reader skips the hash table"""
    import struct
    keys = sorted(rows)
    blob, recs = b"", b""
    for k in keys:
        recs += struct.pack("<IIQq", len(blob), len(k), rows[k], 0)
        blob += k.encode() + b"\0"
    return struct.pack("<8sIIQQQII", b"AMPRIDX3", 3, 24, len(keys), len(blob), 48 + len(recs) + len(blob), 16, 0) \
        + recs + blob


class Trophies(unittest.TestCase):
    def test_structure_and_digest(self):
        good = _ucp([("trophy.json", b"{}"), ("icon0.png", b"x" * 40)])
        self.assertEqual(r.ucp_problem(good), "")
        self.assertTrue(r.ucp_digest_ok(good))
        bad = _ucp([("trophy.json", b"{}")], good=False)
        self.assertEqual(r.ucp_problem(bad), "")
        self.assertFalse(r.ucp_digest_ok(bad))
        self.assertIn("size field", r.ucp_problem(good + b"\0" * 16))
        self.assertEqual(r.ucp_problem(b"\0" * 0x60), "not a UCP archive")

    def test_repair_writes_only_wrong_checksums(self):
        with tempfile.TemporaryDirectory() as d:
            t = Path(d) / "sce_sys" / "trophy2"
            t.mkdir(parents=True)
            (t / "trophy00.ucp").write_bytes(_ucp([("a", b"1")], good=False))
            (t / "trophy01.ucp").write_bytes(_ucp([("a", b"1")]))
            before = (t / "trophy01.ucp").read_bytes()
            self.assertEqual(r.repair_folder(d, log=lambda _l: None, standalone=False, trophies=True), ["trophies"])
            self.assertTrue(r.ucp_digest_ok((t / "trophy00.ucp").read_bytes()))
            self.assertEqual((t / "trophy01.ucp").read_bytes(), before)
            self.assertEqual(r.repair_folder(d, log=lambda _l: None, standalone=False, trophies=True), [])

    def test_findings(self):
        info = {"ucp": [{"path": "sce_sys/trophy2/trophy00.ucp", "problem": "", "digest_ok": False},
                        {"path": "sce_sys/uds/uds00.ucp", "problem": "", "digest_ok": True},
                        {"path": "sce_sys/trophy2/trophy01.ucp", "problem": "not a UCP archive", "digest_ok": False}]}
        rows = {x["check"]: x for x in r.findings(info)}
        self.assertEqual((rows["ucp.trophy00.ucp"]["fix"], rows["ucp.trophy00.ucp"]["group"]), (r.FIX_TROPHY, "Trophies"))
        self.assertEqual((rows["ucp.uds00.ucp"]["level"], rows["ucp.uds00.ucp"]["group"]), ("pass", "Activities"))
        self.assertEqual((rows["ucp.trophy01.ucp"]["level"], rows["ucp.trophy01.ucp"]["fix"]), ("fail", None))


class DumpLeftovers(unittest.TestCase):
    # a folder the dump tool left in the game is a hint, never a reason to rebuild
    ENTRIES = [{"type": "file", "path": "eboot.bin", "size": 5_000_000, "source": "pfs"},
               {"type": "file", "path": "sce_module/libA.prx", "size": 300_000, "source": "pfs"},
               {"type": "file", "path": "decrypted/sce_module/libA.prx", "size": 300_000, "source": "pfs"},
               {"type": "file", "path": "decrypted/sce_sys/about/right.sprx", "size": 40_000_000, "source": "pfs"},
               {"type": "dir", "path": "decrypted"},
               {"type": "file", "path": "sce_sys/param.json", "size": 4_000, "source": "cnt"}]

    def test_found_with_size_and_copies(self):
        self.assertEqual(r.dump_leftovers(self.ENTRIES),
                         [{"name": "decrypted", "files": 2, "bytes": 40_300_000, "dups": 1}])
        self.assertEqual(r.dump_leftovers([e for e in self.ENTRIES if not e.get("path", "").startswith("decrypted")]), [])

    def test_library_total(self):
        info = {"leftovers": r.dump_leftovers(self.ENTRIES), "ident": {"content_type": 32}}
        clean = {"leftovers": [], "ident": {"content_type": 32}}
        self.assertEqual(r.leftover_total([r.verdict(info), r.verdict(clean), r.verdict(info)]), (2, 80_600_000))

    def test_a_hint_that_keeps_the_package_fine(self):
        info = {"leftovers": r.dump_leftovers(self.ENTRIES), "ident": {"content_type": 32}}
        row = next(x for x in r.findings(info) if x["check"] == "inner.leftover.decrypted")
        self.assertEqual(row["level"], "warn")
        self.assertIn("decrypted/: 2 file(s), 40 MB", row["text"])
        self.assertIn("1 are copies", row["text"])
        self.assertEqual(r.verdict(info)["state"], "ok")


class Completeness(unittest.TestCase):
    # against Sony's file list: a dump with holes is a problem, a .pkg only warns (its list may be rebuilt)
    HOLES = {"checkable": True, "listed": 10, "files": 10, "missing": 1, "extra_count": 1, "extra_bytes": 2_000_000,
             "leftover_bytes": 2_000_000, "extra": ["decrypted/sce_module/libA.prx"]}

    def test_an_image_with_holes_is_a_problem(self):
        v = r.verdict({"image": True, "ident": {"content_type": 32}, "complete": self.HOLES})
        rows = {x["check"]: x for x in v["rows"]}
        self.assertEqual(v["state"], "problem")
        self.assertEqual(rows["inner.complete"]["level"], "fail")
        self.assertIn("1 of the 10 files of the original package are missing", rows["inner.complete"]["text"])
        self.assertIn("decrypted/sce_module/libA.prx", rows["inner.extra"]["text"])
        self.assertEqual(r.leftover_total([v]), (1, 2_000_000))

    def test_a_package_only_warns_and_whole_is_a_pass(self):
        v = r.verdict({"ident": {"content_type": 32}, "complete": dict(self.HOLES, extra_count=0, extra=[])})
        self.assertEqual(v["state"], "ok")
        self.assertEqual(next(x for x in v["rows"] if x["check"] == "inner.complete")["level"], "warn")
        whole = r.verdict({"image": True, "ident": {"content_type": 32},
                           "complete": {"checkable": True, "listed": 7, "missing": 0, "extra_count": 0}})
        self.assertEqual(whole["state"], "ok")

    def test_no_list_is_said_for_an_image(self):
        v = r.verdict({"image": True, "ident": {"content_type": 32},
                       "complete": {"checkable": False, "reason": "no playgo-hash-table.dat"}})
        row = next(x for x in v["rows"] if x["check"] == "inner.complete")
        self.assertEqual((v["state"], row["level"]), ("ok", "info"))


class Ps4Checksums(unittest.TestCase):
    # data checksums decide; digests of system files fPKG tools change are only a note
    def info(self, **res):
        names = ["PKG Size", "Content Digest", "NPBIND_DAT digest", "PFS Signed Digest", "PFS Image Digest",
                 "Body Digest", "PKG Header Signature"]
        checks = [{"name": n, "kind": "signature" if "Signature" in n else "hash", "result": res.get(n, "ok")}
                  for n in names]
        return {"ps4": True, "ident": {"content_type": 32}, "ps4_checks": checks}

    def test_changed_system_files_keep_it_fine(self):
        v = r.verdict(self.info(**{"Content Digest": "fail", "NPBIND_DAT digest": "fail",
                                   "PFS Image Digest": "skipped", "PKG Header Signature": "nokey"}))
        rows = {x["check"]: x for x in v["rows"]}
        self.assertEqual(v["state"], "ok")
        self.assertEqual(rows["ps4.changed"]["level"], "info")
        self.assertIn("thorough", rows["ps4.data"]["text"])

    def test_damaged_game_data_is_a_problem(self):
        v = r.verdict(self.info(**{"PFS Image Digest": "fail"}))
        self.assertEqual(v["state"], "problem")
        self.assertIn("PFS Image Digest", v["reasons"][0])

    def test_a_full_pass_says_every_byte(self):
        v = r.verdict(self.info())
        self.assertIn("every byte", next(x for x in v["rows"] if x["check"] == "ps4.data")["text"])


class LihAndBackportMagic(unittest.TestCase):
    def test_an_lih_wrapper_is_named_not_an_error(self):
        with tempfile.TemporaryDirectory() as d:
            p = Path(d) / "game-4xx.pkg"
            p.write_bytes(b"\x7fLIH" + bytes(60))
            info = r.examine(p)
            v = r.verdict(info)
            self.assertTrue(info.get("lih"))
            self.assertEqual(v["state"], "ok")
            self.assertEqual(v["rows"][0]["check"], "package.lih")

    def test_ps4_style_magic_is_a_warning(self):
        info = {"results": [{"Check": "eboot.magic", "Level": "warn",
                             "Message": "PS4-style SELF magic (0x1D3D154F) as backport tools write it"}],
                "ident": {"content_type": 32}}
        v = r.verdict(info)
        self.assertEqual(v["state"], "ok")


def _chunk_dat(lists: list[list[int]], n_m: int) -> bytes:
    n, scen, mask = len(lists), 1, 1
    o1 = 0x100; s1 = 32 * n
    o2 = o1 + s1; s2 = 4 * sum(len(x) for x in lists)
    o3 = o2 + s2; s3 = n
    o4 = (o3 + s3 + 15) & ~15; s4 = 16 * n_m
    o5 = o4 + s4; s5 = 32 * scen
    o6 = o5 + s5; s6 = 2 * n
    o7 = o6 + s6; s7 = 1
    d = bytearray((o7 + s7 + 15) & ~15)
    d[0:4] = b"plgx"
    struct.pack_into("<H", d, 0x0A, n); struct.pack_into("<H", d, 0x0E, scen); struct.pack_into("<I", d, 0x10, len(d))
    struct.pack_into("<I", d, 0x20, n_m); struct.pack_into("<Q", d, 0x38, mask)
    for i, (o, z) in enumerate(((o1, s1), (o2, s2), (o3, s3), (o4, s4), (o5, s5), (o6, s6), (o7, s7))):
        struct.pack_into("<II", d, 0xC0 + 8 * i, o, z)
    at = 0
    for c, ids in enumerate(lists):
        a = o1 + 32 * c
        d[a] = 0x80; d[a + 2] = 3
        struct.pack_into("<I", d, a + 4, len(ids)); struct.pack_into("<Q", d, a + 0x10, mask)
        struct.pack_into("<II", d, a + 0x18, at, c)
        for k, i in enumerate(ids):
            struct.pack_into("<I", d, o2 + at + 4 * k, i)
        at += 4 * len(ids)
    for i in range(n_m):
        struct.pack_into("<QQ", d, o4 + 16 * i, i * 0x10000, 0x10000)
    d[o5] = 0x21
    struct.pack_into("<HHI", d, o5 + 0x14, n, n, 0)
    for c in range(n):
        struct.pack_into("<H", d, o6 + 2 * c, c)
    return bytes(d)


class PlayGoFragmented(unittest.TestCase):
    def test_own_set_is_info_others_warn(self):
        dat = _chunk_dat([[0, 2, 4], [1], [3]], 5)
        made = r.playgo_format_rules(dat)
        own = r.playgo_format_rules(dat, own=True)
        self.assertEqual((made["errors"], own["errors"]), ([], []))
        self.assertEqual(made["warnings"], ["chunk 0 lies in 3 ranges (more than 2 counts as fragmented)"])
        self.assertEqual((own["warnings"], own["info"]), ([], made["warnings"]))
        self.assertEqual(r.playgo_format_rules(_chunk_dat([[0, 2], [1]], 3)), {"errors": [], "warnings": [], "info": []})

    def test_verify_rows(self):
        dat = _chunk_dat([[0, 2, 4], [1], [3]], 5)
        base = {"chunks": 3, "need": 0, "empty": [], "generated": True, "assigned": False, "no_extent": []}
        rows = lambda pg: {x["check"]: x["level"] for x in r.findings({"playgo": pg}) if x["check"].startswith("playgo.")}
        self.assertEqual(rows({**base, "rules": r.playgo_format_rules(dat)}).get("playgo.rules"), "warn")
        got = rows({**base, "generated": False, "own": True, "rules": r.playgo_format_rules(dat, own=True)})
        self.assertEqual((got.get("playgo.rules"), got.get("playgo.fragmented")), ("pass", "info"))


class PlayGoChunks(unittest.TestCase):
    def test_chunk_count_and_the_pak_chunks_a_game_needs(self):
        dat = b"plgx" + bytes(6) + (3).to_bytes(2, "little") + bytes(20)
        self.assertEqual(r.playgo_chunk_count(dat), 3)
        self.assertIsNone(r.playgo_chunk_count(b"nope" + bytes(20)))
        self.assertIsNone(r.playgo_chunk_count(None))
        entries = [{"path": "game/content/paks/pakchunk0-ps5.pak", "type": "file", "size": 9},
                   {"path": "game/content/paks/pakchunk1-ps5.utoc", "type": "file", "size": 5},
                   {"path": "game/content/paks/pakchunk2-ps5.pak", "type": "file", "size": 0},
                   {"path": "game/content/paks", "type": "dir"}]
        self.assertEqual(r.pak_chunk_need(entries), {"chunk": 2, "path": "game/content/paks/pakchunk2-ps5.pak",
                                                     "empty": ["game/content/paks/pakchunk2-ps5.pak"]})
        self.assertEqual(r.pak_chunk_need(entries[:1])["chunk"], 0)
        self.assertIsNone(r.pak_chunk_need(entries[3:]))

    def test_chunks_without_extent(self):
        n, first = 4, 0x100
        dat = bytearray(first + 32 * n)
        dat[:4] = b"plgx"; dat[0x0A:0x0C] = n.to_bytes(2, "little"); dat[0xC0:0xC4] = first.to_bytes(4, "little")
        for i, cnt in enumerate((2, 1, 0, 0)):
            dat[first + 32 * i + 4:first + 32 * i + 6] = cnt.to_bytes(2, "little")
        self.assertEqual(r.playgo_chunks_without_extent(bytes(dat)), [2, 3])
        self.assertEqual(r.playgo_chunks_without_extent(None), [])
        self.assertEqual(r.playgo_chunks_without_extent(bytes(dat[:0x100])), [])

    def test_findings(self):
        def row(pg):
            return next(x for x in r.findings({"playgo": pg}) if x["check"] == "playgo.chunks")
        # the game's config asks for 3 chunks, the package has 1: those files never load; rebuild with PlayGo
        self.assertEqual((row({"chunks": 1, "need": 3})["level"], row({"chunks": 1, "need": 3})["fix"]),
                         ("fail", r.FIX_PLAYGO))
        self.assertEqual(row({"chunks": 3, "need": 3})["level"], "pass")
        # pak files without a chunk mapping: nothing depends on chunks, as before
        self.assertEqual(row({"chunks": None, "need": 0})["level"], "pass")
        self.assertEqual(row({"chunks": None, "need": None})["level"], "pass")
        self.assertEqual(row({"chunks": None, "need": 3})["level"], "warn")
        # enough chunks but an empty pak: the game crashes loading it
        self.assertEqual(row({"chunks": 100, "need": 0, "empty": ["a/pakchunk2-ps5.pak"]})["level"], "fail")
        self.assertEqual(row({"chunks": 1, "need": 0, "empty": ["a/pakchunk2-ps5.pak"]})["level"], "pass")
        # up to 1000 chunks the builder makes what the mapping asks for (library patch 12); above, 1000 is enough
        self.assertEqual(row({"chunks": 255, "need": 531})["level"], "fail")
        self.assertEqual(row({"chunks": 531, "need": 531})["level"], "pass")
        self.assertEqual(row({"chunks": 1000, "need": 1500})["level"], "pass")
        self.assertEqual(row({"chunks": 100, "need": 531})["level"], "fail")
        # a game's own set from the dump is never flagged, whatever the config names
        self.assertEqual(row({"chunks": 100, "need": 531, "generated": False})["level"], "pass")
        # a generated set whose chunks past the 31st own no data (built before library patch 12)
        self.assertEqual(row({"chunks": 34, "need": 34, "no_extent": [32, 33]})["level"], "fail")
        self.assertEqual(row({"chunks": 34, "need": 34, "no_extent": [32, 33]})["fix"], r.FIX_PLAYGO)
        self.assertEqual(row({"chunks": 34, "need": 32, "no_extent": [32, 33]})["level"], "pass")
        self.assertEqual(row({"chunks": 34, "need": 34, "no_extent": [33], "generated": False})["level"], "pass")
        v = r.verdict({"ident": {"content_type": 32}, "playgo": {"chunks": 1, "need": 3}})
        self.assertEqual(v["state"], "rebuild")
        self.assertFalse([x for x in r.findings({}) if x["check"] == "playgo.chunks"])

    def test_left_out_checks_report_nothing(self):
        info = {"param": {"requiredSystemSoftwareVersion": "0x0a00000000000000", "versionFileUri": "x",
                          "kernel": dict(r.ADDED_KERNEL)}, "checks": ["playgo"]}
        self.assertEqual(r.findings(info), [])
        info["checks"] = ["firmware"]
        self.assertEqual([x["check"] for x in r.findings(info)], ["console.firmware"])
        info["checks"] = None
        self.assertTrue({"param.kernel", "console.firmware", "param.versionFileUri"}
                        <= {x["check"] for x in r.findings(info)})


class AmprIndex(unittest.TestCase):
    def test_index_against_the_files(self):
        idx = r.ampr_index_rows(_ampr_index({"/app0/eboot.bin": 10, "/app0/data/a.bin": 5,
                                             "/app0/sce_sys/param.json": 7}))
        self.assertEqual(idx["/app0/data/a.bin"], 5)
        files = {"eboot.bin": 10, "data/a.bin": 5, "sce_sys/param.json": 9, "ampr_emu.index": 99}
        self.assertEqual(r.ampr_mismatch(idx, files), [])          # sce_sys is not compared
        self.assertEqual(r.ampr_mismatch(idx, dict(files, **{"data/a.bin": 6, "data/b.bin": 1})),
                         ["data/a.bin", "data/b.bin"])
        with self.assertRaises(ValueError):
            r.ampr_index_rows(b"nope")
        # files the index writer leaves out are no mismatch
        self.assertEqual(r.ampr_mismatch(idx, dict(files, **{"apr_emu.log": 3, "data/.DS_Store": 6})), [])

    def test_findings(self):
        def lv(ampr):
            row = next(x for x in r.findings({"ampr": ampr}) if x["check"] == "ampr.index")
            return row["level"], row["fix"]
        self.assertEqual(lv({"emu": True, "index": False, "bad": []}), ("fail", r.FIX_REBUILD))
        self.assertEqual(lv({"emu": True, "index": True, "bad": ["data/a.bin"]}), ("fail", r.FIX_REBUILD))
        self.assertEqual(lv({"emu": False, "index": True, "bad": ["data/a.bin"]}), ("warn", None))
        self.assertEqual(lv({"emu": True, "index": True, "bad": []}), ("pass", None))
        self.assertFalse([x for x in r.findings({"ampr": {"emu": False, "index": False, "bad": []}})
                          if x["check"] == "ampr.index"])


class Neighbours(unittest.TestCase):
    def test_paths_with_the_title_id_are_read_first_and_the_limit_counts_matches(self):
        from unittest import mock
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            me = root / "Game [PPSA00001].pkg"
            me.write_bytes(b"x")
            for i in range(40):
                (root / f"a{i:02d} other.pkg").write_bytes(b"x")
            (root / "zz" ).mkdir()
            upd = root / "zz" / "PPSA00001 update.pkg"
            upd.write_bytes(b"x")
            read = []

            def peek(x, scratch=None, title_id=""):
                read.append(Path(x).name)
                return {"name": Path(x).name, "update": True} if "PPSA00001" in Path(x).name else None
            with mock.patch.object(r, "peek", peek), mock.patch.object(r.fpkg, "is_ps4", lambda _p: False):
                got = r.related(me, "PPSA00001", limit=1)
            self.assertEqual([g["name"] for g in got], ["PPSA00001 update.pkg"])
            self.assertEqual(read[0], "PPSA00001 update.pkg")


class UpdatePackages(unittest.TestCase):
    UPD = {"ident": {"package_type": "Delta"}, "param": {"contentVersion": "01.010.000",
                                                          "originContentVersion": "01.000.000"}}

    def test_an_update_is_checked_against_the_game_next_to_it(self):
        game = {"update": False, "version": "01.000.000", "name": "game.pkg", "origin": ""}
        rows = {x["check"]: x for x in r.findings(dict(self.UPD, related=[game]))}
        self.assertEqual(rows["update.version"]["level"], "pass")
        self.assertNotIn("update.origin", rows)
        rows = {x["check"]: x for x in r.findings(dict(self.UPD, related=[dict(game, version="01.020.000")]))}
        self.assertEqual(rows["update.version"]["level"], "fail")
        self.assertEqual(rows["update.origin"]["level"], "warn")
        rows = {x["check"]: x for x in r.findings(dict(self.UPD, related=[]))}
        self.assertEqual(rows["update.base"]["level"], "info")

    def test_an_update_gets_no_repair(self):
        info = dict(self.UPD, results=[{"Check": "image.icon0.png", "Level": "warn", "Message": "interlaced"}],
                    keystone=False, sfo=True)
        self.assertTrue(r.is_update(info))
        self.assertFalse([x for x in r.findings(info) if x["fix"]])
        self.assertTrue(r.is_update({"ident": {"entries": [{"name": "target-deltainfo.dat"}]}}))
        self.assertFalse(r.is_update({"ident": {"package_type": "FullDebug"}}))

    def test_a_game_checks_the_updates_next_to_it(self):
        game = {"ident": {"package_type": "FullDebug"}, "param": {"contentVersion": "01.000.000"}}
        upd = {"update": True, "version": "01.010.000", "origin": "01.000.000", "name": "u.pkg"}
        rows = {x["check"]: x for x in r.findings(dict(game, related=[upd]))}
        self.assertEqual(rows["update.u.pkg"]["level"], "pass")
        rows = {x["check"]: x for x in r.findings(dict(game, related=[dict(upd, origin="01.005.000")]))}
        self.assertEqual(rows["update.u.pkg"]["level"], "warn")
        rows = {x["check"]: x for x in r.findings(dict(game, related=[dict(upd, version="01.000.000")]))}
        self.assertEqual(rows["update.u.pkg"]["level"], "fail")


if __name__ == "__main__":
    unittest.main()
