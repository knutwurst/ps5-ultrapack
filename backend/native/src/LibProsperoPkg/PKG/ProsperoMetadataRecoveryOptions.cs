// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.PKG;

public sealed class ProsperoMetadataRecoveryOptions
{
	public string SourceFolder { get; set; } = "";

	public string? SourceUrl { get; set; }

	public string? CertificatePath { get; set; }

	public long MaximumPackageBytes { get; set; } = 536870912L;

	public bool RestoreOriginalRuntimeSettings { get; set; }
}
