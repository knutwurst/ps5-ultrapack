// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.Content;

public sealed record SelfSegment(ulong Flags, ulong FileOffset, ulong FileSize, ulong MemSize)
{
	public int Id => (int)((Flags >> 20) & 0xFFFF);

	public bool Ordered => (Flags & 1) != 0;

	public bool Encrypted => (Flags & 2) != 0;

	public bool Signed => (Flags & 4) != 0;

	public bool Compressed => (Flags & 8) != 0;

	public bool Blocked => (Flags & 0x800) != 0;
}
