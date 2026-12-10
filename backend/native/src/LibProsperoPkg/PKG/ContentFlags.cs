// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;

namespace LibProsperoPkg.PKG;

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
