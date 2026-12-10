// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
namespace LibProsperoPkg.PFS.Compression;

public readonly record struct ProsperoNapsSpan(int Index, int CblockInfoIndex, long CompressedOffset, int CompressedLength, int FirstChunkCompressedLength, long StoredOffset, long UncompressedOffset, int UncompressedLength, uint TweakIndex, byte KeyTableIndex, byte Even, byte Odd, byte KdePredictor, byte ShuffleIndex);
