// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;

namespace LibUltraPkg.PFS.Compression;

public static class ProsperoPfsShuffle
{
	private const int PfsShuffleChunkSize = 65536;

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

	private static readonly ProsperoPfsShufflePattern[] PredictStructCandidates = new ProsperoPfsShufflePattern[6]
	{
		ProsperoPfsShufflePattern.None,
		ProsperoPfsShufflePattern.Shuffle44,
		ProsperoPfsShufflePattern.Shuffle224,
		ProsperoPfsShufflePattern.Shuffle116,
		ProsperoPfsShufflePattern.Shuffle11111111,
		ProsperoPfsShufflePattern.Shuffle26
	};

	private static readonly ProsperoPfsShufflePattern[] PredictBc1Candidates = new ProsperoPfsShufflePattern[2]
	{
		ProsperoPfsShufflePattern.None,
		ProsperoPfsShufflePattern.Shuffle224
	};

	private static readonly ProsperoPfsShufflePattern[] PredictBc2Candidates = new ProsperoPfsShufflePattern[2]
	{
		ProsperoPfsShufflePattern.None,
		ProsperoPfsShufflePattern.Shuffle8224
	};

	private static readonly ProsperoPfsShufflePattern[] PredictBc3Candidates = new ProsperoPfsShufflePattern[2]
	{
		ProsperoPfsShufflePattern.None,
		ProsperoPfsShufflePattern.Shuffle116224
	};

	private static readonly ProsperoPfsShufflePattern[] PredictBc4Candidates = new ProsperoPfsShufflePattern[2]
	{
		ProsperoPfsShufflePattern.None,
		ProsperoPfsShufflePattern.Shuffle116
	};

	private static readonly ProsperoPfsShufflePattern[] PredictBc5Candidates = new ProsperoPfsShufflePattern[2]
	{
		ProsperoPfsShufflePattern.None,
		ProsperoPfsShufflePattern.Shuffle116116
	};

	private static readonly ProsperoPfsShufflePattern[] AllBasicPatterns = new ProsperoPfsShufflePattern[13]
	{
		ProsperoPfsShufflePattern.None,
		ProsperoPfsShufflePattern.Shuffle44,
		ProsperoPfsShufflePattern.Shuffle224,
		ProsperoPfsShufflePattern.Shuffle116,
		ProsperoPfsShufflePattern.Shuffle11111111,
		ProsperoPfsShufflePattern.Shuffle8224,
		ProsperoPfsShufflePattern.Shuffle116224,
		ProsperoPfsShufflePattern.Shuffle116116,
		ProsperoPfsShufflePattern.Shuffle4444,
		ProsperoPfsShufflePattern.Shuffle88,
		ProsperoPfsShufflePattern.Shuffle844,
		ProsperoPfsShufflePattern.Shuffle26,
		ProsperoPfsShufflePattern.Shuffle2626
	};

	internal static ReadOnlySpan<ProsperoPfsShufflePattern> BasicPatterns => AllBasicPatterns;

	public static bool IsPredictive(ProsperoPfsShufflePattern pattern)
	{
		if (pattern >= ProsperoPfsShufflePattern.PredictForStructs)
		{
			return pattern <= ProsperoPfsShufflePattern.PredictForBc5;
		}
		return false;
	}

	internal static ReadOnlySpan<ProsperoPfsShufflePattern> PredictionCandidates(ProsperoPfsShufflePattern pattern)
	{
		return pattern switch
		{
			ProsperoPfsShufflePattern.PredictForStructs => PredictStructCandidates, 
			ProsperoPfsShufflePattern.PredictForBc1 => PredictBc1Candidates, 
			ProsperoPfsShufflePattern.PredictForBc2 => PredictBc2Candidates, 
			ProsperoPfsShufflePattern.PredictForBc3 => PredictBc3Candidates, 
			ProsperoPfsShufflePattern.PredictForBc4 => PredictBc4Candidates, 
			ProsperoPfsShufflePattern.PredictForBc5 => PredictBc5Candidates, 
			_ => throw new ArgumentOutOfRangeException("pattern", pattern, "Not a predictive PFS shuffle alias."), 
		};
	}

