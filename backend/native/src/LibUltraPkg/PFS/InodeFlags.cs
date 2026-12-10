// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;

namespace LibUltraPkg.PFS;

[Flags]
public enum InodeFlags : uint
{
	compressed = 1u,
	unk1 = 2u,
	unk2 = 4u,
	unk3 = 8u,
	@readonly = 0x10u,
	unk4 = 0x20u,
	unk5 = 0x40u,
	unk6 = 0x80u,
	unk7 = 0x100u,
	unk8 = 0x200u,
	unk9 = 0x400u,
	unk10 = 0x800u,
	unk11 = 0x1000u,
	unk12 = 0x2000u,
	unk13 = 0x4000u,
	unk14 = 0x8000u,
	unk15 = 0x10000u,
	@internal = 0x20000u
}
