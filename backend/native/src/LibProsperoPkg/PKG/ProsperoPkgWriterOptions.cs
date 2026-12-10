// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;
using System.Collections.Generic;

namespace LibProsperoPkg.PKG;

public sealed class ProsperoPkgWriterOptions
{
	public string ContentId { get; init; } = "";

	public uint Flags { get; init; }

	public uint DrmType { get; init; }

	public uint ContentType { get; init; }

	public ushort ScEntryCount { get; init; }

	public IReadOnlyList<ProsperoPkgWriterEntry> Entries { get; init; } = Array.Empty<ProsperoPkgWriterEntry>();
}
