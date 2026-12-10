// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PKG;

public sealed class ProsperoMetadataRecoveryOptions
{
	public string SourceFolder { get; set; } = "";

	public string? SourceUrl { get; set; }

	public string? CertificatePath { get; set; }

	public long MaximumPackageBytes { get; set; } = 536870912L;

	public bool RestoreOriginalRuntimeSettings { get; set; }
}
