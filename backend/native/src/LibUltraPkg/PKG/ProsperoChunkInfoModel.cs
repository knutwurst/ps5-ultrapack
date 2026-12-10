// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PKG;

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
