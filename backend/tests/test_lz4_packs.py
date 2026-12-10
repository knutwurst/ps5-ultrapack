# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
import filecmp
import hashlib
import io
import contextlib
import os
import random
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest.mock
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
BACKEND = HERE.parent
sys.path.insert(0, str(BACKEND))
sys.path.insert(0, str(HERE))

import ampr_index  # noqa: E402
import lz4_format  # noqa: E402
import lz4_packs  # noqa: E402
from test_backport import _elf_with_imports  # noqa: E402

CLI = BACKEND / "cli.py"
HAVE_RUNTIME = (BACKEND / "native" / "ampr-ng" / "libSceAmpr.sprx").is_file()


def _game(root: Path, ampr: bool = True) -> Path:
    random.seed(7)
    words = [b"alpha", b"beta", b"gamma", b"vertex", b"texture", b"mesh", b"[level]"]
    lib = "libSceAmpr" if ampr else "libSceAgc"
    (root / "sce_sys").mkdir(parents=True)
    (root / "sce_sys" / "param.json").write_text('{"titleId": "PPSA99099"}')
    (root / "eboot.bin").write_bytes(_elf_with_imports([("mc36MRb8k1w", 0, lib, 0, lib)]))
    (root / "data" / "levels").mkdir(parents=True)
    for i in range(3):
        (root / "data" / "levels" / f"l{i}.bin").write_bytes(b" ".join(random.choice(words) for _ in range(60000)))
    (root / "data" / "[odd] name.bin").write_bytes(b"x " * 40000)
    (root / "data" / "config.json").write_text('{"a": 1}')
    (root / "movies").mkdir()
    (root / "movies" / "intro.bik").write_bytes(os.urandom(50000))
    (root / "movies" / "intro_de.srt").write_text("1\n00:00:01,000 --> 00:00:02,000\nHallo\n" * 200)
    (root / "root.dat").write_bytes(b"r" * 50000)
    return root


def _files(root: Path) -> set[str]:
    return {p.relative_to(root).as_posix() for p in root.rglob("*") if p.is_file()}


@unittest.skipUnless(HAVE_RUNTIME, "run ./FETCH_AMPR_EMU.sh for the ampr-emu-ng runtime")
class PackGame(unittest.TestCase):
    def setUp(self):
        self.d = Path(tempfile.mkdtemp(prefix="lz4-test-"))

    def tearDown(self):
        shutil.rmtree(self.d, ignore_errors=True)

    def test_detects_ampr_from_the_eboot_imports(self):
        self.assertTrue(lz4_packs.uses_ampr(_game(self.d / "a")))
        self.assertFalse(lz4_packs.uses_ampr(_game(self.d / "b", ampr=False)))
        (self.d / "c").mkdir()
        self.assertIsNone(lz4_packs.uses_ampr(self.d / "c"))

    def test_packs_data_keeps_the_rest_loose_and_round_trips(self):
        game = _game(self.d / "app0")
        original = self.d / "original"
        shutil.copytree(game, original)
        with contextlib.redirect_stdout(io.StringIO()):
            numbers = lz4_packs.pack_game(game, workers=4)
        self.assertLess(numbers["stored_bytes"], numbers["logical_bytes"])
        now = _files(game)
        for packed in ("data/levels/l0.bin", "data/levels/l1.bin", "data/levels/l2.bin", "data/[odd] name.bin"):
            self.assertNotIn(packed, now)
        for loose in ("eboot.bin", "root.dat", "data/config.json", "movies/intro.bik", "movies/intro_de.srt",
                      "sce_sys/param.json",
                      "fakelib/libSceAmpr.sprx", "ampr_emu.index", "ampr_assets.index"):
            self.assertIn(loose, now)
        self.assertTrue(any(n.startswith("ampr_assets-") and n.endswith(".pak") for n in now))
        self.assertEqual((game / "fakelib" / "libSceAmpr.sprx").read_bytes(), lz4_packs.runtime_path().read_bytes())
        # unpacked again, every packed file is the original
        out = self.d / "unpacked"
        with lz4_format.Archive(game / "ampr_assets.index") as arc:
            arc.extract_to(out)
        for rel in ("data/levels/l0.bin", "data/levels/l2.bin", "data/[odd] name.bin"):
            self.assertTrue(filecmp.cmp(out / rel, original / rel, shallow=False), rel)

    def test_unpack_brings_the_plain_game_back(self):
        game = _game(self.d / "app0")
        original = self.d / "original"
        shutil.copytree(game, original)
        with contextlib.redirect_stdout(io.StringIO()):
            lz4_packs.pack_game(game, workers=4)
            self.assertTrue(lz4_packs.is_packed(game))
            got = lz4_packs.unpack_game(game)
        self.assertEqual(got["files"], 4)
        self.assertFalse(lz4_packs.is_packed(game))
        self.assertEqual([n for n in _files(game) if n.startswith("ampr_assets")], [])
        extra = {"fakelib/libSceAmpr.sprx", "ampr_emu.index"}
        self.assertEqual(_files(game) - extra, _files(original))
        for rel in _files(original):
            self.assertTrue(filecmp.cmp(game / rel, original / rel, shallow=False), rel)

    def test_unpack_refuses_a_game_without_packs(self):
        with self.assertRaises(lz4_packs.Lz4Error):
            lz4_packs.unpack_game(_game(self.d / "app0"))

    def test_refuses_a_game_without_ampr(self):
        game = _game(self.d / "app0", ampr=False)
        with self.assertRaises(lz4_packs.Lz4Error):
            lz4_packs.pack_game(game)
        self.assertFalse((game / "fakelib").exists())

    def test_refuses_packs_that_save_almost_nothing(self):
        game = _game(self.d / "app0")
        for p in (game / "data").rglob("*.bin"):
            p.write_bytes(os.urandom(p.stat().st_size))
        before = _files(game)
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaises(lz4_packs.Lz4Error) as e:
            lz4_packs.pack_game(game, workers=4)
        self.assertIn("not worth it", str(e.exception))
        self.assertTrue(before <= _files(game))
        self.assertFalse(any(n.startswith("ampr_assets") for n in _files(game)))

    def test_refuses_a_game_that_is_packed_already(self):
        game = _game(self.d / "app0")
        (game / "ampr_assets.index").write_bytes(b"x")
        with self.assertRaises(lz4_packs.Lz4Error):
            lz4_packs.pack_game(game)


