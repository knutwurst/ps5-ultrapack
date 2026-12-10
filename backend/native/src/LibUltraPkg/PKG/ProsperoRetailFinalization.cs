// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;

namespace LibUltraPkg.PKG;

public sealed class ProsperoRetailFinalizationRequest
{
    public required ReadOnlyMemory<byte> FihHeader { get; init; }

    public int FihFinalizationOffset => ProsperoPkgLayout.FihRetailFinalizationOffset;

    public int FihFinalizationSize => ProsperoPkgLayout.FihRetailFinalizationSize;
}

public sealed class ProsperoRetailFinalizationResult
{
    public required byte[] FihFinalizationMaterial { get; init; }

    public byte[] SupplementalData { get; init; } = [];
}

public sealed class ProsperoRetailCntFinalizationRequest
{
    public required ReadOnlyMemory<byte> CntHeader { get; init; }
}

public interface IProsperoRetailFinalizationProvider
{
    ProsperoRetailFinalizationResult FinalizeFih(ProsperoRetailFinalizationRequest request);

    byte[] FinalizeCntHeader(ProsperoRetailCntFinalizationRequest request);
}
