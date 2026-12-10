// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;

namespace LibUltraPkg.PKG;

public sealed class ProsperoPkgWriterEntry
{
	public required uint Id { get; init; }

	public string Name { get; init; } = "";

	public byte[] Data { get; init; } = Array.Empty<byte>();

	public uint Flags1 { get; init; }

	public uint Flags2 { get; init; }
}
