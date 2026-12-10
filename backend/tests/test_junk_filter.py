# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""PYTHONPATH=. /tmp/ps5venv/bin/python -m unittest backend.tests.test_junk_filter"""

from __future__ import annotations

import os
import shutil
import sys
import tempfile
import time
import unittest
import zipfile
from pathlib import Path

_SCRATCH = Path(tempfile.mkdtemp(prefix="junk_filter_"))
os.environ.setdefault("PS5_FFPFSC_APP_DIR", str(_SCRATCH / "app_dir"))   # before ultra_core loads
ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "backend"))
sys.path.insert(0, str(ROOT))
import after_job  # noqa: E402
import cli  # noqa: E402
import ultra_core  # noqa: E402
from mkpfs import utils as mk_utils  # noqa: E402

REAL = ["Game/eboot.bin", "Game/sce_sys/param.json", "Game/data/level.bin"]
JUNK = ["__MACOSX/Game/._eboot.bin", "Game/.DS_Store", "Game/._eboot.bin",
        "Game/sce_sys/.DS_Store", "Game/Thumbs.db", "Game/.Spotlight-V100/store.db"]
CLEAN_TREE = ["Game", "Game/data", "Game/data/level.bin", "Game/eboot.bin",
              "Game/sce_sys", "Game/sce_sys/param.json"]


def make_zip(path: Path) -> Path:
    with zipfile.ZipFile(path, "w") as zf:
        for m in REAL + JUNK:
            zf.writestr(m, b"x" * 8)
    return path


def plant(root: Path) -> None:
    for m in REAL + JUNK:
        p = root / m
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(b"x" * 8)


def tree(root: Path) -> list[str]:
    return sorted(p.relative_to(root).as_posix() for p in Path(root).rglob("*"))


class OneList(unittest.TestCase):
    def test_every_module_names_the_same_clutter(self):
        self.assertEqual(set(cli._JUNK_NAMES), set(mk_utils.IGNORED_NAMES))
        self.assertEqual(set(cli._JUNK_NAMES), {n.lower() for n in ultra_core.FS_JUNK_NAMES})
        self.assertEqual(set(cli._JUNK_NAMES), set(after_job._JUNK_NAMES))
        for src in ("ffpfsc-pkg-tool/FsJunk.cs", "LibProsperoPkg/Util/SourceHooks.cs"):  # the tool, and the library's own walk
            cs = (ROOT / "backend/native/src" / src).read_text(encoding="utf-8")
            for n in cli._JUNK_NAMES:
                self.assertIn('"' + n.replace("\r", "\\r") + '"', cs, f"{src}: {n}")
        globbed = {g.lower() for g in cli._JUNK_GLOBS} | {g.lower() for g in ultra_core._COPYTREE_JUNK_GLOBS}
        self.assertTrue(set(cli._JUNK_NAMES) <= globbed, set(cli._JUNK_NAMES) - globbed)

    def test_the_rule(self):
        for n in ("._x", "._Game.rar", ".DS_Store", ".ds_store", "__MACOSX", "Thumbs.db", "$RECYCLE.BIN"):
            self.assertTrue(cli._is_junk_name(n), n)
            self.assertTrue(ultra_core.is_fs_junk_name(n), n)
            self.assertTrue(after_job._is_junk(n), n)
            self.assertTrue(mk_utils.is_ignored_name(n), n)
        for n in ("eboot.bin", "_DUPLEX_", ".nomedia", "sce_sys", "Icon.png", "_ffpfsc_temp"):
            self.assertFalse(cli._is_junk_name(n), n)
            self.assertFalse(ultra_core.is_fs_junk_name(n), n)
            self.assertFalse(after_job._is_junk(n), n)
            self.assertFalse(mk_utils.is_ignored_name(n), n)


