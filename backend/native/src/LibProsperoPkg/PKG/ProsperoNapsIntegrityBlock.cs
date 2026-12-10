// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;

namespace LibProsperoPkg.PKG;

public readonly record struct ProsperoNapsIntegrityBlock(int Index, ulong CompressedOffset, uint StoredSize, uint PlainSize, bool IsHole, uint OwnerFlag, ulong Tail, long OnDiskOffset, uint OnDiskLength, ReadOnlyMemory<byte> Plaintext, byte[] Sha3Digest, string? PlaintextPath = null, long PlaintextOffset = 0L);
