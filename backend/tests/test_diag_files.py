# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""The diagnostic report carries the last job's source and output: file lists, key-file checksums."""
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parent.parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE))

import diag_files  # noqa: E402
import fpkg  # noqa: E402

CID, TID = "UP9000-PPSA99099_00-PROSPERO00000000", "PPSA99099"


def _elf(seed: int) -> bytes:
    eh = bytearray(64)
    eh[0:4] = b"\x7fELF"; eh[4] = 2; eh[5] = 1; eh[6] = 1; eh[7] = 9
    import struct
    struct.pack_into("<HHIQQQIHHHHHH", eh, 16, 0xFE10, 0x3E, 1, 0, 64, 0, 0, 64, 56, 1, 64, 0, 0)
    ph = struct.pack("<IIQQQQQQ", 1, 5, 0x4000, 0, 0, 0x2000, 0x2000, 0x4000)
    body = bytes(eh) + ph
    return body + b"\x00" * (0x4000 - len(body)) + bytes([seed]) * 0x2000


def _png_1x1() -> bytes:
    import binascii, struct, zlib
    def chunk(tag: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", binascii.crc32(tag + data) & 0xFFFFFFFF)
    ihdr = struct.pack(">IIBBBBB", 1, 1, 8, 2, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(b"\x00\xff\xff\xff")) + chunk(b"IEND", b"")


class DiagFilesTest(unittest.TestCase):
    def setUp(self):
        self.td = Path(tempfile.mkdtemp(prefix="diag_test_"))
        src = self.td / "src"
        (src / "sce_sys").mkdir(parents=True); (src / "fakelib").mkdir(); (src / "data").mkdir()
        (src / "sce_sys/param.json").write_text(json.dumps({
            "contentId": CID, "titleId": TID, "applicationDrmType": "standard", "contentVersion": "01.000.000",
            "masterVersion": "01.00", "attribute": 0,
            "localizedParameters": {"defaultLanguage": "en-US", "en-US": {"titleName": "Probe"}}}))
        (src / "sce_sys/icon0.png").write_bytes(_png_1x1())
        (src / "eboot.bin").write_bytes(_elf(1))
        (src / "fakelib/libSceAgc.sprx").write_bytes(_elf(2))
        (src / "data/a.bin").write_bytes(b"\xff" * 300000)
        self.src = src

    def tearDown(self):
        shutil.rmtree(self.td, ignore_errors=True)

    def test_folder_source(self):
        zp = self.td / "r.zip"
        with zipfile.ZipFile(zp, "w") as zf:
            notes = diag_files.collect(zf, str(self.src), "")
        with zipfile.ZipFile(zp) as zf:
            names = set(zf.namelist())
            self.assertIn("job/source_files.tsv", names)
            self.assertIn("job/source_param.json", names)
            rows = {l.split("\t")[0]: l.split("\t") for l in zf.read("job/source_key_files.tsv").decode().splitlines() if l}
        self.assertNotIn("data/a.bin", rows)                       # game data: listed, not hashed
        self.assertEqual(rows["eboot.bin"][2], hashlib.sha256((self.src / "eboot.bin").read_bytes()).hexdigest())
        self.assertEqual(rows["eboot.bin"][3], (self.src / "eboot.bin").read_bytes()[:64].hex())
        self.assertIn("fakelib/libSceAgc.sprx", rows)
        self.assertTrue(any(n.startswith("source: folder") for n in notes))
        self.assertTrue(any(n == "output: none" for n in notes))

    @unittest.skipUnless(fpkg.tool_path().exists(), "package tool not built")
    def test_package_output(self):
        out = self.td / "out"; out.mkdir()
        r = subprocess.run([str(fpkg.tool_path()), "build", str(self.src), str(out), "--content-id", CID,
                            "--title-id", TID, "--mode", "kraken", "--kraken-backend", "builtin"],
                           capture_output=True, text=True)
        self.assertEqual(r.returncode, 0, r.stdout[-400:] + r.stderr[-400:])
        pkg = next(out.glob("*.pkg"))
        zp = self.td / "r.zip"
        with zipfile.ZipFile(zp, "w") as zf:
            notes = diag_files.collect(zf, str(self.src), str(pkg))
        with zipfile.ZipFile(zp) as zf:
            names = set(zf.namelist())
            for n in ("job/output_inspect.json", "job/output_files.json", "job/output_param.json",
                      "job/output_key_files.tsv", "job/output_constant_spans.json"):
                self.assertIn(n, names)
            spans = json.loads(zf.read("job/output_constant_spans.json"))
            rows = {l.split("\t")[0]: l.split("\t") for l in zf.read("job/output_key_files.tsv").decode().splitlines() if l}
        self.assertGreater(spans["constant_spans"], 0)               # the 0xFF file
        self.assertIn("eboot.bin", rows)
        self.assertNotEqual(rows["eboot.bin"][1], "missing")
        self.assertTrue(rows["eboot.bin"][3].startswith("5414f5ee"))   # fake-signed in the package
        self.assertTrue(any(n.startswith("output: package") for n in notes))

    def test_gone_paths_are_noted(self):
        zp = self.td / "r.zip"
        with zipfile.ZipFile(zp, "w") as zf:
            notes = diag_files.collect(zf, str(self.td / "nope"), str(self.td / "nope.pkg"))
        self.assertEqual(sum("(gone)" in n for n in notes), 2)


if __name__ == "__main__":
    unittest.main()


class DiagnosticsButtonTest(unittest.TestCase):
    """App.export_diagnostics runs the export off the main thread and shows the result through root.after"""

    def test_button_saves_and_reports(self):
        td = Path(tempfile.mkdtemp(prefix="diag_btn_"))
        old = os.environ.get("PS5_FFPFSC_APP_DIR")
        os.environ["PS5_FFPFSC_APP_DIR"] = str(td / "app")
        try:
            code = (
                "import sys, time, types\n"
                f"sys.path.insert(0, {str(REPO)!r})\n"
                "sys.argv = ['x']\n"
                "import PS5_UltraPack as m\n"
                "shown = []\n"
                "m.ask_confirm = lambda *a, **k: shown.append(a[1]) or False\n"
                "class Root:\n"
                "    def __init__(self): self.calls = []\n"
                "    def after(self, ms, fn): self.calls.append(fn)\n"
                "root = Root()\n"
                "app = types.SimpleNamespace(root=root, _last_cmd_str='', _last_job_paths=('', ''), log=lambda *a: None)\n"
                "m.App.export_diagnostics(app)\n"
                "t = time.time()\n"
                "while not shown and time.time() - t < 60:\n"
                "    if root.calls: root.calls.pop(0)()\n"
                "    time.sleep(0.05)\n"
                "print('SHOWN' if shown else 'NOTHING', shown)\n")
            r = subprocess.run([sys.executable, "-c", code], capture_output=True, text=True, timeout=120)
            self.assertIn("SHOWN", r.stdout, r.stdout[-500:] + r.stderr[-1500:])
        finally:
            if old is None:
                os.environ.pop("PS5_FFPFSC_APP_DIR", None)
            else:
                os.environ["PS5_FFPFSC_APP_DIR"] = old
            shutil.rmtree(td, ignore_errors=True)