@unittest.skipUnless(HAVE_RUNTIME, "run ./FETCH_AMPR_EMU.sh for the ampr-emu-ng runtime")
class ChainLz4(unittest.TestCase):
    def setUp(self):
        self.d = Path(tempfile.mkdtemp(prefix="lz4-chain-"))

    def tearDown(self):
        shutil.rmtree(self.d, ignore_errors=True)

    def _run(self, *argv):
        env = dict(os.environ, PYTHONUTF8="1")
        return subprocess.run([sys.executable, "-u", str(CLI), *map(str, argv), "--temp-dir", str(self.d / "tmp")],
                              capture_output=True, text=True, encoding="utf-8", errors="replace", env=env,
                              timeout=600)

    def test_folder_to_exfat_with_lz4_leaves_the_source_alone(self):
        game = _game(self.d / "Game")
        before = {p: p.read_bytes() for p in game.rglob("*") if p.is_file()}
        (self.d / "tmp").mkdir()
        r = self._run(game, self.d / "out" / "Game.exfat", "--to", "exfat", "--lz4")
        self.assertEqual(r.returncode, 0, r.stdout[-1500:] + r.stderr[-800:])
        self.assertEqual({p: p.read_bytes() for p in game.rglob("*") if p.is_file()}, before)
        image = self.d / "out" / "Game.exfat"
        self.assertTrue(image.is_file())
        import cli
        back = self.d / "back"
        self.assertTrue(cli._extract_exfat_to(image, back))
        inside = _files(back)
        self.assertIn("ampr_assets.index", inside)
        self.assertIn("fakelib/libSceAmpr.sprx", inside)
        self.assertNotIn("data/levels/l0.bin", inside)
        self.assertIn("root.dat", inside)
        self.assertEqual([p.name for p in (self.d / "tmp").rglob("chain-*")], [])

    def test_a_packed_exfat_unpacks_into_a_folder(self):
        game = _game(self.d / "Game")
        (self.d / "tmp").mkdir()
        r = self._run(game, self.d / "out" / "Game.exfat", "--to", "exfat", "--lz4")
        self.assertEqual(r.returncode, 0, r.stdout[-800:])
        r = self._run(self.d / "out" / "Game.exfat", self.d / "back" / "Game [unpacked]", "--to", "folder", "--lz4-unpack")
        self.assertEqual(r.returncode, 0, r.stdout[-1500:] + r.stderr[-500:])
        back = self.d / "back" / "Game [unpacked]"
        self.assertEqual(_files(back) - {"fakelib/libSceAmpr.sprx", "ampr_emu.index"}, _files(game))
        self.assertTrue(filecmp.cmp(back / "data" / "levels" / "l1.bin", game / "data" / "levels" / "l1.bin", shallow=False))

    def test_lz4_refuses_an_ffpfsc_output(self):
        game = _game(self.d / "Game")
        (self.d / "tmp").mkdir()
        r = self._run(game, self.d / "out", "--to", "ffpfsc", "--lz4")
        self.assertEqual(r.returncode, 2, r.stdout[-800:])
        self.assertIn("LZ4 asset packs go into a folder or an .exfat", r.stdout)

    def test_a_game_without_ampr_fails_before_any_change(self):
        game = _game(self.d / "Game", ampr=False)
        (self.d / "tmp").mkdir()
        r = self._run(game, self.d / "out" / "Game.exfat", "--to", "exfat", "--lz4")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("does not load through AMPR", r.stdout)
        self.assertFalse((self.d / "out" / "Game.exfat").exists())

    def test_folder_to_exfat_without_changes(self):
        game = _game(self.d / "Game", ampr=False)
        (self.d / "tmp").mkdir()
        r = self._run(game, self.d / "out" / "Game.exfat", "--to", "exfat")
        self.assertEqual(r.returncode, 0, r.stdout[-1500:])
        import cli
        back = self.d / "back"
        self.assertTrue(cli._extract_exfat_to(self.d / "out" / "Game.exfat", back))
        self.assertEqual(_files(back), _files(game))


