// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace LibUltraPkg.PFS.Compression.Oodle;

internal static class OodleKrakenEncoder
{
	private readonly struct Command(int litStart, int litLen, int distance, int matchLen, int offsIndex)
	{
		public readonly int LitStart = litStart;

		public readonly int LitLen = litLen;

		public readonly int Distance = distance;

		public readonly int MatchLen = matchLen;

		public readonly int OffsIndex = offsIndex;
	}

	private readonly record struct EncodedChunk(byte[] Payload, int LiteralMode);

	private readonly struct EncodedSubChunk(byte[]? payload, KrakenSubChunkForm form, int litMode)
	{
		public readonly byte[]? Payload = payload;

		public readonly KrakenSubChunkForm Form = form;

		public readonly int LitMode = litMode;
	}

	private readonly struct Cand(int len, int dist, int idx)
	{
		public readonly int Len = len;

		public readonly int Dist = dist;

		public readonly int Idx = idx;

		public bool Valid => Idx >= 0;

		public int Value
		{
			get
			{
				if (Idx >= 0)
				{
					return Len * 4 - ((Idx >= 3) ? (BitLen((uint)Dist) + 2) : 0);
				}
				return -1073741824;
			}
		}
	}

	private struct Arrival
	{
		public int Cost;

		public int R0;

		public int R1;

		public int R2;

		public int Ml;

		public int Lrl;

		public int Src;

		public int Idx;

		public int Dist;

		public int ContLrl;

		public int ContMl;
	}

	private sealed class Ctmf
	{
		private const uint Mul4 = 3081069667u;

		private const ulong Mul8 = 14923729446382167139uL;

		private const int Ways = 16;

		private const uint PosMask = 67108863u;

		private const uint CheckMask = 4227858432u;

		private readonly int _bits;

		private readonly int _ways;

		private readonly int _maskA;

		private readonly int _shiftB;

		private readonly uint[] _table;

		public Ctmf(int bits, int dataLength)
		{
			_bits = bits & 0x1F;
			if (_bits < 5)
			{
				_bits = 5;
			}
			_ways = ((CtmfWaysOverride > 0) ? CtmfWaysOverride : 16);
			_maskA = (1 << _bits) - 16;
			_shiftB = 64 - _bits;
			_table = new uint[(1 << _bits) + 64];
		}

		private static uint Read32(ReadOnlySpan<byte> d, int p)
		{
			uint num = 0u;
			int length = d.Length;
			for (int i = 0; i < 4; i++)
			{
				int num2 = p + i;
				if ((uint)num2 < (uint)length)
				{
					num |= (uint)(d[num2] << 8 * i);
				}
			}
			return num;
		}

		private static ulong Read64(ReadOnlySpan<byte> d, int p)
		{
			ulong num = 0uL;
			int length = d.Length;
			for (int i = 0; i < 8; i++)
			{
				int num2 = p + i;
				if ((uint)num2 < (uint)length)
				{
					num |= (ulong)d[num2] << 8 * i;
				}
			}
			return num;
		}

		private static uint Rotl32(uint v, int r)
		{
			r &= 0x1F;
			if (r != 0)
			{
				return (v << r) | (v >> 32 - r);
			}
			return v;
		}

		private uint Hash1(ReadOnlySpan<byte> d, int p)
		{
			return Rotl32(Read32(d, p) * 3081069667u, _bits);
		}

		private int RowA(uint h1)
		{
			return (int)h1 & _maskA;
		}

		private int RowB(ReadOnlySpan<byte> d, int p)
		{
			return (int)((long)Read64(d, p) * -3523014627327384477L >>> _shiftB) & -16;
		}

		public void Insert(ReadOnlySpan<byte> d, int p)
		{
			uint num = Hash1(d, p);
			uint entry = (uint)(p & 0x3FFFFFF) | (num & 0xFC000000u);
			InsertRow(RowA(num), entry);
			InsertRow(RowB(d, p), entry);
		}

		private void InsertRow(int row, uint entry)
		{
			uint[] table = _table;
			for (int num = 15; num > 0; num--)
			{
				table[row + num] = table[row + num - 1];
			}
			table[row] = entry;
		}

		public int Query(ReadOnlySpan<byte> d, int pos, int matchLimit, Span<int> outLen, Span<int> outDist)
		{
			int n = 0;
			uint num = Hash1(d, pos);
			uint check = num & 0xFC000000u;
			if (!CtmfRowAOff)
			{
				int prevml = 0;
				n = ScanRow(d, pos, matchLimit, RowA(num), check, ref prevml, outLen, outDist, n);
			}
			int prevml2 = 0;
			return ScanRow(d, pos, matchLimit, RowB(d, pos), check, ref prevml2, outLen, outDist, n);
		}

		private int ScanRow(ReadOnlySpan<byte> d, int pos, int matchLimit, int row, uint check, ref int prevml, Span<int> outLen, Span<int> outDist, int n)
		{
			uint[] table = _table;
			for (int i = 0; i < 16; i++)
			{
				uint num = table[row + i];
				if ((num & 0xFC000000u) != check)
				{
					continue;
				}
				int num2 = (int)(num & 0x3FFFFFF);
				int num3 = ((pos - 1 - num2) & 0x3FFFFFF) + 1;
				if (num3 < 8 || num3 > pos)
				{
					continue;
				}
				int num4 = pos - num3;
				if (Read32(d, num4) != Read32(d, pos))
				{
					continue;
				}
				int num5 = MatchLength(d, num4, pos, matchLimit);
				if (num5 > prevml)
				{
					if (n < outLen.Length)
					{
						outLen[n] = num5;
						outDist[n] = num3;
						n++;
					}
					prevml = num5;
				}
			}
			return n;
		}
	}

	private const int ChunkMax = 131072;

	private const int MinChunk = 128;

	private const int TinyChunk = 32;

	private const int MinMatch = 4;

	private const int MinRepMatch = 2;

	private const int MinDistance = 8;

	private const int LiteralTail = 8;

	private const int NoMatchZone = 16;

	private const int MaxMatch = 271;

	private const int MaxArrayLength = 262143;

	private const int MaxChainWalk = 128;

	[ThreadStatic]
	private static int ActiveCompressionLevel;

	[ThreadStatic]
	private static bool HasActiveCompressionLevel;

	private const int HashBits = 17;

	private const int HashSize = 131072;

	private const byte CtrlExcessMode = 128;

	private const int MaxEscapes = 512;

	private const int ConstantRunArrayLength = 8;

	[ThreadStatic]
	internal static int[]? MatchTable;

	private const float ArrayLambda = 0.04f;

	private const float ArrayCompressedBias = 5f;

	private const int RawArrayHeader = 3;

	private const int MinEntropyArray = 32;

	private static readonly int[] NormalMatchOffsetThreshold = new int[6] { 0, 0, 0, 16384, 131072, 1048576 };

	internal static bool UseOptimalParse = false;

	internal static bool ProductionOptimalSingleChunk = true;

	internal static int ProductionOptimalMaxBlock = 4096;

	internal static bool ProductionWindowedOptimal = true;

	internal static int ProductionOptimalWindowedMaxBlock = 262144;

	internal static bool UseCtmfFinder = true;

	internal static int CtmfWaysOverride = 0;

	internal static bool UseChainUnion = false;

	internal static bool UseLrmSupplement = false;

	internal static bool UseSuffixTrieFinder = true;

	internal static bool CtmfRowAOff = false;

	internal static int CtmfBitsOverride = 0;

	[ThreadStatic]
	internal static int GreedyMmlOverride;

	[ThreadStatic]
	internal static int GreedyHashBytesOverride;

	internal static bool UseFaef0 = true;

	[ThreadStatic]
	internal static bool UseExactGreedy;

	[ThreadStatic]
	internal static bool UseSeedDecay = false;

	[ThreadStatic]
	internal static bool UseDpMml3;

	private const int DpMml3 = 3;

	[ThreadStatic]
	internal static bool UseSublenGate = false;

	internal static bool UseLrlExitGate = true;

	private const bool UseLongMatchSkip = true;

	internal static bool UseReanchorTie;

	internal static bool UseRepFrontierGate;

	private const int SublenFillThreshold = 128;

	[ThreadStatic]
	internal static bool UseTieBreakLast = false;

	[ThreadStatic]
	internal static bool UseWindowedParse = false;

	[ThreadStatic]
	internal static bool UseFrontierGate;

	[ThreadStatic]
	internal static int DpMaxReached;

	private const int WindowCommitStride = 256;

	private const int WindowLookahead = 4096;

	[ThreadStatic]
	internal static bool UseTinyOffsetRemap = false;

	private static readonly int[] RoundUpTinyTable = new int[8] { 0, 8, 8, 9, 8, 10, 12, 14 };

	[ThreadStatic]
	internal static int[]? CarriedPassinfo;

	[ThreadStatic]
	internal static int CarriedLitMode;

	[ThreadStatic]
	internal static int[]? PendingCarryPassinfo;

	[ThreadStatic]
	internal static int SeedDecayBaseOverride;

	private static int ChainWalkLimit
	{
		get
		{
			if (!HasActiveCompressionLevel)
			{
				return 128;
			}
			int activeCompressionLevel = ActiveCompressionLevel;
			return (activeCompressionLevel <= -4) ? 4 : (activeCompressionLevel switch
			{
				-3 => 8, 
				-2 => 16, 
				-1 => 32, 
				0 => 48, 
				1 => 64, 
				2 => 80, 
				3 => 96, 
				_ => 128, 
			});
		}
	}

