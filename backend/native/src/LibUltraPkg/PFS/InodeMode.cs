// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;

namespace LibUltraPkg.PFS;

[Flags]
public enum InodeMode : ushort
{
	o_read = 1,
	o_write = 2,
	o_execute = 4,
	g_read = 8,
	g_write = 0x10,
	g_execute = 0x20,
	u_read = 0x40,
	u_write = 0x80,
	u_execute = 0x100,
	dir = 0x4000,
	file = 0x8000
}
