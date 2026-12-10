// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;

namespace LibProsperoPkg.PFS;

public sealed class ProsperoPs5InnerPayload
{
	public byte[] Data = Array.Empty<byte>();

	public bool StoreRaw;

	public bool BlockAligned;

	public bool BlockAlignedAfter;
}