class Extraction(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="case_", dir=_SCRATCH))
        self.zip = make_zip(self.tmp / "release.zip")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_backend_zip_extraction_writes_no_clutter(self):
        dest = self.tmp / "out"
        cli._extract_archive_into(self.zip, dest)
        self.assertEqual(tree(dest), CLEAN_TREE)

    def test_app_zip_extraction_writes_no_clutter_and_finds_the_root(self):
        root = ultra_core.ArchiveExtractor.extract(self.zip, self.tmp / "ex", log_fn=lambda *a: None)
        self.assertEqual(root.name, "Game")
        self.assertEqual(tree(root.parent), CLEAN_TREE)

    def test_a_whole_extraction_is_swept(self):
        d = self.tmp / "ex2"
        plant(d)
        self.assertEqual(ultra_core.strip_fs_junk(d), 7)
        self.assertEqual(tree(d), CLEAN_TREE)
        d2 = self.tmp / "ex3"
        plant(d2)
        self.assertEqual(cli._strip_junk_files(d2), 7)
        self.assertEqual(tree(d2), CLEAN_TREE)

    def test_7z_extraction_ends_clean(self):
        try:
            import py7zr
        except ImportError:
            self.skipTest("py7zr is not installed")
        arc = self.tmp / "release.7z"
        with py7zr.SevenZipFile(arc, "w") as sz:
            for m in REAL + JUNK:
                sz.writestr(b"x" * 8, m)
        root = ultra_core.ArchiveExtractor.extract(arc, self.tmp / "ex7", log_fn=lambda *a: None)
        self.assertEqual(root.name, "Game")
        self.assertEqual(tree(root.parent), CLEAN_TREE)

    def test_unwrapping_a_nested_image_moves_no_clutter_up(self):
        # exFAT: macOS adds ._ files and may take them back a moment later. lovely
        out = self.tmp / "unpacked"
        out.mkdir()
        (out / "inner.ffpfs").write_bytes(b"")

        def fake_unpack(img, sub, _cmd, _cwd, overwrite=False):
            (Path(sub) / "Game").mkdir()
            (Path(sub) / "Game" / "eboot.bin").write_bytes(b"e")
            (Path(sub) / "ps5.kpf").write_bytes(b"k")
            (Path(sub) / "._ps5.kpf").write_bytes(b"\x00\x05\x16\x07")
            (Path(sub) / ".DS_Store").write_bytes(b"d")

        real = cli.unpack_pfs_image
        cli.unpack_pfs_image = fake_unpack
        try:
            cli._fully_unwrap(out, [], None)
        finally:
            cli.unpack_pfs_image = real
        self.assertEqual(tree(out), ["Game", "Game/eboot.bin", "ps5.kpf"])

    def test_the_patch_overlay_carries_none_of_it(self):
        game = self.tmp / "game"
        (game / "sce_sys").mkdir(parents=True)
        (game / "sce_sys" / "param.json").write_text('{"titleId": "PPSA00001"}')
        (game / "eboot.bin").write_bytes(b"old")
        patch = self.tmp / "patch"
        plant(patch)
        (patch / "Game" / "sce_sys" / "param.json").write_text('{"titleId": "PPSA00001"}')
        cli.overlay_patch(game, patch / "Game")
        self.assertFalse(any(ultra_core.is_fs_junk_name(p.name) for p in game.rglob("*")))
        self.assertEqual((game / "eboot.bin").read_bytes(), b"x" * 8)


def tearDownModule():
    shutil.rmtree(_SCRATCH, ignore_errors=True)


class WrittenClutter(unittest.TestCase):
    def test_file_output(self):
        import tempfile
        root = Path(tempfile.mkdtemp()); title = root / "Title [PPSA00001]"; title.mkdir()
        out = title / "Title.ffpfsc"; out.write_bytes(b"x")
        (title / "._Title.ffpfsc").write_bytes(b"\0\x05\x16\x07")
        (root / "._Title [PPSA00001]").write_bytes(b"\0\x05\x16\x07")
        (title / "._other.ffpfsc").write_bytes(b"x")          # not this job's: stays
        (root / "._Unrelated").write_bytes(b"x")              # beside another folder: stays
        self.assertEqual(ultra_core.strip_written_clutter(out), 2)
        self.assertEqual(sorted(p.name for p in root.rglob("._*")), ["._Unrelated", "._other.ffpfsc"])

    def test_folder_output(self):
        import tempfile
        root = Path(tempfile.mkdtemp()); out = root / "Game [extracted]"; (out / "sce_sys").mkdir(parents=True)
        (out / "sce_sys" / "._param.json").write_bytes(b"x"); (out / ".DS_Store").write_bytes(b"x")
        (root / "._Game [extracted]").write_bytes(b"x")
        self.assertEqual(ultra_core.strip_written_clutter(out), 3)
        self.assertFalse(list(root.rglob("._*")) or list(root.rglob(".DS_Store")))

    def test_nothing_to_do(self):
        self.assertEqual(ultra_core.strip_written_clutter(""), 0)
        self.assertEqual(ultra_core.strip_written_clutter("/nonexistent/x.ffpfsc"), 0)


