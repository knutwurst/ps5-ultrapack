// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.Content;

public sealed record SelfSegment(ulong Flags, ulong FileOffset, ulong FileSize, ulong MemSize)
{
	public int Id => (int)((Flags >> 20) & 0xFFFF);

	public bool Ordered => (Flags & 1) != 0;

	public bool Encrypted => (Flags & 2) != 0;

	public bool Signed => (Flags & 4) != 0;

	public bool Compressed => (Flags & 8) != 0;

	public bool Blocked => (Flags & 0x800) != 0;
}
