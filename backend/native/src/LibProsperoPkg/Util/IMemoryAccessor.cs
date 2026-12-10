// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
#nullable disable
using System;

namespace LibProsperoPkg.Util;

public interface IMemoryAccessor : IMemoryReader, IDisposable
{
	void Read<T>(long pos, out T value) where T : struct;

	void ReadArray<T>(long pos, T[] value, int offset, int count) where T : struct;
}
