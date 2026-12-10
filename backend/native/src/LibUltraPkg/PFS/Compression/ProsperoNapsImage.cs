// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using LibUltraPkg.PFS.Compression.Oodle;
using LibUltraPkg.PKG;

namespace LibUltraPkg.PFS.Compression;

public static class ProsperoNapsImage
{
	private sealed class LogicalReadStream : Stream
	{
		private readonly Stream pfsImage;

		private readonly NapsLayoutDocument layout;

		private readonly ProsperoNapsPlan plan;

		private readonly CancellationToken cancellationToken;

		private int cachedSpanIndex = -1;

		private byte[]? cachedSpan;

		private long position;

		private bool disposed;

		public override bool CanRead => !disposed;

		public override bool CanSeek => !disposed;

		public override bool CanWrite => false;

		public override long Length => plan.UncompressedSize;

		public override long Position
		{
			get
			{
				ObjectDisposedException.ThrowIf(disposed, this);
				return position;
			}
			set
			{
				Seek(value, SeekOrigin.Begin);
			}
		}

		public LogicalReadStream(Stream pfsImage, NapsLayoutDocument layout, CancellationToken cancellationToken)
		{
			this.pfsImage = pfsImage;
			this.layout = layout;
			this.cancellationToken = cancellationToken;
			plan = BuildPlan(layout);
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			ArgumentNullException.ThrowIfNull(buffer, "buffer");
			if (offset < 0 || count < 0 || offset > buffer.Length - count)
			{
				throw new ArgumentOutOfRangeException("count");
			}
			return Read(buffer.AsSpan(offset, count));
		}

		public override int Read(Span<byte> buffer)
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (buffer.IsEmpty || position >= Length)
			{
				return 0;
			}
			int num = 0;
			while (num < buffer.Length && position < Length)
			{
				cancellationToken.ThrowIfCancellationRequested();
				int num2 = FindSpan(position);
				if (num2 < 0)
				{
					int num3 = ~num2;
					int num4 = checked((int)Math.Min(((num3 < plan.Spans.Count) ? plan.Spans[num3].UncompressedOffset : Length) - position, buffer.Length - num));
					if (num4 <= 0)
					{
						throw new InvalidDataException($"Invalid sparse NAPS range at logical offset 0x{position:x}.");
					}
					buffer.Slice(num, num4).Clear();
					position += num4;
					num += num4;
				}
				else
				{
					ProsperoNapsSpan prosperoNapsSpan = plan.Spans[num2];
					byte[] span = GetSpan(num2);
					int num5 = checked((int)(position - prosperoNapsSpan.UncompressedOffset));
					int num6 = Math.Min(span.Length - num5, buffer.Length - num);
					span.AsSpan(num5, num6).CopyTo(buffer.Slice(num, num6));
					position += num6;
					num += num6;
				}
			}
			return num;
		}

		public override int ReadByte()
		{
			Span<byte> buffer = stackalloc byte[1];
			if (Read(buffer) != 0)
			{
				return buffer[0];
			}
			return -1;
		}

