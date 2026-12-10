// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;

namespace LibProsperoPkg.PFS;

[Flags]
public enum PfsMode : ushort
{
	None = 0,
	Signed = 1,
	Is64Bit = 2,
	Encrypted = 4,
	UnknownFlagAlwaysSet = 8,
	PprDirectOffsets = 0x10
}
