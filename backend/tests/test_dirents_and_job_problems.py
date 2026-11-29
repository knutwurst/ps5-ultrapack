# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""Directory entries stay inside their block; failed jobs name their error, checks their warnings."""
import struct
import sys
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE.parent.parent))

from mkpfs import pfs  # noqa: E402
import ultra_core  # noqa: E402

BS = 65536


def block_walk(blob: bytes, bs: int) -> list[str]:
    """how a reader that walks a directory block by block sees it (LibProsperoPkg's PfsReader)"""
    names = []
    for start in range(0, len(blob), bs):
        blk = blob[start:start + bs].ljust(bs, b"\0")
        off = 0
        while off + 16 <= bs:
            _ino, _typ, nl, es = struct.unpack_from("<Iiii", blk, off)
            if es == 0:
                break
            if off + es > bs:
                raise ValueError(f"entry at {start + off} runs into the next block")
            names.append(blk[off + 16:off + 16 + nl].decode("ascii"))
            off += es
    return names


class DirectoryBlobTest(unittest.TestCase):
    def entries(self, n):
        return [pfs.Dirent(i + 10, 2, f"asset_texture_variant_{i:05d}.bin") for i in range(n)]

    def test_small_folder_is_unchanged(self):
        ents = self.entries(20)
        self.assertEqual(pfs.directory_blob(ents, BS), b"".join(e.to_bytes() for e in ents))

    def test_no_entry_crosses_a_block(self):
        ents = self.entries(5000)
        blob = pfs.directory_blob(ents, BS)
        self.assertGreater(len(blob), 2 * BS)
        self.assertFalse(pfs.dirents_cross_blocks(blob, BS))
        self.assertEqual(block_walk(blob, BS), [e.name for e in ents])
        parsed, errors = pfs.parse_image_dirents(blob, strict=True)
        self.assertEqual(errors, [])
        self.assertEqual([d.name for d in parsed], [e.name for e in ents])

    def test_old_layout_is_detected(self):
        ents = self.entries(5000)
        old = b"".join(e.to_bytes() for e in ents)
        self.assertTrue(pfs.dirents_cross_blocks(old, BS))
        with self.assertRaises(ValueError):
            block_walk(old, BS)


def gap_layout(ents, bs: int) -> bytes:
    """LibOrbisPkg's PFSBuilder: a block ends with zeros once the next entry might not fit"""
    out = bytearray()
    for e in ents:
        raw = e.to_bytes()
        out += raw
        if len(out) % bs > bs - 280:
            out += b"\x00" * (bs - len(out) % bs)
    return bytes(out)


class ReaderLayoutsTest(unittest.TestCase):
    """the Python reader takes all three layouts a directory can have"""
    ents = [pfs.Dirent(i + 10, 2, f"asset_texture_variant_{i:05d}.bin") for i in range(5000)]
    want = [e.name for e in ents]

    def parse(self, blob):
        parsed, errors = pfs.parse_image_dirents(blob, strict=True, block_size=BS)
        self.assertEqual(errors, [])
        return [d.name for d in parsed]

    def test_new_layout(self):
        self.assertEqual(self.parse(pfs.directory_blob(self.ents, BS)), self.want)

    def test_old_layout(self):
        self.assertEqual(self.parse(b"".join(e.to_bytes() for e in self.ents)), self.want)

    def test_gap_layout(self):
        blob = gap_layout(self.ents, BS)
        self.assertEqual(block_walk(blob, BS), self.want)       # what the libraries see
        self.assertEqual(self.parse(blob), self.want)
        self.assertFalse(pfs.dirents_cross_blocks(blob, BS))
        # without the block size it stops at the first gap: what the reader did before
        self.assertLess(len(pfs.parse_image_dirents(blob)[0]), len(self.want))


