// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
using System.Globalization;

namespace LibProsperoPkg;

public readonly record struct ProsperoContentVersion(int Major, int Minor, int Patch)
{
	public string Canonical => $"{Major:00}.{Minor:000}.{Patch:000}";

	public string PackageNameComponent => $"{Major:00}{Minor:00}";

	public override string ToString()
	{
		return Canonical;
	}

	public static bool TryParse(string? value, out ProsperoContentVersion version)
	{
		version = default;
		if (string.IsNullOrWhiteSpace(value))
		{
			return false;
		}
		string[] array = value.Trim().Split('.');
		int part = 0;
		int num = array.Length;
		bool flag = ((num < 2 || num > 3) ? true : false);
		if (flag || !TryPart(array[0], 99, out var part2) || !TryPart(array[1], 999, out var part3) || (array.Length == 3 && !TryPart(array[2], 999, out part)))
		{
			return false;
		}
		version = new ProsperoContentVersion(part2, part3, part);
		return true;
		static bool TryPart(string text, int maximum, out int reference)
		{
			if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out reference) && reference >= 0)
			{
				return reference <= maximum;
			}
			return false;
		}
	}

	public static ProsperoContentVersion ParseOrDefault(string? value)
	{
		if (!TryParse(value, out var version))
		{
			return new ProsperoContentVersion(1, 0, 0);
		}
		return version;
	}
}
