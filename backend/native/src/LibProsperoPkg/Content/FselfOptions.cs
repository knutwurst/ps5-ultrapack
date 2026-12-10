// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.Content;

public sealed class FselfOptions
{
	public ulong AppVersion { get; init; }

	public ulong FirmwareVersion { get; init; }

	public ulong? AuthorityId { get; init; }

	public string? SceVersionName { get; init; }

	public byte[]? SceVersionRecord { get; init; }

	public ulong? SdkVersionOverride { get; init; }
}