class EmptyScratch(unittest.TestCase):
    def setUp(self):
        import ultra_core
        self.uc = ultra_core
        self.base = Path(tempfile.mkdtemp(prefix="scratch_prune_"))

    def tearDown(self):
        shutil.rmtree(self.base, ignore_errors=True)

    def test_empty_work_folders_go_and_real_files_stay(self):
        b = self.base
        (b / "_ffpfsc_temp" / "_extracted").mkdir(parents=True)
        (b / "_ffpfsc_temp" / ".DS_Store").write_bytes(b"x")
        (b / "._" "_ffpfsc_temp").write_bytes(b"\0\5\26\7")            # the exFAT sidecar beside it
        (b / "_ffpfsc_extract" / "kept-job" / "sce_sys").mkdir(parents=True)
        (b / "_ffpfsc_extract" / "kept-job" / "eboot.bin").write_bytes(b"E")
        (b / "_ffpfsc_extract" / "empty-job").mkdir(parents=True)
        (b / "_ffpfsc_inner").mkdir()
        (b / "_mine").mkdir()                                            # not ours
        (b / "Library" / "_extracted").mkdir(parents=True)               # deeper: not where we work
        gone = self.uc.prune_empty_scratch([b, b / "missing"])
        left = sorted(p.relative_to(b).as_posix() for p in b.rglob("*"))
        self.assertEqual(left, ["Library", "Library/_extracted", "_ffpfsc_extract", "_ffpfsc_extract/kept-job",
                                "_ffpfsc_extract/kept-job/eboot.bin", "_ffpfsc_extract/kept-job/sce_sys", "_mine"])
        self.assertIn(b / "_ffpfsc_temp", gone)

    def test_a_fresh_folder_and_a_running_job_are_left_alone(self):
        b = self.base
        (b / "_ffpfsc_temp").mkdir()
        self.assertEqual(self.uc.prune_empty_scratch([b], min_age=60), [])      # made just now
        self.assertEqual(self.uc.prune_empty_scratch([b], stop=lambda: True), [])   # a job runs
        (b / "_ffpfsc_temp" / "_extracted").mkdir()
        old = os.path.getmtime(b) - 120
        for d in (b / "_ffpfsc_temp" / "_extracted", b / "_ffpfsc_temp"):
            os.utime(d, (old, old))
        gone = self.uc.prune_empty_scratch([b], min_age=60)            # a nested pair, both settled
        self.assertEqual(gone, [b / "_ffpfsc_temp" / "_extracted", b / "_ffpfsc_temp"])

    def test_our_spotlight_marker_does_not_keep_a_folder(self):
        b = self.base
        for d in (b / "_ultrapack_temp" / "_extracted", b / "_ultrapack_extract", b / "_ultrapack_inner"):
            d.mkdir(parents=True)
            (d / ".metadata_never_index").touch()
        (b / "_ultrapack_extract" / "kept" / "eboot.bin").parent.mkdir()
        (b / "_ultrapack_extract" / "kept" / "eboot.bin").write_bytes(b"E")
        gone = self.uc.prune_empty_scratch([b])
        self.assertEqual(sorted(p.relative_to(b).as_posix() for p in b.rglob("*")),
                         ["_ultrapack_extract", "_ultrapack_extract/.metadata_never_index",
                          "_ultrapack_extract/kept", "_ultrapack_extract/kept/eboot.bin"])
        self.assertIn(b / "_ultrapack_temp", gone)
        self.assertIn(b / "_ultrapack_inner", gone)

    def test_a_temp_folder_named_like_ours_and_its_old_twin_go(self):
        b = self.base
        for name in ("_ultrapack_temp", "_ffpfsc_temp"):
            (b / name).mkdir()
            (b / name / ".metadata_never_index").touch()
        gone = self.uc.prune_empty_scratch([b / "_ultrapack_temp"])
        self.assertEqual(sorted(g.name for g in gone), ["_ffpfsc_temp", "_ultrapack_temp"])
        self.assertEqual(list(b.iterdir()), [])

    def test_no_minimum_age_ignores_a_clock_behind_the_file_times(self):
        # Windows can stamp a fresh folder a little after time.time()
        d = self.base / "_ultrapack_extract"; d.mkdir()
        future = time.time() + 5
        os.utime(d, (future, future))
        gone = self.uc.prune_empty_scratch([self.base])
        self.assertEqual([g.name for g in gone], ["_ultrapack_extract"])


