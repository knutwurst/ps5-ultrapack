// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;

namespace LibProsperoPkg.PFS;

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