class DefaultProfile(unittest.TestCase):
    def test_lists_the_top_files_and_escapes_glob_characters(self):
        d = Path(tempfile.mkdtemp())
        try:
            (d / "a[1].dat").write_bytes(b"x")
            (d / "sub").mkdir()
            text = lz4_packs.default_profile(d)
            import tomllib
            cfg = tomllib.loads(text)
            loose = cfg["rule"][1]["include"]
            self.assertIn("a[[]1[]].dat", loose)
            self.assertNotIn("sub", loose)
            import fnmatch
            self.assertTrue(fnmatch.fnmatchcase("a[1].dat", "a[[]1[]].dat"))
        finally:
            shutil.rmtree(d, ignore_errors=True)


# same input, same profile: ampr_emu's ampr_pack 4.0 (commit e0b24bd, lz4 4.4.5) wrote these bytes
_MTIME = 1_700_000_000
_WORDS = [b"alpha", b"beta", b"gamma", b"vertex", b"texture", b"mesh", b"[level]", b"shader", b"\x00\x01\x02"]


def _noise(seed: str, n: int) -> bytes:
    out, k = bytearray(), 0
    while len(out) < n:
        out += hashlib.sha256(f"{seed}/{k}".encode()).digest()
        k += 1
    return bytes(out[:n])


def _text(seed: str, n: int) -> bytes:
    return b" ".join(_WORDS[b % len(_WORDS)] for b in _noise(seed, n))


