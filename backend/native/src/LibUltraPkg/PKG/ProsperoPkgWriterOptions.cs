// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

public sealed class ProsperoPkgWriterOptions
{
	public string ContentId { get; init; } = "";

	public uint Flags { get; init; }

	public uint DrmType { get; init; }

	public uint ContentType { get; init; }

	public ushort ScEntryCount { get; init; }

	public IReadOnlyList<ProsperoPkgWriterEntry> Entries { get; init; } = Array.Empty<ProsperoPkgWriterEntry>();
}
