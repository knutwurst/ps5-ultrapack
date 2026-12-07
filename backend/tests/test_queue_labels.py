# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""PYTHONPATH=. /tmp/ps5venv/bin/python -m unittest backend.tests.test_queue_labels"""

from __future__ import annotations

import os
import shutil
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace

_SCRATCH = Path(tempfile.mkdtemp(prefix="queue_labels_"))
os.environ.setdefault("PS5_FFPFSC_APP_DIR", str(_SCRATCH / "app_dir"))   # before ultra_core loads
sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import ultra_core  # noqa: E402


def item(**kw):
    base = dict(path="", archive_path=None, origin_archive=None, source_kind="inplace",
                title_id="", archive_title_id="")
    base.update(kw)
    return SimpleNamespace(**base)


class SourceLabel(unittest.TestCase):
    def test_a_folder_that_was_moved_away_is_still_a_folder(self):
        gone = _SCRATCH / "gone" / "Example Title 1.000 ppsa00001"
        self.assertEqual(ultra_core.source_label(item(path=str(gone))), "Folder")
        self.assertEqual(ultra_core.source_label(item(path=str(_SCRATCH / "gone" / "PPSA00001-app0"))), "Folder")

    def test_a_folder_on_disk(self):
        d = _SCRATCH / "Example Title v1.100 ppsa00002"
        d.mkdir(parents=True)
        self.assertEqual(ultra_core.source_label(item(path=str(d))), "Folder")

    def test_an_archive_reads_as_its_kind_also_once_it_is_unpacked(self):
        self.assertEqual(ultra_core.source_label(item(path=str(_SCRATCH / "x" / "PPSA00003-app0"),
                                                      origin_archive="/dl/release.part1.rar")), ".rar")
        self.assertEqual(ultra_core.source_label(item(path="/dl/release.rar", archive_path="/dl/release.rar",
                                                      source_kind="archive")), ".rar")
        for name, label in (("set.part01.rar", ".rar"), ("set.r00", ".rar"), ("set.RAR", ".rar"),
                            ("set.7z", ".7z"), ("set.7z.001", ".7z"), ("set.zip", ".zip"), ("set.z01", ".zip"),
                            ("set.zip.001", ".zip")):
            self.assertEqual(ultra_core.source_label(item(archive_path=f"/dl/{name}", source_kind="archive")), label, name)
        self.assertEqual(ultra_core.source_label(item(source_kind="archive")), "Archive")   # nothing to go by

    def test_containers_keep_their_type_on_disk_or_not(self):
        for suf in (".ffpfsc", ".ffpfs", ".pkg", ".exfat", ".ffpkg"):
            self.assertEqual(ultra_core.source_label(item(path=str(_SCRATCH / f"gone/Example [PPSA00004]{suf}"))), suf)
        f = _SCRATCH / "Example [PPSA00005] [v01.000].ffpfsc"
        f.write_bytes(b"x")
        self.assertEqual(ultra_core.source_label(item(path=str(f))), ".ffpfsc")

    def test_never_file_or_a_piece_of_the_folder_name(self):
        for p in ("", str(_SCRATCH / "gone" / "Example.of.the.End.1.000 ppsa00006")):
            label = ultra_core.source_label(item(path=p))
            self.assertEqual(label, "Folder", p)


class ShownTitleId(unittest.TestCase):
    def test_placeholders_are_never_shown(self):
        for glyph in ("📦", "💾", "📤", "Unknown", ""):
            self.assertEqual(ultra_core.shown_title_id(item(title_id=glyph)), "")

    def test_the_archive_id_wins_once_known(self):
        self.assertEqual(ultra_core.shown_title_id(item(title_id="📦", archive_title_id="PPSA00007")), "PPSA00007")
        self.assertEqual(ultra_core.shown_title_id(item(title_id="PPSA00008")), "PPSA00008")


def tearDownModule():
    shutil.rmtree(_SCRATCH, ignore_errors=True)


class ChainSteps(unittest.TestCase):
    # 2026-12-07: a .rar holding a .pkg read ".pkg -> .pkg" and looked like a package being rebuilt
    def steps(self, **kw):
        return ultra_core.chain_steps(item(**kw))

    def test_an_archive_shows_itself_what_it_holds_and_a_copy(self):
        rar = str(_SCRATCH / "Example [PKG]" / "example.part1.rar")
        self.assertEqual(self.steps(archive_path=rar, source_kind="archive", archive_content="pkg", chain_to="pkg"),
                         [".rar", ".pkg", "Copy"])
        unpacked = str(_SCRATCH / "unpacked" / "example.pkg")
        self.assertEqual(self.steps(path=unpacked, origin_archive=rar, archive_content="pkg", chain_to="pkg"),
                         [".rar", ".pkg", "Copy"])
        self.assertEqual(self.steps(archive_path=rar, source_kind="archive", chain_to="pkg"), [".rar", "Unpack", ".pkg"])
        self.assertEqual(ultra_core.chain_summary(item(archive_path=rar, source_kind="archive", archive_content="pkg",
                                                       chain_to="pkg")), "Unpack, then copy the .pkg")

    def test_a_folder_in_between_where_the_backend_unpacks(self):
        rar = str(_SCRATCH / "example.rar")
        self.assertEqual(self.steps(archive_path=rar, source_kind="archive", archive_content="folder", chain_to="ffpfsc",
                                    backport_target="7.61"), [".rar", "Folder", "Backport 7.61", ".ffpfsc"])
        self.assertEqual(self.steps(path=str(_SCRATCH / "g.exfat"), chain_to="pkg"), [".exfat", "Folder", ".pkg"])
        self.assertEqual(self.steps(path=str(_SCRATCH / "g.pkg"), chain_to="ffpfsc"), [".pkg", "Folder", ".ffpfsc"])
        self.assertEqual(self.steps(path=str(_SCRATCH / "g.ffpfsc"), chain_to="pkg", backport_target="7.61"),
                         [".ffpfsc", "Folder", "Backport 7.61", ".pkg"])

    def test_straight_builds_have_no_folder_step(self):
        self.assertEqual(self.steps(path=str(_SCRATCH / "g.ffpfsc"), chain_to="pkg"), [".ffpfsc", ".pkg"])
        self.assertEqual(self.steps(path=str(_SCRATCH / "g.exfat"), chain_to="ffpfsc"), [".exfat", ".ffpfsc"])
        self.assertEqual(self.steps(path=str(_SCRATCH / "g.pkg"), chain_to="folder"), [".pkg", "Folder"])

    def test_a_package_is_copied_unless_rebuild_is_ticked(self):
        pkg = str(_SCRATCH / "g.pkg")
        self.assertEqual(self.steps(path=pkg, chain_to="pkg"), [".pkg", "Copy"])
        self.assertEqual(self.steps(path=pkg, chain_to="pkg", chain_rebuild=True), [".pkg", "Rebuild", ".pkg"])
        self.assertEqual(ultra_core.chain_summary(item(path=pkg, chain_to="pkg", chain_rebuild=True)),
                         "Rebuild the package")


if __name__ == "__main__":
    unittest.main()
