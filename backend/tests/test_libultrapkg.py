# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
"""LibUltraPkg's own regression tests (backend/native/src/LibUltraPkg.Tests), run through the .NET SDK"""
from __future__ import annotations

import os
import shutil
import subprocess
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "backend" / "native" / "src" / "LibUltraPkg.Tests"


def dotnet() -> str | None:
    for cand in (os.environ.get("DOTNET"), shutil.which("dotnet"),
                 str(Path.home() / ".dotnet" / ("dotnet.exe" if os.name == "nt" else "dotnet"))):
        if cand and Path(cand).is_file():
            return cand
    return None


class LibUltraPkg(unittest.TestCase):
    def test_library_regressions(self):
        exe = dotnet()
        self.assertIsNotNone(exe, "the .NET SDK is needed (set DOTNET or put dotnet on PATH)")
        env = dict(os.environ, DOTNET_CLI_UI_LANGUAGE="en", DOTNET_NOLOGO="1")
        env.setdefault("DOTNET_ROOT", str(Path(exe).parent))
        p = subprocess.run([exe, "run", "-c", "Release", "--project", str(PROJECT)],
                           capture_output=True, text=True, env=env, timeout=900)
        out = p.stdout + p.stderr
        print(out[-4000:])
        self.assertEqual(p.returncode, 0, out[-2000:])
        self.assertIn("all passed", p.stdout)


if __name__ == "__main__":
    unittest.main()
