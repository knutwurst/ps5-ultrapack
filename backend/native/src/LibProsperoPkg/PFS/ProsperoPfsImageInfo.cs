// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsImageInfo
{
	public required long Version { get; init; }

	public required ushort Mode { get; init; }

	public required uint BlockSize { get; init; }

	public required byte[] Seed { get; init; }

	public bool Encrypted => (Mode & 4) != 0;

	public bool Signed => (Mode & 1) != 0;
}
