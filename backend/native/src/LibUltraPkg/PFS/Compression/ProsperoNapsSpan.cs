// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PFS.Compression;

public readonly record struct ProsperoNapsSpan(int Index, int CblockInfoIndex, long CompressedOffset, int CompressedLength, int FirstChunkCompressedLength, long StoredOffset, long UncompressedOffset, int UncompressedLength, uint TweakIndex, byte KeyTableIndex, byte Even, byte Odd, byte KdePredictor, byte ShuffleIndex);
