// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LibUltraPkg.Content;

public static class ProsperoFself
{
	private readonly record struct SelectedSegment(int PhdrIndex, int FileOffset, int FileSize);

	public const uint Magic = 4009038932u;

	public const uint OrbisMagic = 490542415u;

	private const int SceHeaderSize = 32;

	private const int SegEntrySize = 32;

	private const int ExtInfoSize = 64;

	private const int ControlRegionSize = 48;

	private const int MetaBlockSize = 80;

	private const int MetaFooterSize = 80;

	private const int SignatureSize = 544;

	private const int DigestSize = 32;

	private const int SignedBlockSize = 16384;

	private const int FooterMarkerOffset = 48;

	private const uint DefaultProgramType = 268435713u;

	private const ulong PaidExec = 3530822107858468865uL;

	private const ulong PaidDynamic = 3530822107858468866uL;

	private const ulong PaidExecA = 3530822107858473217uL;

	private const ulong PaidDynamicA = 3530822107858473218uL;

	private const ulong PaidExecB = 3530822107858472961uL;

	private const ulong PaidDynamicB = 3530822107858472962uL;

	private const int ElfHeaderSize = 64;

	private const int ElfPhdrSize = 56;

	private const int ExInfoByteOffset = 16128;

	private const int MaxMetadataProbeSize = 67108864;

	private const uint PtLoad = 1u;

	private const uint PtModuleData = 1627389952u;

	private const uint PtRelro = 1627389968u;

	private const uint PtComment = 1879047936u;

	public static bool IsSelf(ReadOnlySpan<byte> data)
	{
		if (data.Length < 32)
		{
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(data);
		if (num == 490542415 || num == 4009038932u)
		{
			return true;
		}
		return false;
	}

	public static bool IsElf(ReadOnlySpan<byte> data)
	{
		if (data.Length >= 64 && data[0] == 127 && data[1] == 69 && data[2] == 76)
		{
			return data[3] == 70;
		}
		return false;
	}

	internal static bool IsElf(Stream image, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(image, "image");
		if (!image.CanRead || !image.CanSeek)
		{
			throw new ArgumentException("Executable stream must be readable and seekable.", "image");
		}
		long position = image.Position;
		try
		{
			Span<byte> destination = stackalloc byte[64];
			image.Position = 0L;
			return IsElf(destination[..ReadAtMost(image, destination, cancellationToken)]);
		}
		finally
		{
			image.Position = position;
		}
	}

	public static bool TryGetSdkVersion(byte[] image, out ulong sdkVersion)
	{
		ArgumentNullException.ThrowIfNull(image, "image");
		return TryDecodeSdkVersion(GetSceVersionRecords(image), out sdkVersion);
	}

	public static bool TryGetSdkVersion(Stream image, out ulong sdkVersion, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(image, "image");
		if (!image.CanRead || !image.CanSeek)
		{
			throw new ArgumentException("Executable stream must be readable and seekable.", "image");
		}
		long position = image.Position;
		try
		{
			return TryDecodeSdkVersion(ReadSceVersionRecords(image, cancellationToken), out sdkVersion);
		}
		finally
		{
			image.Position = position;
		}
	}

	private static bool TryDecodeSdkVersion(ReadOnlySpan<byte> records, out ulong sdkVersion)
	{
		ulong num = 0uL;
		bool flag = false;
		int num4;
		for (int i = 0; i + 4 <= records.Length; i += num4)
		{
			int num2 = i + 2;
			int num3 = BinaryPrimitives.ReadUInt16LittleEndian(records[num2..]);
			num4 = num3 + 4;
			if (num3 < 17 || num4 > records.Length - i)
			{
				break;
			}
			int num5 = num3 - 17;
			int num6 = i + 5 + num5;
			num2 = num6;
			ulong num7 = BinaryPrimitives.ReadUInt64BigEndian(records[num2..]);
			if (!flag || num7 > num)
			{
				num = num7;
				flag = true;
			}
		}
		if (!flag)
		{
			sdkVersion = 0uL;
			return false;
		}
		sdkVersion = num;
		return true;
	}

	public static bool TryGetSceVersionRecord(byte[] image, out byte[] record)
	{
		ArgumentNullException.ThrowIfNull(image, "image");
		return TryGetFirstSceVersionRecord(GetSceVersionRecords(image), out record);
	}

	internal static bool TryGetSceVersionRecord(Stream image, out byte[] record, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(image, "image");
		if (!image.CanRead || !image.CanSeek)
		{
			throw new ArgumentException("Executable stream must be readable and seekable.", "image");
		}
		long position = image.Position;
		try
		{
			return TryGetFirstSceVersionRecord(ReadSceVersionRecords(image, cancellationToken), out record);
		}
		finally
		{
			image.Position = position;
		}
	}

	private static bool TryGetFirstSceVersionRecord(ReadOnlySpan<byte> records, out byte[] record)
	{
		int num = 0;
		if (num + 4 <= records.Length)
		{
			int num2 = num + 2;
			int num3 = BinaryPrimitives.ReadUInt16LittleEndian(records.Slice(num2, records.Length - num2));
			int num4 = num3 + 4;
			if (num3 >= 17 && num4 <= records.Length - num)
			{
				int num5 = num3 - 17;
				int start = num + 5 + num5;
				record = records.Slice(start, 8).ToArray();
				return true;
			}
		}
		record = Array.Empty<byte>();
		return false;
	}

	internal static byte[] BuildSdkVersionTuple(ulong sdkVersion)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt64BigEndian(array, sdkVersion);
		return array;
	}

