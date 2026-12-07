# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""PYTHONPATH=. .venv/bin/python -m unittest backend.tests.test_free_space_cache"""

from __future__ import annotations

import os
import shutil
import sys
import tempfile
import threading
import time
import unittest
from collections import namedtuple
from pathlib import Path
from unittest import mock

_SCRATCH = Path(tempfile.mkdtemp(prefix="free_space_cache_"))
os.environ.setdefault("PS5_FFPFSC_APP_DIR", str(_SCRATCH / "app_dir"))   # before ultra_core loads
sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import ultra_core  # noqa: E402

_Usage = namedtuple("_Usage", "total used free")


def tearDownModule():
    shutil.rmtree(_SCRATCH, ignore_errors=True)


class QuickFreeSpace(unittest.TestCase):
    # a busy exFAT drive took 47 s for one free-space query; the window must not wait for it
    def setUp(self):
        with ultra_core._free_lock:
            ultra_core._free_cache.clear()
            ultra_core._free_busy.clear()
        self.gate = threading.Event()

    def slow_usage(self, path):
        self.gate.wait(5)
        return _Usage(100, 40, 60)

    def test_quick_mode_never_waits_and_fills_in_later(self):
        with mock.patch.object(ultra_core.shutil, "disk_usage", self.slow_usage):
            t = time.monotonic()
            with ultra_core.quick_free_space():
                with self.assertRaises(ultra_core.FreeSpacePending):
                    ultra_core.get_free_space(_SCRATCH)
            self.assertLess(time.monotonic() - t, 0.5)
            self.gate.set()
            for _ in range(100):
                if not ultra_core._free_busy:
                    break
                time.sleep(0.02)
            with ultra_core.quick_free_space():
                self.assertEqual(ultra_core.get_free_space(_SCRATCH), 60)

    def test_one_measurement_at_a_time_per_drive(self):
        calls = []

        def usage(path):
            calls.append(path)
            self.gate.wait(5)
            return _Usage(100, 40, 60)
        with mock.patch.object(ultra_core.shutil, "disk_usage", usage):
            with ultra_core.quick_free_space():
                for _ in range(5):
                    with self.assertRaises(ultra_core.FreeSpacePending):
                        ultra_core.get_free_space(_SCRATCH)
            self.gate.set()
            time.sleep(0.1)
        self.assertEqual(len(calls), 1)

    def test_outside_quick_mode_it_measures(self):
        self.gate.set()
        with mock.patch.object(ultra_core.shutil, "disk_usage", self.slow_usage):
            self.assertEqual(ultra_core.get_free_space(_SCRATCH), 60)


class QuickStat(unittest.TestCase):
    # 2026-12-07: one stat on a busy exFAT drive took over 20 s and the window hung with it
    def setUp(self):
        with ultra_core._free_lock:
            ultra_core._stat_cache.clear()
            ultra_core._stat_busy.clear()
        self.gate = threading.Event()
        self.slow = str(_SCRATCH / "busy")
        Path(self.slow).mkdir(exist_ok=True)
        (Path(self.slow) / "Game.pkg").write_bytes(b"x")
        self.real_stat = os.stat

    def stat(self, p, *a, **k):
        if os.fspath(p).startswith(self.slow):
            self.gate.wait(5)
        return self.real_stat(p, *a, **k)

    def tearDown(self):
        self.gate.set()

    def test_quick_mode_never_waits_and_fills_in_later(self):
        with mock.patch.object(ultra_core.os, "stat", self.stat):
            t = time.monotonic()
            with ultra_core.quick_free_space():
                with self.assertRaises(ultra_core.FreeSpacePending):
                    ultra_core.quick_is_dir(self.slow)
            self.assertLess(time.monotonic() - t, 0.5)
            self.gate.set()
            for _ in range(100):
                if not ultra_core._stat_busy:
                    break
                time.sleep(0.02)
            with ultra_core.quick_free_space():
                self.assertTrue(ultra_core.quick_is_dir(self.slow))
                self.assertFalse(ultra_core.quick_exists(Path(self.slow) / "missing"))

    def test_display_helpers_answer_from_the_name(self):
        item = type("I", (), {"path": Path(self.slow) / "Game.pkg", "archive_path": None})()
        with mock.patch.object(ultra_core.os, "stat", self.stat):
            t = time.monotonic()
            with ultra_core.quick_free_space():
                self.assertEqual(ultra_core.source_label(item), ".pkg")
                with self.assertRaises(ultra_core.FreeSpacePending):
                    ultra_core.same_drive(Path(self.slow) / "a", Path(self.slow) / "b")
            self.assertLess(time.monotonic() - t, 1.0)

    def test_outside_quick_mode_it_looks(self):
        self.gate.set()
        with mock.patch.object(ultra_core.os, "stat", self.stat):
            self.assertTrue(ultra_core.quick_is_dir(self.slow))
            self.assertTrue(ultra_core.quick_is_file(Path(self.slow) / "Game.pkg"))
            self.assertIsNone(ultra_core.quick_stat(Path(self.slow) / "missing"))


class UiWatchdogTest(unittest.TestCase):
    def test_a_late_beat_writes_where_the_thread_hangs(self):
        log = _SCRATCH / "ui_stalls.log"
        dog = ultra_core.UiWatchdog(path=log, threshold=0.3)
        dog.tick()                                # the window is up
        wrote = []

        def look():
            time.sleep(0.5)
            wrote.append(dog.check())
        th = threading.Thread(target=look)
        th.start()

        def hangs_in_a_drive_call():
            th.join()
        hangs_in_a_drive_call()
        dog.tick()
        text = log.read_text(encoding="utf-8")
        self.assertEqual(wrote, [True])
        self.assertIn("hangs_in_a_drive_call", text)
        self.assertIn("answered again after", text)
        self.assertFalse(dog.check())             # the beat came, nothing more to write

    def test_a_start_that_hangs_is_written_down_after_the_grace(self):
        log = _SCRATCH / "ui_stalls_start.log"
        dog = ultra_core.UiWatchdog(path=log, threshold=0.05, first=0.3)
        time.sleep(0.1)
        self.assertFalse(dog.check())             # a normal start takes a moment
        time.sleep(0.3)
        self.assertTrue(dog.check())
        self.assertIn("was still not open while starting", log.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
