// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using LibProsperoPkg.PFS.Compression;

namespace LibProsperoPkg.PFS;

public readonly record struct ProsperoInnerDataBlockChunk(int CompressedSize, int UncompressedSize, bool IsStored, bool IsMultiChunk, int FirstChunkCompressedSize, int BoundaryFlags = 0, long OnDiskOffset = -1L, ProsperoPfsShufflePattern ShufflePattern = ProsperoPfsShufflePattern.None);
