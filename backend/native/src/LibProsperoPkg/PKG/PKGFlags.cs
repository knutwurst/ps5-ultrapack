// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;

namespace LibProsperoPkg.PKG;

[Flags]
public enum PKGFlags : uint
{
	BASE_PACKAGE_PROFILE = 1u,
	VER_1 = 0x1000000u,
	VER_2 = 0x2000000u,
	INTERNAL = 0x40000000u,
	FINALIZED = 0x80000000u
}
