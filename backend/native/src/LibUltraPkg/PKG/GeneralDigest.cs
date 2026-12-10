// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System;

namespace LibUltraPkg.PKG;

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
