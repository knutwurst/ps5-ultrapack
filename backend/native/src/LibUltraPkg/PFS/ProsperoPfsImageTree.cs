// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable enable
using System.Collections.Generic;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPfsImageNode
{
    public string Name { get; init; } = "";

    public bool IsDirectory { get; init; }

    public uint InodeNumber { get; init; }

    public long StoredSize { get; init; }

    public long PlainSize { get; init; }

    public uint Flags { get; init; }

    public ushort Mode { get; init; }

    public ushort Nlink { get; init; }

    public int StartBlock { get; init; }

    public uint Blocks { get; init; }

    public bool Compressed { get; init; }

    public bool Internal { get; init; }

    public List<ProsperoPfsImageNode> Children { get; } = [];
}

public sealed class ProsperoPfsImageTreeInfo
{
    public int BlockSize { get; init; }

    public long ImageBlocks { get; init; }

    public int InodeCount { get; init; }

    public int DinodeBlockCount { get; init; }

    public uint RootInodeNumber { get; init; }

    public int DinodeBlock { get; init; }

    public long DinodeSize { get; init; }

    public uint DinodeFlags { get; init; }

    public byte[]? Seed { get; init; }

    public byte[]? SuperblockIcv { get; init; }

    public bool Signed { get; init; }

    public bool Encrypted { get; init; }

    public ProsperoPfsImageNode Root { get; init; } = new();
}
