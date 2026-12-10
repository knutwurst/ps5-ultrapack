// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// The Kraken decoding follows ooz by Powzix, https://github.com/powzix/ooz.
#nullable disable
namespace LibUltraPkg.PFS.Compression.Oodle;

internal enum KrakenDecodeStatus
{
	Success,
	Malformed,
	UnsupportedEntropy,
	UnsupportedExcessMode
}