def _golden_game(root: Path) -> Path:
    (root / "sce_sys").mkdir(parents=True)
    # bytes only: write_text turns \n into \r\n on Windows and the hashes no longer match
    (root / "sce_sys" / "param.json").write_bytes(b'{"titleId": "PPSA99099"}')
    (root / "eboot.bin").write_bytes(b"\x7fELF" + bytes(5000))
    (root / "fakelib").mkdir()
    (root / "fakelib" / "libSceAmpr.sprx").write_bytes(b"rt" * 3000)
    for d in ("data/levels", "data/Audio", "Movies", "stream/big", "mods", "Ü dir"):
        (root / d).mkdir(parents=True, exist_ok=True)
    for i, n in enumerate((1000, 9000, 30000, 61000, 90000, 2500)):
        (root / "data" / "levels" / f"l{i}.bin").write_bytes(_text(f"l{i}", n))
    shared = _text("shared", 40000)
    for i in range(3):
        (root / "data" / f"dup{i}.dat").write_bytes(shared + _text("tail", 100) * i)
    (root / "data" / "[odd] name.bin").write_bytes(b"x " * 40000)
    (root / "data" / "config.json").write_bytes(b'{"a": 1}')
    (root / "data" / "Audio" / "a.wem").write_bytes(_noise("wem", 70000))
    (root / "data" / "Audio" / "noise.raw").write_bytes(_noise("raw", 150000))
    (root / "data" / "half.bin").write_bytes(_noise("half", 30000) + bytes(60000))
    (root / "data" / "big_noise.bin").write_bytes(_noise("big", 600000))
    (root / "data" / "tiny.bin").write_bytes(b"t" * 100)
    (root / "data" / "empty.bin").write_bytes(b"")
    (root / "data" / "exact64k.bin").write_bytes(_text("exact", 20000)[:65536])
    (root / "Movies" / "intro.bik").write_bytes(_noise("bik", 50000))
    (root / "stream" / "big" / "s.bin").write_bytes(_text("stream", 300000))
    (root / "mods" / "m.txt").write_bytes(b"mod\n")
    (root / "Ü dir" / "ä b.dat").write_bytes(_text("umlaut", 5000))
    (root / "root.dat").write_bytes(b"r" * 50000)
    # case-sensitive name order everywhere; WindowsPath sorts ignoring case
    for i, p in enumerate(sorted(root.rglob("*"), key=lambda p: p.relative_to(root).parts)):
        os.utime(p, (_MTIME, _MTIME + i * 37))
    return root


def _listing(root: Path) -> str:
    """sha256 over every file's path, size, mtime and bytes: the fixture itself, apart from any writer"""
    h = hashlib.sha256()
    for p in sorted((p for p in root.rglob("*") if p.is_file()), key=lambda p: p.relative_to(root).as_posix()):
        st = p.stat()
        h.update(f"{p.relative_to(root).as_posix()}\0{st.st_size}\0{int(st.st_mtime)}\0".encode())
        h.update(p.read_bytes())
    return h.hexdigest()


_GOLDEN_PROFILES = {
    "default": None,
    "features": """
[pack]
compression_level = 9
min_savings_ratio = 0.02
deduplicate_scope = "group"
auto_loose_min_file_size = "256KiB"
auto_loose_sample_blocks = 6
[runtime]
decoded_cache_bytes = "64MiB"
physical_cache_bytes = "32MiB"
workers = 4
latency_reserve_workers = 1
[groups.assets]
pack_count = 3
assignment = "hash"
max_pack_size = "512KiB"
[groups.stream]
pack_count = 2
assignment = "round_robin"
stripe_large_files = true
stripe_threshold = "200KiB"
stripe_group_blocks = 2
io_page_size = "16KiB"
[[rule]]
include = ["data/**"]
group = "assets"
block_size = "32KiB"
[[rule]]
action = "store"
include = ["data/Audio/**"]
group = "assets"
[[rule]]
include = ["stream/**"]
group = "stream"
streaming = true
block_size = "128KiB"
[[rule]]
include = ["data/levels/l1.bin", "data/levels/l2.bin"]
hot = true
compression_mode = "fast"
acceleration = 4
[[rule]]
action = "loose"
include = "data/config.json"
""",
    "streaming": """
[pack]
default_action = "compress"
default_block_size = "16KiB"
deduplicate_streaming = true
io_page_size = "4KiB"
payload_alignment = "64KiB"
chunk_alignment = "128B"
auto_loose_large_files = false
[[rule]]
include = ["**/*.dat", "**/*.bin"]
layout = "streaming"
[[rule]]
include = ["data/levels/**"]
layout = "random"
block_size = "1MiB"
[[rule]]
include = ["sce_sys/**", "eboot.bin", "fakelib/**", "mods/**"]
action = "loose"
""",
}

