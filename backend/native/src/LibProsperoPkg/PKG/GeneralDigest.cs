// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;

namespace LibProsperoPkg.PKG;

[Flags]
public enum GeneralDigest
{
	DigestMetaData = 1,
	ContentDigest = 2,
	GameDigest = 4,
	HeaderDigest = 8,
	SystemDigest = 0x10,
	MajorParamDigest = 0x20,
	ParamDigest = 0x40,
	PlaygoDigest = 0x80,
	TrophyDigest = 0x100,
	ManualDigest = 0x200,
	KeymapDigest = 0x400,
	OriginDigest = 0x800,
	TargetDigest = 0x1000,
	OriginGameDigest = 0x2000,
	TargetGameDigest = 0x4000
}
