// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PKG;

public readonly record struct NapsSectionMap(NapsSection Header, NapsSection OuterBlockDigest, NapsSection ShufflePattern, NapsSection UncompressedOffsetStartByFileIdx, NapsSection CblockInfoOffsetByUblockIdxCompressed, NapsSection CblockInfo, long TotalSize);