class DropEmptyScratch(unittest.TestCase):
    def setUp(self):
        import ultra_core
        self.uc = ultra_core
        self.base = Path(tempfile.mkdtemp(prefix="scratch_drop_"))

    def tearDown(self):
        shutil.rmtree(self.base, ignore_errors=True)

    def test_markers_only_goes_with_its_sidecar(self):
        d = self.base / "_ultrapack_extract"; d.mkdir()
        (d / ".metadata_never_index").touch()
        (d / "._.metadata_never_index").write_bytes(b"\0\5\26\7")
        (self.base / "._" "_ultrapack_extract").write_bytes(b"\0\5\26\7")
        self.assertTrue(self.uc.drop_empty_scratch(d))
        self.assertEqual(list(self.base.iterdir()), [])

    def test_a_subfolder_or_a_real_file_keeps_it(self):
        for name, make in (("_ultrapack_temp", lambda d: (d / "next-job").mkdir()),
                           ("_ffpfsc_extract", lambda d: (d / "eboot.bin").write_bytes(b"E"))):
            d = self.base / name; d.mkdir(); (d / ".metadata_never_index").touch(); make(d)
            self.assertFalse(self.uc.drop_empty_scratch(d))
            self.assertTrue((d / ".metadata_never_index").exists())

    def test_a_folder_that_is_not_ours_stays(self):
        d = self.base / "Games"; d.mkdir(); (d / ".metadata_never_index").touch()
        self.assertFalse(self.uc.drop_empty_scratch(d))
        self.assertTrue(d.is_dir())

    def test_temp_roots_know_the_old_name(self):
        b = self.base
        self.assertEqual(self.uc.temp_scratch_roots(b), [b / "_ultrapack_temp", b / "_ffpfsc_temp"])
        self.assertEqual(self.uc.temp_scratch_roots(b / "_ffpfsc_temp"), [b / "_ffpfsc_temp", b / "_ultrapack_temp"])
        self.assertEqual(self.uc.scratch_temp_of(b), b / "_ultrapack_temp")
        self.assertEqual(self.uc.scratch_temp_of(b / "_ffpfsc_temp"), b / "_ffpfsc_temp")

    def test_an_old_temp_setting_gets_the_new_name(self):
        self.assertEqual(self.uc.renamed_temp_folder("/V/x/_ffpfsc_temp"), str(Path("/V/x/_ultrapack_temp")))
        for keep in ("", "/V/x", "/V/x/_ultrapack_temp", "/V/_ffpfsc_temp/sub"):
            self.assertEqual(self.uc.renamed_temp_folder(keep), keep)

class RemovableParts(unittest.TestCase):
    def setUp(self):
        import ultra_core
        self.uc = ultra_core
        self.root = Path(tempfile.mkdtemp()).resolve()
        for rel in ("_extracted/a__1/Set/A-app0/eboot.bin", "_extracted/a__1/Set/B-app0/eboot.bin",
                    "_extracted/b__2/G/eboot.bin", "_extracted/c__3/G/eboot.bin"):
            (self.root / rel).parent.mkdir(parents=True, exist_ok=True)
            (self.root / rel).write_bytes(b"x")

    def tearDown(self):
        shutil.rmtree(self.root, ignore_errors=True)

    def names(self, keep):
        ex = self.root / "_extracted"
        return sorted(p.relative_to(ex).as_posix() for p in self.uc.removable_parts(ex, keep))

    def test_nothing_in_use_takes_the_whole_folder(self):
        self.assertEqual(self.uc.removable_parts(self.root / "_extracted", set()), [self.root / "_extracted"])

    def test_a_folder_in_use_and_what_holds_it_stay(self):
        ex = self.root / "_extracted"
        self.assertEqual(self.names({ex / "a__1"}), ["b__2", "c__3"])
        self.assertEqual(self.names({ex / "a__1" / "Set" / "B-app0"}), ["a__1/Set/A-app0", "b__2", "c__3"])
        self.assertEqual(self.uc.removable_parts(ex, {ex}), [])


if __name__ == "__main__":
    unittest.main()
