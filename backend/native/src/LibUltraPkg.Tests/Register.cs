// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
namespace LibUltraPkg.Tests;

static partial class Program
{
    static void Register()
    {
        KrakenDecoderTests();
        PlayGoTests();
        PfsTests();
        CompressionTests();
        ExecTests();
        LicenseTests();
        OfficialTests();
    }
}
