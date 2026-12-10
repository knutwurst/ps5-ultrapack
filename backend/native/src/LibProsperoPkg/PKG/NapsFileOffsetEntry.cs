// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
namespace LibProsperoPkg.PKG;

public readonly record struct NapsFileOffsetEntry(byte Type, ulong UncompressedOffsetStart)
{
	public bool Continuation => (Type & 0x40) != 0;
}