_GOLDEN_LISTING = "3f88e4aa37b06cb079b802c84499d68d092224bf6615d51c00e7b46735d1e685"
_GOLDEN_INDEX = "e02be40bf3403a2517501fcfa53ea34411464bf0c240e8a570cd660e2fa6fcd0"
_GOLDEN = {
    "default": {
        "ampr_assets-000.pak": "77bdbb392497d880e16bb8f1b821533560943a6a0df44baccfeeeaf6dd2c52eb",
        "ampr_assets-001.pak": "9e8e4231704ffe346a69709370de7abfd756fd8d856bc43f320689b12567cd7f",
        "ampr_assets-002.pak": "db9d5482b9cd9f85f9a137eee1db7957a8c238e8eb8b085bf8a1e91cf241075c",
        "ampr_assets-003.pak": "55c0b97f7d54e2d5b1ae3c2e610c99e1b36e569dd970044759d5fcd0b0efea10",
        "ampr_assets.index": "d5763af1e74b22eb249463a3483070fefcb9ed7ba0539831a546b26e8b0cde5a",
        "ampr_assets.index.crc": "f52eb55aa5d1ab659bd8104c86e22b7093111da4e42c5af60be14bd374e8ff4c",
    },
    "features": {
        "ampr_assets-000.pak": "3436543a7dd98a56589e6057d4311887261bc490b85cf771f14d09350929bc5f",
        "ampr_assets-001.pak": "f4a827c0be493f73ecfab876180e6ec08bee485969a6b0162a14561074183930",
        "ampr_assets-002.pak": "a8288aee41d597fa1aa68865ae7b8e27c704a874dc7fffd5be6715b17d2d0445",
        "ampr_assets-003.pak": "91683d0cf95ae1cc57be85ffa771f3673011569650a3c2bbcc90a36056c4d372",
        "ampr_assets-004.pak": "bd80f58d54aae095bae7b4029df73961a3d8aee53be94fc4ae9233706892b16c",
        "ampr_assets-005.pak": "1280515730e5d9b05fd0bb7449dfb6d4cf70c141dfa0df5ebf915b9afc03e0e5",
        "ampr_assets.index": "35f719e61dec78309f43cfb9eb38773596c7bf41e6b5416b0dd1bb8b8a628e54",
        "ampr_assets.index.crc": "1cd7bb9ce5329815bdb616ee3adce1d324a3052692a32e8e615b235c0a18f73a",
        "ampr_assets.index.runtime": "1121e5c9f5bf590ed713a6e80329dd8464fa9751d37843e81d1fea8d0d605e25",
    },
    "streaming": {
        "ampr_assets-000.pak": "b27a229ed1780fe72137aa2d03ab1b22d5ab5b44d1d6160377fabb5d4ed88223",
        "ampr_assets.index": "c161e2e0d8c3844a3e8aa4b09359aead95d62e9cc970a45280d6f4596f763759",
        "ampr_assets.index.crc": "296e31b9d06b725c8547b46e8477bb900d1c7dcc457f6014747f6c41f208c4dd",
    },
}


def _hashes(d: Path) -> dict:
    return {p.relative_to(d).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in sorted(d.rglob("*")) if p.is_file()}


class SameBytesAsAmprPack(unittest.TestCase):
    """the own writer against ampr_pack's output for the same game and profile"""

    @classmethod
    def setUpClass(cls):
        cls.d = Path(tempfile.mkdtemp(prefix="lz4-golden-"))
        cls.root = _golden_game(cls.d / "app0")
        cls.index = cls.d / "ampr_emu.index"
        ampr_index.build(cls.root, cls.index, warn=lambda _m: None)

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.d, ignore_errors=True)

    def _pack(self, name: str) -> Path:
        text = _GOLDEN_PROFILES[name] or lz4_packs.default_profile(self.root)
        out = self.d / name
        lz4_format.pack(self.root, self.index, out, lz4_format.load_profile(text=text), workers=3)
        return out

    def test_the_game_is_the_same_on_every_system(self):
        # when this fails, the fixture differs (newlines, mtimes), not the writer
        self.assertEqual(_listing(self.root), _GOLDEN_LISTING)

    def test_ampr_emu_index(self):
        self.assertEqual(hashlib.sha256(self.index.read_bytes()).hexdigest(), _GOLDEN_INDEX)

    def test_walk_order_does_not_matter(self):
        real = os.walk

        def shuffled(top, *a, **k):
            # another file system's order: reversed, upper case first
            for d, dirs, files in real(top, *a, **k):
                dirs.sort(key=lambda n: (n.swapcase(), n), reverse=True)
                yield d, dirs, sorted(files, key=lambda n: (n.swapcase(), n), reverse=True)
        out = self.d / "shuffled.index"
        with unittest.mock.patch.object(ampr_index.os, "walk", shuffled):
            ampr_index.build(self.root, out, warn=lambda _m: None)
        self.assertEqual(hashlib.sha256(out.read_bytes()).hexdigest(), _GOLDEN_INDEX)

    def test_windows_separators_in_the_index_give_the_same_packs(self):
        rows = [ampr_index.Entry(e.path.replace("/", "\\"), e.size, e.mtime)
                for e in ampr_index.parse(self.index.read_bytes())]
        index = self.d / "backslash.index"
        index.write_bytes(ampr_index.to_bytes(rows))
        out = self.d / "backslash"
        lz4_format.pack(self.root, index, out, lz4_format.load_profile(text=_GOLDEN_PROFILES["streaming"]), workers=2)
        self.assertEqual(_hashes(out), _GOLDEN["streaming"])

    def test_every_profile(self):
        for name in _GOLDEN_PROFILES:
            with self.subTest(profile=name):
                self.assertEqual(_hashes(self._pack(name)), _GOLDEN[name])

    def test_the_packs_hold_the_game(self):
        for name in _GOLDEN_PROFILES:
            out = self._pack(name)
            with lz4_format.Archive(out / "ampr_assets.index") as arc:
                self.assertTrue(arc.packed)
                arc.verify()
                arc.compare_with(self.root)
                # one manifest record per index record, in its order
                self.assertEqual([f.path for f in arc.manifest.files],
                                 [e.path for e in ampr_index.parse(self.index.read_bytes())])


