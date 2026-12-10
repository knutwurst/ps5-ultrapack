// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable

namespace LibUltraPkg.PFS;

public class PfsProperties
{
    public FSDir root;
    public long FileTime;
    public uint BlockSize;
    public uint MinBlocks = 0;
    public bool Encrypt;
    public bool Sign;
    public bool DirectRootLayout;

    public bool FilterOuterPackageEntries = true;

    public bool OptimizeFileLayoutForReadSpeed;
    public byte[] EKPFS;
    public byte[] Seed;

    public long Version = PfsHeader.VersionPs5;
}
