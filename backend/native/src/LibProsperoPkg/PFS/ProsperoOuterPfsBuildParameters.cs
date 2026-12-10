// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PFS;

public sealed class ProsperoOuterPfsBuildParameters
{
	public long TimestampSeconds { get; init; } = 1781638585L;

	public uint TimestampNanoseconds { get; init; } = 350000000u;

	public byte[]? Seed { get; init; }

	public ProsperoPublisherImageMode ImageMode { get; init; }
}
