// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;

namespace LibUltraPkg.PKG;

public readonly record struct ProsperoNapsIntegrityBlock(int Index, ulong CompressedOffset, uint StoredSize, uint PlainSize, bool IsHole, uint OwnerFlag, ulong Tail, long OnDiskOffset, uint OnDiskLength, ReadOnlyMemory<byte> Plaintext, byte[] Sha3Digest, string? PlaintextPath = null, long PlaintextOffset = 0L);
