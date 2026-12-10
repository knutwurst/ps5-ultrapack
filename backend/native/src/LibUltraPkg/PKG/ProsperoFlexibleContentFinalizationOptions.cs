// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PKG;

public sealed class ProsperoFlexibleContentFinalizationOptions
{
	public required string FixedInfoHeaderPath { get; init; }

	public required string PfsMetadataPath { get; init; }

	public required string SubcontainerPath { get; init; }

	public required string ManifestPath { get; init; }

	public required string TokenPath { get; init; }

	public required string PartnerPrivateKeyPath { get; init; }

	public required string Passcode { get; init; }
}