	internal static int SeedDecayBase
	{
		get
		{
			if (SeedDecayBaseOverride == 0)
			{
				return 1;
			}
			return SeedDecayBaseOverride;
		}
	}

	public static EncodedBlock? EncodeBlock(ReadOnlySpan<byte> data)
	{
		return EncodeBlock(data, useHuffmanArrays: false);
	}

	public static EncodedBlock? EncodeBlock(ReadOnlySpan<byte> data, bool useHuffmanArrays, int compressionLevel)
	{
		return EncodeBlock(data, useHuffmanArrays, compressionLevel, allowSubLiterals: true, allowStoredHalves: true);
	}

	public static EncodedBlock? EncodeBlock(ReadOnlySpan<byte> data, bool useHuffmanArrays, int compressionLevel, bool allowSubLiterals, bool allowStoredHalves)
	{
		if ((compressionLevel < -4 || compressionLevel > 9) ? true : false)
		{
			throw new ArgumentOutOfRangeException("compressionLevel");
		}
		int activeCompressionLevel = ActiveCompressionLevel;
		bool hasActiveCompressionLevel = HasActiveCompressionLevel;
		ActiveCompressionLevel = compressionLevel;
		HasActiveCompressionLevel = true;
		try
		{
			return EncodeBlockCore(data, useHuffmanArrays && compressionLevel >= 0, allowSubLiterals, allowStoredHalves);
		}
		finally
		{
			ActiveCompressionLevel = activeCompressionLevel;
			HasActiveCompressionLevel = hasActiveCompressionLevel;
		}
	}

	public static EncodedBlock? EncodeBlock(ReadOnlySpan<byte> data, bool useHuffmanArrays)
	{
		return EncodeBlockCore(data, useHuffmanArrays, allowSubLiterals: true, allowStoredHalves: true);
	}

	private static EncodedBlock? EncodeBlockCore(ReadOnlySpan<byte> data, bool useHuffmanArrays, bool allowSubLiterals, bool allowStoredHalves)
	{
		int length = data.Length;
		if (length < 128)
		{
			return null;
		}
		if (length > 262144)
		{
			return null;
		}
		int[] array = ArrayPool<int>.Shared.Rent(131072);
		int[] array2 = ArrayPool<int>.Shared.Rent(length);
		try
		{
			array.AsSpan(0, 131072).Fill(-1);
			array2.AsSpan(0, length).Clear();
			return EncodeBlockWithWorkspace(data, useHuffmanArrays, allowSubLiterals, allowStoredHalves, array, array2);
		}
		finally
		{
			ArrayPool<int>.Shared.Return(array);
			ArrayPool<int>.Shared.Return(array2);
		}
	}

	private static EncodedBlock? EncodeBlockWithWorkspace(ReadOnlySpan<byte> data, bool useHuffmanArrays, bool allowSubLiterals, bool allowStoredHalves, int[] head, int[] prev)
	{
		int length = data.Length;
		int[] matchTable = MatchTable;
		int[] array = (MatchTable = ((!HasActiveCompressionLevel || ActiveCompressionLevel >= 7) ? BuildMatchTable(data) : null));
		CarriedPassinfo = null;
		CarriedLitMode = -1;
		PendingCarryPassinfo = null;
		try
		{
			int num = ((length < 131072) ? length : 131072);
			bool blockConstant = IsConstantRun(data);
			EncodedSubChunk encodedSubChunk = EncodeSubChunk(data, head, prev, 0, num, isFirst: true, useHuffmanArrays, allowSubLiterals, blockConstant);
			if (encodedSubChunk.Payload == null)
			{
				return null;
			}
			if (num == length)
			{
				if (encodedSubChunk.Form == KrakenSubChunkForm.Verbatim || encodedSubChunk.Payload.Length >= length)
				{
					return null;
				}
				return new EncodedBlock(encodedSubChunk.Payload, multiChunk: false, encodedSubChunk.Payload.Length, encodedSubChunk.LitMode, 1, encodedSubChunk.Form, KrakenSubChunkForm.Verbatim);
			}
			EncodedSubChunk encodedSubChunk2 = EncodeSubChunk(data, head, prev, num, length, isFirst: false, useHuffmanArrays, allowSubLiterals, blockConstant);
			if (encodedSubChunk2.Payload == null)
			{
				return null;
			}
			if (encodedSubChunk.Form == KrakenSubChunkForm.Verbatim && encodedSubChunk2.Form == KrakenSubChunkForm.Verbatim)
			{
				return null;
			}
			if (!allowStoredHalves && (encodedSubChunk.Form == KrakenSubChunkForm.Verbatim || encodedSubChunk2.Form == KrakenSubChunkForm.Verbatim))
			{
				return null;
			}
			if (encodedSubChunk.Payload.Length > 131072)
			{
				return null;
			}
			byte[] array2 = new byte[encodedSubChunk.Payload.Length + encodedSubChunk2.Payload.Length];
			Buffer.BlockCopy(encodedSubChunk.Payload, 0, array2, 0, encodedSubChunk.Payload.Length);
			Buffer.BlockCopy(encodedSubChunk2.Payload, 0, array2, encodedSubChunk.Payload.Length, encodedSubChunk2.Payload.Length);
			if (array2.Length >= length)
			{
				return null;
			}
			return new EncodedBlock(array2, multiChunk: true, encodedSubChunk.Payload.Length, encodedSubChunk.LitMode, encodedSubChunk2.LitMode, encodedSubChunk.Form, encodedSubChunk2.Form);
		}
		finally
		{
			MatchTable = matchTable;
			if (array != null)
			{
				ArrayPool<int>.Shared.Return(array);
			}
			CarriedPassinfo = null;
			CarriedLitMode = -1;
			PendingCarryPassinfo = null;
		}
	}

	private static float CopyDecodeTime(int length)
	{
		return (float)length * 0.0625f;
	}

	private static float WholeChunkDeadline(int length)
	{
		return (float)length * 0.57f - 50f;
	}

	private static EncodedSubChunk EncodeSubChunk(ReadOnlySpan<byte> data, int[] head, int[] prev, int chunkStart, int chunkEnd, bool isFirst, bool useHuffmanArrays, bool allowSubLiterals, bool blockConstant)
	{
		int num = chunkEnd - chunkStart;
		ReadOnlySpan<byte> chunk = data.Slice(chunkStart, num);
		if (blockConstant)
		{
			if (num <= 8)
			{
				return new EncodedSubChunk(chunk.ToArray(), KrakenSubChunkForm.Verbatim, 1);
			}
			return new EncodedSubChunk(ConstantRunArray(chunk[0], num), KrakenSubChunkForm.BareEntropy, 1);
		}
		if (num < 32)
		{
			return new EncodedSubChunk(chunk.ToArray(), KrakenSubChunkForm.Verbatim, 1);
		}
		if (IsConstantRun(chunk))
		{
			return new EncodedSubChunk(ConstantRunArray(chunk[0], num), KrakenSubChunkForm.BareEntropy, 1);
		}
		float num2 = (float)num + 3f + 0.04f * CopyDecodeTime(num);
		byte[] array = null;
		int litMode = 1;
		float num3 = float.MaxValue;
		if (num > 128)
		{
			EncodedChunk? encodedChunk = EncodeChunk(data, head, prev, chunkStart, chunkEnd, isFirst, useHuffmanArrays, allowSubLiterals, out var score, allowOptimal: true);
			if (encodedChunk.HasValue)
			{
				EncodedChunk valueOrDefault = encodedChunk.GetValueOrDefault();
				if (valueOrDefault.Payload.Length < num)
				{
					array = valueOrDefault.Payload;
					litMode = valueOrDefault.LiteralMode;
					num3 = score + 3f;
					goto IL_00ed;
				}
			}
			array = null;
		}
		goto IL_00ed;
		IL_00ed:
		float budget = ((num3 < num2) ? num3 : num2);
		float score2 = float.MaxValue;
		byte[] array2 = (useHuffmanArrays ? TryWholeChunkArray(chunk, budget, out score2) : null);
		if (array != null && num3 < num2 && num3 <= score2)
		{
			return new EncodedSubChunk(array, KrakenSubChunkForm.Lz, litMode);
		}
		if (array2 == null || num2 <= score2)
		{
			return new EncodedSubChunk(chunk.ToArray(), KrakenSubChunkForm.Verbatim, 1);
		}
		return new EncodedSubChunk(array2, KrakenSubChunkForm.BareEntropy, 1);
	}

	private static bool IsConstantRun(ReadOnlySpan<byte> chunk)
	{
		byte b = chunk[0];
		for (int i = 1; i < chunk.Length; i++)
		{
			if (chunk[i] != b)
			{
				return false;
			}
		}
		return true;
	}

	private static byte[] ConstantRunArray(byte value, int length)
	{
		return KrakenHuffmanArrayEncoder.BuildSingleSymbolArray(value, length);
	}

