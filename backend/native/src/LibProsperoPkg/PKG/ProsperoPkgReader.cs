using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LibProsperoPkg.PKG;

public static class ProsperoPkgReader
{
	public static ProsperoPkgType? DetectType(string path)
	{
		using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		return DetectType(stream);
	}

	public static ProsperoPkgType? DetectType(Stream stream)
	{
		ArgumentNullException.ThrowIfNull(stream, "stream");
		if (stream.Length < 6)
		{
			return null;
		}
		stream.Position = 0L;
		Span<byte> span = stackalloc byte[4];
		stream.ReadExactly(span);
		if (span.SequenceEqual(ProsperoPkgLayout.CntMagic))
		{
			return ProsperoPkgType.Meta;
		}
		if (span.SequenceEqual(ProsperoPkgLayout.FihMagic))
		{
			stream.Position = 5L;
			return stream.ReadByte() switch
			{
				128 => (ProsperoPkgType?)ProsperoPkgType.FullRetail, 
				0 => ProsperoPkgType.FullDebug, 
				_ => null, 
			};
		}
		return null;
	}

	public static ProsperoPkg Read(string path)
	{
		using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		return Read(stream);
	}

	public static ProsperoPkg Read(Stream stream)
	{
		ArgumentNullException.ThrowIfNull(stream, "stream");
		ProsperoPkgType prosperoPkgType = DetectType(stream) ?? throw new InvalidDataException("Not a recognisable PS5 PKG (unknown magic).");
		if (prosperoPkgType == ProsperoPkgType.Meta)
		{
			ProsperoPkgHeader header = ReadHeader(stream, 0L);
			List<ProsperoPkgEntry> entries = ReadEntryTable(stream, header, 0L);
			ResolveNames(stream, entries, 0L);
			return new ProsperoPkg
			{
				Type = prosperoPkgType,
				Header = header,
				Entries = entries
			};
		}
		ProsperoFihHeader prosperoFihHeader = ReadFihHeader(stream);
		if (prosperoFihHeader.EmbeddedCntOffset == 0L)
		{
			return new ProsperoPkg
			{
				Type = prosperoPkgType,
				Fih = prosperoFihHeader
			};
		}
		if (prosperoFihHeader.EmbeddedCntOffset > (ulong)stream.Length || 1440uL > (ulong)(stream.Length - (long)prosperoFihHeader.EmbeddedCntOffset))
		{
			throw new InvalidDataException("Embedded CNT header lies outside the package.");
		}
		long embeddedCntOffset = (long)prosperoFihHeader.EmbeddedCntOffset;
		ProsperoPkgHeader header2 = ReadHeader(stream, embeddedCntOffset);
		List<ProsperoPkgEntry> entries2 = ReadEntryTable(stream, header2, embeddedCntOffset);
		ResolveNames(stream, entries2, embeddedCntOffset);
		return new ProsperoPkg
		{
			Type = prosperoPkgType,
			Fih = prosperoFihHeader,
			Header = header2,
			Entries = entries2
		};
	}

	private static ProsperoFihHeader ReadFihHeader(Stream stream)
	{
		byte[] array = new byte[256];
		stream.Position = 0L;
		ReadExactly(stream, array, 0, array.Length);
		Span<byte> span = array.AsSpan();
		ProsperoFihHeader prosperoFihHeader = new ProsperoFihHeader
		{
			SignedByte = array[5]
		};
		prosperoFihHeader.PfsImageOffset = BinaryPrimitives.ReadUInt64LittleEndian(span[16..]);
		prosperoFihHeader.PfsImageSize = BinaryPrimitives.ReadUInt64LittleEndian(span[24..]);
		prosperoFihHeader.EmbeddedCntOffset = BinaryPrimitives.ReadUInt64LittleEndian(span[88..]);
		prosperoFihHeader.InnerImageBlockCount = BinaryPrimitives.ReadUInt32LittleEndian(span[144..]);
		prosperoFihHeader.MetadataBlockCount = BinaryPrimitives.ReadUInt32LittleEndian(span[148..]);
		prosperoFihHeader.NapsLayoutSize = BinaryPrimitives.ReadUInt64LittleEndian(span[168..]);
		return prosperoFihHeader;
	}

	private static ProsperoPkgHeader ReadHeader(Stream stream, long baseOffset)
	{
		byte[] array = new byte[1440];
		stream.Position = baseOffset;
		ReadExactly(stream, array, 0, array.Length);
		Span<byte> span = array.AsSpan();
		if (!span.Slice(0, 4).SequenceEqual(ProsperoPkgLayout.CntMagic))
		{
			throw new InvalidDataException("Embedded container has invalid CNT magic.");
		}
		ProsperoPkgHeader prosperoPkgHeader = new ProsperoPkgHeader
		{
			Magic = array[..4]
		};
		prosperoPkgHeader.Flags = BinaryPrimitives.ReadUInt32BigEndian(span[4..]);
		prosperoPkgHeader.EntryCount = BinaryPrimitives.ReadUInt32BigEndian(span[16..]);
		prosperoPkgHeader.ScEntryCount = BinaryPrimitives.ReadUInt16BigEndian(span[20..]);
		prosperoPkgHeader.EntryTableOffset = BinaryPrimitives.ReadUInt32BigEndian(span[24..]);
		prosperoPkgHeader.BodyOffset = BinaryPrimitives.ReadUInt64BigEndian(span[32..]);
		prosperoPkgHeader.BodySize = BinaryPrimitives.ReadUInt64BigEndian(span[40..]);
		prosperoPkgHeader.ContentId = ReadNulTrimmedAscii(span.Slice(64, 48));
		prosperoPkgHeader.DrmType = BinaryPrimitives.ReadUInt32BigEndian(span[112..]);
		prosperoPkgHeader.ContentType = BinaryPrimitives.ReadUInt32BigEndian(span[116..]);
		return prosperoPkgHeader;
	}

