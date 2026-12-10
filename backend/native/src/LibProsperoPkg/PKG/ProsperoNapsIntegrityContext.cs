// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System;
using System.Collections.Generic;
using System.IO;

namespace LibProsperoPkg.PKG;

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