class Reader(unittest.TestCase):
    def setUp(self):
        self.d = Path(tempfile.mkdtemp(prefix="lz4-reader-"))
        self.root = _golden_game(self.d / "app0")
        self.index = self.d / "ampr_emu.index"
        ampr_index.build(self.root, self.index, warn=lambda _m: None)
        self.out = self.d / "packs"
        lz4_format.pack(self.root, self.index, self.out,
                        lz4_format.load_profile(text=lz4_packs.default_profile(self.root)), workers=2)
        self.manifest = self.out / "ampr_assets.index"

    def tearDown(self):
        shutil.rmtree(self.d, ignore_errors=True)

    def _patch(self, path: Path, at: int, value: bytes) -> None:
        b = bytearray(path.read_bytes())
        b[at:at + len(value)] = value
        path.write_bytes(bytes(b))

    def test_extracts_without_the_crc_list(self):
        Path(str(self.manifest) + ".crc").unlink()
        with lz4_format.Archive(self.manifest) as arc:
            self.assertIsNone(arc.crcs)
            got = arc.extract_to(self.d / "x")
            for rec in arc.packed:
                self.assertEqual((self.d / "x" / rec.rel).read_bytes(), (self.root / rec.rel).read_bytes())
                self.assertEqual(int((self.d / "x" / rec.rel).stat().st_mtime), rec.mtime)
        self.assertEqual(got["files"], len(arc.packed))

    def test_a_flipped_payload_byte_fails_the_check(self):
        with lz4_format.Archive(self.manifest) as arc:
            c = arc.manifest.chunks[arc.packed[0].first_chunk]
            vol = self.out / arc.manifest.packs[c.pack_id].name
        self._patch(vol, c.offset + 3, bytes([vol.read_bytes()[c.offset + 3] ^ 0x55]))
        with self.assertRaises(lz4_format.Lz4FormatError), lz4_format.Archive(self.manifest) as arc:
            arc.verify()

    def test_damaged_headers_and_strangers_are_refused(self):
        vol = sorted(self.out.glob("ampr_assets-*.pak"))[0]
        good_vol, good_index = vol.read_bytes(), self.manifest.read_bytes()
        crc = Path(str(self.manifest) + ".crc")
        good_crc = crc.read_bytes()
        cases = [
            (self.manifest, 130, b"\xff"),          # payload CRC
            (self.manifest, 8, b"\x05"),            # version
            (vol, 30, b"\xee"),                     # build id in the volume header
            (crc, 20, b"\xee"),                     # build id in the CRC list
        ]
        for path, at, value in cases:
            with self.subTest(path=path.name, at=at):
                self._patch(path, at, value)
                with self.assertRaises(lz4_format.Lz4FormatError):
                    lz4_format.Archive(self.manifest).close()
                vol.write_bytes(good_vol)
                self.manifest.write_bytes(good_index)
                crc.write_bytes(good_crc)
        vol.write_bytes(good_vol[:-1])
        with self.assertRaises(lz4_format.Lz4FormatError):
            lz4_format.Archive(self.manifest).close()

    def test_a_chunk_across_a_page_is_refused(self):
        data = bytearray(self.manifest.read_bytes())
        m = lz4_format.Manifest.parse(bytes(data))
        n = next(i for i, c in enumerate(m.chunks) if c.flags & lz4_format.C_CONTAINED and c.stored > 200)
        at = struct.unpack_from("<Q", data, 80)[0] + n * 12
        loc = struct.unpack_from("<Q", data, at)[0]
        page = m.packs[m.chunks[n].pack_id].io_page_size
        off = loc & lz4_format.OFFSET_MASK
        struct.pack_into("<Q", data, at, (loc - off) | (off - off % page + page - 64))   # last 64 bytes of a page
        struct.pack_into("<I", data, 112, lz4_format.crc32(data[128:]))
        struct.pack_into("<I", data, 116, lz4_format._crc_zeroed(bytes(data[:128]), 116))
        with self.assertRaises(lz4_format.Lz4FormatError):
            lz4_format.Manifest.parse(bytes(data))


