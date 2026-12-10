// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;

namespace LibProsperoPkg.PKG;

public sealed class ProsperoPkgWriterEntry
{
	public required uint Id { get; init; }

	public string Name { get; init; } = "";

	public byte[] Data { get; init; } = Array.Empty<byte>();

	public uint Flags1 { get; init; }

	public uint Flags2 { get; init; }
}