		public override long Seek(long offset, SeekOrigin origin)
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			long num = checked(origin switch
			{
				SeekOrigin.Begin => offset, 
				SeekOrigin.Current => position + offset, 
				SeekOrigin.End => Length + offset, 
				_ => throw new ArgumentOutOfRangeException("origin"), 
			});
			if (num < 0)
			{
				throw new IOException("Cannot seek before the beginning of the NAPS image.");
			}
			position = num;
			return position;
		}

		public override void Flush()
		{
		}

		public override void SetLength(long value)
		{
			throw new NotSupportedException();
		}

		public override void Write(byte[] buffer, int offset, int count)
		{
			throw new NotSupportedException();
		}

		protected override void Dispose(bool disposing)
		{
			disposed = true;
			cachedSpan = null;
			base.Dispose(disposing);
		}

		private int FindSpan(long logicalOffset)
		{
			int num = 0;
			int num2 = plan.Spans.Count - 1;
			while (num <= num2)
			{
				int num3 = num + (num2 - num) / 2;
				ProsperoNapsSpan prosperoNapsSpan = plan.Spans[num3];
				long num4 = checked(prosperoNapsSpan.UncompressedOffset + prosperoNapsSpan.UncompressedLength);
				if (logicalOffset < prosperoNapsSpan.UncompressedOffset)
				{
					num2 = num3 - 1;
					continue;
				}
				if (logicalOffset >= num4)
				{
					num = num3 + 1;
					continue;
				}
				return num3;
			}
			return ~num;
		}

		private byte[] GetSpan(int spanIndex)
		{
			if (cachedSpanIndex == spanIndex && cachedSpan != null)
			{
				return cachedSpan;
			}
			cancellationToken.ThrowIfCancellationRequested();
			cachedSpan = DecodeSpan(pfsImage, layout, plan.Spans[spanIndex]);
			cachedSpanIndex = spanIndex;
			return cachedSpan;
		}
	}

	public const int UBlockSize = 262144;

	public const int OuterBlockSize = 65536;

	public static byte[] ComputeOuterBlockDigest(ReadOnlySpan<byte> outerBlock, ReadOnlySpan<byte> cmacKey)
	{
		if (outerBlock.Length != 65536)
		{
			throw new ArgumentException($"NAPS outer block must be {65536} bytes.", "outerBlock");
		}
		if (cmacKey.Length != 16)
		{
			throw new ArgumentException("AES-CMAC key must be 16 bytes.", "cmacKey");
		}
		byte[] array = ProsperoImageDigests.Sha3_256(outerBlock);
		Array.Reverse(array);
		return AesCmac(cmacKey, array).AsSpan(8, 8).ToArray();
	}

	public static ProsperoNapsPlan BuildPlan(NapsLayoutDocument layout)
	{
		ArgumentNullException.ThrowIfNull(layout, "layout");
		if (layout.FileOffsets.Count < 1)
		{
			throw new InvalidDataException("NAPS layout has no terminal file boundary.");
		}
		List<ProsperoNapsLogicalFile> list = new List<ProsperoNapsLogicalFile>(layout.FileOffsets.Count - 1);
		for (int i = 0; i + 1 < layout.FileOffsets.Count; i++)
		{
			NapsFileOffsetEntry napsFileOffsetEntry = layout.FileOffsets[i];
			NapsFileOffsetEntry napsFileOffsetEntry2 = layout.FileOffsets[i + 1];
			if (napsFileOffsetEntry2.UncompressedOffsetStart < napsFileOffsetEntry.UncompressedOffsetStart)
			{
				throw new InvalidDataException($"NAPS file boundary {i + 1} moves backwards.");
			}
			list.Add(checked(new ProsperoNapsLogicalFile(i, napsFileOffsetEntry.Type, (long)napsFileOffsetEntry.UncompressedOffsetStart, (long)(napsFileOffsetEntry2.UncompressedOffsetStart - napsFileOffsetEntry.UncompressedOffsetStart))));
		}
		List<ProsperoNapsSpan> list2 = new List<ProsperoNapsSpan>();
		ProsperoNapsSpan? prosperoNapsSpan = null;
		foreach (ProsperoNapsLogicalFile item in list)
		{
			if ((item.Type & 0x40) != 0)
			{
				if (!prosperoNapsSpan.HasValue)
				{
					throw new InvalidDataException($"NAPS continuation file {item.Index} has no preceding span.");
				}
				continue;
			}
			long num = item.UncompressedOffset;
			long num2 = item.Length;
			int num3 = ResolveCblockInfoIndex(layout, num);
			while (num2 != 0L)
			{
				if ((uint)num3 >= (uint)layout.CblockInfos.Count)
				{
					throw new InvalidDataException($"NAPS file {item.Index} runs past CblockInfo.");
				}
				NapsCblockInfoEntry napsCblockInfoEntry = layout.CblockInfos[num3];
				if (napsCblockInfoEntry.IsRunBase)
				{
					num3++;
					continue;
				}
				if (napsCblockInfoEntry.IsTerminal)
				{
					throw new InvalidDataException($"NAPS file {item.Index} reaches the terminal boundary early.");
				}
				int num4 = checked(num3 + 1);
				if ((uint)num4 >= (uint)layout.CblockInfos.Count)
				{
					throw new InvalidDataException("NAPS normal CblockInfo has no following boundary.");
				}
				NapsCblockInfoEntry napsCblockInfoEntry2 = layout.CblockInfos[num4];
				int num5 = (napsCblockInfoEntry2.IsRunBase ? checked(num4 + 1) : num4);
				if ((uint)num5 >= (uint)layout.CblockInfos.Count)
				{
					throw new InvalidDataException("NAPS run-base has no following logical boundary.");
				}
				if (layout.CblockInfos[num5].IsRunBase)
				{
					throw new InvalidDataException($"NAPS contains adjacent RUN records at CblockInfo {num4}/{num5}.");
				}
				NapsCblockInfoEntry napsCblockInfoEntry3 = layout.CblockInfos[num5];
				int num6 = Delta18(napsCblockInfoEntry2.IsRunBase ? napsCblockInfoEntry2.CoffsetEndMod256K : napsCblockInfoEntry2.CoffsetStartMod256K, napsCblockInfoEntry.CoffsetStartMod256K);
				int num7 = Delta18(napsCblockInfoEntry3.UoffsetStart, napsCblockInfoEntry.UoffsetStart);
				if (num6 <= 0 || num7 <= 0 || num7 > 262144)
				{
					throw new InvalidDataException($"NAPS span at CblockInfo {num3} has invalid lengths.");
				}
				if (num7 > num2)
				{
					throw new InvalidDataException($"NAPS span at CblockInfo {num3} crosses file {item.Index}: position=0x{num:x}, file=[0x{item.UncompressedOffset:x},+0x{item.Length:x}), span=0x{num7:x}, remaining=0x{num2:x}, next-uoff=0x{napsCblockInfoEntry3.UoffsetStart:x}.");
				}
				long num8;
				uint tweakIndex;
				byte keyTableIndex;
				if (num3 > 0 && layout.CblockInfos[num3 - 1].IsRunBase)
				{
					NapsCblockInfoEntry napsCblockInfoEntry4 = layout.CblockInfos[num3 - 1];
					num8 = (long)(((ulong)napsCblockInfoEntry4.CoffsetStart256K << 18) | napsCblockInfoEntry.CoffsetStartMod256K);
					tweakIndex = napsCblockInfoEntry4.TweakIdxStart;
					keyTableIndex = napsCblockInfoEntry4.KeyTableIdx;
				}
				else
				{
					if (!prosperoNapsSpan.HasValue)
					{
						throw new InvalidDataException("The first NAPS span is not preceded by a run-base.");
					}
					ProsperoNapsSpan valueOrDefault = prosperoNapsSpan.GetValueOrDefault();
					num8 = checked(valueOrDefault.CompressedOffset + valueOrDefault.CompressedLength);
					long num9 = (num8 >> 16) - (valueOrDefault.CompressedOffset >> 16);
					tweakIndex = checked((uint)(valueOrDefault.TweakIndex + num9));
					keyTableIndex = valueOrDefault.KeyTableIndex;
				}
				long storedOffset = num8;
				ProsperoNapsSpan prosperoNapsSpan2 = new ProsperoNapsSpan(list2.Count, num3, num8, num6, checked((int)napsCblockInfoEntry.ClenEvenMinus1 + 1), storedOffset, num, num7, tweakIndex, keyTableIndex, napsCblockInfoEntry.Even, napsCblockInfoEntry.Odd, napsCblockInfoEntry.KdePredictor, napsCblockInfoEntry.ShuffleIdx);
				list2.Add(prosperoNapsSpan2);
				prosperoNapsSpan = prosperoNapsSpan2;
				num += num7;
				num2 -= num7;
				num3++;
			}
		}
		int num10 = 0;
		foreach (NapsCblockInfoEntry cblockInfo in layout.CblockInfos)
		{
			if (!cblockInfo.IsRunBase && !cblockInfo.IsTerminal)
			{
				num10++;
			}
		}
		if (list2.Count != num10)
		{
			throw new InvalidDataException($"NAPS span graph used {list2.Count} of {num10} normal entries.");
		}
		IReadOnlyList<NapsFileOffsetEntry> fileOffsets = layout.FileOffsets;
		return new ProsperoNapsPlan
		{
			Spans = list2,
			Files = list,
			UncompressedSize = checked((long)fileOffsets[unchecked(fileOffsets.Count - 1)].UncompressedOffsetStart)
		};
	}

	public static void Decompress(Stream pfsImage, NapsLayoutDocument layout, Stream destination)
	{
		Decompress(pfsImage, layout, destination, CancellationToken.None, null);
	}

	public static Stream OpenRead(Stream pfsImage, NapsLayoutDocument layout, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(pfsImage, "pfsImage");
		ArgumentNullException.ThrowIfNull(layout, "layout");
		if (!pfsImage.CanRead || !pfsImage.CanSeek)
		{
			throw new ArgumentException("NAPS pfs_image stream must be readable and seekable.", "pfsImage");
		}
		return new LogicalReadStream(pfsImage, layout, cancellationToken);
	}

	public static void Decompress(Stream pfsImage, NapsLayoutDocument layout, Stream destination, CancellationToken cancellationToken, Action<int>? progress)
	{
		ArgumentNullException.ThrowIfNull(pfsImage, "pfsImage");
		ArgumentNullException.ThrowIfNull(destination, "destination");
		if (!pfsImage.CanRead || !pfsImage.CanSeek)
		{
			throw new ArgumentException("NAPS pfs_image stream must be readable and seekable.", "pfsImage");
		}
		if (!destination.CanWrite || !destination.CanSeek)
		{
			throw new ArgumentException("NAPS output stream must be writable and seekable.", "destination");
		}
		ProsperoNapsPlan prosperoNapsPlan = BuildPlan(layout);
		destination.SetLength(0L);
		destination.SetLength(prosperoNapsPlan.UncompressedSize);
		int num = 0;
		int num2 = -1;
		progress?.Invoke(0);
		foreach (ProsperoNapsSpan span in prosperoNapsPlan.Spans)
		{
			cancellationToken.ThrowIfCancellationRequested();
			byte[] array = DecodeSpan(pfsImage, layout, span);
			destination.Position = span.UncompressedOffset;
			destination.Write(array);
			num++;
			checked
			{
				int num3 = ((prosperoNapsPlan.Spans.Count == 0) ? 100 : ((int)unchecked(checked(unchecked((long)num) * 100L) / prosperoNapsPlan.Spans.Count)));
				if (num3 != num2)
				{
					progress?.Invoke(num3);
					num2 = num3;
				}
			}
		}
		destination.Position = 0L;
	}

	public static byte[] DecompressRange(Stream pfsImage, NapsLayoutDocument layout, long offset, int length)
	{
		ArgumentNullException.ThrowIfNull(pfsImage, "pfsImage");
		if (!pfsImage.CanRead || !pfsImage.CanSeek)
		{
			throw new ArgumentException("NAPS pfs_image stream must be readable and seekable.", "pfsImage");
		}
		if (offset < 0)
		{
			throw new ArgumentOutOfRangeException("offset");
		}
		if (length < 0)
		{
			throw new ArgumentOutOfRangeException("length");
		}
		ProsperoNapsPlan prosperoNapsPlan = BuildPlan(layout);
		checked
		{
			long num = offset + length;
			if (num > prosperoNapsPlan.UncompressedSize)
			{
				throw new ArgumentOutOfRangeException("length", "Requested NAPS range exceeds the logical image.");
			}
			if (length == 0)
			{
				return Array.Empty<byte>();
			}
			byte[] array = new byte[length];
			foreach (ProsperoNapsSpan span in prosperoNapsPlan.Spans)
			{
				long val = span.UncompressedOffset + span.UncompressedLength;
				long num2 = Math.Max(offset, span.UncompressedOffset);
				long num3 = Math.Min(num, val);
				if (num2 < num3)
				{
					byte[] array2 = DecodeSpan(pfsImage, layout, span);
					int start = (int)(num2 - span.UncompressedOffset);
					int start2 = (int)(num2 - offset);
					int length2 = (int)(num3 - num2);
					array2.AsSpan(start, length2).CopyTo(array.AsSpan(start2, length2));
				}
			}
			return array;
		}
	}

	private static byte[] DecodeSpan(Stream pfsImage, NapsLayoutDocument layout, ProsperoNapsSpan span)
	{
		if (span.KdePredictor != 0)
		{
			throw new NotSupportedException($"NAPS span {span.Index} requires KDE predictor {span.KdePredictor}.");
		}
		ProsperoPfsShufflePattern prosperoPfsShufflePattern = ResolveShufflePattern(layout, span.ShuffleIndex);
		if (span.StoredOffset < 0 || span.StoredOffset > pfsImage.Length || span.CompressedLength > pfsImage.Length - span.StoredOffset)
		{
			throw new InvalidDataException($"NAPS span {span.Index} lies outside pfs_image.dat.");
		}
		byte[] array = new byte[span.CompressedLength];
		pfsImage.Position = span.StoredOffset;
		pfsImage.ReadExactly(array);
		byte[] array2 = new byte[span.UncompressedLength];
		if (!IsStoredZeroSpan(span, array))
		{
			if (span.CompressedLength == span.UncompressedLength)
			{
				array.CopyTo(array2, 0);
			}
			else
			{
				int firstChunk = ((span.UncompressedLength > 131072) ? span.FirstChunkCompressedLength : 0);
				DecodeKrakenSpan(array, array2, firstChunk, span);
			}
		}
		if (prosperoPfsShufflePattern != ProsperoPfsShufflePattern.None)
		{
			ProsperoPfsShuffle.DeshufflePfsBlock(array2, prosperoPfsShufflePattern).CopyTo(array2, 0);
		}
		return array2;
	}

	private static ProsperoPfsShufflePattern ResolveShufflePattern(NapsLayoutDocument layout, byte shuffleIndex)
	{
		int count = layout.ShufflePatterns.Count;
		if (shuffleIndex == 0)
		{
			return ProsperoPfsShufflePattern.None;
		}
		if (shuffleIndex > count)
		{
			throw new InvalidDataException($"NAPS shuffle index {shuffleIndex} exceeds the {count}-entry pattern table.");
		}
		ReadOnlySpan<byte> bytes = layout.ShufflePatterns[shuffleIndex - 1];
		if (bytes.Length != 8)
		{
			throw new InvalidDataException($"NAPS shuffle pattern {shuffleIndex} has invalid size {bytes.Length}.");
		}
		int num = bytes.Length;
		while (num > 0 && bytes[num - 1] == 0)
		{
			num--;
		}
		if (num == 0)
		{
			return ProsperoPfsShufflePattern.None;
		}
		for (ProsperoPfsShufflePattern prosperoPfsShufflePattern = ProsperoPfsShufflePattern.Shuffle44; prosperoPfsShufflePattern <= ProsperoPfsShufflePattern.Shuffle2626; prosperoPfsShufflePattern++)
		{
			int[] item = ProsperoPfsShuffle.Describe(prosperoPfsShufflePattern).Fields;
			bool flag = item.Length == num;
			int num2 = 0;
			while (flag && num2 < item.Length)
			{
				flag = bytes[num2] == item[num2];
				num2++;
			}
			if (flag)
			{
				return prosperoPfsShufflePattern;
			}
		}
		throw new NotSupportedException($"NAPS shuffle pattern {shuffleIndex} has unknown descriptor {Convert.ToHexString(bytes)}.");
	}

	private static bool IsDeduplicatedZeroSpan(ProsperoNapsSpan span)
	{
		bool num = span.Odd == 1 && span.CompressedLength == 16 && span.UncompressedLength > 16;
		bool flag = span.Odd == 0 && span.CompressedLength == 8 && span.UncompressedLength > 8 && span.UncompressedLength <= 131072;
		if ((num | flag) && span.FirstChunkCompressedLength == 8 && span.Even == 1 && span.KdePredictor == 0)
		{
			return span.ShuffleIndex == 0;
		}
		return false;
	}

	private static bool IsStoredZeroSpan(ProsperoNapsSpan span, byte[] stored)
	{
		if (!IsDeduplicatedZeroSpan(span))
		{
			return false;
		}
		for (int i = 0; i + 8 <= stored.Length; i += 8)
		{
			if (stored[i + 6] != 0x40 || stored[i + 7] != 0)
			{
				return false;
			}
		}
		return true;
	}

	private static int ResolveCblockInfoIndex(NapsLayoutDocument layout, long uncompressedOffset)
	{
		if (uncompressedOffset < 0)
		{
			throw new ArgumentOutOfRangeException("uncompressedOffset");
		}
		int num;
		uint num2;
		uint num3;
		checked
		{
			num = (int)(uncompressedOffset >> 18);
			num2 = ResolveU2c(layout, num);
			num3 = ((unchecked(num + 1) < layout.Counts.UBlockCount) ? ResolveU2c(layout, num + 1) : ((uint)layout.CblockInfos.Count));
		}
		long num4 = (long)num << 18;
		for (uint num5 = num2; num5 < num3 && num5 < layout.CblockInfos.Count; num5++)
		{
			NapsCblockInfoEntry napsCblockInfoEntry = layout.CblockInfos[(int)num5];
			if (!napsCblockInfoEntry.IsRunBase && !napsCblockInfoEntry.IsTerminal && uncompressedOffset == num4 + napsCblockInfoEntry.UoffsetStart)
			{
				return checked((int)num5);
			}
		}
		throw new InvalidDataException($"No NAPS CblockInfo starts at logical offset 0x{uncompressedOffset:x}.");
	}

	private static uint ResolveU2c(NapsLayoutDocument layout, int ublock)
	{
		if (ublock < 0 || ublock >= layout.Counts.UBlockCount)
		{
			throw new InvalidDataException($"NAPS ublock {ublock} is outside the u2c table.");
		}
		NapsU2cEntry napsU2cEntry = layout.CblockInfoOffsetByUblock[ublock >> 3];
		if ((ublock & 7) != 0)
		{
			return checked(napsU2cEntry.InfoOffset9BBase + napsU2cEntry.DeltaFromBase[(ublock & 7) - 1]);
		}
		return napsU2cEntry.InfoOffset9BBase;
	}

	private static byte[] AesCmac(ReadOnlySpan<byte> key, ReadOnlySpan<byte> message)
	{
		using Aes aes = Aes.Create();
		aes.Key = key.ToArray();
		Span<byte> span = stackalloc byte[16];
		Span<byte> span2 = stackalloc byte[16];
		aes.EncryptEcb(span, span2, PaddingMode.None);
		Span<byte> span3 = stackalloc byte[16];
		Span<byte> span4 = stackalloc byte[16];
		DoubleCmacBlock(span2, span3);
		DoubleCmacBlock(span3, span4);
		int num = Math.Max(1, (message.Length + 15) / 16);
		bool flag = message.Length != 0 && (message.Length & 0xF) == 0;
		Span<byte> span5 = stackalloc byte[16];
		Span<byte> span6 = stackalloc byte[16];
		for (int i = 0; i < num; i++)
		{
			span6.Clear();
			int num2 = i * 16;
			int num3 = Math.Min(16, message.Length - num2);
			if (num3 > 0)
			{
				message.Slice(num2, num3).CopyTo(span6);
			}
			if (i == num - 1)
			{
				if (flag)
				{
					XorInPlace(span6, span3);
				}
				else
				{
					span6[num3] = 128;
					XorInPlace(span6, span4);
				}
			}
			XorInPlace(span6, span5);
			aes.EncryptEcb(span6, span5, PaddingMode.None);
		}
		return span5.ToArray();
	}

	private static void DoubleCmacBlock(ReadOnlySpan<byte> input, Span<byte> output)
	{
		int num = 0;
		for (int num2 = 15; num2 >= 0; num2--)
		{
			int num3 = input[num2];
			output[num2] = (byte)((num3 << 1) | num);
			num = num3 >> 7;
		}
		if (num != 0)
		{
			output[15] ^= 135;
		}
	}

	private static void XorInPlace(Span<byte> target, ReadOnlySpan<byte> value)
	{
		for (int i = 0; i < target.Length; i++)
		{
			target[i] ^= value[i];
		}
	}

	private static int Delta18(uint next, uint previous)
	{
		int num = checked((int)next - (int)previous);
		if (num <= 0)
		{
			num += 262144;
		}
		return num;
	}

	private static void DecodeKrakenSpan(byte[] payload, byte[] output, int firstChunk, ProsperoNapsSpan span)
	{
		int flags = (int)((uint)(((span.Even & 4) != 0) ? 2 : 0) | (((span.Even & 2) != 0) ? 1u : 0u) | (uint)(((span.Odd & 4) != 0) ? 32 : 0)) | (((span.Odd & 2) != 0) ? 16 : 0);
		KrakenDecodeStatus krakenDecodeStatus = KrakenDecoder.DecodeBlock(payload, flags, firstChunk, output);
		if (krakenDecodeStatus != KrakenDecodeStatus.Success)
		{
			throw new InvalidDataException($"NAPS span {span.Index} (CBI {span.CblockInfoIndex}, stored=0x{span.StoredOffset:x}, compressed=0x{span.CompressedLength:x}, first=0x{firstChunk:x}, uncompressed=0x{span.UncompressedLength:x}) Kraken decode failed ({krakenDecodeStatus}, modes {span.Even}/{span.Odd}, payload={Convert.ToHexString(payload.AsSpan(0, Math.Min(16, payload.Length)))}).");
		}
	}
}
