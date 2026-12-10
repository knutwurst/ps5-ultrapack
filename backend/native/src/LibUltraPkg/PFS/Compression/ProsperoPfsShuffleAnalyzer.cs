// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;
using System.Threading;
using LibUltraPkg.PFS.Compression.Oodle;

namespace LibUltraPkg.PFS.Compression;

internal static class ProsperoPfsShuffleAnalyzer
{
	internal delegate EncodedBlock? Encoder(ReadOnlySpan<byte> input, int level);

	internal static (ProsperoPfsShufflePattern Pattern, EncodedBlock? Encoded) Analyze(ReadOnlySpan<byte> input, int level, int predictionLevel, Encoder encode, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (input.IsEmpty)
		{
			return (Pattern: ProsperoPfsShufflePattern.None, Encoded: null);
		}
		byte[] array = ArrayPool<byte>.Shared.Rent(input.Length);
		byte[] array2 = null;
		try
		{
			EncodedBlock? encodedBlock = encode(input, level);
			int num = StoredSize(encodedBlock, input.Length);
			ProsperoPfsShufflePattern item = ProsperoPfsShufflePattern.None;
			if (num == input.Length)
			{
				encodedBlock = null;
			}
			bool flag = level >= 9 || level == predictionLevel;
			ReadOnlySpan<byte> readOnlySpan = input;
			if (!flag && level <= 3 && input.Length > 65536)
			{
				array2 = ArrayPool<byte>.Shared.Rent(65536);
				for (int i = 0; i < 4; i++)
				{
					int start = (int)((long)(input.Length - 16384) * (long)i / 3) & -16;
					input.Slice(start, 16384).CopyTo(array2.AsSpan(i * 16384));
				}
				readOnlySpan = array2.AsSpan(0, 65536);
			}
			int num2 = ((level >= 8) ? 4 : ((level <= 3) ? 1 : 2));
			Span<ProsperoPfsShufflePattern> span = stackalloc ProsperoPfsShufflePattern[4];
			Span<int> span2 = stackalloc int[4];
			span2.Fill(int.MaxValue);
			int num3 = 0;
			ReadOnlySpan<ProsperoPfsShufflePattern> basicPatterns = ProsperoPfsShuffle.BasicPatterns;
			for (int j = 0; j < basicPatterns.Length; j++)
			{
				ProsperoPfsShufflePattern prosperoPfsShufflePattern = basicPatterns[j];
				if (prosperoPfsShufflePattern == ProsperoPfsShufflePattern.None || !ProsperoPfsShuffle.IsBlockLengthCompatible(prosperoPfsShufflePattern, input.Length))
				{
					continue;
				}
				cancellationToken.ThrowIfCancellationRequested();
				ReadOnlySpan<byte> readOnlySpan2 = (flag ? input : readOnlySpan);
				Span<byte> span3 = array.AsSpan(0, readOnlySpan2.Length);
				ProsperoPfsShuffle.ShufflePfsBlock(readOnlySpan2, span3, prosperoPfsShufflePattern);
				if (readOnlySpan2.SequenceEqual(span3))
				{
					continue;
				}
				EncodedBlock? encodedBlock2 = encode(span3, flag ? level : predictionLevel);
				int num4 = StoredSize(encodedBlock2, readOnlySpan2.Length);
				if (flag)
				{
					if (num4 < num)
					{
						num = num4;
						item = prosperoPfsShufflePattern;
						encodedBlock = encodedBlock2;
					}
					continue;
				}
				int k;
				for (k = 0; k < num3 && (span2[k] < num4 || (span2[k] == num4 && span[k] < prosperoPfsShufflePattern)); k++)
				{
				}
				if (k < num2)
				{
					for (int num5 = Math.Min(num3, num2 - 1); num5 > k; num5--)
					{
						span2[num5] = span2[num5 - 1];
						span[num5] = span[num5 - 1];
					}
					span[k] = prosperoPfsShufflePattern;
					span2[k] = num4;
					num3 = Math.Min(num3 + 1, num2);
				}
			}
			for (int l = 0; l < num3; l++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				Span<byte> span4 = array.AsSpan(0, input.Length);
				ProsperoPfsShuffle.ShufflePfsBlock(input, span4, span[l]);
				if (!input.SequenceEqual(span4))
				{
					EncodedBlock? encodedBlock3 = encode(span4, level);
					int num6 = StoredSize(encodedBlock3, input.Length);
					if (num6 < num)
					{
						num = num6;
						item = span[l];
						encodedBlock = encodedBlock3;
					}
				}
			}
			cancellationToken.ThrowIfCancellationRequested();
			return (Pattern: item, Encoded: encodedBlock);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(array);
			if (array2 != null)
			{
				ArrayPool<byte>.Shared.Return(array2);
			}
		}
	}

	private static int StoredSize(EncodedBlock? encoded, int length)
	{
		if (encoded.HasValue)
		{
			EncodedBlock valueOrDefault = encoded.GetValueOrDefault();
			if (ProsperoCompressedPfsFileWriter.KeepSdkCompressedPayload(valueOrDefault.Payload.Length, length))
			{
				return valueOrDefault.Payload.Length;
			}
		}
		return length;
	}
}
