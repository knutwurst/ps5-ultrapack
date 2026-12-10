// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.IO;

namespace LibUltraPkg.PKG;

public sealed class ProsperoNapsIntegrityContext
{
	public required ulong InnerImageSize { get; init; }

	public required ReadOnlyMemory<byte> MountImage { get; init; }

	public required ReadOnlyMemory<byte> PhysicalInnerImage { get; init; }

	public string? PhysicalInnerImagePath { get; init; }

	internal Func<Stream>? OpenPhysicalImage { get; init; }

	public ReadOnlyMemory<byte> PfsImageKey { get; init; }

	public ReadOnlyMemory<byte> PfsImageSeed { get; init; }

	public required IReadOnlyList<ProsperoNapsIntegrityBlock> MappingBlocks { get; init; }

	public int PhysicalInnerBlockCount
	{
		get
		{
			checked
			{
				return (int)unchecked(InnerImageSize / 65536);
			}
		}
	}

	public ReadOnlyMemory<byte> PhysicalBlockDigests { get; init; }

	public ReadOnlyMemory<byte> PhysicalBlockCheckCodes { get; init; }
}
