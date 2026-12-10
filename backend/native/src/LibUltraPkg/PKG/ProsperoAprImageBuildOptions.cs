// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

public sealed class ProsperoAprImageBuildOptions
{
	public required string SourceFolder { get; init; }

	public required string OutputDirectory { get; init; }

	public required string ContentId { get; init; }

	public string Passcode { get; init; } = new string('0', 32);

	public ProsperoVolumeType VolumeType { get; init; }

	public byte[]? NapsOuterBlockCmacKey { get; init; }

	public byte[]? OuterSeed { get; init; }

	public bool DeterministicBuild { get; init; }

	public bool EncryptOuterPfs { get; init; } = true;

	public bool DeferOuterBlockDigestsToA53 { get; init; }

	public DateTime TimeStamp { get; init; } = DateTime.UnixEpoch;

	public IReadOnlyDictionary<string, uint>? AfidAssignments { get; init; }
}
