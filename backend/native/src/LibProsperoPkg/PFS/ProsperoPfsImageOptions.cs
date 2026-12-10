// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsImageOptions
{
	public byte[]? Ekpfs { get; set; }

	public byte[]? Seed { get; set; }

	public bool DeterministicSeed { get; set; }

	public bool NewCrypt { get; set; }
}
