// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PFS;

public sealed class ProsperoPfsImageInfo
{
	public required long Version { get; init; }

	public required ushort Mode { get; init; }

	public required uint BlockSize { get; init; }

	public required byte[] Seed { get; init; }

	public bool Encrypted => (Mode & 4) != 0;

	public bool Signed => (Mode & 1) != 0;
}
