// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.Content;

public sealed class FselfOptions
{
	public ulong AppVersion { get; init; }

	public ulong FirmwareVersion { get; init; }

	public ulong? AuthorityId { get; init; }

	public string? SceVersionName { get; init; }

	public byte[]? SceVersionRecord { get; init; }

	public ulong? SdkVersionOverride { get; init; }
}
