// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
using LibUltraPkg.PFS.Compression;

namespace LibUltraPkg.PFS;

public readonly record struct ProsperoInnerDataBlockChunk(int CompressedSize, int UncompressedSize, bool IsStored, bool IsMultiChunk, int FirstChunkCompressedSize, int BoundaryFlags = 0, long OnDiskOffset = -1L, ProsperoPfsShufflePattern ShufflePattern = ProsperoPfsShufflePattern.None);