class Profiles(unittest.TestCase):
    def test_sizes(self):
        for text, want in (("64KiB", 65536), ("1_000k", 1_000_000), ("2 MiB", 2 << 20), (" 512 ", 512),
                           ("1.5k", 1500), (4096, 4096)):
            self.assertEqual(lz4_format.parse_size(text), want, text)
        for bad in ("", "12xb", "-1", -1, "nanK", 1.5):
            with self.assertRaises(lz4_format.Lz4FormatError, msg=repr(bad)):
                lz4_format.parse_size(bad)

    def test_refuses_bad_values(self):
        for text in ('[pack]\ncompression_level = 13', '[pack]\nio_page_size = "3KiB"',
                     '[pack]\ndefault_block_size = "8KiB"', '[[rule]]\ngroup = "nope"',
                     '[[rule]]\naction = "zip"', '[pack]\npack_pattern = "../x{id}.pak"',
                     '[pack]\npack_pattern = "x{name}.pak"', '[groups.g]\npack_count = 0',
                     '[runtime]\nworkers = 2', 'rule = 3', '[pack\n'):
            with self.assertRaises(lz4_format.Lz4FormatError, msg=text):
                lz4_format.load_profile(text=text)

    def test_last_matching_rule_wins_and_patterns_come_from_files(self):
        d = Path(tempfile.mkdtemp())
        try:
            (d / "keep.txt").write_text("# loose ones\n\ndata/a.bin\n")
            (d / "p.toml").write_text('[pack]\ndefault_action = "compress"\n'
                                      '[[rule]]\naction = "loose"\ninclude_from = "keep.txt"\n')
            p = lz4_format.load_profile(d / "p.toml")
            self.assertEqual(p.rule_for("data/a.bin").action, "loose")
            self.assertEqual(p.rule_for("data/b.bin").action, "compress")
            (d / "q.toml").write_text('[[rule]]\ninclude_from = "../escape.txt"\n')
            with self.assertRaises(lz4_format.Lz4FormatError):
                lz4_format.load_profile(d / "q.toml")
        finally:
            shutil.rmtree(d, ignore_errors=True)


class AmprIndex(unittest.TestCase):
    def setUp(self):
        self.d = Path(tempfile.mkdtemp(prefix="ampr-index-"))

    def tearDown(self):
        shutil.rmtree(self.d, ignore_errors=True)

    def test_reads_back_and_skips_the_journal(self):
        (self.d / "Data").mkdir()
        (self.d / "Data" / "B.bin").write_bytes(b"b" * 7)
        (self.d / "a.bin").write_bytes(b"a")
        (self.d / "ampr_commands.bin").write_bytes(b"j")
        n = ampr_index.build(self.d)
        rows = ampr_index.parse((self.d / "ampr_emu.index").read_bytes())
        self.assertEqual(n, 2)
        self.assertEqual([(e.path, e.size) for e in rows], [("/app0/a.bin", 1), ("/app0/Data/B.bin", 7)])

    def test_case_twins_are_an_error(self):
        (self.d / "x.bin").write_bytes(b"1")
        (self.d / "X.bin").write_bytes(b"2")
        if len(list(self.d.iterdir())) < 2:
            self.skipTest("the file system folds case")
        with self.assertRaises(ampr_index.AmprIndexError):
            ampr_index.build(self.d)


if __name__ == "__main__":
    unittest.main()