	private static byte[]? TryWholeChunkArray(ReadOnlySpan<byte> chunk, float budget, out float score)
	{
		score = float.MaxValue;
		int length = chunk.Length;
		KrakenHuffmanArrayEncoder.Prepared prepared = KrakenHuffmanArrayEncoder.Prepare(chunk, out var cost);
		if (prepared == null)
		{
			return null;
		}
		if (prepared.SingleSymbol)
		{
			float num = 0.04f * CopyDecodeTime(length) + 8f;
			if (num >= ((budget < (float)(length + 3)) ? budget : ((float)(length + 3))))
			{
				return null;
			}
			score = num;
			return KrakenHuffmanArrayEncoder.Finish(chunk, prepared);
		}
		float num2 = ArrayDecodeTime(length, cost.NonZeroSymbols, cost.AlphabetRuns, (float)cost.CodeLengthBits / (float)length);
		if (num2 > WholeChunkDeadline(length))
		{
			return null;
		}
		float num3 = ((budget < (float)(length + 3)) ? budget : ((float)(length + 3)));
		float num4 = 0.04f * num2 + 5f;
		if ((float)((cost.CodeLengthBits + 7 >> 3) + 13 + cost.HeaderBytes) + num4 >= num3)
		{
			return null;
		}
		byte[] array = KrakenHuffmanArrayEncoder.Finish(chunk, prepared);
		if (array == null || array.Length >= length)
		{
			return null;
		}
		score = (float)array.Length + num4;
		if (!(score < (float)(length + 3)))
		{
			return null;
		}
		return array;
	}

	private static int[] BuildMatchTable(ReadOnlySpan<byte> data)
	{
		int num = checked(Math.Max(1, data.Length) * 8);
		int[] array = ArrayPool<int>.Shared.Rent(num);
		try
		{
			array.AsSpan(0, num).Clear();
			using KrakenSuffixTrieMatcher krakenSuffixTrieMatcher = new KrakenSuffixTrieMatcher(data);
			krakenSuffixTrieMatcher.Run(array);
			return array;
		}
		catch
		{
			ArrayPool<int>.Shared.Return(array);
			throw;
		}
	}

	private static EncodedChunk? EncodeChunk(ReadOnlySpan<byte> data, int[] head, int[] prev, int chunkStart, int chunkEnd, bool withSeed, bool useHuffmanArrays, bool allowSubLiterals, out float score, bool allowOptimal = false)
	{
		score = float.MaxValue;
		int matchLimit = chunkEnd - 8;
		int matchStartLimit = chunkEnd - 16;
		int num = (withSeed ? (chunkStart + 8) : chunkStart);
		if (withSeed)
		{
			for (int i = chunkStart; i < num; i++)
			{
				Insert(data, i, head, prev);
			}
		}
		bool flag = MatchTable != null;
		bool flag2 = (flag & allowOptimal) && ProductionOptimalSingleChunk && chunkEnd - chunkStart <= ProductionOptimalMaxBlock;
		int num2 = chunkEnd - chunkStart;
		bool flag3 = (flag & allowOptimal) && ProductionWindowedOptimal && num2 > ProductionOptimalMaxBlock && num2 <= ProductionOptimalWindowedMaxBlock;
		List<Command> list;
		if (flag && (UseOptimalParse | flag2 | flag3))
		{
			bool useDpMml = UseDpMml3;
			bool useWindowedParse = UseWindowedParse;
			bool useFrontierGate = UseFrontierGate;
			bool useTinyOffsetRemap = UseTinyOffsetRemap;
			UseDpMml3 = true;
			if (flag3 && !UseOptimalParse)
			{
				UseWindowedParse = true;
				UseFrontierGate = false;
				UseTinyOffsetRemap = true;
			}
			try
			{
				list = ParseOptimal(data, head, prev, num, num, matchLimit, matchStartLimit, chunkStart, chunkEnd, withSeed, useHuffmanArrays, allowSubLiterals);
			}
			finally
			{
				UseDpMml3 = useDpMml;
				UseWindowedParse = useWindowedParse;
				UseFrontierGate = useFrontierGate;
				UseTinyOffsetRemap = useTinyOffsetRemap;
			}
		}
		else
		{
			list = Parse(data, head, prev, num, num, matchLimit, matchStartLimit);
		}
		if (list.Count == 0)
		{
			return null;
		}
		byte[] array = EmitChunkFromCommands(data, list, chunkStart, chunkEnd, withSeed, useHuffmanArrays, (!allowSubLiterals) ? 1 : (-1), out var chosenLitMode, out score);
		if (PendingCarryPassinfo != null && array != null)
		{
			CarriedPassinfo = PendingCarryPassinfo;
			CarriedLitMode = chosenLitMode;
		}
		PendingCarryPassinfo = null;
		if (array != null)
		{
			return new EncodedChunk(array, chosenLitMode);
		}
		return null;
	}

	private static byte[]? EmitChunkFromCommands(ReadOnlySpan<byte> data, List<Command> commands, int chunkStart, int chunkEnd, bool withSeed, bool useHuffmanArrays, int litMode, out int chosenLitMode)
	{
		float score;
		return EmitChunkFromCommands(data, commands, chunkStart, chunkEnd, withSeed, useHuffmanArrays, litMode, out chosenLitMode, out score);
	}

	private static byte[]? EmitChunkFromCommands(ReadOnlySpan<byte> data, List<Command> commands, int chunkStart, int chunkEnd, bool withSeed, bool useHuffmanArrays, int litMode, out int chosenLitMode, out float score)
	{
		chosenLitMode = 1;
		score = 0f;
		int num = chunkEnd - 16;
		foreach (Command command in commands)
		{
			if (command.MatchLen > 0 && command.LitStart + command.LitLen > num)
			{
				return null;
			}
		}
		List<byte> list = new List<byte>(chunkEnd - chunkStart);
		List<byte> list2 = new List<byte>(chunkEnd - chunkStart);
		BuildLiteralStreams(data, commands, chunkEnd, list, list2);
		List<byte> list3 = new List<byte>();
		List<byte> list4 = new List<byte>();
		List<byte> packedLitLen = new List<byte>();
		KrakenBitWriter krakenBitWriter = new KrakenBitWriter();
		KrakenBitWriter krakenBitWriter2 = new KrakenBitWriter();
		List<uint> escapeValues = new List<uint>();
		int num2 = 0;
		foreach (Command command2 in commands)
		{
			if (command2.MatchLen != 0)
			{
				int litLen = command2.LitLen;
				int num3 = ((litLen >= 3) ? 3 : litLen);
				int num4 = ((command2.MatchLen <= 16) ? (command2.MatchLen - 2) : 15);
				list3.Add((byte)((command2.OffsIndex << 6) | (num4 << 2) | num3));
				if (num3 == 3)
				{
					EmitLen(litLen - 3);
				}
				if (command2.OffsIndex == 3)
				{
					byte item = (((num2 & 1) == 0) ? krakenBitWriter.WriteDistance(command2.Distance) : krakenBitWriter2.WriteDistance(command2.Distance));
					list4.Add(item);
					num2++;
				}
				if (num4 == 15)
				{
					EmitLen(command2.MatchLen - 17);
				}
			}
		}
		if (escapeValues.Count > 512)
		{
			return null;
		}
		if (list.Count > 262143 || list3.Count > 262143 || list4.Count > 262143 || packedLitLen.Count > 262143)
		{
			return null;
		}
		chosenLitMode = ((litMode >= 0) ? litMode : ChooseLitMode(list, list2, useHuffmanArrays));
		List<byte> array = ((chosenLitMode == 0) ? list2 : list);
		byte[] collection = krakenBitWriter.ToBytes();
		byte[] array2 = krakenBitWriter2.ToBytes();
		List<byte> list5 = new List<byte>(chunkEnd - chunkStart);
		if (withSeed)
		{
			for (int i = 0; i < 8; i++)
			{
				list5.Add(data[chunkStart + i]);
			}
		}
		KrakenBitWriter krakenBitWriter3 = new KrakenBitWriter();
		KrakenBitWriter krakenBitWriter4 = new KrakenBitWriter();
		for (int j = 0; j < escapeValues.Count; j++)
		{
			if ((j & 1) == 0)
			{
				krakenBitWriter3.WriteLength(escapeValues[j]);
			}
			else
			{
				krakenBitWriter4.WriteLength(escapeValues[j]);
			}
		}
		byte[] array3 = krakenBitWriter3.ToBytes();
		byte[] array4 = krakenBitWriter4.ToBytes();
		int num5 = array3.Length + array4.Length;
		if (num5 > 8191)
		{
			return null;
		}
		if (num5 <= 31)
		{
			list5.Add((byte)(0x80 | num5));
		}
		else
		{
			list5.Add((byte)(0xA0 | (num5 & 0x1F)));
			list5.Add((byte)((num5 >> 5) - 1));
		}
		int count = list5.Count;
		score += WriteArray(list5, array, useHuffmanArrays);
		score += WriteArray(list5, list3, useHuffmanArrays);
		score += WriteArray(list5, list4, useHuffmanArrays);
		score += WriteArray(list5, packedLitLen, useHuffmanArrays);
		int num6 = list5.Count - count;
		list5.AddRange(collection);
		for (int num7 = array2.Length - 1; num7 >= 0; num7--)
		{
			list5.Add(array2[num7]);
		}
		list5.AddRange(array3);
		for (int num8 = array4.Length - 1; num8 >= 0; num8--)
		{
			list5.Add(array4[num8]);
		}
		score += list5.Count - num6;
		return list5.ToArray();
		void EmitLen(int packedValue)
		{
			if (packedValue < 255)
			{
				packedLitLen.Add((byte)packedValue);
			}
			else
			{
				packedLitLen.Add(byte.MaxValue);
				escapeValues.Add((uint)(packedValue - 255));
			}
		}
	}

