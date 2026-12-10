// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

public sealed class ProsperoPkgHeader
{
    public required byte[] Magic { get; init; }

    public uint Flags { get; init; }

    public uint EntryCount { get; init; }

    public ushort ScEntryCount { get; init; }

    public uint EntryTableOffset { get; init; }

    public ulong BodyOffset { get; init; }

    public ulong BodySize { get; init; }

    public string ContentId { get; init; } = "";

    public uint DrmType { get; init; }

    public uint ContentType { get; init; }
}

public sealed class ProsperoPkgEntry
{
    public ProsperoEntryId Id { get; init; }

    public uint RawId { get; init; }

    public uint NameTableOffset { get; init; }

    public uint Flags1 { get; init; }

    public uint Flags2 { get; init; }

    public uint DataOffset { get; init; }

    public uint DataSize { get; init; }

    public string? Name { get; set; }

    public uint KeyIndex => (Flags2 & 0xF000) >> 12;

    public bool Encrypted => (Flags1 & ProsperoPkgLayout.EntryFlagEncrypted) != 0;
}

public sealed class ProsperoFihHeader
{
    public byte SignedByte { get; init; }

    public bool IsOfficial => SignedByte == 0x80;

    public ulong PfsImageOffset { get; init; }

    public ulong PfsImageSize { get; init; }

    public ulong EmbeddedCntOffset { get; init; }

    public uint InnerImageBlockCount { get; init; }

    public uint MetadataBlockCount { get; init; }

    public ulong NapsLayoutSize { get; init; }
}

public sealed class ProsperoPkg
{
    public required ProsperoPkgType Type { get; init; }

    public ProsperoPkgHeader? Header { get; init; }

    public IReadOnlyList<ProsperoPkgEntry> Entries { get; init; } = Array.Empty<ProsperoPkgEntry>();

    public ProsperoFihHeader? Fih { get; init; }
}
