// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;

namespace LibUltraPkg.PFS.Compression;

public static class PfsShuffle
{
	private static readonly int[] Fields44 = new int[2] { 4, 4 };

	private static readonly int[] Fields224 = new int[3] { 2, 2, 4 };

	private static readonly int[] Fields116 = new int[3] { 1, 1, 6 };

	private static readonly int[] Fields11111111 = new int[8] { 1, 1, 1, 1, 1, 1, 1, 1 };

	private static readonly int[] Fields8224 = new int[4] { 8, 2, 2, 4 };

	private static readonly int[] Fields116224 = new int[6] { 1, 1, 6, 2, 2, 4 };

	private static readonly int[] Fields116116 = new int[6] { 1, 1, 6, 1, 1, 6 };

	private static readonly int[] Fields4444 = new int[4] { 4, 4, 4, 4 };

	private static readonly int[] Fields88 = new int[2] { 8, 8 };

	private static readonly int[] Fields844 = new int[3] { 8, 4, 4 };

	private static readonly int[] Fields26 = new int[2] { 2, 6 };

	private static readonly int[] Fields2626 = new int[4] { 2, 6, 2, 6 };

	public static bool IsPredictive(PfsShufflePattern pattern)
	{
		if (pattern >= PfsShufflePattern.PredictForStructs)
		{
			return pattern <= PfsShufflePattern.PredictForBc5;
		}
		return false;
	}

	public static (int Stride, int[] Fields) Describe(PfsShufflePattern pattern)
	{
		return pattern switch
		{
			PfsShufflePattern.None => (Stride: 0, Fields: Array.Empty<int>()), 
			PfsShufflePattern.Shuffle44 => (Stride: 8, Fields: Fields44), 
			PfsShufflePattern.Shuffle224 => (Stride: 8, Fields: Fields224), 
			PfsShufflePattern.Shuffle116 => (Stride: 8, Fields: Fields116), 
			PfsShufflePattern.Shuffle11111111 => (Stride: 8, Fields: Fields11111111), 
			PfsShufflePattern.Shuffle8224 => (Stride: 16, Fields: Fields8224), 
			PfsShufflePattern.Shuffle116224 => (Stride: 16, Fields: Fields116224), 
			PfsShufflePattern.Shuffle116116 => (Stride: 16, Fields: Fields116116), 
			PfsShufflePattern.Shuffle4444 => (Stride: 16, Fields: Fields4444), 
			PfsShufflePattern.Shuffle88 => (Stride: 16, Fields: Fields88), 
			PfsShufflePattern.Shuffle844 => (Stride: 16, Fields: Fields844), 
			PfsShufflePattern.Shuffle26 => (Stride: 8, Fields: Fields26), 
			PfsShufflePattern.Shuffle2626 => (Stride: 16, Fields: Fields2626), 
			_ => throw new ArgumentOutOfRangeException("pattern", pattern, "Undefined PFS shuffle pattern."), 
		};
	}

	public static byte[] Shuffle(ReadOnlySpan<byte> input, PfsShufflePattern pattern)
	{
		(int Stride, int[] Fields) tuple = Describe(pattern);
		int item = tuple.Stride;
		int[] item2 = tuple.Fields;
		byte[] array = new byte[input.Length];
		if (item == 0)
		{
			input.CopyTo(array);
			return array;
		}
		int num = input.Length / item;
		int num2 = 0;
		int num3 = 0;
		int[] array2 = item2;
		foreach (int num4 in array2)
		{
			for (int j = 0; j < num; j++)
			{
				input.Slice(j * item + num3, num4).CopyTo(array.AsSpan(num2, num4));
				num2 += num4;
			}
			num3 += num4;
		}
		int i = num * item;
		input.Slice(i, input.Length - i).CopyTo(array.AsSpan(num2));
		return array;
	}

	public static byte[] Deshuffle(ReadOnlySpan<byte> input, PfsShufflePattern pattern)
	{
		(int Stride, int[] Fields) tuple = Describe(pattern);
		int item = tuple.Stride;
		int[] item2 = tuple.Fields;
		byte[] array = new byte[input.Length];
		if (item == 0)
		{
			input.CopyTo(array);
			return array;
		}
		int num = input.Length / item;
		int num2 = 0;
		int num3 = 0;
		int[] array2 = item2;
		foreach (int num4 in array2)
		{
			for (int j = 0; j < num; j++)
			{
				input.Slice(num2, num4).CopyTo(array.AsSpan(j * item + num3, num4));
				num2 += num4;
			}
			num3 += num4;
		}
		int start = num * item;
		int i = num2;
		input.Slice(i, input.Length - i).CopyTo(array.AsSpan(start));
		return array;
	}
}