	internal static byte[] BuildSdkVersionRecord(string moduleName, ulong sdkVersion)
	{
		return BuildSceVersionRecord(moduleName, BuildSdkVersionTuple(sdkVersion));
	}

	internal static bool TryBuildSelfSdkVersionPatch(Stream image, ulong sdkVersion, out long offset, out byte[] replacement, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(image, "image");
		if (!image.CanRead || !image.CanSeek)
		{
			throw new ArgumentException("Executable stream must be readable and seekable.", "image");
		}
		long position = image.Position;
		try
		{
			if (!TryBuildSelfRewritePlan(image, sdkVersion, out SelfRewritePlan plan, cancellationToken) || (object)plan == null || !plan.HasVersionTrailer)
			{
				offset = 0L;
				replacement = Array.Empty<byte>();
				return false;
			}
			offset = plan.PatchOffset;
			replacement = plan.Patch;
			return true;
		}
		finally
		{
			image.Position = position;
		}
	}

	internal static bool TryBuildSelfRewritePlan(Stream image, ulong? sdkVersion, out SelfRewritePlan? plan, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(image, "image");
		if (!image.CanRead || !image.CanSeek)
		{
			throw new ArgumentException("Executable stream must be readable and seekable.", "image");
		}
		long position = image.Position;
		try
		{
			Span<byte> span = stackalloc byte[64];
			image.Position = 0L;
			if (!IsSelf(span[..ReadAtMost(image, span, cancellationToken)]))
			{
				plan = null;
				return false;
			}
			bool rewriteMagic = BinaryPrimitives.ReadUInt32LittleEndian(span) == 490542415;
			ulong num = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(16, span.Length - 16));
			if (num < 32 || num > (ulong)image.Length)
			{
				plan = new SelfRewritePlan(rewriteMagic, HasVersionTrailer: false, 0L, Array.Empty<byte>());
				return true;
			}
			long num2 = checked((long)num);
			long num3 = Math.Max(0L, num2 - 15);
			long num4 = image.Length - num3;
			if (num4 <= 0 || num4 > 67108864)
			{
				plan = new SelfRewritePlan(rewriteMagic, HasVersionTrailer: false, 0L, Array.Empty<byte>());
				return true;
			}
			byte[] array;
			int num5;
			int num6;
			checked
			{
				array = new byte[(int)num4];
				image.Position = num3;
				if (!ReadExactly(image, array, cancellationToken))
				{
					plan = new SelfRewritePlan(rewriteMagic, HasVersionTrailer: false, 0L, Array.Empty<byte>());
					return true;
				}
				num5 = (int)(num2 - num3);
				num6 = Math.Min(15, num5);
			}
			for (int i = 0; i <= num6; i++)
			{
				ReadOnlySpan<byte> records = array.AsSpan(num5 - i);
				if (!IsCompleteSceVersionRecordSequence(records))
				{
					continue;
				}
				bool num7 = i != 0 || sdkVersion.HasValue;
				byte[] array2 = Array.Empty<byte>();
				if (num7)
				{
					byte[] array3;
					if (sdkVersion.HasValue)
					{
						ulong valueOrDefault = sdkVersion.GetValueOrDefault();
						array3 = OverrideSdkVersionRecords(records, valueOrDefault);
					}
					else
					{
						array3 = records.ToArray();
					}
					byte[] array4 = array3;
					array2 = new byte[checked(i + array4.Length)];
					array4.CopyTo(array2, i);
				}
				plan = new SelfRewritePlan(rewriteMagic, HasVersionTrailer: true, num2 - i, array2);
				return true;
			}
			plan = new SelfRewritePlan(rewriteMagic, HasVersionTrailer: false, 0L, Array.Empty<byte>());
			return true;
		}
		finally
		{
			image.Position = position;
		}
	}

	private static byte[] OverrideSdkVersionRecords(ReadOnlySpan<byte> records, ulong sdkVersion)
	{
		if (!IsCompleteSceVersionRecordSequence(records))
		{
			throw new InvalidDataException("The .sceversion record stream is malformed.");
		}
		byte[] array = records.ToArray();
		Span<byte> destination = stackalloc byte[8];
		BinaryPrimitives.WriteUInt64BigEndian(destination, sdkVersion);
		int num;
		for (int i = 0; i < array.Length; i += num + 4)
		{
			num = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(i + 2));
			int num2 = num - 17;
			int num3 = i + 5 + num2;
			destination.CopyTo(array.AsSpan(num3, 8));
			destination.CopyTo(array.AsSpan(num3 + 8, 8));
		}
		return array;
	}

	private static byte[] ReadSceVersionRecords(Stream image, CancellationToken cancellationToken)
	{
		Span<byte> destination = stackalloc byte[64];
		image.Position = 0L;
		ReadOnlySpan<byte> readOnlySpan = destination[..ReadAtMost(image, destination, cancellationToken)];
		if (IsSelf(readOnlySpan))
		{
			ulong num = BinaryPrimitives.ReadUInt64LittleEndian(readOnlySpan.Slice(16, readOnlySpan.Length - 16));
			if (num < 32 || num > (ulong)image.Length)
			{
				return Array.Empty<byte>();
			}
			long num2 = checked((long)num);
			long num3 = Math.Max(0L, num2 - 15);
			long num4 = image.Length - num3;
			if (num4 <= 0 || num4 > 67108864)
			{
				return Array.Empty<byte>();
			}
			checked
			{
				byte[] array = new byte[(int)num4];
				image.Position = num3;
				if (!ReadExactly(image, array, cancellationToken))
				{
					return Array.Empty<byte>();
				}
				int boundary = (int)(num2 - num3);
				return FindSelfSceVersionRecords(array, boundary).ToArray();
			}
		}
		if (!IsElf(readOnlySpan))
		{
			return Array.Empty<byte>();
		}
		return ReadElfSceVersionRecords(image, readOnlySpan, cancellationToken);
	}

	private static ReadOnlySpan<byte> GetSceVersionRecords(byte[] image)
	{
		if (IsElf(image))
		{
			return FindElfSection(image, ".sceversion");
		}
		if (IsSelf(image))
		{
			ulong num = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(16));
			if (num <= (ulong)image.LongLength)
			{
				return FindSelfSceVersionRecords(image, checked((int)num));
			}
		}
		return ReadOnlySpan<byte>.Empty;
	}

	private static ReadOnlySpan<byte> FindSelfSceVersionRecords(ReadOnlySpan<byte> image, int boundary)
	{
		if ((uint)boundary > (uint)image.Length)
		{
			return ReadOnlySpan<byte>.Empty;
		}
		int num = Math.Min(15, boundary);
		for (int i = 0; i <= num; i++)
		{
			int num2 = boundary - i;
			ReadOnlySpan<byte> readOnlySpan = image.Slice(num2, image.Length - num2);
			if (IsCompleteSceVersionRecordSequence(readOnlySpan))
			{
				return readOnlySpan;
			}
		}
		return ReadOnlySpan<byte>.Empty;
	}

	private static int ReadAtMost(Stream source, Span<byte> destination, CancellationToken cancellationToken)
	{
		int i;
		int num;
		for (i = 0; i < destination.Length; i += num)
		{
			cancellationToken.ThrowIfCancellationRequested();
			num = source.Read(destination.Slice(i, Math.Min(1048576, destination.Length - i)));
			if (num == 0)
			{
				break;
			}
		}
		return i;
	}

	private static bool ReadExactly(Stream source, Span<byte> destination, CancellationToken cancellationToken)
	{
		return ReadAtMost(source, destination, cancellationToken) == destination.Length;
	}

	private static byte[] ReadElfSceVersionRecords(Stream elf, ReadOnlySpan<byte> elfHeader, CancellationToken cancellationToken)
	{
		ulong num = BinaryPrimitives.ReadUInt64LittleEndian(elfHeader[40..]);
		int num2 = BinaryPrimitives.ReadUInt16LittleEndian(elfHeader[58..]);
		int num3 = BinaryPrimitives.ReadUInt16LittleEndian(elfHeader[60..]);
		int num4 = BinaryPrimitives.ReadUInt16LittleEndian(elfHeader[62..]);
		if (num == 0L || num3 == 0 || num2 < 64 || num4 >= num3)
		{
			return Array.Empty<byte>();
		}
		byte[] data;
		byte[] payload;
		ReadOnlySpan<byte> other;
		checked
		{
			long size = unchecked((long)num3) * unchecked((long)num2);
			if (!TryReadRange(elf, num, unchecked((ulong)size), 67108864, cancellationToken, out data))
			{
				return Array.Empty<byte>();
			}
			ReadOnlySpan<byte> sectionHeader = data.AsSpan(num4 * num2, num2);
			if (!TryReadElfSection(elf, sectionHeader, 67108864, cancellationToken, out payload))
			{
				return Array.Empty<byte>();
			}
			other = ".sceversion"u8;
		}
		for (int i = 0; i < num3; i++)
		{
			ReadOnlySpan<byte> readOnlySpan = data.AsSpan(checked(i * num2), num2);
			uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan);
			if (num5 >= payload.Length)
			{
				continue;
			}
			ReadOnlySpan<byte> span = payload.AsSpan((int)num5);
			int num6 = span.IndexOf((byte)0);
			if (num6 >= 0 && span.Slice(0, num6).SequenceEqual(other))
			{
				if (!TryReadElfSection(elf, readOnlySpan, 67108864, cancellationToken, out byte[] payload2))
				{
					return Array.Empty<byte>();
				}
				return payload2;
			}
		}
		return Array.Empty<byte>();
	}

	private static bool TryReadElfSection(Stream elf, ReadOnlySpan<byte> sectionHeader, int maximumSize, CancellationToken cancellationToken, out byte[] payload)
	{
		ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(sectionHeader[24..]);
		ulong size = BinaryPrimitives.ReadUInt64LittleEndian(sectionHeader[32..]);
		return TryReadRange(elf, offset, size, maximumSize, cancellationToken, out payload);
	}

	private static bool TryReadRange(Stream source, ulong offset, ulong size, int maximumSize, CancellationToken cancellationToken, out byte[] data)
	{
		if (offset > long.MaxValue || size > (ulong)maximumSize || offset > (ulong)source.Length || size > (ulong)(source.Length - (long)offset))
		{
			data = Array.Empty<byte>();
			return false;
		}
		data = new byte[(uint)size];
		source.Position = (long)offset;
		if (ReadExactly(source, data, cancellationToken))
		{
			return true;
		}
		data = Array.Empty<byte>();
		return false;
	}

	private static bool IsCompleteSceVersionRecordSequence(ReadOnlySpan<byte> records)
	{
		if (records.IsEmpty)
		{
			return false;
		}
		int num = 0;
		int num2 = 0;
		while (num < records.Length)
		{
			if (records.Length - num < 4 || records[num] != 0 || records[num + 1] != 0)
			{
				return false;
			}
			int num3 = num + 2;
			int num4 = BinaryPrimitives.ReadUInt16LittleEndian(records.Slice(num3, records.Length - num3));
			int num5 = num4 + 4;
			if (num4 < 18 || num5 > records.Length - num || records[num + 4] != 8)
			{
				return false;
			}
			int num6 = num4 - 17;
			ReadOnlySpan<byte> span = records.Slice(num + 5, num6);
			if (span[span.Length - 1] != 58 || span.IndexOfAnyExceptInRange((byte)32, (byte)126) >= 0)
			{
				return false;
			}
			int num7 = num + 5 + num6;
			if (!records.Slice(num7, 8).SequenceEqual(records.Slice(num7 + 8, 8)))
			{
				return false;
			}
			num += num5;
			num2++;
		}
		return num2 != 0;
	}

	public static SelfImage Parse(ReadOnlySpan<byte> data)
	{
		if (!Validate(data, out string error))
		{
			throw new InvalidDataException(error);
		}
		uint programType = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
		int num = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
		int metaSize = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
		ulong fileSize = BinaryPrimitives.ReadUInt64LittleEndian(data[16..]);
		int num2 = BinaryPrimitives.ReadUInt16LittleEndian(data[24..]);
		List<SelfSegment> list = new List<SelfSegment>(num2);
		int num4;
		for (int i = 0; i < num2; i++)
		{
			int num3 = 32 + i * 32;
			num4 = num3;
			ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(data[num4..]);
			num4 = num3 + 8;
			ulong fileOffset = BinaryPrimitives.ReadUInt64LittleEndian(data[num4..]);
			num4 = num3 + 16;
			ulong fileSize2 = BinaryPrimitives.ReadUInt64LittleEndian(data[num4..]);
			num4 = num3 + 24;
			list.Add(new SelfSegment(flags, fileOffset, fileSize2, BinaryPrimitives.ReadUInt64LittleEndian(data[num4..])));
		}
		int num5 = 32 + num2 * 32;
		SelfExtInfo extInfo = null;
		byte[] elf = Array.Empty<byte>();
		num4 = num5;
		if (IsElf(data[num4..]))
		{
			num4 = num5 + 56;
			int num6 = BinaryPrimitives.ReadUInt16LittleEndian(data[num4..]);
			int num7 = 64 + num6 * 56;
			if (num5 + num7 <= data.Length)
			{
				elf = data.Slice(num5, num7).ToArray();
				int num8 = AlignUp(num5 + num7, 16);
				if (num8 + 64 <= num && num8 + 64 <= data.Length)
				{
					num4 = num8;
					ulong authorityId = BinaryPrimitives.ReadUInt64LittleEndian(data[num4..]);
					num4 = num8 + 8;
					ulong programType2 = BinaryPrimitives.ReadUInt64LittleEndian(data[num4..]);
					num4 = num8 + 16;
					ulong appVersion = BinaryPrimitives.ReadUInt64LittleEndian(data[num4..]);
					num4 = num8 + 24;
					extInfo = new SelfExtInfo(authorityId, programType2, appVersion, BinaryPrimitives.ReadUInt64LittleEndian(data[num4..]), data.Slice(num8 + 32, 32).ToArray());
				}
			}
		}
		return new SelfImage(programType, num, metaSize, fileSize, list, elf, extInfo);
	}

	public static bool Validate(ReadOnlySpan<byte> data, out string? error)
	{
		if (data.Length < 32)
		{
			error = "Buffer is smaller than an SCE header.";
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(data);
		if (num != 4009038932u && num != 490542415)
		{
			error = "Bad SCE magic.";
			return false;
		}
		int num2 = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
		int num3 = BinaryPrimitives.ReadUInt16LittleEndian(data[24..]);
		if (32 + (long)num3 * 32L > data.Length)
		{
			error = "Segment table overruns the buffer.";
			return false;
		}
		if (num2 > data.Length)
		{
			error = "Header size exceeds the buffer.";
			return false;
		}
		error = null;
		return true;
	}

	public static byte[] MakeFself(byte[] elf, FselfOptions? options = null)
	{
		ArgumentNullException.ThrowIfNull(elf, "elf");
		if (options == null)
		{
			options = new FselfOptions();
		}
		if (!IsElf(elf))
		{
			throw new ArgumentException("Input is not an ELF file.", "elf");
		}
		if (elf[4] != 2)
		{
			throw new ArgumentException("Only 64-bit ELF modules are supported.", "elf");
		}
		byte[] sceVersionRecord = options.SceVersionRecord;
		if (sceVersionRecord != null && sceVersionRecord.Length != 8)
		{
			throw new ArgumentException("The synthesized .sceversion tuple must contain exactly eight bytes.", "options");
		}
		ushort eType = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(16));
		ulong num = BinaryPrimitives.ReadUInt64LittleEndian(elf.AsSpan(32));
		if (num != 64)
		{
			throw new ArgumentException($"The ELF program-header table must follow the ELF header at 0x{64:X} (e_phoff is 0x{num:X}).", "elf");
		}
		int num2 = 64;
		int num3 = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(54));
		int num4 = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(56));
		if (num3 != 56)
		{
			throw new ArgumentException($"Unexpected ELF program-header size {num3}.", "elf");
		}
		if (num2 + (long)num4 * 56L > elf.Length)
		{
			throw new ArgumentException("ELF program headers overrun the file.", "elf");
		}
		List<SelectedSegment> list = SelectSegments(elf, num2, num4);
		if (list.Count == 0)
		{
			throw new ArgumentException("The ELF has no loadable segment content.", "elf");
		}
		int num5 = list.Count * 2;
		int num6 = 32 + num5 * 32;
		int num7 = 64 + num4 * 56;
		int num8 = AlignUp(num6 + num7, 16);
		int num9 = num8 + 64 + 48;
		int num10 = checked(num5 * 80 + 80 + 544);
		int num11 = num9 + num10;
		if (num9 > 65535 || num10 > 65535)
		{
			throw new ArgumentException($"The ELF has too many segments to fake-sign (header 0x{num9:X}, meta 0x{num10:X} exceed the 16-bit SCE fields).", "elf");
		}
		int[] array = new int[num5];
		int[] array2 = new int[list.Count];
		int num12 = num11;
		for (int i = 0; i < list.Count; i++)
		{
			checked
			{
				array2[i] = unchecked(checked(list[i].FileSize + 16384 - 1) / 16384) * 32;
			}
			array[i * 2] = num12;
			num12 = (array[i * 2 + 1] = num12 + array2[i]) + list[i].FileSize;
			if (i + 1 < list.Count)
			{
				num12 = AlignUp(num12, 16);
			}
		}
		int num13 = num12;
		ReadOnlySpan<byte> readOnlySpan = FindElfSection(elf, ".sceversion");
		ulong? sdkVersionOverride = options.SdkVersionOverride;
		object obj;
		if (sdkVersionOverride.HasValue)
		{
			ulong valueOrDefault = sdkVersionOverride.GetValueOrDefault();
			if (!readOnlySpan.IsEmpty)
			{
				obj = OverrideSdkVersionRecords(readOnlySpan, valueOrDefault);
				goto IL_035a;
			}
		}
		obj = null;
		goto IL_035a;
		IL_035a:
		byte[] array3 = (byte[])obj;
		byte[] array4 = null;
		if (readOnlySpan.IsEmpty && !string.IsNullOrWhiteSpace(options.SceVersionName))
		{
			byte[] sceVersionRecord2 = options.SceVersionRecord;
			if (sceVersionRecord2 != null && sceVersionRecord2.Length == 8)
			{
				sdkVersionOverride = options.SdkVersionOverride;
				byte[] array5;
				if (sdkVersionOverride.HasValue)
				{
					ulong valueOrDefault2 = sdkVersionOverride.GetValueOrDefault();
					array5 = BuildSdkVersionTuple(valueOrDefault2);
				}
				else
				{
					array5 = sceVersionRecord2.AsSpan().ToArray();
				}
				byte[] array6 = array5;
				array4 = BuildSceVersionRecord(options.SceVersionName, array6);
			}
		}
		ReadOnlySpan<byte> readOnlySpan2;
		if (array3 != null)
		{
			readOnlySpan2 = array3;
		}
		else
		{
			readOnlySpan2 = ((array4 != null) ? ((ReadOnlySpan<byte>)array4) : readOnlySpan);
		}
		byte[] array7 = new byte[checked(num13 + readOnlySpan2.Length)];
		Span<byte> span = array7.AsSpan();
		BinaryPrimitives.WriteUInt32LittleEndian(span, 4009038932u);
		span[4] = 16;
		span[5] = 1;
		span[6] = 1;
		span[7] = 18;
		BinaryPrimitives.WriteUInt32LittleEndian(span[8..], 268435713u);
		BinaryPrimitives.WriteUInt16LittleEndian(span[12..], (ushort)num9);
		BinaryPrimitives.WriteUInt16LittleEndian(span[14..], (ushort)num10);
		BinaryPrimitives.WriteUInt64LittleEndian(span[16..], (ulong)num13);
		BinaryPrimitives.WriteUInt16LittleEndian(span[24..], (ushort)num5);
		BinaryPrimitives.WriteUInt16LittleEndian(span[26..], 50);
		for (int j = 0; j < list.Count; j++)
		{
			int entry = 32 + j * 2 * 32;
			int entry2 = 32 + (j * 2 + 1) * 32;
			ulong flags = (ulong)(((long)(j * 2 + 1) << 20) | 0x10004);
			WriteSegment(span, entry, flags, (ulong)array[j * 2], (ulong)array2[j], (ulong)array2[j]);
			ulong flags2 = (ulong)(((long)list[j].PhdrIndex << 20) | 0x2804);
			WriteSegment(span, entry2, flags2, (ulong)array[j * 2 + 1], (ulong)list[j].FileSize, (ulong)list[j].FileSize);
		}
		Span<byte> span2 = elf.AsSpan(0, num7);
		int num14 = num6;
		span2.CopyTo(span[num14..]);
		ulong value = options.AuthorityId ?? DeriveAuthorityId(elf, eType);
		num14 = num8;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num14..], value);
		num14 = num8 + 8;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num14..], 1uL);
		num14 = num8 + 16;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num14..], options.AppVersion);
		num14 = num8 + 24;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num14..], options.FirmwareVersion);
		byte[] source = SHA256.HashData(elf);
		num14 = num8 + 32;
		source.CopyTo(span[num14..]);
		num14 = num8 + 64;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num14..], 3uL);
		int num15 = checked(num9 + num5 * 80);
		num14 = num15 + 48;
		BinaryPrimitives.WriteUInt32LittleEndian(span[num14..], 65536u);
		for (int k = 0; k < list.Count; k++)
		{
			span2 = elf.AsSpan(list[k].FileOffset, list[k].FileSize);
			num14 = array[k * 2 + 1];
			span2.CopyTo(span[num14..]);
		}
		num14 = num13;
		readOnlySpan2.CopyTo(span[num14..]);
		return array7;
	}

	private static byte[] BuildSceVersionRecord(string moduleName, ReadOnlySpan<byte> version)
	{
		string s = (moduleName.EndsWith(':') ? moduleName : (moduleName + ":"));
		byte[] bytes = Encoding.ASCII.GetBytes(s);
		int num;
		byte[] array;
		checked
		{
			num = 1 + bytes.Length + 16;
			if (num > 65535)
			{
				throw new ArgumentException("The synthesized .sceversion module name is too long.", "moduleName");
			}
			array = new byte[num + 4];
		}
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), (ushort)num);
		array[4] = 8;
		bytes.CopyTo(array, 5);
		version.CopyTo(array.AsSpan(5 + bytes.Length, 8));
		version.CopyTo(array.AsSpan(13 + bytes.Length, 8));
		return array;
	}

	private static List<SelectedSegment> SelectSegments(byte[] elf, int phoff, int phnum)
	{
		List<SelectedSegment> list = new List<SelectedSegment>();
		for (int i = 0; i < phnum; i++)
		{
			int num = phoff + i * 56;
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(elf.AsSpan(num));
			long num3 = (long)BinaryPrimitives.ReadUInt64LittleEndian(elf.AsSpan(num + 8));
			long num4 = (long)BinaryPrimitives.ReadUInt64LittleEndian(elf.AsSpan(num + 32));
			if (num4 > 0 && num3 + num4 <= elf.Length && (num2 == 1 || num2 == 1627389952 || num2 == 1627389968 || num2 == 1879047936))
			{
				list.Add(new SelectedSegment(i, (int)num3, (int)num4));
			}
		}
		return list;
	}

	private static ReadOnlySpan<byte> FindElfSection(byte[] elf, string sectionName)
	{
		ulong num = BinaryPrimitives.ReadUInt64LittleEndian(elf.AsSpan(40));
		int num2 = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(58));
		int num3 = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(60));
		int num4 = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(62));
		if (num == 0L || num3 == 0 || num2 < 64 || num4 >= num3 || num > int.MaxValue)
		{
			return ReadOnlySpan<byte>.Empty;
		}
		int num5 = (int)num;
		if (num5 + (long)num3 * (long)num2 > elf.Length)
		{
			return ReadOnlySpan<byte>.Empty;
		}
		int header = checked(num5 + num4 * num2);
		ReadOnlySpan<byte> readOnlySpan = SectionPayload(elf, header);
		for (int i = 0; i < num3; i++)
		{
			int num6 = checked(num5 + i * num2);
			uint num7 = BinaryPrimitives.ReadUInt32LittleEndian(elf.AsSpan(num6));
			if (num7 >= readOnlySpan.Length)
			{
				continue;
			}
			int num8 = (int)num7;
			ReadOnlySpan<byte> span = readOnlySpan.Slice(num8, readOnlySpan.Length - num8);
			int num9 = span.IndexOf((byte)0);
			if (num9 >= 0)
			{
				span = span.Slice(0, num9);
				if (span.SequenceEqual(Encoding.ASCII.GetBytes(sectionName)))
				{
					return SectionPayload(elf, num6);
				}
			}
		}
		return ReadOnlySpan<byte>.Empty;
		static ReadOnlySpan<byte> SectionPayload(byte[] source, int num11)
		{
			ulong num10 = BinaryPrimitives.ReadUInt64LittleEndian(source.AsSpan(num11 + 24));
			ulong num12 = BinaryPrimitives.ReadUInt64LittleEndian(source.AsSpan(num11 + 32));
			if (num10 > int.MaxValue || num12 > int.MaxValue || num10 > (ulong)source.LongLength || num12 > (ulong)(source.LongLength - (long)num10))
			{
				return ReadOnlySpan<byte>.Empty;
			}
			return source.AsSpan((int)num10, (int)num12);
		}
	}

	private static ulong DeriveAuthorityId(byte[] elf, ushort eType)
	{
		bool flag = eType == 2 || eType == 65024 || eType == 65040;
		return (byte)((16128 < elf.Length) ? elf[16128] : 0) switch
		{
			64 => flag ? 3530822107858473217uL : 3530822107858473218uL, 
			128 => flag ? 3530822107858472961uL : 3530822107858472962uL, 
			_ => flag ? 3530822107858468865uL : 3530822107858468866uL, 
		};
	}

	private static void WriteSegment(Span<byte> span, int entry, ulong flags, ulong offset, ulong fileSize, ulong memSize)
	{
		int num = entry;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num..], flags);
		num = entry + 8;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num..], offset);
		num = entry + 16;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num..], fileSize);
		num = entry + 24;
		BinaryPrimitives.WriteUInt64LittleEndian(span[num..], memSize);
	}

	private static int AlignUp(int value, int alignment)
	{
		return (value + alignment - 1) & ~(alignment - 1);
	}
}
