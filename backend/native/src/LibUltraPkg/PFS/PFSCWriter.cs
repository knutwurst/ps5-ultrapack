// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using LibUltraPkg.Util;
using System.IO;

namespace LibUltraPkg.PFS;

class PFSCWriter
{
    const int BlockSize = 0x10000;
    private long num_blocks;
    public PFSCWriter(long size)
    {
        num_blocks = (size + BlockSize - 1) / BlockSize;
        var pointer_table_size = 8 + num_blocks * 8;
        var additional_pointer_blocks = ((pointer_table_size - 0xFC00) + 0xFFFF) / 0x10000;
        HeaderSize = 0x10000 + (additional_pointer_blocks > 0 ? BlockSize * additional_pointer_blocks : 0);
    }

    public readonly long HeaderSize;
    public void WritePFSCHeader(Stream s)
    {
        var start = s.Position;
        s.WriteInt32BE(0x50465343);
        s.WriteLE(0);
        s.WriteLE(6);
        s.WriteLE(BlockSize);
        s.WriteLE((long)BlockSize);
        s.WriteLE(0x400L);
        s.WriteLE(HeaderSize);
        s.WriteLE(num_blocks * BlockSize);
        s.Position = start + 0x400L;
        for (long i = 0; i <= num_blocks; i++)
        {
            s.WriteLE(HeaderSize + (i * BlockSize));
        }
        s.Position = start + HeaderSize;
    }
}
