# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""The history keeps the last 10000 jobs, and each entry says what the job was built from."""
import json
import shutil
import sys
import tempfile
import types
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO))
import ultra_core as m  # noqa: E402


class HistoryKeepTest(unittest.TestCase):
    def setUp(self):
        self.td = Path(tempfile.mkdtemp(prefix="hist_keep_"))
        self._saved = (m.APP_DIR, m.HISTORY_FILE)
        m.APP_DIR = self.td
        m.HISTORY_FILE = self.td / "history.json"

    def tearDown(self):
        m.APP_DIR, m.HISTORY_FILE = self._saved
        shutil.rmtree(self.td, ignore_errors=True)

    def test_keeps_the_last_10000(self):
        self.assertTrue(m.save_history([{"name": f"g{i}"} for i in range(10500)]))
        got = json.loads(m.HISTORY_FILE.read_text())
        self.assertEqual(len(got), 10000)
        self.assertEqual(got[0]["name"], "g500")
        self.assertEqual(got[-1]["name"], "g10499")

    def test_entry_names_its_source(self):
        e = m.history_entry(types.SimpleNamespace(name="Game", title_id="PPSA00000", size=100,
                                                  path=Path("/src/Game.pkg"), operation="chain", chain_to="pkg"),
                            "/out/Game.pkg", 90, 12.5, app_version="9.9.9")
        self.assertEqual(e["source"], str(Path("/src/Game.pkg")))      # the platform's own separators
        self.assertEqual((e["operation"], e["chain_to"]), ("chain", "pkg"))
        self.assertEqual(e["app_version"], "9.9.9")
        self.assertEqual((e["original"], e["final"], e["saved"]), (100, 90, 10))


if __name__ == "__main__":
    unittest.main()


class AddHistoryEntryPointTest(unittest.TestCase):
    """App.add_history, as the done handler calls it, writes the new fields"""

    def test_app_add_history(self):
        import os, subprocess
        td = Path(tempfile.mkdtemp(prefix="hist_app_"))
        try:
            code = (
                "import sys, types, json\n"
                f"sys.path.insert(0, {str(REPO)!r})\n"
                "sys.argv = ['x']\n"
                "import PS5_UltraPack as m\n"
                "var = lambda: types.SimpleNamespace(set=lambda v: None)\n"
                "app = types.SimpleNamespace(saved_var=var(), ratio_var=var(), rating_var=var(),\n"
                "                            refresh_history=lambda: None, refresh_statistics=lambda: None)\n"
                "item = types.SimpleNamespace(name='G', title_id='PPSA00000', size=100, path='/s/G.pkg', operation='chain', chain_to='pkg')\n"
                "m.App.add_history(app, item, '/o/G.pkg', 90, 1.0)\n"
                "e = json.loads(m.HISTORY_FILE.read_text())[-1]\n"
                "print(e['source'], e['chain_to'], e['app_version'] == m.APP_VERSION)\n")
            r = subprocess.run([sys.executable, "-c", code], capture_output=True, text=True, timeout=120,
                               env=dict(os.environ, PS5_FFPFSC_APP_DIR=str(td)))
            self.assertIn("/s/G.pkg pkg True", r.stdout, r.stdout[-300:] + r.stderr[-1500:])
        finally:
            shutil.rmtree(td, ignore_errors=True)