	private static List<ProsperoPkgEntry> ReadEntryTable(Stream stream, ProsperoPkgHeader header, long baseOffset)
	{
		long num = stream.Length - baseOffset;
		if (header.EntryTableOffset > num || header.EntryCount > 65536 || (long)header.EntryCount * 32L > num - header.EntryTableOffset)
		{
			throw new InvalidDataException("PS5 PKG entry table is malformed (entry count out of range).");
		}
		List<ProsperoPkgEntry> list = new List<ProsperoPkgEntry>((int)header.EntryCount);
		byte[] array = new byte[32];
		stream.Position = baseOffset + header.EntryTableOffset;
		for (uint num2 = 0u; num2 < header.EntryCount; num2++)
		{
			ReadExactly(stream, array, 0, array.Length);
			Span<byte> span = array.AsSpan();
			uint num3 = BinaryPrimitives.ReadUInt32BigEndian(span);
			ProsperoPkgEntry prosperoPkgEntry = new ProsperoPkgEntry
			{
				RawId = num3,
				Id = (Enum.IsDefined(typeof(ProsperoEntryId), num3) ? ((ProsperoEntryId)num3) : ProsperoEntryId.Unknown)
			};
			prosperoPkgEntry.NameTableOffset = BinaryPrimitives.ReadUInt32BigEndian(span[4..]);
			prosperoPkgEntry.Flags1 = BinaryPrimitives.ReadUInt32BigEndian(span[8..]);
			prosperoPkgEntry.Flags2 = BinaryPrimitives.ReadUInt32BigEndian(span[12..]);
			prosperoPkgEntry.DataOffset = BinaryPrimitives.ReadUInt32BigEndian(span[16..]);
			prosperoPkgEntry.DataSize = BinaryPrimitives.ReadUInt32BigEndian(span[20..]);
			list.Add(prosperoPkgEntry);
		}
		return list;
	}

	private static void ResolveNames(Stream stream, List<ProsperoPkgEntry> entries, long baseOffset)
	{
		ProsperoPkgEntry prosperoPkgEntry = null;
		foreach (ProsperoPkgEntry entry in entries)
		{
			if (entry.Id == ProsperoEntryId.EntryNames)
			{
				prosperoPkgEntry = entry;
				break;
			}
		}
		if (prosperoPkgEntry == null || prosperoPkgEntry.DataSize == 0)
		{
			return;
		}
		long num = stream.Length - baseOffset;
		if (prosperoPkgEntry.DataOffset > num || prosperoPkgEntry.DataSize > num - prosperoPkgEntry.DataOffset)
		{
			throw new InvalidDataException("PS5 PKG name table lies outside the package.");
		}
		Dictionary<uint, string> dictionary = new Dictionary<uint, string>();
		byte[] array = new byte[4096];
		foreach (ProsperoPkgEntry entry2 in entries)
		{
			if (entry2.NameTableOffset == 0 || entry2.NameTableOffset >= prosperoPkgEntry.DataSize)
			{
				continue;
			}
			if (!dictionary.TryGetValue(entry2.NameTableOffset, out var value))
			{
				stream.Position = baseOffset + prosperoPkgEntry.DataOffset + entry2.NameTableOffset;
				long num2 = prosperoPkgEntry.DataSize - entry2.NameTableOffset;
				StringBuilder stringBuilder = new StringBuilder();
				while (num2 > 0)
				{
					int num3 = (int)Math.Min(array.Length, num2);
					stream.ReadExactly(array.AsSpan(0, num3));
					int num4 = array.AsSpan(0, num3).IndexOf<byte>(0);
					stringBuilder.Append(Encoding.ASCII.GetString(array, 0, (num4 < 0) ? num3 : num4));
					if (num4 >= 0)
					{
						break;
					}
					num2 -= num3;
				}
				value = stringBuilder.ToString();
				dictionary.Add(entry2.NameTableOffset, value);
			}
			entry2.Name = value;
		}
	}

	private static string ReadNulTrimmedAscii(ReadOnlySpan<byte> span)
	{
		int num = span.IndexOf((byte)0);
		if (num < 0)
		{
			num = span.Length;
		}
		return Encoding.ASCII.GetString(span.Slice(0, num));
	}

	private static void ReadExactly(Stream stream, byte[] buffer, int offset, int count)
	{
		int num;
		for (int i = 0; i < count; i += num)
		{
			num = stream.Read(buffer, offset + i, count - i);
			if (num == 0)
			{
				throw new EndOfStreamException("Unexpected end of PS5 PKG while reading container.");
			}
		}
	}
}
