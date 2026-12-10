// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PFS;

public sealed class ProsperoPfsImageOptions
{
	public byte[]? Ekpfs { get; set; }

	public byte[]? Seed { get; set; }

	public bool DeterministicSeed { get; set; }

	public bool NewCrypt { get; set; }
}