	public static (int Stride, int[] Fields) Describe(ProsperoPfsShufflePattern pattern)
	{
		return pattern switch
		{
			ProsperoPfsShufflePattern.None => (Stride: 0, Fields: Array.Empty<int>()), 
			ProsperoPfsShufflePattern.Shuffle44 => (Stride: 8, Fields: Fields44), 
			ProsperoPfsShufflePattern.Shuffle224 => (Stride: 8, Fields: Fields224), 
			ProsperoPfsShufflePattern.Shuffle116 => (Stride: 8, Fields: Fields116), 
			ProsperoPfsShufflePattern.Shuffle11111111 => (Stride: 8, Fields: Fields11111111), 
			ProsperoPfsShufflePattern.Shuffle8224 => (Stride: 16, Fields: Fields8224), 
			ProsperoPfsShufflePattern.Shuffle116224 => (Stride: 16, Fields: Fields116224), 
			ProsperoPfsShufflePattern.Shuffle116116 => (Stride: 16, Fields: Fields116116), 
			ProsperoPfsShufflePattern.Shuffle4444 => (Stride: 16, Fields: Fields4444), 
			ProsperoPfsShufflePattern.Shuffle88 => (Stride: 16, Fields: Fields88), 
			ProsperoPfsShufflePattern.Shuffle844 => (Stride: 16, Fields: Fields844), 
			ProsperoPfsShufflePattern.Shuffle26 => (Stride: 8, Fields: Fields26), 
			ProsperoPfsShufflePattern.Shuffle2626 => (Stride: 16, Fields: Fields2626), 
			_ => throw new ArgumentOutOfRangeException("pattern", pattern, "Undefined PFS shuffle pattern."), 
		};
	}

	public static bool IsBlockLengthCompatible(ProsperoPfsShufflePattern pattern, int blockLength)
	{
		if (blockLength < 0)
		{
			throw new ArgumentOutOfRangeException("blockLength");
		}
		int item = Describe(pattern).Stride;
		if (item != 0)
		{
			return blockLength % item == 0;
		}
		return true;
	}

	public static byte[] Shuffle(ReadOnlySpan<byte> input, ProsperoPfsShufflePattern pattern)
	{
		byte[] array = new byte[input.Length];
		Shuffle(input, array, pattern);
		return array;
	}

	public static void Shuffle(ReadOnlySpan<byte> input, Span<byte> output, ProsperoPfsShufflePattern pattern)
	{
		if (output.Length != input.Length)
		{
			throw new ArgumentException("Shuffle output must have the same length as its input.", "output");
		}
		var (num, array) = Describe(pattern);
		if (num == 0)
		{
			input.CopyTo(output);
			return;
		}
		int num2 = input.Length / num;
		int num3 = 0;
		int num4 = 0;
		int[] array2 = array;
		foreach (int num5 in array2)
		{
			for (int j = 0; j < num2; j++)
			{
				input.Slice(j * num + num4, num5).CopyTo(output.Slice(num3, num5));
				num3 += num5;
			}
			num4 += num5;
		}
		int i = num2 * num;
		ReadOnlySpan<byte> readOnlySpan = input.Slice(i, input.Length - i);
		int num6 = num3;
		readOnlySpan.CopyTo(output.Slice(num6, output.Length - num6));
	}

	public static byte[] Deshuffle(ReadOnlySpan<byte> input, ProsperoPfsShufflePattern pattern)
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

	public static byte[] ShufflePfsBlock(ReadOnlySpan<byte> input, ProsperoPfsShufflePattern pattern)
	{
		byte[] array = new byte[input.Length];
		ShufflePfsBlock(input, array, pattern);
		return array;
	}

	public static void ShufflePfsBlock(ReadOnlySpan<byte> input, Span<byte> output, ProsperoPfsShufflePattern pattern)
	{
		if (output.Length != input.Length)
		{
			throw new ArgumentException("Shuffle output must have the same length as its input.", "output");
		}
		for (int i = 0; i < input.Length; i += 65536)
		{
			int length = Math.Min(65536, input.Length - i);
			Shuffle(input.Slice(i, length), output.Slice(i, length), pattern);
		}
	}

	public static byte[] DeshufflePfsBlock(ReadOnlySpan<byte> input, ProsperoPfsShufflePattern pattern)
	{
		byte[] array = new byte[input.Length];
		for (int i = 0; i < input.Length; i += 65536)
		{
			int length = Math.Min(65536, input.Length - i);
			Deshuffle(input.Slice(i, length), pattern).CopyTo(array, i);
		}
		return array;
	}
}
