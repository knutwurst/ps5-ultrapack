// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;

namespace LibUltraPkg.PKG;

[Flags]
public enum ContentFlags : uint
{
	FIRST_PATCH = 0x100000u,
	PATCHGO = 0x200000u,
	REMASTER = 0x400000u,
	PS_CLOUD = 0x800000u,
	GD_AC = 0x2000000u,
	NON_GAME = 0x4000000u,
	UPGRADABLE_APPLICATION = 0x8000000u,
	SUBSEQUENT_PATCH = 0x40000000u,
	DELTA_PATCH = 0x41000000u,
	CUMULATIVE_PATCH = 0x60000000u
}
