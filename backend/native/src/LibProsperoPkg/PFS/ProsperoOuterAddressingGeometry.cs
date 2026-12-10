// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PFS;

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