	private static void WriteRawArray(List<byte> outBuf, List<byte> array)
	{
		int count = array.Count;
		outBuf.Add((byte)((count >> 16) & 0xFF));
		outBuf.Add((byte)((count >> 8) & 0xFF));
		outBuf.Add((byte)(count & 0xFF));
		outBuf.AddRange(array);
	}

	private static void BuildLiteralStreams(ReadOnlySpan<byte> data, List<Command> commands, int chunkEnd, List<byte> litRaw, List<byte> litSub)
	{
		int num = -8;
		foreach (Command command2 in commands)
		{
			for (int i = 0; i < command2.LitLen; i++)
			{
				int num2 = command2.LitStart + i;
				litRaw.Add(data[num2]);
				litSub.Add((byte)(data[num2] - data[num2 + num]));
			}
			if (command2.MatchLen > 0)
			{
				num = -command2.Distance;
			}
		}
		Command command = commands[commands.Count - 1];
		for (int j = command.LitStart + command.LitLen + command.MatchLen; j < chunkEnd; j++)
		{
			litRaw.Add(data[j]);
			litSub.Add((byte)(data[j] - data[j + num]));
		}
	}

	internal static int ChooseLitMode(List<byte> litRaw, List<byte> litSub, bool useHuffmanArrays)
	{
		int count = litSub.Count;
		if (count < 32)
		{
			return 1;
		}
		float budget = float.MaxValue;
		PutArray(litSub, useHuffmanArrays, ref budget, out byte[] entropyForm, out int writtenLength);
		if (writtenLength >= count)
		{
			return 1;
		}
		int writtenLength2;
		return PutArray(litRaw, useHuffmanArrays, ref budget, out entropyForm, out writtenLength2) ? 1 : 0;
	}

	private static int LitModeForParse(ReadOnlySpan<byte> data, List<Command> commands, int chunkEnd, bool useHuffmanArrays)
	{
		if (commands.Count == 0)
		{
			return 1;
		}
		List<byte> litRaw = new List<byte>(chunkEnd);
		List<byte> litSub = new List<byte>(chunkEnd);
		BuildLiteralStreams(data, commands, chunkEnd, litRaw, litSub);
		return ChooseLitMode(litRaw, litSub, useHuffmanArrays);
	}

	private static float ArrayDecodeTime(int length, int nonZeroSymbols, int alphabetRuns, float averageBits)
	{
		float num = averageBits - 6f;
		return ((num <= 0f) ? 0.25f : ((num >= 1f) ? 0.375f : (0.25f + num * 0.125f))) * (float)length + 20f + (float)nonZeroSymbols * 1f + (float)alphabetRuns * 4f;
	}

	private static bool PutArray(List<byte> array, bool useHuffman, ref float budget, out byte[]? entropyForm, out int writtenLength)
	{
		entropyForm = null;
		int count = array.Count;
		float num = count + 3;
		float num2 = ((budget < num) ? budget : num);
		if (useHuffman && count > 32)
		{
			Span<byte> span = CollectionsMarshal.AsSpan(array);
			KrakenHuffmanArrayEncoder.Prepared prepared = KrakenHuffmanArrayEncoder.Prepare(span, out var cost);
			if (prepared != null && prepared.SingleSymbol)
			{
				float num3 = 0.04f * CopyDecodeTime(count) + 8f;
				if (num3 < num2)
				{
					budget = num3;
					entropyForm = KrakenHuffmanArrayEncoder.Finish(span, prepared);
					writtenLength = 8;
					return true;
				}
				prepared = null;
			}
			if (prepared != null)
			{
				float num4 = ArrayDecodeTime(count, cost.NonZeroSymbols, cost.AlphabetRuns, (float)cost.CodeLengthBits / (float)count);
				float num5 = 0.04f * num4 + 5f;
				if ((float)((cost.CodeLengthBits + 7 >> 3) + 13 + cost.HeaderBytes) + num5 < num2)
				{
					byte[] array2 = KrakenHuffmanArrayEncoder.Finish(span, prepared);
					if (array2 != null)
					{
						float num6 = (float)array2.Length + num5;
						if (num6 < num)
						{
							budget = num6;
							entropyForm = array2;
							writtenLength = array2.Length;
							return true;
						}
					}
				}
			}
		}
		if (budget <= num)
		{
			writtenLength = 0;
			return false;
		}
		budget = num;
		writtenLength = count + 3;
		return true;
	}

	private static int EncodedArraySize(List<byte> array, bool useHuffman)
	{
		float budget = float.MaxValue;
		PutArray(array, useHuffman, ref budget, out byte[] _, out int writtenLength);
		return writtenLength;
	}

	private static float WriteArray(List<byte> outBuf, List<byte> array, bool useHuffman)
	{
		float budget = float.MaxValue;
		PutArray(array, useHuffman, ref budget, out byte[] entropyForm, out int _);
		if (entropyForm != null)
		{
			outBuf.AddRange(entropyForm);
		}
		else
		{
			WriteRawArray(outBuf, array);
		}
		return budget;
	}

	private static List<Command> Parse(ReadOnlySpan<byte> data, int[] head, int[] prev, int startPos, int litStart0, int matchLimit, int matchStartLimit)
	{
		bool flag = !UseExactGreedy;
		List<Command> list = new List<Command>();
		int num = litStart0;
		int num2 = startPos;
		int r = 8;
		int r2 = 8;
		int r3 = 8;
		int inserted = startPos;
		while (num2 <= matchStartLimit)
		{
			if (flag)
			{
				inserted = InsertUpTo(data, head, prev, inserted, num2);
			}
			Cand cand = (UseExactGreedy ? FindMatchExact(data, num2, head, prev, matchLimit, r, r2, r3, num2 - num) : FindMatch(data, num2, head, prev, matchLimit, r, r2, r3));
			if (!cand.Valid)
			{
				num2++;
				continue;
			}
			while (num2 + 1 <= matchStartLimit)
			{
				if (flag)
				{
					inserted = InsertUpTo(data, head, prev, inserted, num2 + 1);
				}
				Cand cand2 = (UseExactGreedy ? FindMatchExact(data, num2 + 1, head, prev, matchLimit, r, r2, r3, num2 + 1 - num) : FindMatch(data, num2 + 1, head, prev, matchLimit, r, r2, r3));
				if (cand2.Value - cand.Value - 4 >= 1)
				{
					num2++;
					cand = cand2;
					continue;
				}
				if (num2 + 2 > matchStartLimit)
				{
					break;
				}
				if (flag)
				{
					inserted = InsertUpTo(data, head, prev, inserted, num2 + 2);
				}
				Cand cand3 = (UseExactGreedy ? FindMatchExact(data, num2 + 2, head, prev, matchLimit, r, r2, r3, num2 + 2 - num) : FindMatch(data, num2 + 2, head, prev, matchLimit, r, r2, r3));
				if (cand3.Value - cand.Value - 4 < 4)
				{
					break;
				}
				num2 += 2;
				cand = cand3;
			}
			int num3 = cand.Idx;
			if (num3 == 0 && num2 == startPos && r == 8 && r2 == r)
			{
				num3 = 1;
			}
			list.Add(new Command(num, num2 - num, cand.Dist, cand.Len, num3));
			UpdateRecent(ref r, ref r2, ref r3, num3, cand.Dist);
			int num4 = num2 + cand.Len;
			if (flag)
			{
				inserted = InsertUpTo(data, head, prev, inserted, Math.Min(num4, matchStartLimit + 1));
			}
			num2 = num4;
			num = num4;
		}
		return list;
	}

	private static int BitLen(uint v)
	{
		if (v != 0)
		{
			return 32 - BitOperations.LeadingZeroCount(v);
		}
		return 0;
	}

	private static Cand FindMatch(ReadOnlySpan<byte> data, int pos, int[] head, int[] prev, int matchLimit, int r0, int r1, int r2)
	{
		int num = RepMatchLength(data, pos, r0, matchLimit);
		int num2 = RepMatchLength(data, pos, r1, matchLimit);
		int num3 = RepMatchLength(data, pos, r2, matchLimit);
		int num4 = num;
		int num5 = 0;
		if (num2 > num4)
		{
			num4 = num2;
			num5 = 1;
		}
		if (num3 > num4)
		{
			num4 = num3;
			num5 = 2;
		}
		int num6 = ((GreedyMmlOverride > 0) ? GreedyMmlOverride : 4);
		int num7 = 0;
		int dist = 0;
		int num8 = -1073741824;
		uint num9 = Hash(data, pos);
		int num10 = head[num9];
		int num11 = 0;
		while (num10 >= 0 && num11 < ChainWalkLimit)
		{
			int num12 = pos - num10;
			if (num12 >= 8)
			{
				int num13 = MatchLength(data, num10, pos, matchLimit);
				if (num13 >= num6)
				{
					int num14 = num13 * 4 - (BitLen((uint)num12) + 2);
					if (num14 > num8)
					{
						num8 = num14;
						num7 = num13;
						dist = num12;
					}
				}
			}
			num10 = prev[num10];
			num11++;
		}
		bool flag = num4 >= 2;
		bool flag2 = num7 >= num6;
		int num15 = (flag ? (num4 * 4) : (-1073741824));
		int num16 = (flag2 ? num8 : (-1073741824));
		if (!flag && !flag2)
		{
			return new Cand(0, 0, -1);
		}
		if (num15 >= num16)
		{
			return new Cand(num4, num5 switch
			{
				1 => r1, 
				0 => r0, 
				_ => r2, 
			}, num5);
		}
		return new Cand(num7, dist, 3);
	}

