// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PFS;

public sealed class ProsperoOuterAddressingGeometry
{
	public required long DataBlocks { get; init; }

	public required long DirectDataBlocks { get; init; }

	public required long[] DataBlocksByIndirectLevel { get; init; }

	public required long[] MetadataBlocksByIndirectLevel { get; init; }

	public required int HighestIndirectLevel { get; init; }

	public long TotalIndirectMetadataBlocks
	{
		get
		{
			long num = 0L;
			long[] metadataBlocksByIndirectLevel = MetadataBlocksByIndirectLevel;
			foreach (long num2 in metadataBlocksByIndirectLevel)
			{
				num = checked(num + num2);
			}
			return num;
		}
	}
}