class PaddingPropertyTest(unittest.TestCase):
    """random folders, names up to 255 chars, many sizes: every layout reads back complete"""
    def test_random_folders(self):
        import random
        rnd = random.Random(7)
        for case in range(300):
            n = rnd.choice([1, 2, 50, 700, 1800, 2500, 4000, rnd.randint(1, 6000)])
            maxlen = rnd.choice([8, 24, 64, 255])
            ents = [pfs.Dirent(i + 3, rnd.choice([2, 3]), f"{i:05d}" + "x" * rnd.randint(0, maxlen - 5))
                    for i in range(n)]
            want = [e.name for e in ents]
            blob = pfs.directory_blob(ents, BS)
            self.assertFalse(pfs.dirents_cross_blocks(blob, BS), case)
            self.assertEqual(block_walk(blob, BS), want, case)
            for bsz in (BS, 0):                         # block aware and plain stream
                parsed, errors = pfs.parse_image_dirents(blob, strict=True, block_size=bsz)
                self.assertEqual((errors, [d.name for d in parsed]), ([], want), (case, bsz))
            # every block starts with an entry, and no entry is longer than the rest of its block
            off = 0
            while off < len(blob):
                es = struct.unpack_from("<i", blob, off + 12)[0]
                self.assertGreater(es, 0)
                self.assertLessEqual(off % BS + es, BS)
                off += es

    def test_exact_fit_at_the_block_end(self):
        # names chosen so the entries fill a block to the byte: no padding entry, the next one starts the block
        name = "a" * (64 - 17)                         # ent_size 64
        ents = [pfs.Dirent(i + 3, 2, name[:-5] + f"{i:05d}") for i in range(BS // 64 + 3)]
        blob = pfs.directory_blob(ents, BS)
        self.assertEqual(struct.unpack_from("<i", blob, BS - 64 + 12)[0], 64)
        self.assertEqual(struct.unpack_from("<I", blob, BS)[0], ents[BS // 64].inode_number)
        self.assertEqual(block_walk(blob, BS), [e.name for e in ents])


    def test_tail_too_short_for_a_header(self):
        # another packer leaves 8 zero bytes at the block end: the reader goes on in the next block
        head = [pfs.Dirent(i + 3, 2, "b" * 40 + f"{i:07d}") for i in range(1023)]      # 64 bytes each
        head.append(pfs.Dirent(5000, 2, "c" * 32 + "0000007"))                          # 56 bytes
        tail = [pfs.Dirent(6000 + i, 2, f"next_{i:03d}") for i in range(30)]
        first = b"".join(e.to_bytes() for e in head)
        self.assertEqual(len(first), BS - 8)
        blob = first + bytes(8) + b"".join(e.to_bytes() for e in tail)
        want = [e.name for e in head + tail]
        parsed, errors = pfs.parse_image_dirents(blob, strict=True, block_size=BS)
        self.assertEqual((errors, [d.name for d in parsed]), ([], want))
        self.assertFalse(pfs.dirents_cross_blocks(blob, BS))
        self.assertEqual(block_walk(blob, BS), want)


class SingleFileNameTest(unittest.TestCase):
    def test_fallback_name_is_stable(self):
        a = pfs.resolve_single_file_inner_name(source_name="!!!.ffpfs")
        self.assertEqual(a, pfs.resolve_single_file_inner_name(source_name="!!!.ffpfs"))
        self.assertNotEqual(a, pfs.resolve_single_file_inner_name(source_name="???.ffpfs"))
        self.assertTrue(a.endswith(".ffpfs") and len(a) == 15 + 6)


class JobProblemsTest(unittest.TestCase):
    def test_specific_error_beats_the_wrapper(self):
        lines = ["[error] EndOfStreamException: Unable to read beyond the end of the stream.",
                 "[ERROR] fPKG build failed (rc=1)."]
        err, warn = ultra_core.job_problems(lines)
        self.assertEqual(err, "EndOfStreamException: Unable to read beyond the end of the stream.")
        self.assertEqual(warn, "")

    def test_failed_checks_are_the_error(self):
        lines = ["  [ok  ]  header                    content_id=X",
                 "  [FAIL]  license.license.dat       missing (applicationDrmType 'upgradable')",
                 "summary: 37 passed, 0 warned, 1 failed",
                 "[ERROR] [ERROR] The package failed validation (1 check(s)): ..."]
        err, _warn = ultra_core.job_problems(lines)
        self.assertEqual(err, "license.license.dat: missing (applicationDrmType 'upgradable')")

    def test_check_warnings(self):
        lines = ["  [WARN]  param.titleId             title id PPSA01911 differs from PPSA01903 in the content id",
                 "[WARN] Queue finished - 1 of 8 job(s) done, 1 failed."]
        err, warn = ultra_core.job_problems(lines)
        self.assertEqual(err, "")
        self.assertEqual(warn, "param.titleId: title id PPSA01911 differs from PPSA01903 in the content id")

    def test_problem_lines(self):
        self.assertTrue(ultra_core.is_problem_line("[error] x"))
        self.assertTrue(ultra_core.is_problem_line("  [FAIL]  a  b"))
        self.assertFalse(ultra_core.is_problem_line("  [ok  ]  a  b"))


class InPlaceSidecarTest(unittest.TestCase):
    def test_in_place_strips_only_its_own_sidecar(self):
        import tempfile
        with tempfile.TemporaryDirectory() as td:
            game = Path(td) / "Game [PPSA00001]"; game.mkdir()
            out = game / "Game.pkg"; out.write_bytes(b"P")
            (game / "._Game.pkg").write_bytes(b"s")
            (Path(td) / "._Game [PPSA00001]").write_bytes(b"s")     # the folder's, not ours
            self.assertEqual(ultra_core.strip_written_clutter(out, own_only=True), 1)
            self.assertTrue((Path(td) / "._Game [PPSA00001]").exists())
            self.assertFalse((game / "._Game.pkg").exists())


class LibraryVerdictTest(unittest.TestCase):
    def setUp(self):
        sys.path.insert(0, str(HERE.parent))
        import ps5_repair
        self.m = ps5_repair

    def row(self, check, level, msg="x"):
        return {"Check": check, "Level": level, "Message": msg}

    def test_half_read_package_is_never_fine(self):
        info = {"ident": {"content_type": 32}, "results": [self.row("header", "pass")], "error": "listing failed"}
        self.assertEqual(self.m.verdict(info)["state"], "error")

    def test_junk_only_game_is_rebuilt_addon_without_eboot_is_fine(self):
        game = {"ident": {"content_type": 32}, "results": [self.row("inner.junk", "fail", "3 OS junk file(s)")]}
        self.assertEqual(self.m.verdict(game)["state"], "rebuild")
        addon = {"ident": {"content_type": 33}, "results": [self.row("inner.eboot", "pass")]}
        self.assertEqual(self.m.verdict(addon)["state"], "ok")

    def test_update_package_is_never_rebuilt(self):
        upd = {"ident": {"content_type": 32, "package_type": "patch"},
               "results": [self.row("inner.junk", "fail", "3 OS junk file(s)")]}
        v = self.m.verdict(upd)
        self.assertEqual((v["state"], v["update"]), ("problem", True))


class FailedLogTest(unittest.TestCase):
    def test_kept_and_capped(self):
        import tempfile
        from unittest import mock
        with tempfile.TemporaryDirectory() as td:
            raw = Path(td) / "raw.log"; raw.write_text("[error] boom\n")
            with mock.patch.object(ultra_core, "RAW_LOG_FILE", raw), \
                 mock.patch.object(ultra_core, "FAILED_LOGS_DIR", Path(td) / "failed"), \
                 mock.patch.object(ultra_core, "FAILED_LOGS_KEPT", 3):
                paths = [ultra_core.keep_failed_log(f"Game {i}/x") for i in range(5)]
                self.assertTrue(Path(paths[-1]).read_text().startswith("[error] boom"))
                self.assertEqual(len(list((Path(td) / "failed").glob("*.log"))), 3)
                self.assertNotIn("/x", Path(paths[-1]).name)


if __name__ == "__main__":
    unittest.main()


class LogTagTest(unittest.TestCase):
    def test_a_clean_check_summary_is_ok(self):
        self.assertEqual(ultra_core.log_tag("summary: 45 passed, 0 warned, 0 failed"), "OK")

    def test_a_summary_with_warnings_is_warn(self):
        self.assertEqual(ultra_core.log_tag("summary: 43 passed, 2 warned, 0 failed"), "WARN")

    def test_a_summary_with_failures_is_error(self):
        self.assertEqual(ultra_core.log_tag("summary: 44 passed, 0 warned, 1 failed"), "ERROR")

    def test_other_lines_keep_their_tags(self):
        self.assertEqual(ultra_core.log_tag("[ERROR] fPKG extract failed (rc=1)"), "ERROR")
        self.assertEqual(ultra_core.log_tag("[WARN] low space"), "WARN")
        self.assertEqual(ultra_core.log_tag("[OK] fPKG complete"), "OK")
        self.assertEqual(ultra_core.log_tag("MemoryError seen in a name"), "INFO")
        self.assertEqual(ultra_core.log_tag("[INFO] 0 failed, 3 copied"), "INFO")
