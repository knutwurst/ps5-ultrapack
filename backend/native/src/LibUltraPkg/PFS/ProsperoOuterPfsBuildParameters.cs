// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PFS;

public sealed class ProsperoOuterPfsBuildParameters
{
	public long TimestampSeconds { get; init; } = 1781638585L;

	public uint TimestampNanoseconds { get; init; } = 350000000u;

	public byte[]? Seed { get; init; }

	public ProsperoPublisherImageMode ImageMode { get; init; }
}
