// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PKG;

public sealed class ProsperoChunkInfoModel
{
	public int PlayGoChunkDatSize { get; set; }

	public string Sdk { get; set; } = "0x00000000";

	public string Disps { get; set; } = "0x0011";

	public ulong LanguageMask { get; set; } = ulong.MaxValue;

	public long TotalSize { get; set; }

	public long Outer0Size { get; set; }

	public long Outer1Size { get; set; }
}
