// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
namespace LibProsperoPkg.Content;

internal sealed record SelfRewritePlan(bool RewriteMagic, bool HasVersionTrailer, long PatchOffset, byte[] Patch)
{
	public bool RequiresRewrite
	{
		get
		{
			if (!RewriteMagic)
			{
				return Patch.Length != 0;
			}
			return true;
		}
	}
}