	private static Cand FindMatchExact(ReadOnlySpan<byte> data, int pos, int[] head, int[] prev, int matchLimit, int r0, int r1, int r2, int lrl)
	{
		int num = RepExtendMml2(data, pos, r0, matchLimit);
		int num2 = RepExtendMml2(data, pos, r1, matchLimit);
		int num3 = RepExtendMml2(data, pos, r2, matchLimit);
		int num4 = -1;
		int num5 = -1;
		if (num4 < num)
		{
			num4 = num;
			num5 = 0;
		}
		if (num4 < num2)
		{
			num4 = num2;
			num5 = 1;
		}
		if (num4 < num3)
		{
			num4 = num3;
			num5 = 2;
		}
		if (num4 >= 4)
		{
			return new Cand(num4, num5 switch
			{
				1 => r1, 
				0 => r0, 
				_ => r2, 
			}, num5);
		}
		int num6 = ((GreedyMmlOverride > 0) ? GreedyMmlOverride : 4);
		if (lrl > 55)
		{
			if (num4 < 3)
			{
				num4 = 0;
			}
			num6++;
		}
		Span<int> outLen = stackalloc int[4];
		Span<int> outDist = stackalloc int[4];
		int num7 = FindParetoPairs(data, pos, matchLimit, outLen, outDist);
		int num8 = 0;
		int num9 = 0;
		for (int i = 0; i < num7; i++)
		{
			int num10 = outLen[i];
			int num11 = outDist[i];
			if (num10 < num6)
			{
				break;
			}
			int num12 = num10;
			int num13 = num11;
			if (UseTinyOffsetRemap && num11 < 8)
			{
				int num14 = RoundUpTiny(num11);
				if (num14 == 0 || num14 > pos)
				{
					continue;
				}
				int num15 = MatchLength(data, pos - num14, pos, matchLimit);
				if (num15 < num6)
				{
					continue;
				}
				num12 = num15;
				num13 = num14;
			}
			if (IsAllowedNormalMatch(num12, num13) && IsNormalMatchBetter(num12, num13, num8, num9))
			{
				num8 = num12;
				num9 = num13;
			}
		}
		if (!TakeNewOverRep(num4, num8, num9))
		{
			return new Cand(num4, num5 switch
			{
				1 => r1, 
				0 => r0, 
				_ => r2, 
			}, num5);
		}
		if (num8 <= 0)
		{
			return new Cand(0, 0, -1);
		}
		return new Cand(num8, num9, 3);
	}

	private static int FindParetoPairs(ReadOnlySpan<byte> data, int pos, int matchLimit, Span<int> outLen, Span<int> outDist)
	{
		int[] matchTable = MatchTable;
		if (matchTable == null)
		{
			return 0;
		}
		int num = ((GreedyMmlOverride > 0) ? GreedyMmlOverride : 4);
		int num2 = pos * 8;
		int num3 = -1;
		int num4 = 0;
		for (int i = 0; i < 4 && num4 < outLen.Length; i++)
		{
			int num5 = matchTable[num2 + i * 2];
			if (num5 == 0)
			{
				break;
			}
			int num6 = matchTable[num2 + i * 2 + 1];
			if (num6 >= 8 && num5 > matchLimit - pos)
			{
				num5 = matchLimit - pos;
				if (num5 < num || num5 == num3)
				{
					continue;
				}
				num3 = num5;
			}
			outLen[num4] = num5;
			outDist[num4] = num6;
			num4++;
		}
		return num4;
	}

	private static int RepExtendMml2(ReadOnlySpan<byte> data, int pos, int dist, int limit)
	{
		int num = RepMatchLength(data, pos, dist, limit);
		if (num >= 2)
		{
			return num;
		}
		return 0;
	}

	private static bool IsNormalMatchBetter(int newml, int newoff, int bestml, int bestoff)
	{
		if (newml < bestml)
		{
			return false;
		}
		if (newml == bestml)
		{
			return newoff < bestoff;
		}
		if (newml >= bestml + 2)
		{
			return true;
		}
		return newoff >> 7 <= bestoff;
	}

	private static bool TakeNewOverRep(int repLen, int newLen, int newOff)
	{
		if (repLen < 2)
		{
			return true;
		}
		if (newLen < repLen + 2)
		{
			return false;
		}
		if (newLen < repLen + 3 && newOff >= 1024)
		{
			return false;
		}
		if (newLen < repLen + 4 && newOff >= 65536)
		{
			return false;
		}
		return true;
	}

	private static bool IsAllowedNormalMatch(int ml, int off)
	{
		if (ml < 6)
		{
			return off < NormalMatchOffsetThreshold[ml];
		}
		return true;
	}

	private static int InsertUpTo(ReadOnlySpan<byte> data, int[] head, int[] prev, int inserted, int target)
	{
		while (inserted < target)
		{
			Insert(data, inserted, head, prev);
			inserted++;
		}
		return inserted;
	}

	private static void UpdateRecent(ref int r0, ref int r1, ref int r2, int idx, int dist)
	{
		switch (idx)
		{
		case 1:
		{
			int num2 = r1;
			int num3 = r0;
			r0 = num2;
			r1 = num3;
			break;
		}
		case 2:
		{
			int num = r2;
			r2 = r1;
			r1 = r0;
			r0 = num;
			break;
		}
		default:
			r2 = r1;
			r1 = r0;
			r0 = dist;
			break;
		case 0:
			break;
		}
	}

	private static int RepMatchLength(ReadOnlySpan<byte> data, int pos, int dist, int limit)
	{
		int num = pos - dist;
		if (num < 0)
		{
			return 0;
		}
		return CommonPrefixLength(data, num, pos, limit - pos);
	}

	private static void Insert(ReadOnlySpan<byte> data, int pos, int[] head, int[] prev)
	{
		uint num = Hash(data, pos);
		prev[pos] = head[num];
		head[num] = pos;
	}

	private static uint Hash(ReadOnlySpan<byte> data, int pos)
	{
		if (GreedyHashBytesOverride == 3)
		{
			return (uint)((data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16)) * 506832829) >> 15;
		}
		return (uint)((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)) * -1640531535) >> 15;
	}

	private static int MatchLengthMinimum4(ReadOnlySpan<byte> data, int a, int b, int limit)
	{
		if (a < 0)
		{
			return 0;
		}
		int num = MatchLength(data, a, b, limit);
		if (num < 4)
		{
			return 0;
		}
		return num;
	}

	private static int MatchLengthMinimum3(ReadOnlySpan<byte> data, int a, int b, int limit)
	{
		if (a < 0)
		{
			return 0;
		}
		int num = MatchLength(data, a, b, limit);
		if (num >= 4)
		{
			return num;
		}
		if (num < 3)
		{
			return 0;
		}
		return 3;
	}

	private static int MatchLength(ReadOnlySpan<byte> data, int a, int b, int limit)
	{
		return CommonPrefixLength(data, a, b, limit - b);
	}

	private static int CommonPrefixLength(ReadOnlySpan<byte> data, int first, int second, int maxLength)
	{
		int i;
		for (i = 0; i <= maxLength - 8; i += 8)
		{
			ulong num = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(first + i, 8)) ^ BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(second + i, 8));
			if (num != 0L)
			{
				return i + BitOperations.TrailingZeroCount(num) / 8;
			}
		}
		for (; i < maxLength && data[first + i] == data[second + i]; i++)
		{
		}
		return i;
	}

	private static bool SublenFillAllowed(int lo, int range, int len)
	{
		return (uint)(len - lo) < (uint)range;
	}

	private static int RoundUpTiny(int dist)
	{
		return RoundUpTinyTable[dist];
	}

	private static List<Command> ParseOptimal(ReadOnlySpan<byte> data, int[] head, int[] prev, int startPos, int litStart0, int matchLimit, int matchStartLimit, int chunkStart, int chunkEnd, bool withSeed, bool useHuffmanArrays, bool allowSubLiterals)
	{
		List<Command> list = Greedy(data, 4, 0);
		if (list.Count == 0)
		{
			return list;
		}
		List<Command> list2 = list;
		int num = RealEmit(data, list);
		List<Command>[] array = new List<Command>[2]
		{
			Greedy(data, 3, 3),
			Greedy(data, 8, 0)
		};
		foreach (List<Command> list3 in array)
		{
			int num2 = RealEmit(data, list3);
			if (num2 < num)
			{
				num = num2;
				list2 = list3;
			}
		}
		List<Command> commands = list2;
		int[] dpHead = (UseSuffixTrieFinder ? Array.Empty<int>() : new int[131072]);
		int[] dpPrev = (UseSuffixTrieFinder ? Array.Empty<int>() : new int[data.Length]);
		int num3 = LitModeForParse(data, commands, chunkEnd, useHuffmanArrays);
		int[] array2 = Tally(commands, data, startPos, 1);
		int[] carriedPassinfo = CarriedPassinfo;
		if (carriedPassinfo == null)
		{
			DecaySeedPassinfo(array2);
		}
		else
		{
			BlendSeedPassinfo(array2, carriedPassinfo, CarriedLitMode == num3);
		}
		KrakenOptimalCost.CodeCosts cc = KrakenOptimalCost.BuildFromPassinfo(array2, num3);
		int[] adaptPassinfo = (UseWindowedParse ? array2 : null);
		List<Command> list4 = ForwardDp(data, dpHead, dpPrev, startPos, matchLimit, matchStartLimit, cc, adaptPassinfo, num3);
		int num4 = RealEmit(data, list4);
		PendingCarryPassinfo = null;
		if (num4 < num)
		{
			num = num4;
			list2 = list4;
			PendingCarryPassinfo = array2;
		}
		int num5 = ((HasActiveCompressionLevel && ActiveCompressionLevel >= 8) ? ((ActiveCompressionLevel == 8) ? 1 : 3) : 0);
		for (int j = 0; j < num5; j++)
		{
			int num6 = ((!allowSubLiterals) ? 1 : ((j == 0) ? LitModeForParse(data, list2, chunkEnd, useHuffmanArrays) : (j - 1)));
			int[] array3 = Tally(list2, data, startPos, 1, chunkEnd);
			DecaySeedPassinfo(array3);
			KrakenOptimalCost.CodeCosts cc2 = KrakenOptimalCost.BuildFromPassinfo(array3, num6);
			List<Command> list5 = ForwardDp(data, dpHead, dpPrev, startPos, matchLimit, matchStartLimit, cc2, UseWindowedParse ? array3 : null, num6);
			int num7 = RealEmit(data, list5);
			if (num7 < num)
			{
				num = num7;
				list2 = list5;
				PendingCarryPassinfo = array3;
			}
		}
		return list2;
		List<Command> Greedy(ReadOnlySpan<byte> d, int mml, int hashBytes)
		{
			int greedyMmlOverride = GreedyMmlOverride;
			int greedyHashBytesOverride = GreedyHashBytesOverride;
			bool useExactGreedy = UseExactGreedy;
			bool useTinyOffsetRemap = UseTinyOffsetRemap;
			GreedyMmlOverride = mml;
			GreedyHashBytesOverride = hashBytes;
			UseExactGreedy = true;
			UseTinyOffsetRemap = true;
			try
			{
				return Parse(d, Array.Empty<int>(), Array.Empty<int>(), startPos, litStart0, matchLimit, matchStartLimit);
			}
			finally
			{
				GreedyMmlOverride = greedyMmlOverride;
				GreedyHashBytesOverride = greedyHashBytesOverride;
				UseExactGreedy = useExactGreedy;
				UseTinyOffsetRemap = useTinyOffsetRemap;
			}
		}
		int RealEmit(ReadOnlySpan<byte> d, List<Command> cand)
		{
			if (cand.Count == 0)
			{
				return int.MaxValue;
			}
			int chosenLitMode;
			return EmitChunkFromCommands(d, cand, chunkStart, chunkEnd, withSeed, useHuffmanArrays, (!allowSubLiterals) ? 1 : (-1), out chosenLitMode)?.Length ?? int.MaxValue;
		}
	}

	private static long CostOfParse(List<Command> cmds, ReadOnlySpan<byte> data, int start, int chunkEnd, KrakenOptimalCost.CodeCosts cc)
	{
		long num = 0L;
		int r = 8;
		int r2 = 8;
		int r3 = 8;
		int num2 = start;
		foreach (Command cmd in cmds)
		{
			int lo = ((r < 8) ? 8 : r);
			num += KrakenOptimalCost.CostLiterals(data, cmd.LitStart, cmd.LitLen, lo, cc);
			int litField = ((cmd.LitLen < 3) ? cmd.LitLen : 3);
			if (cmd.LitLen > 2)
			{
				num += KrakenOptimalCost.CostLen(cc, cmd.LitLen - 3);
			}
			num = ((cmd.OffsIndex >= 3) ? (num + (KrakenOptimalCost.CostOffset(cmd.Distance, cc) + KrakenOptimalCost.CostNormalMatch(cc, litField, cmd.MatchLen))) : (num + KrakenOptimalCost.CostLoMatch(cc, litField, cmd.MatchLen, cmd.OffsIndex)));
			UpdateRecent(ref r, ref r2, ref r3, cmd.OffsIndex, cmd.Distance);
			num2 = cmd.LitStart + cmd.LitLen + cmd.MatchLen;
		}
		int lo2 = ((r < 8) ? 8 : r);
		return num + KrakenOptimalCost.CostLiterals(data, num2, chunkEnd - num2, lo2, cc);
	}

	private static void BlendSeedPassinfo(int[] pi, int[] carried, bool litModeUnchanged)
	{
		if (!litModeUnchanged)
		{
			Decay(pi, 0);
			Decay(pi, 256);
		}
		else
		{
			Blend(pi, carried, 0);
			Blend(pi, carried, 256);
		}
		Blend(pi, carried, 512);
		Blend(pi, carried, 768);
		if (pi[1024] == carried[1024])
		{
			Blend(pi, carried, 1025);
			if (pi[1024] > 1)
			{
				Blend(pi, carried, 1281);
			}
			return;
		}
		Array.Copy(carried, 1025, pi, 1025, 256);
		Array.Copy(carried, 1281, pi, 1281, 256);
		pi[1024] = carried[1024];
		Decay(pi, 1025);
		if (pi[1024] > 1)
		{
			Decay(pi, 1281);
		}
		static void Blend(int[] dst, int[] src, int start)
		{
			for (int i = 0; i < 256; i++)
			{
				dst[start + i] = (dst[start + i] + src[start + i] >> 5) + 1;
			}
		}
		static void Decay(int[] p, int start)
		{
			for (int i = 0; i < 256; i++)
			{
				p[start + i] = (p[start + i] >> 4) + 1;
			}
		}
	}

	internal static void DecaySeedPassinfo(int[] pi)
	{
		int b = SeedDecayBase;
		Decay(pi, 0, 0, blend: true);
		Decay(pi, 256, 0, blend: true);
		Decay(pi, 1025, 36, blend: true);
		if (pi[1024] > 1)
		{
			Decay(pi, 1281, 0, blend: true);
		}
		Decay(pi, 512, 18, blend: true);
		Decay(pi, 768, 12, blend: true);
		void Decay(int[] p, int start, int bias, bool blend)
		{
			for (int i = 0; i < 256; i++)
			{
				p[start + i] = (p[start + i] >> 4) + b;
			}
		}
	}

	private static int[] Tally(List<Command> commands, ReadOnlySpan<byte> data, int start, int inc = 2, int chunkEnd = -1)
	{
		int r = 8;
		int r2 = 8;
		int r3 = 8;
		return TallyRecents(commands, data, start, inc, chunkEnd, ref r, ref r2, ref r3);
	}

	private static int[] TallyRecents(List<Command> commands, ReadOnlySpan<byte> data, int start, int inc, int chunkEnd, ref int r0, ref int r1, ref int r2)
	{
		int[] array = new int[1537];
		int num = start;
		foreach (Command command in commands)
		{
			int litStart = command.LitStart;
			for (int i = 0; i < command.LitLen; i++)
			{
				int num2 = data[litStart + i];
				array[num2] += inc;
				int num3 = litStart + i - r0;
				int num4 = ((num3 >= 0) ? data[num3] : 0);
				array[256 + ((num2 - num4) & 0xFF)] += inc;
			}
			if (command.LitLen >= 3)
			{
				array[768 + Math.Min(command.LitLen - 3, 255)] += inc;
			}
			int num5 = ((command.LitLen < 3) ? command.LitLen : 3);
			int matchLen = command.MatchLen;
			bool flag = command.OffsIndex < 3;
			int num6 = ((matchLen < 17) ? (matchLen - 2) : 15);
			int num7 = (flag ? (command.OffsIndex * 64) : 192);
			array[512 + num5 + num6 * 4 + num7] += inc;
			if (matchLen >= 17)
			{
				array[768 + Math.Min(matchLen - 17, 255)] += inc;
			}
			if (!flag)
			{
				array[1025 + KrakenOptimalCost.OffsetBucketByte(command.Distance, out var _)] += inc;
			}
			UpdateRecent(ref r0, ref r1, ref r2, command.OffsIndex, command.Distance);
			num = command.LitStart + command.LitLen + command.MatchLen;
		}
		if (chunkEnd > num)
		{
			for (int j = num; j < chunkEnd; j++)
			{
				int num8 = data[j];
				array[num8] += inc;
				int num9 = j - r0;
				int num10 = ((num9 >= 0) ? data[num9] : 0);
				array[256 + ((num8 - num10) & 0xFF)] += inc;
			}
		}
		return array;
	}

	private static List<Command> ForwardDp(ReadOnlySpan<byte> data, int[] dpHead, int[] dpPrev, int startPos, int matchLimit, int matchStartLimit, KrakenOptimalCost.CodeCosts cc, int[]? adaptPassinfo = null, int adaptLitMode = 1)
	{
		int greedyHashBytesOverride = GreedyHashBytesOverride;
		if (UseDpMml3)
		{
			GreedyHashBytesOverride = 3;
		}
		try
		{
			int chunkEnd = matchLimit + 8;
			Arrival[] array = new Arrival[matchLimit + 1];
			for (int i = 0; i <= matchLimit; i++)
			{
				array[i].Cost = int.MaxValue;
			}
			array[startPos] = new Arrival
			{
				Cost = 0,
				R0 = 8,
				R1 = 8,
				R2 = 8,
				Src = startPos,
				Idx = -1
			};
			bool flag = !UseSuffixTrieFinder;
			if (flag)
			{
				dpHead.AsSpan().Fill(-1);
			}
			int num = 0;
			int num2 = ((data.Length < 1) ? 1 : data.Length);
			int j;
			for (j = 0; j < 24 && 1 << j < num2; j++)
			{
			}
			int bits = ((j < 18) ? 18 : j);
			if (CtmfBitsOverride > 0)
			{
				bits = CtmfBitsOverride;
			}
			Ctmf ctmf = ((UseCtmfFinder && !UseSuffixTrieFinder) ? new Ctmf(bits, data.Length) : null);
			int k = num;
			Span<int> cml = stackalloc int[8];
			Span<int> cdist = stackalloc int[8];
			Span<int> coff = stackalloc int[8];
			bool flag2 = UseWindowedParse && adaptPassinfo != null;
			int num3 = startPos;
			List<Command> list = (flag2 ? new List<Command>() : null);
			int r = 8;
			int r2 = 8;
			int r3 = 8;
			int num4 = startPos;
			long num5 = 0L;
			int num6 = startPos;
			do
			{
				int num7 = matchStartLimit;
				if (flag2)
				{
					num4 = num3;
					num5 = 0L;
					int num8 = num3 + 256;
					if (num8 > matchStartLimit)
					{
						num8 = matchStartLimit;
					}
					if (matchStartLimit - 16 <= num8)
					{
						num8 = matchStartLimit;
					}
					DpMaxReached = num8;
					num7 = num3 + 4096;
					if (num7 > matchStartLimit)
					{
						num7 = matchStartLimit;
					}
					if (matchStartLimit - 16 <= num7)
					{
						num7 = matchStartLimit;
					}
					if (num3 > startPos)
					{
						int num9 = ((num6 < matchLimit) ? num6 : matchLimit);
						for (int l = num3 + 1; l <= num9; l++)
						{
							array[l].Cost = int.MaxValue;
						}
					}
				}
				int num10 = -1;
				for (int m = num3; m <= matchStartLimit; m++)
				{
					if (flag2)
					{
						if (DpMaxReached > num7)
						{
							num10 = DpMaxReached;
							break;
						}
						if (m >= matchStartLimit)
						{
							num10 = -1;
							break;
						}
					}
					if (m > num3)
					{
						int lo = ((array[num4].R0 < 8) ? 8 : array[num4].R0);
						num5 += KrakenOptimalCost.CostAddLiteral(data, m - 1, lo, cc);
						if (array[m].Cost != int.MaxValue)
						{
							int num11 = m - num4;
							long num12 = (long)array[num4].Cost + (long)((num11 > 2) ? KrakenOptimalCost.CostLen(cc, num11 - 3) : 0) + num5;
							if (UseReanchorTie ? (array[m].Cost <= num12) : (array[m].Cost < num12))
							{
								num4 = m;
								num5 = 0L;
							}
						}
					}
					if (flag)
					{
						num = InsertUpTo(data, dpHead, dpPrev, num, m);
					}
					if (ctmf != null)
					{
						for (; k < num; k++)
						{
							ctmf.Insert(data, k);
						}
					}
					int num13 = FindCandidates(data, m, dpHead, dpPrev, matchLimit, cc, cml, cdist, coff, ctmf);
					long num14 = long.MaxValue;
					int num15 = 0;
					for (int n = 0; n <= 3; n++)
					{
						int num16 = n;
						if (n == 3 && 3 < m - num4)
						{
							num16 = m - num4;
						}
						int num17 = m - num16;
						if (num17 < num3)
						{
							break;
						}
						if (array[num17].Cost == int.MaxValue)
						{
							continue;
						}
						int lo2 = ((array[num17].R0 < 8) ? 8 : array[num17].R0);
						long num18 = ((num16 == m - num4) ? num5 : KrakenOptimalCost.CostLiterals(data, m - num16, num16, lo2, cc));
						long num19 = array[num17].Cost + num18;
						int litField = ((num16 < 3) ? num16 : 3);
						if (num16 > 2)
						{
							num19 += KrakenOptimalCost.CostLen(cc, num16 - 3);
						}
						int r4 = array[num17].R0;
						int r5 = array[num17].R1;
						int r6 = array[num17].R2;
						int num20 = 0;
						for (int num21 = 0; num21 < 3; num21++)
						{
							int num22 = num21 switch
							{
								1 => r5, 
								0 => r4, 
								_ => r6, 
							};
							if (num22 < 8)
							{
								continue;
							}
							int num23 = RepMatchLength(data, m, num22, matchLimit);
							if (num23 < 2 || num23 <= num20)
							{
								continue;
							}
							num20 = num23;
							int num24;
							int num25;
							switch (num21)
							{
							case 0:
								num24 = r5;
								num25 = r6;
								break;
							case 1:
								num24 = r4;
								num25 = r6;
								break;
							default:
								num24 = r4;
								num25 = r5;
								break;
							}
							if ((UseRepFrontierGate & flag2) && (long)m + (long)num23 <= DpMaxReached)
							{
								continue;
							}
							RelaxRep(array, m, num23, num21, num19, litField, num22, num24, num25, num16, num17, cc);
							if (SublenFillAllowed(3, 125, num23))
							{
								for (int num26 = 2; num26 < num23; num26++)
								{
									RelaxRep(array, m, num26, num21, num19, litField, num22, num24, num25, num16, num17, cc);
								}
							}
							if (UseFaef0)
							{
								long costAtE = num19 + KrakenOptimalCost.CostLoMatch(cc, litField, num23, num21);
								Faef0(array, data, m + num23, costAtE, num23, num16, num21, num22, num17, num22, num24, num25, num22, matchLimit, cc);
							}
						}
						if (num20 > num15)
						{
							num15 = num20;
						}
						if (UseLrlExitGate && num15 >= 128)
						{
							break;
						}
						if (num15 >= 128 || !(UseTieBreakLast ? (num19 <= num14) : (num19 < num14)))
						{
							continue;
						}
						num14 = num19;
						for (int num27 = 0; num27 < num13; num27++)
						{
							int num28 = cml[num27];
							if (num28 <= num20)
							{
								break;
							}
							int num29 = cdist[num27];
							if (num29 == r4 || num29 == r5 || num29 == r6 || ((UseFrontierGate & flag2) && num28 >= 128 && m + num28 <= DpMaxReached))
							{
								continue;
							}
							if (num28 > num15)
							{
								num15 = num28;
							}
							long num30 = num19 + coff[num27];
							int num31 = (UseDpMml3 ? 3 : 4);
							int num32 = num31 + 1;
							RelaxNew(array, m, num28, num30, litField, num29, r4, r5, num16, num17, cc);
							if (SublenFillAllowed(num32, 128 - num32, num28))
							{
								for (int num33 = num31; num33 < num28; num33++)
								{
									RelaxNew(array, m, num33, num30, litField, num29, r4, r5, num16, num17, cc);
								}
							}
							if (UseFaef0)
							{
								long costAtE2 = num30 + KrakenOptimalCost.CostNormalMatch(cc, litField, num28);
								Faef0(array, data, m + num28, costAtE2, num28, num16, 3, num29, num17, num29, r4, r5, num29, matchLimit, cc);
							}
						}
					}
					if (flag2 && num15 >= 128)
					{
						int num34 = m + num15;
						if (num34 > matchStartLimit)
						{
							num34 = matchStartLimit;
						}
						if (num34 > m && array[num34].Cost != int.MaxValue)
						{
							num4 = num34;
							num5 = 0L;
							num10 = num34;
							break;
						}
					}
				}
				if (!flag2)
				{
					int num35 = EstarSelect(array, data, startPos, matchLimit, chunkEnd, cc);
					if (num35 < 0)
					{
						return new List<Command>();
					}
					return BackTraceSeg(array, startPos, num35, matchLimit) ?? new List<Command>();
				}
				if (num10 < 0 || num10 >= matchStartLimit)
				{
					int num36 = EstarSelect(array, data, num3, matchLimit, chunkEnd, cc);
					if (num36 > num3)
					{
						List<Command> list2 = BackTraceSeg(array, num3, num36, matchLimit);
						if (list2 != null)
						{
							list.AddRange(list2);
						}
					}
					return list;
				}
				num6 = DpMaxReached + 128;
				if (num6 > matchLimit)
				{
					num6 = matchLimit;
				}
				List<Command> list3 = BackTraceSeg(array, num3, num10, matchLimit);
				if (list3 == null)
				{
					return list;
				}
				list.AddRange(list3);
				int[] array2 = TallyRecents(list3, data, num3, 2, -1, ref r, ref r2, ref r3);
				int num37 = ((adaptPassinfo.Length < array2.Length) ? adaptPassinfo.Length : array2.Length);
				for (int num38 = 0; num38 < num37; num38++)
				{
					adaptPassinfo[num38] += array2[num38];
				}
				cc = KrakenOptimalCost.BuildFromPassinfo(adaptPassinfo, adaptLitMode);
				num3 = num10;
			}
			while (num3 < matchStartLimit);
			int num39 = EstarSelect(array, data, num3, matchLimit, chunkEnd, cc);
			if (num39 > num3)
			{
				List<Command> list4 = BackTraceSeg(array, num3, num39, matchLimit);
				if (list4 != null)
				{
					list.AddRange(list4);
				}
			}
			return list;
		}
		finally
		{
			GreedyHashBytesOverride = greedyHashBytesOverride;
		}
	}

	private static int EstarSelect(Arrival[] arr, ReadOnlySpan<byte> data, int from, int matchLimit, int chunkEnd, KrakenOptimalCost.CodeCosts cc)
	{
		int result = -1;
		long num = long.MaxValue;
		for (int i = from + 1; i <= matchLimit; i++)
		{
			if (arr[i].Cost != int.MaxValue)
			{
				int lo = ((arr[i].R0 < 8) ? 8 : arr[i].R0);
				long num2 = (long)arr[i].Cost + (long)KrakenOptimalCost.CostLiterals(data, i, chunkEnd - i, lo, cc);
				if (num2 < num)
				{
					num = num2;
					result = i;
				}
			}
		}
		return result;
	}

	private static List<Command>? BackTraceSeg(Arrival[] arr, int from, int to, int maxArr)
	{
		List<Command> list = new List<Command>();
		int num = to;
		int num2 = 0;
		while (num != from && num2++ <= maxArr)
		{
			Arrival arrival = arr[num];
			if (arrival.Ml <= 0 || arrival.Src < from || arrival.Src >= num)
			{
				break;
			}
			if (arrival.ContMl > 0)
			{
				int litStart = arrival.Src + arrival.Lrl + arrival.Ml;
				list.Add(new Command(litStart, arrival.ContLrl, arrival.R0, arrival.ContMl, 0));
			}
			list.Add(new Command(arrival.Src, arrival.Lrl, arrival.Dist, arrival.Ml, arrival.Idx));
			num = arrival.Src;
		}
		if (num != from)
		{
			return null;
		}
		list.Reverse();
		return list;
	}

	private static void RelaxRep(Arrival[] arr, int pos, int ml, int loi, long baseCost, int litField, int r0, int r1, int r2, int run, int src, KrakenOptimalCost.CodeCosts cc)
	{
		long num = baseCost + KrakenOptimalCost.CostLoMatch(cc, litField, ml, loi);
		int num2 = pos + ml;
		if (UseWindowedParse && num2 > DpMaxReached)
		{
			DpMaxReached = num2;
		}
		if (UseTieBreakLast ? (num <= arr[num2].Cost) : (num < arr[num2].Cost))
		{
			arr[num2].Cost = (int)num;
			arr[num2].R0 = r0;
			arr[num2].R1 = r1;
			arr[num2].R2 = r2;
			arr[num2].Ml = ml;
			arr[num2].Lrl = run;
			arr[num2].Src = src;
			arr[num2].Idx = loi;
			arr[num2].Dist = r0;
			arr[num2].ContLrl = 0;
			arr[num2].ContMl = 0;
		}
	}

	private static void RelaxNew(Arrival[] arr, int pos, int ml, long baseWithOff, int litField, int dist, int sr0, int sr1, int run, int src, KrakenOptimalCost.CodeCosts cc)
	{
		long num = baseWithOff + KrakenOptimalCost.CostNormalMatch(cc, litField, ml);
		int num2 = pos + ml;
		if (UseWindowedParse && num2 > DpMaxReached)
		{
			DpMaxReached = num2;
		}
		if (UseTieBreakLast ? (num <= arr[num2].Cost) : (num < arr[num2].Cost))
		{
			arr[num2].Cost = (int)num;
			arr[num2].R0 = dist;
			arr[num2].R1 = sr0;
			arr[num2].R2 = sr1;
			arr[num2].Ml = ml;
			arr[num2].Lrl = run;
			arr[num2].Src = src;
			arr[num2].Idx = 3;
			arr[num2].Dist = dist;
			arr[num2].ContLrl = 0;
			arr[num2].ContMl = 0;
		}
	}

	private static void Faef0(Arrival[] arr, ReadOnlySpan<byte> data, int s, long costAtE, int primaryMl, int primaryLrl, int primaryIdx, int primaryDist, int src, int pr0, int pr1, int pr2, int contDist, int matchLimit, KrakenOptimalCost.CodeCosts cc)
	{
		if (s + 3 > matchLimit || contDist < 8 || s + 1 - contDist < 0)
		{
			return;
		}
		int num = ((data[s + 2] == data[s + 2 - contDist]) ? ((data[s + 1] != data[s + 1 - contDist]) ? 1 : 2) : 0);
		int num2 = RepMatchLength(data, s + 3, contDist, matchLimit);
		int num3 = 3 - num;
		int num4 = num2 + num;
		if (num4 >= 2)
		{
			long num5 = costAtE + KrakenOptimalCost.CostLiterals(data, s, num3, contDist, cc);
			int litField = num3;
			if (num3 > 2)
			{
				litField = 3;
				num5 += KrakenOptimalCost.CostLen(cc, 0);
			}
			num5 += KrakenOptimalCost.CostLoMatch(cc, litField, num4, 0);
			int num6 = s + num3 + num4;
			if (UseWindowedParse && num6 > DpMaxReached)
			{
				DpMaxReached = num6;
			}
			if (UseTieBreakLast ? (num5 <= arr[num6].Cost) : (num5 < arr[num6].Cost))
			{
				arr[num6].Cost = (int)num5;
				arr[num6].R0 = pr0;
				arr[num6].R1 = pr1;
				arr[num6].R2 = pr2;
				arr[num6].Ml = primaryMl;
				arr[num6].Lrl = primaryLrl;
				arr[num6].Src = src;
				arr[num6].Idx = primaryIdx;
				arr[num6].Dist = primaryDist;
				arr[num6].ContLrl = num3;
				arr[num6].ContMl = num4;
			}
		}
	}

	private static int FindCandidates(ReadOnlySpan<byte> data, int pos, int[] dpHead, int[] dpPrev, int matchLimit, KrakenOptimalCost.CodeCosts cc, Span<int> cml, Span<int> cdist, Span<int> coff, Ctmf? ctmf)
	{
		int num = 0;
		if (UseSuffixTrieFinder)
		{
			int[] matchTable = MatchTable;
			if (matchTable == null)
			{
				return 0;
			}
			int num2 = (UseDpMml3 ? 3 : 4);
			int num3 = pos * 8;
			int num4 = -1;
			for (int i = 0; i < 4; i++)
			{
				int num5 = matchTable[num3 + i * 2];
				if (num5 == 0)
				{
					break;
				}
				int num6 = matchTable[num3 + i * 2 + 1];
				if (num6 < 8)
				{
					int num7 = RoundUpTiny(num6);
					if (num7 == 0 || num7 > pos)
					{
						continue;
					}
					int num8 = MatchLengthMinimum4(data, pos - num7, pos, matchLimit);
					if (num8 < num2)
					{
						continue;
					}
					num5 = num8;
					num6 = num7;
				}
				else if (num5 > matchLimit - pos)
				{
					num5 = matchLimit - pos;
				}
				if (num5 >= num2 && num5 != num4)
				{
					if (pos + num5 >= matchLimit)
					{
						num4 = num5;
					}
					num = InsertCandidate(cml, cdist, num, num5, num6, 4);
				}
			}
			int num9 = MatchLengthMinimum3(data, pos - 8, pos, matchLimit);
			if (pos >= 8 && num9 >= num2)
			{
				num = InsertCandidate(cml, cdist, num, num9, 8, cml.Length);
			}
			for (int j = 0; j < num; j++)
			{
				coff[j] = KrakenOptimalCost.CostOffset(cdist[j], cc);
			}
			return num;
		}
		int num10 = 0;
		if (ctmf != null)
		{
			Span<int> outLen = stackalloc int[40];
			Span<int> outDist = stackalloc int[40];
			for (int num11 = ctmf.Query(data, pos, matchLimit, outLen, outDist) - 1; num11 >= 0; num11--)
			{
				num = InsertCandidate(cml, cdist, num, outLen[num11], outDist[num11], 4);
				if (outLen[num11] > num10)
				{
					num10 = outLen[num11];
				}
			}
		}
		if (ctmf == null || UseChainUnion || UseLrmSupplement)
		{
			bool flag = ctmf != null && !UseChainUnion;
			uint num12 = Hash(data, pos);
			int num13 = dpHead[num12];
			int num14 = 0;
			while (num13 >= 0 && num14 < ChainWalkLimit)
			{
				int num15 = pos - num13;
				if (num15 >= 8)
				{
					int num16 = MatchLength(data, num13, pos, matchLimit);
					if (num16 >= 4 && (!flag || num16 > num10))
					{
						num = InsertCandidate(cml, cdist, num, num16, num15, 4);
					}
				}
				num13 = dpPrev[num13];
				num14++;
			}
		}
		int num17 = RepMatchLength(data, pos, 8, matchLimit);
		if (num17 >= 4)
		{
			num = InsertCandidate(cml, cdist, num, num17, 8, cml.Length);
		}
		for (int k = 0; k < num; k++)
		{
			coff[k] = KrakenOptimalCost.CostOffset(cdist[k], cc);
		}
		return num;
	}

	private static int InsertCandidate(Span<int> cml, Span<int> cdist, int n, int len, int dist, int cap)
	{
		for (int i = 0; i < n; i++)
		{
			if (cdist[i] == dist)
			{
				return n;
			}
		}
		int j;
		for (j = 0; j < n && cml[j] >= len; j++)
		{
		}
		if (j >= cap)
		{
			return n;
		}
		for (int num = ((n < cap) ? n : (cap - 1)); num > j; num--)
		{
			cml[num] = cml[num - 1];
			cdist[num] = cdist[num - 1];
		}
		cml[j] = len;
		cdist[j] = dist;
		if (n >= cap)
		{
			return n;
		}
		return n + 1;
	}
}
