using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using LibProsperoPkg.PFS;
using LibProsperoPkg.PFS.Compression;
using LibProsperoPkg.Util;

namespace LibProsperoPkg.PKG;

public static class ProsperoNapsMeta
{
	private readonly record struct Meta18Block(ulong Co, uint Cs, uint Ps, uint C0, uint C1, uint Flag, bool IsHole, uint OwnerFlag, ulong Tail, long OnDiskOffset, uint OnDiskLen, ReadOnlyMemory<byte> Plaintext, long LogicalOffset, string? PlaintextPath = null, long PlaintextOffset = 0L, ProsperoInnerPlaintextIntegrityBlock? CachedIntegrity = null);

	private sealed class PlaintextBlockReader : IDisposable
	{
		private string? currentPath;

		private FileStream? currentStream;

		private byte[]? buffer;

		public ReadOnlySpan<byte> Read(ReadOnlyMemory<byte> plaintext, string? sourcePath, long sourceOffset, uint length)
		{
			int num = checked((int)length);
			if (plaintext.Length == num)
			{
				return plaintext.Span;
			}
			if (num == 0)
			{
				return ReadOnlySpan<byte>.Empty;
			}
			if (sourcePath == null)
			{
				throw new InvalidDataException($"NAPS integrity block requires {length:N0} plaintext bytes but no source is available.");
			}
			if (!string.Equals(currentPath, sourcePath, StringComparison.Ordinal))
			{
				currentStream?.Dispose();
				currentStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
				currentPath = sourcePath;
			}
			if (buffer == null || buffer.Length < num)
			{
				if (buffer != null)
				{
					ArrayPool<byte>.Shared.Return(buffer);
				}
				buffer = ArrayPool<byte>.Shared.Rent(num);
			}
			FileStream? fileStream = currentStream ?? throw new InvalidOperationException("NAPS plaintext source was not opened.");
			fileStream.Position = sourceOffset;
			fileStream.ReadExactly(buffer.AsSpan(0, num));
			return buffer.AsSpan(0, num);
		}

		public void Dispose()
		{
			currentStream?.Dispose();
			if (buffer != null)
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}
		}
	}

	public const int Meta300Length = 48;

	public const ulong Meta300KindId = 1001uL;

	public const ulong PfsBlockSize = 65536uL;

	public const ulong Meta300TrailingExtentSize = 131072uL;

	private const int Meta18BlockSize = 65536;

	private static readonly byte[] Meta18DataKey = new byte[16]
	{
		2, 45, 202, 246, 209, 17, 229, 143, 37, 147,
		110, 245, 70, 147, 69, 171
	};

	private static readonly byte[] Meta18TweakKey = new byte[16]
	{
		173, 172, 22, 55, 96, 218, 81, 70, 152, 194,
		69, 171, 76, 156, 66, 108
	};

	private static readonly byte[] Meta18Tweak = new byte[16]
	{
		60, 186, 16, 125, 0, 0, 0, 0, 0, 0,
		0, 0, 0, 0, 0, 0
	};

	private const long Meta18UBlock = 262144L;

	private const string PfsMetadataFileName = "*PFSmetadata";

	public static ReadOnlySpan<int> Meta300Ids => new int[4] { 300, 301, 302, 308 };

	public static byte[] BuildMeta300(ulong innerImageDataRegionSize)
	{
		byte[] array = new byte[48];
		Span<byte> span = array;
		BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(16, 8), innerImageDataRegionSize);
		BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(24, 8), 1001uL);
		BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(32, 8), innerImageDataRegionSize);
		BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(40, 8), 131072uL);
		return array;
	}

	public static byte[] BuildMeta300FromInnerImageSize(ulong innerImageSize)
	{
		if (innerImageSize < 131072)
		{
			throw new ArgumentOutOfRangeException("innerImageSize", $"inner-image size 0x{innerImageSize:X} is smaller than the 0x{131072uL:X} trailing extent");
		}
		return BuildMeta300(innerImageSize - 131072);
	}

	public static byte[] BuildMeta18(ulong innerImageSize, byte[] mountImage, IReadOnlyList<(string Path, long Size)> contentFiles, ProsperoPs5InnerImageResult? inner = null, IProsperoNapsIntegrityProvider? integrityProvider = null, byte[]? pfsImageKey = null, byte[]? pfsImageSeed = null, CancellationToken cancellationToken = default(CancellationToken), Action<string>? progressLogger = null)
	{
		ArgumentNullException.ThrowIfNull(mountImage, "mountImage");
		ArgumentNullException.ThrowIfNull(contentFiles, "contentFiles");
		return BuildMeta18Core(innerImageSize, mountImage.LongLength, mountImage, contentFiles, inner, integrityProvider, pfsImageKey, pfsImageSeed, cancellationToken, progressLogger);
	}

	public static byte[] BuildMeta18(ulong innerImageSize, long mountImageSize, IReadOnlyList<(string Path, long Size)> contentFiles, ProsperoPs5InnerImageResult inner, IProsperoNapsIntegrityProvider? integrityProvider = null, byte[]? pfsImageKey = null, byte[]? pfsImageSeed = null, CancellationToken cancellationToken = default(CancellationToken), Action<string>? progressLogger = null)
	{
		ArgumentNullException.ThrowIfNull(contentFiles, "contentFiles");
		ArgumentNullException.ThrowIfNull(inner, "inner");
		return BuildMeta18Core(innerImageSize, mountImageSize, Array.Empty<byte>(), contentFiles, inner, integrityProvider, pfsImageKey, pfsImageSeed, cancellationToken, progressLogger);
	}

	private static byte[] BuildMeta18Core(ulong innerImageSize, long mountImageSize, byte[] mountImage, IReadOnlyList<(string Path, long Size)> contentFiles, ProsperoPs5InnerImageResult? inner, IProsperoNapsIntegrityProvider? integrityProvider, byte[]? pfsImageKey, byte[]? pfsImageSeed, CancellationToken cancellationToken, Action<string>? progressLogger)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (innerImageSize < 65536 || mountImageSize < 65536)
		{
			return Array.Empty<byte>();
		}
		if (mountImageSize < 0 || mountImageSize % 65536 != 0L)
		{
			throw new ArgumentOutOfRangeException("mountImageSize", "Mount-image size must be a non-negative multiple of 64 KiB.");
		}
		uint value = (uint)(innerImageSize / 65536);
		int num;
		HashSet<uint> hashSet;
		List<Meta18Block> list;
		int num2;
		ProsperoNapsIntegrityContext item;
		byte[] array4;
		byte[] item2;
		byte[] item3;
		byte[] array6;
		List<byte> list2;
		scoped Span<byte> span;
		checked
		{
			num = (int)unchecked(mountImageSize / 65536);
			hashSet = inner?.Nodes.Where((ProsperoPs5MetaNode node) => !node.IsDirectory && (node.Flags & 0x40) != 0).Select((ProsperoPs5MetaNode node) => node.Afid).ToHashSet();
			list = ((inner != null) ? BuildInnerBlocks(inner, hashSet) : null);
			num2 = list?.FindIndex((Meta18Block b) => b.Tail == 1001) ?? (-1);
			(ProsperoNapsIntegrityContext Context, byte[] IhshPrefixes, byte[] RollingHashes) tuple = BuildIntegrityTables(innerImageSize, mountImage, inner, list, pfsImageKey, pfsImageSeed, cancellationToken, progressLogger);
			item = tuple.Context;
			item2 = tuple.IhshPrefixes;
			item3 = tuple.RollingHashes;
			byte[] array = integrityProvider?.BuildIhshPrefixes(item);
			byte[] array2 = integrityProvider?.BuildRollingHashes(item);
			byte[] array3 = integrityProvider?.BuildOuterBlockCheckCodes(item);
			ValidateProtectedTable(array, item.MappingBlocks.Count * 8, "ihsh prefix");
			ValidateProtectedTable(array2, item.MappingBlocks.Count * 8, "rhsh");
			ValidateProtectedTable(array3, item.PhysicalInnerBlockCount * 4, "obcc");
			byte[] array5;
			(array4, array5) = BuildPhysicalIntegrityTables(item, array3 == null, includeDigests: true, cancellationToken, progressLogger);
			if (array == null)
			{
				array = item2;
			}
			item2 = array;
			item3 = array2 ?? item3;
			array6 = array3 ?? array5;
			list2 = new List<byte>(4096);
			span = stackalloc byte[24];
			WriteU32(span, 0, 1u);
			WriteU32(span, 4, 80u);
			WriteU32(span, 8, value);
		}
		WriteU32(span, 12, (uint)(innerImageSize - 65536));
		WriteU32(span, 16, 1u);
		WriteU32(span, 20, 65536u);
		WriteRecord(list2, "phdr", 1, span);
		byte[] array7 = new byte[contentFiles.Count * 24];
		uint num3 = 0u;
		int i = 0;
		while (i < contentFiles.Count)
		{
			Span<byte> dst = array7.AsSpan(i * 24, 24);
			int num4;
			int num5;
			if (list != null)
			{
				num4 = ((contentFiles[i].Path == "*PFSmetadata") ? 1 : 0);
				if (num4 != 0)
				{
					num5 = 3;
					goto IL_02fc;
				}
			}
			else
			{
				num4 = 0;
			}
			num5 = (int)((inner == null || i >= inner.Placements.Count) ? 1 : checked((uint)PlacementBlockCount(inner.Placements[i])));
			goto IL_02fc;
			IL_02fc:
			uint num6 = (uint)num5;
			uint num7 = ((num4 == 0 && inner != null && i < inner.Placements.Count) ? checked((uint)Enumerable.Count(inner.SparseAfidHoles, (ProsperoPs5SparseAfidHole hole) => hole.Afid < inner.Placements[i].Afid)) : 0u);
			uint value2 = ((num4 != 0 && num2 >= 0) ? ((uint)num2) : checked(num3 + num7));
			uint value3 = ((num4 != 0) ? 1001u : 0u);
			uint value4 = ((num4 == 0 && inner != null && i < inner.Placements.Count && hashSet.Contains(inner.Placements[i].Afid)) ? 1u : 0u);
			BinaryPrimitives.WriteUInt64LittleEndian(value: (ulong)((num4 != 0 && inner != null) ? inner.MetadataPlaintext.Length : contentFiles[i].Size), destination: dst.Slice(0, 8));
			WriteU32(dst, 8, value2);
			WriteU32(dst, 12, num6);
			WriteU32(dst, 16, value3);
			WriteU32(dst, 20, value4);
			if (num4 == 0)
			{
				num3 = checked(num3 + num6);
			}
			i++;
		}
		WriteRecord(list2, "file", 2, array7);
		if (list != null)
		{
			byte[] array8 = new byte[contentFiles.Count * 56];
			for (int num8 = 0; num8 < contentFiles.Count; num8++)
			{
				Span<byte> span2 = array8.AsSpan(num8 * 56, 56);
				bool flag = contentFiles[num8].Path == "*PFSmetadata";
				ulong value5 = (ulong)((flag && inner != null) ? inner.MetadataPlaintext.Length : contentFiles[num8].Size);
				ulong value6;
				if (flag)
				{
					value6 = 3uL;
				}
				else
				{
					value6 = (ulong)((inner != null && num8 < inner.Placements.Count) ? PlacementBlockCount(inner.Placements[num8]) : 1);
				}
				BinaryPrimitives.WriteUInt64LittleEndian(span2.Slice(0, 8), 1uL);
				BinaryPrimitives.WriteUInt64LittleEndian(span2.Slice(8, 8), value5);
				BinaryPrimitives.WriteUInt64LittleEndian(span2.Slice(16, 8), value5);
				BinaryPrimitives.WriteUInt64LittleEndian(span2.Slice(24, 8), value6);
			}
			WriteRecord(list2, "ftyp", 1, array8);
		}
		if (list != null)
		{
			byte[] array9 = new byte[list.Count];
			for (int num9 = 0; num9 < list.Count; num9++)
			{
				array9[num9] = (byte)((list[num9].OwnerFlag == 1) ? 1 : 15);
			}
			WriteRecord(list2, "ibcl", 1, array9);
		}
		else
		{
			byte[] array10 = new byte[num];
			Array.Fill(array10, (byte)15);
			WriteRecord(list2, "ibcl", 1, array10);
		}
		if (list != null)
		{
			WriteRecord(list2, "ibcl", 1, new byte[list.Count]);
		}
		if (list != null)
		{
			byte[] array11 = new byte[list.Count * 40];
			for (int num10 = 0; num10 < list.Count; num10++)
			{
				Meta18Block meta18Block = list[num10];
				Span<byte> dst2 = array11.AsSpan(num10 * 40, 40);
				BinaryPrimitives.WriteUInt64LittleEndian(dst2.Slice(0, 8), meta18Block.Co);
				WriteU32(dst2, 8, meta18Block.Cs);
				WriteU32(dst2, 12, meta18Block.Ps);
				WriteU32(dst2, 16, meta18Block.C0);
				WriteU32(dst2, 20, meta18Block.C1);
				WriteU32(dst2, 24, (uint)(meta18Block.Co >> 16));
				WriteU32(dst2, 32, 1u);
				WriteU32(dst2, 36, meta18Block.Flag);
			}
			WriteRecord(list2, "i2ob", 1, array11);
		}
		else
		{
			byte[] array12 = new byte[num * 40];
			for (int num11 = 0; num11 < num; num11++)
			{
				Span<byte> dst3 = array12.AsSpan(num11 * 40, 40);
				BinaryPrimitives.WriteUInt64LittleEndian(dst3.Slice(0, 8), (ulong)num11 * 65536uL);
				WriteU32(dst3, 8, 65536u);
				WriteU32(dst3, 12, 65536u);
				WriteU32(dst3, 16, 65536u);
				WriteU32(dst3, 36, 1074331648u);
			}
			WriteRecord(list2, "i2ob", 1, array12);
		}
		if (list != null)
		{
			byte[] array13 = new byte[list.Count * 16];
			for (int num12 = 0; num12 < list.Count; num12++)
			{
				Span<byte> span3 = array13.AsSpan(num12 * 16, 16);
				BinaryPrimitives.WriteUInt64LittleEndian(span3.Slice(0, 8), list[num12].Co);
				BinaryPrimitives.WriteUInt64LittleEndian(span3.Slice(8, 8), list[num12].Co >> 16);
			}
			WriteRecord(list2, "i2op", 1, array13);
		}
		else
		{
			byte[] array14 = new byte[num * 16];
			for (int num13 = 0; num13 < num; num13++)
			{
				Span<byte> span4 = array14.AsSpan(num13 * 16, 16);
				BinaryPrimitives.WriteUInt64LittleEndian(span4.Slice(0, 8), (ulong)num13 * 65536uL);
				BinaryPrimitives.WriteUInt64LittleEndian(span4.Slice(8, 8), (ulong)num13 * 65536uL);
			}
			WriteRecord(list2, "i2op", 1, array14);
		}
		if (list != null)
		{
			byte[] array15 = new byte[list.Count * 48];
			for (int num14 = 0; num14 < list.Count; num14++)
			{
				Meta18Block meta18Block2 = list[num14];
				Span<byte> span5 = array15.AsSpan(num14 * 48, 48);
				item2.AsSpan(num14 * 8, 8).CopyTo(span5.Slice(0, 8));
				item.MappingBlocks[num14].Sha3Digest.AsSpan(0, 32).CopyTo(span5.Slice(8, 32));
				BinaryPrimitives.WriteUInt64LittleEndian(span5.Slice(40, 8), meta18Block2.Tail);
			}
			WriteRecord(list2, "ihsh", 1, array15);
		}
		else
		{
			byte[] array16 = new byte[num * 48];
			for (int num15 = 0; num15 < num; num15++)
			{
				Span<byte> span6 = array16.AsSpan(num15 * 48, 48);
				item2.AsSpan(num15 * 8, 8).CopyTo(span6.Slice(0, 8));
				item.MappingBlocks[num15].Sha3Digest.AsSpan(0, 32).CopyTo(span6.Slice(8, 32));
			}
			WriteRecord(list2, "ihsh", 1, array16);
		}
		byte[] array17 = new byte[checked((list?.Count ?? num) * 8)];
		item3.CopyTo(array17, 0);
		WriteRecord(list2, "rhsh", 1, array17);
		StringBuilder stringBuilder = new StringBuilder();
		foreach (var contentFile in contentFiles)
		{
			string item4 = contentFile.Path;
			stringBuilder.Append(item4.Replace('\\', '/'));
			stringBuilder.Append('\0');
		}
		WriteRecord(list2, "fstr", 1, Encoding.ASCII.GetBytes(stringBuilder.ToString()));
		Span<byte> span7 = stackalloc byte[20];
		WriteU32(span7, 4, value);
		WriteRecord(list2, "twek", 1, span7);
		WriteRecord(list2, "obdg", 1, array4);
		WriteRecord(list2, "obcc", 1, array6);
		byte[] array18 = BuildMeta300FromInnerImageSize(innerImageSize);
		WriteRecord(list2, "pgpl", 1, array18);
		WriteRecord(list2, "pgil", 1, array18);
		WriteRecord(list2, "pgpi", 1, array18);
		WriteRecord(list2, "pgpu", 1, array18);
		WriteRecord(list2, "gitt", 1, Encoding.ASCII.GetBytes("v1.5.0\0"));
		WriteRecord(list2, "gith", 1, Encoding.ASCII.GetBytes("7553c74caeba25754fbd4bee717652da631c08e4\0"));
		int num16 = (16 - list2.Count % 16) % 16;
		WriteRecord(list2, "zero", 1, new byte[num16]);
		return AesXtsTransform(list2.ToArray(), decrypt: false);
	}

	public static byte[] DecryptMeta18(byte[] encrypted)
	{
		ArgumentNullException.ThrowIfNull(encrypted, "encrypted");
		if (encrypted.Length == 0 || encrypted.Length % 16 != 0)
		{
			throw new InvalidDataException("naps_meta_18.dat must be a non-empty multiple of the 16-byte AES-XTS block size.");
		}
		return AesXtsTransform(encrypted, decrypt: true);
	}

	private static void WriteU32(Span<byte> dst, int offset, uint value)
	{
		BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(offset, 4), value);
	}

	private static void ValidateProtectedTable(byte[]? table, int expectedLength, string name)
	{
		if (table != null && table.Length != expectedLength)
		{
			throw new InvalidDataException($"NAPS {name} provider returned 0x{table.Length:X} bytes; expected 0x{expectedLength:X}.");
		}
	}

	private static void WriteRecord(List<byte> dst, string tag, byte version, ReadOnlySpan<byte> payload)
	{
		dst.Add((byte)tag[3]);
		dst.Add((byte)tag[2]);
		dst.Add((byte)tag[1]);
		dst.Add((byte)tag[0]);
		dst.Add(version);
		dst.Add(0);
		dst.Add(0);
		dst.Add(0);
		Span<byte> destination = stackalloc byte[8];
		BinaryPrimitives.WriteUInt64LittleEndian(destination, (ulong)payload.Length);
		for (int i = 0; i < 8; i++)
		{
			dst.Add(destination[i]);
		}
		for (int j = 0; j < payload.Length; j++)
		{
			dst.Add(payload[j]);
		}
	}

	private static byte[] AesXtsTransform(byte[] input, bool decrypt)
	{
		using Aes aes = Aes.Create();
		aes.Mode = CipherMode.ECB;
		aes.Padding = PaddingMode.None;
		aes.Key = Meta18DataKey;
		using Aes aes2 = Aes.Create();
		aes2.Mode = CipherMode.ECB;
		aes2.Padding = PaddingMode.None;
		aes2.Key = Meta18TweakKey;
		using ICryptoTransform cryptoTransform = (decrypt ? aes.CreateDecryptor() : aes.CreateEncryptor());
		using ICryptoTransform cryptoTransform2 = aes2.CreateEncryptor();
		byte[] array = cryptoTransform2.TransformFinalBlock(Meta18Tweak, 0, 16);
		byte[] array2 = new byte[input.Length];
		byte[] array3 = new byte[16];
		for (int i = 0; i < input.Length; i += 16)
		{
			for (int j = 0; j < 16; j++)
			{
				array3[j] = (byte)(input[i + j] ^ array[j]);
			}
			byte[] array4 = cryptoTransform.TransformFinalBlock(array3, 0, 16);
			for (int k = 0; k < 16; k++)
			{
				array2[i + k] = (byte)(array4[k] ^ array[k]);
			}
			array = GfMulAlpha(array);
		}
		return array2;
	}

	private static byte[] GfMulAlpha(byte[] t)
	{
		byte[] array = new byte[16];
		int num = 0;
		for (int i = 0; i < 16; i++)
		{
			int num2 = t[i];
			array[i] = (byte)(((num2 << 1) | num) & 0xFF);
			num = (num2 >> 7) & 1;
		}
		if (num != 0)
		{
			array[0] ^= 135;
		}
		return array;
	}

	private static int PlacementBlockCount(ProsperoPs5InnerPlacement placement)
	{
		IReadOnlyList<ProsperoInnerDataBlockChunk> compressionBlocks = placement.CompressionBlocks;
		if (compressionBlocks != null && compressionBlocks.Count > 0)
		{
			return compressionBlocks.Count;
		}
		checked
		{
			return (int)Math.Max(1L, unchecked(checked(placement.UncompressedSize + 262144 - 1) / 262144));
		}
	}

	private static List<Meta18Block> BuildInnerBlocks(ProsperoPs5InnerImageResult inner, IReadOnlySet<uint> executableAfids)
	{
		List<Meta18Block> list = new List<Meta18Block>();
		Dictionary<uint, byte[]> dictionary = new Dictionary<uint, byte[]>();
		IReadOnlyList<ProsperoPs5InnerPlacement> placements = inner.Placements;
		for (int i = 0; i < placements.Count; i++)
		{
			ProsperoPs5InnerPlacement placement = placements[i];
			uint ownerFlag = (executableAfids.Contains(placement.Afid) ? 1u : 0u);
			IReadOnlyList<ProsperoInnerDataBlockChunk> compressionBlocks = placement.CompressionBlocks;
			if (compressionBlocks != null && compressionBlocks.Count > 0)
			{
				long num = placement.OnDiskOffset;
				long num2 = 0L;
				int num3 = 0;
				foreach (ProsperoInnerDataBlockChunk item in compressionBlocks)
				{
					long num4 = ((item.OnDiskOffset >= 0) ? item.OnDiskOffset : num);
					checked
					{
						uint num5 = (uint)item.CompressedSize;
						uint num6 = (uint)item.UncompressedSize;
						bool flag = num2 >= 0 && num2 <= placement.PlainData.Length && num6 <= unchecked(placement.PlainData.Length - num2);
						if (!flag && placement.PlainDataPath == null)
						{
							throw new InvalidDataException($"NAPS placement {i} does not retain the 0x{num6:X}-byte plaintext block at 0x{num2:X}.");
						}
						uint num7 = (item.IsMultiChunk ? ((uint)item.FirstChunkCompressedSize) : num5);
						uint num8 = (item.IsMultiChunk ? unchecked(num5 - num7) : 0u);
						uint flag2;
						if (placement.StoreRaw)
						{
							flag2 = 1074331648u;
						}
						else
						{
							flag2 = ((num8 != 0) ? 1078263808u : 1074069504u);
						}
						list.Add(new Meta18Block(unchecked((ulong)num4), num5, num6, num7, num8, flag2, IsHole: false, ownerFlag, 0uL, num4, num5, flag ? placement.PlainData.Slice((int)num2, (int)num6) : ReadOnlyMemory<byte>.Empty, placement.LogicalOffset + num2, flag ? null : placement.PlainDataPath, num2, GetCapturedIntegrity(placement, num3, (int)num6)));
						num = num4 + num5;
						num2 += num6;
					}
					num3++;
				}
				continue;
			}
			long num9 = 0L;
			int num10 = 0;
			while (num9 < placement.UncompressedSize || num9 == 0L)
			{
				uint num11 = checked((uint)Math.Min(262144L, Math.Max(0L, placement.UncompressedSize - num9)));
				uint num12 = Math.Min(num11, 131072u);
				uint c = num11 - num12;
				long num13 = placement.OnDiskOffset + num9;
				bool flag3 = num9 >= 0 && num9 <= placement.PlainData.Length && num11 <= placement.PlainData.Length - num9;
				if (!flag3 && placement.PlainDataPath == null)
				{
					throw new InvalidDataException($"NAPS raw placement {i} does not retain the 0x{num11:X}-byte plaintext block at 0x{num9:X}.");
				}
				checked
				{
					list.Add(new Meta18Block(unchecked((ulong)num13), num11, num11, num12, c, 1074331648u, IsHole: false, ownerFlag, 0uL, num13, num11, flag3 ? placement.PlainData.Slice((int)num9, (int)num11) : ReadOnlyMemory<byte>.Empty, placement.LogicalOffset + num9, flag3 ? null : placement.PlainDataPath, num9, GetCapturedIntegrity(placement, num10, (int)num11)));
				}
				num9 += num11;
				num10++;
				if (num11 == 0)
				{
					break;
				}
			}
		}
		checked
		{
			foreach (ProsperoPs5SparseAfidHole sparseAfidHole in inner.SparseAfidHoles)
			{
				uint num14 = (uint)sparseAfidHole.Size;
				if (!dictionary.TryGetValue(num14, out var value))
				{
					value = (dictionary[num14] = new byte[num14]);
				}
				list.Add(new Meta18Block((ulong)inner.BlockInfoOnDiskOffset, 16u, num14, 8u, 8u, 1074855936u, IsHole: true, 0u, 0uL, 0L, 0u, value, sparseAfidHole.LogicalOffset, null, 0L));
			}
		}
		long num15 = inner.MetaBaseLogical - inner.DataEndLogical;
		if (num15 > 0)
		{
			int num16 = (int)((num15 + 262144 - 1) / 262144);
			Dictionary<uint, ulong> dictionary2 = new Dictionary<uint, ulong>();
			ulong num17 = (ulong)inner.BlockInfoOnDiskOffset;
			for (int j = 0; j < num16; j++)
			{
				uint num18 = (uint)Math.Min(262144L, num15 - (long)j * 262144L);
				if (!dictionary2.TryGetValue(num18, out var value2))
				{
					value2 = (dictionary2[num18] = num17);
					num17 += 16;
				}
				if (!dictionary.TryGetValue(num18, out var value3))
				{
					value3 = (dictionary[num18] = new byte[num18]);
				}
				checked
				{
					list.Add(new Meta18Block(value2, 16u, num18, 8u, 8u, 1074855936u, IsHole: true, 0u, 1001uL, 0L, 0u, value3, inner.DataEndLogical + unchecked((long)j) * 262144L, null, 0L));
				}
			}
		}
		IReadOnlyList<ProsperoInnerMetaBlockChunk> readOnlyList = inner.MetadataBlocks;
		if (readOnlyList.Count == 0 && inner.MetadataPlaintext.Length != 0)
		{
			readOnlyList = ProsperoCompressedPfsFile.Parse(ProsperoCompressedPfsImage.Pack(inner.MetadataPlaintext, 7, inner.CompressionBlockSize)).Blocks.Select((ProsperoPfsBlock b) => new ProsperoInnerMetaBlockChunk(b.CompressedSize, b.UncompressedSize, b.IsMultiChunk, b.FirstChunkCompressedSize, b.Flags)).ToList();
		}
		ulong num20 = (ulong)inner.MetadataOnDiskOffset;
		int num21 = 0;
		foreach (ProsperoInnerMetaBlockChunk item2 in readOnlyList)
		{
			uint compressedSize = (uint)item2.CompressedSize;
			int uncompressedSize = item2.UncompressedSize;
			if (num21 > inner.MetadataPlaintext.Length - uncompressedSize)
			{
				throw new InvalidDataException($"NAPS metadata map exceeds its 0x{inner.MetadataPlaintext.Length:X}-byte plaintext.");
			}
			bool flag4 = compressedSize == uncompressedSize;
			uint num22;
			if (flag4)
			{
				num22 = compressedSize;
			}
			else
			{
				num22 = (item2.IsMultiChunk ? ((uint)item2.FirstChunkCompressedSize) : compressedSize);
			}
			uint num23 = ((!flag4) ? (item2.IsMultiChunk ? (compressedSize - num22) : 0u) : 0u);
			uint flag5;
			if (flag4)
			{
				flag5 = 1074331648u;
			}
			else
			{
				flag5 = ((num23 != 0) ? 1078263808u : 1074069504u);
			}
			list.Add(new Meta18Block(num20, compressedSize, (uint)uncompressedSize, num22, num23, flag5, IsHole: false, 0u, 1001uL, (long)num20, compressedSize, inner.MetadataPlaintext.AsMemory(num21, uncompressedSize), checked(inner.MetaBaseLogical + num21), null, 0L));
			num20 += compressedSize;
			num21 += uncompressedSize;
		}
		return list.OrderBy((Meta18Block block) => block.LogicalOffset).ToList();
		static ProsperoInnerPlaintextIntegrityBlock? GetCapturedIntegrity(ProsperoPs5InnerPlacement prosperoPs5InnerPlacement, int blockIndex, int expectedSize)
		{
			if (prosperoPs5InnerPlacement.PlaintextIntegrityBlocks.Count == 0)
			{
				return null;
			}
			if ((uint)blockIndex >= (uint)prosperoPs5InnerPlacement.PlaintextIntegrityBlocks.Count)
			{
				throw new InvalidDataException($"NAPS placement AFID {prosperoPs5InnerPlacement.Afid} has fewer captured integrity blocks than its layout.");
			}
			ProsperoInnerPlaintextIntegrityBlock value4 = prosperoPs5InnerPlacement.PlaintextIntegrityBlocks[blockIndex];
			if (value4.PlaintextSize == expectedSize)
			{
				byte[] digest = value4.Digest;
				if (digest != null && digest.Length == 32)
				{
					return value4;
				}
			}
			throw new InvalidDataException($"NAPS placement AFID {prosperoPs5InnerPlacement.Afid} has invalid captured integrity block {blockIndex}.");
		}
	}

	private static byte[] InnerHoleDigestPreimage(uint plaintextSize)
	{
		return new byte[plaintextSize];
	}

	private static (ProsperoNapsIntegrityContext Context, byte[] IhshPrefixes, byte[] RollingHashes) BuildIntegrityTables(ulong innerImageSize, byte[] mountImage, ProsperoPs5InnerImageResult? inner, IReadOnlyList<Meta18Block>? blocks, byte[]? pfsImageKey, byte[]? pfsImageSeed, CancellationToken cancellationToken, Action<string>? progressLogger)
	{
		List<ProsperoNapsIntegrityBlock> list = new List<ProsperoNapsIntegrityBlock>();
		int num = blocks?.Count ?? (mountImage.Length / 65536);
		byte[] array;
		byte[] array2;
		ProsperoProgressReporter prosperoProgressReporter;
		ProsperoSha3.Incremental blockHasher;
		checked
		{
			array = new byte[num * 8];
			array2 = new byte[num * 8];
			prosperoProgressReporter = new ProsperoProgressReporter(progressLogger, (blocks == null) ? "NAPS mount-image integrity tables (SHA3/ihsh/rhsh)" : "NAPS plaintext integrity tables (SHA3/ihsh/rhsh)", num, (blocks == null) ? 65536 : 0);
			blockHasher = new ProsperoSha3.Incremental();
		}
		try
		{
			if (blocks != null)
			{
				using PlaintextBlockReader plaintextBlockReader = new PlaintextBlockReader();
				for (int i = 0; i < blocks.Count; i++)
				{
					cancellationToken.ThrowIfCancellationRequested();
					Meta18Block meta18Block = blocks[i];
					ProsperoInnerPlaintextIntegrityBlock? cachedIntegrity = meta18Block.CachedIntegrity;
					byte[] sha3Digest;
					ulong inputChecksum;
					ulong rollingHash;
					if (cachedIntegrity.HasValue)
					{
						ProsperoInnerPlaintextIntegrityBlock valueOrDefault = cachedIntegrity.GetValueOrDefault();
						sha3Digest = valueOrDefault.Digest;
						inputChecksum = valueOrDefault.InputChecksum;
						rollingHash = valueOrDefault.RollingHash;
					}
					else
					{
						ReadOnlySpan<byte> readOnlySpan = plaintextBlockReader.Read(meta18Block.Plaintext, meta18Block.PlaintextPath, meta18Block.PlaintextOffset, meta18Block.Ps);
						sha3Digest = HashBlock(readOnlySpan);
						ComputeInputReductions(readOnlySpan, out inputChecksum, out rollingHash);
					}
					BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(i * 8, 8), inputChecksum);
					BinaryPrimitives.WriteUInt64LittleEndian(array2.AsSpan(i * 8, 8), rollingHash);
					list.Add(new ProsperoNapsIntegrityBlock(i, meta18Block.Co, meta18Block.Cs, meta18Block.Ps, meta18Block.IsHole, meta18Block.OwnerFlag, meta18Block.Tail, meta18Block.OnDiskOffset, meta18Block.OnDiskLen, meta18Block.Plaintext, sha3Digest, meta18Block.PlaintextPath, meta18Block.PlaintextOffset));
					prosperoProgressReporter.Report((long)i + 1L);
				}
			}
			else
			{
				for (int j = 0; j < num; j++)
				{
					cancellationToken.ThrowIfCancellationRequested();
					ReadOnlySpan<byte> readOnlySpan2 = mountImage.AsSpan(j * 65536, 65536);
					byte[] sha3Digest2 = HashBlock(readOnlySpan2);
					ComputeInputReductions(readOnlySpan2, out var inputChecksum2, out var rollingHash2);
					BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(j * 8, 8), inputChecksum2);
					BinaryPrimitives.WriteUInt64LittleEndian(array2.AsSpan(j * 8, 8), rollingHash2);
					list.Add(new ProsperoNapsIntegrityBlock(j, (ulong)j * 65536uL, 65536u, 65536u, IsHole: false, 0u, 0uL, (long)j * 65536L, 65536u, mountImage.AsMemory(j * 65536, 65536), sha3Digest2, null, 0L));
					prosperoProgressReporter.Report((long)j + 1L);
				}
			}
			ProsperoNapsIntegrityContext prosperoNapsIntegrityContext = new ProsperoNapsIntegrityContext
			{
				InnerImageSize = innerImageSize,
				MountImage = mountImage
			};
			byte[] array3 = inner?.Image;
			prosperoNapsIntegrityContext.PhysicalInnerImage = ((array3 != null) ? ((ReadOnlyMemory<byte>)array3) : ReadOnlyMemory<byte>.Empty);
			prosperoNapsIntegrityContext.PhysicalInnerImagePath = ((inner?.ImageStreamFactory != null) ? null : inner?.ImagePath);
			prosperoNapsIntegrityContext.OpenPhysicalImage = inner?.ImageStreamFactory;
			array3 = pfsImageKey;
			prosperoNapsIntegrityContext.PfsImageKey = ((array3 != null) ? ((ReadOnlyMemory<byte>)array3) : ReadOnlyMemory<byte>.Empty);
			array3 = pfsImageSeed;
			prosperoNapsIntegrityContext.PfsImageSeed = ((array3 != null) ? ((ReadOnlyMemory<byte>)array3) : ReadOnlyMemory<byte>.Empty);
			prosperoNapsIntegrityContext.MappingBlocks = list;
			array3 = inner?.PhysicalBlockDigests;
			prosperoNapsIntegrityContext.PhysicalBlockDigests = ((array3 != null) ? ((ReadOnlyMemory<byte>)array3) : ReadOnlyMemory<byte>.Empty);
			array3 = inner?.PhysicalBlockCheckCodes;
			prosperoNapsIntegrityContext.PhysicalBlockCheckCodes = ((array3 != null) ? ((ReadOnlyMemory<byte>)array3) : ReadOnlyMemory<byte>.Empty);
			return (Context: prosperoNapsIntegrityContext, IhshPrefixes: array, RollingHashes: array2);
		}
		finally
		{
			if (blockHasher != null)
			{
				((IDisposable)blockHasher).Dispose();
			}
		}
		byte[] HashBlock(ReadOnlySpan<byte> plaintext)
		{
			byte[] array4 = new byte[32];
			blockHasher.AppendData(plaintext);
			blockHasher.GetHashAndReset(array4);
			return array4;
		}
	}

	internal static void ComputeInputReductions(ReadOnlySpan<byte> input, out ulong inputChecksum, out ulong rollingHash)
	{
		int num = Math.Min(65536, input.Length);
		ComputeReduction64(input.Slice(0, num), out var sum, out var weighted);
		ulong num2 = weighted + (ulong)((long)(65536 - num) * (long)sum);
		uint sum2;
		uint num3;
		if (input.Length == num)
		{
			sum2 = (uint)sum;
			num3 = (uint)(input.Length + (int)weighted);
		}
		else
		{
			int num4 = num;
			ComputeReduction32(input.Slice(num4, input.Length - num4), (uint)sum, (uint)weighted, out sum2, out var weighted2);
			num3 = (uint)input.Length + weighted2;
		}
		inputChecksum = sum2 | ((ulong)num3 << 32);
		rollingHash = sum ^ (num2 << 25);
	}

	private static void ComputeReduction64(ReadOnlySpan<byte> input, out ulong sum, out ulong weighted)
	{
		ulong num = 0uL;
		ulong num2 = 0uL;
		int i;
		for (i = 0; i <= input.Length - 8; i += 8)
		{
			ulong num3 = input[i];
			ulong num4 = input[i + 1];
			ulong num5 = input[i + 2];
			ulong num6 = input[i + 3];
			ulong num7 = input[i + 4];
			ulong num8 = input[i + 5];
			ulong num9 = input[i + 6];
			ulong num10 = input[i + 7];
			num2 += 8 * num + 8 * num3 + 7 * num4 + 6 * num5 + 5 * num6 + 4 * num7 + 3 * num8 + 2 * num9 + num10;
			num += num3 + num4 + num5 + num6 + num7 + num8 + num9 + num10;
		}
		for (; i < input.Length; i++)
		{
			num += input[i];
			num2 += num;
		}
		sum = num;
		weighted = num2;
	}

	private static void ComputeReduction32(ReadOnlySpan<byte> input, uint initialSum, uint initialWeighted, out uint sum, out uint weighted)
	{
		uint num = initialSum;
		uint num2 = initialWeighted;
		int i;
		for (i = 0; i <= input.Length - 8; i += 8)
		{
			uint num3 = input[i];
			uint num4 = input[i + 1];
			uint num5 = input[i + 2];
			uint num6 = input[i + 3];
			uint num7 = input[i + 4];
			uint num8 = input[i + 5];
			uint num9 = input[i + 6];
			uint num10 = input[i + 7];
			num2 += 8 * num + 8 * num3 + 7 * num4 + 6 * num5 + 5 * num6 + 4 * num7 + 3 * num8 + 2 * num9 + num10;
			num += num3 + num4 + num5 + num6 + num7 + num8 + num9 + num10;
		}
		for (; i < input.Length; i++)
		{
			num += input[i];
			num2 += num;
		}
		sum = num;
		weighted = num2;
	}

	public static byte[] BuildOuterBlockCheckCodes(ProsperoNapsIntegrityContext context, CancellationToken cancellationToken = default(CancellationToken), Action<string>? progressLogger = null)
	{
		ArgumentNullException.ThrowIfNull(context, "context");
		return BuildPhysicalIntegrityTables(context, buildCheckCodes: true, includeDigests: false, cancellationToken, progressLogger).CheckCodes;
	}

	private static (byte[] Digests, byte[] CheckCodes) BuildPhysicalIntegrityTables(ProsperoNapsIntegrityContext context, bool buildCheckCodes, bool includeDigests, CancellationToken cancellationToken, Action<string>? progressLogger)
	{
		int physicalInnerBlockCount = context.PhysicalInnerBlockCount;
		byte[] array;
		byte[] array2;
		ReadOnlyMemory<byte> readOnlyMemory;
		int num;
		checked
		{
			array = (includeDigests ? new byte[physicalInnerBlockCount * 32] : Array.Empty<byte>());
			array2 = new byte[physicalInnerBlockCount * 4];
			readOnlyMemory = context.PfsImageKey;
			if (readOnlyMemory.IsEmpty)
			{
				readOnlyMemory = context.PfsImageSeed;
				num = ((!readOnlyMemory.IsEmpty) ? 1 : 0);
			}
			else
			{
				num = 1;
			}
		}
		bool flag = (byte)num != 0;
		if (flag)
		{
			readOnlyMemory = context.PfsImageKey;
			if (readOnlyMemory.Length == 32)
			{
				readOnlyMemory = context.PfsImageSeed;
				if (readOnlyMemory.Length == 16)
				{
					goto IL_007f;
				}
			}
			throw new InvalidDataException("NAPS pfs-image-key and pfs-image-seed must contain exactly 32 and 16 bytes.");
		}
		goto IL_007f;
		IL_007f:
		bool flag2 = buildCheckCodes & flag;
		int num4;
		ProsperoProgressReporter prosperoProgressReporter;
		checked
		{
			int num2 = physicalInnerBlockCount * 32;
			int num3 = physicalInnerBlockCount * 4;
			readOnlyMemory = context.PhysicalBlockDigests;
			bool flag3 = !readOnlyMemory.IsEmpty;
			readOnlyMemory = context.PhysicalBlockCheckCodes;
			bool flag4 = !readOnlyMemory.IsEmpty;
			if (flag3)
			{
				readOnlyMemory = context.PhysicalBlockDigests;
				if (readOnlyMemory.Length != num2)
				{
					throw new InvalidDataException("The cached NAPS physical-block digest table has an invalid length.");
				}
			}
			if (flag4)
			{
				readOnlyMemory = context.PhysicalBlockCheckCodes;
				if (readOnlyMemory.Length != num3)
				{
					throw new InvalidDataException("The cached NAPS physical-block check-code table has an invalid length.");
				}
			}
			if ((!includeDigests | flag3) && (!flag2 | flag4))
			{
				return (Digests: includeDigests ? GetBackingArray(context.PhysicalBlockDigests) : Array.Empty<byte>(), CheckCodes: flag2 ? GetBackingArray(context.PhysicalBlockCheckCodes) : new byte[num3]);
			}
			if (!includeDigests && !flag2)
			{
				return (Digests: array, CheckCodes: array2);
			}
			if (context.OpenPhysicalImage == null && string.IsNullOrWhiteSpace(context.PhysicalInnerImagePath))
			{
				readOnlyMemory = context.PhysicalInnerImage;
				num4 = ((!readOnlyMemory.IsEmpty) ? 1 : 0);
			}
			else
			{
				num4 = 1;
			}
			string operation;
			if (includeDigests & flag2)
			{
				operation = "NAPS physical integrity tables (obdg/obcc)";
			}
			else
			{
				operation = (includeDigests ? "NAPS physical-block SHA3 table (obdg)" : "NAPS encrypted block checksums (obcc)");
			}
			prosperoProgressReporter = new ProsperoProgressReporter(progressLogger, operation, physicalInnerBlockCount, 65536L);
		}
		if (num4 == 0)
		{
			if (flag2)
			{
				throw new InvalidDataException("NAPS obcc generation requires the physical pfs_image.dat bytes or file path.");
			}
			if (includeDigests)
			{
				byte[] array3 = ProsperoImageDigests.Sha3_256(ReadOnlySpan<byte>.Empty);
				for (int i = 0; i < physicalInnerBlockCount; i++)
				{
					cancellationToken.ThrowIfCancellationRequested();
					array3.CopyTo(array, i * 32);
					prosperoProgressReporter.Report((long)i + 1L);
				}
			}
			return (Digests: array, CheckCodes: array2);
		}
		XtsBlockTransform xtsBlockTransform = null;
		if (flag2)
		{
			Span<byte> span = stackalloc byte[20];
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0, 4), 1u);
			readOnlyMemory = context.PfsImageSeed;
			ReadOnlySpan<byte> span2 = readOnlyMemory.Span;
			span2.CopyTo(span.Slice(4, span.Length - 4));
			readOnlyMemory = context.PfsImageKey;
			byte[] array4 = HMACSHA256.HashData(readOnlyMemory.Span, span);
			xtsBlockTransform = new XtsBlockTransform(array4.AsSpan(16, 16).ToArray(), array4.AsSpan(0, 16).ToArray());
		}
		using (xtsBlockTransform)
		{
			using Stream stream = OpenPhysicalInnerImage(context);
			using ProsperoSha3.Incremental incremental = (includeDigests ? new ProsperoSha3.Incremental() : null);
			byte[] array5 = new byte[65536];
			for (int j = 0; j < physicalInnerBlockCount; j++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				stream.ReadExactly(array5);
				if (includeDigests)
				{
					incremental.AppendData(array5);
					incremental.GetHashAndReset(array.AsSpan(j * 32, 32));
				}
				if (xtsBlockTransform != null)
				{
					xtsBlockTransform.CryptSector(array5, (ulong)j, encrypt: true);
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(j * 4, 4), ProsperoCrc32C.Compute(array5));
				}
				prosperoProgressReporter.Report((long)j + 1L);
			}
		}
		return (Digests: array, CheckCodes: array2);
		static byte[] GetBackingArray(ReadOnlyMemory<byte> memory)
		{
			if (MemoryMarshal.TryGetArray(memory, out var segment) && segment.Offset == 0 && segment.Count == segment.Array.Length)
			{
				return segment.Array;
			}
			return memory.ToArray();
		}
	}

	private static Stream OpenPhysicalInnerImage(ProsperoNapsIntegrityContext context)
	{
		if (context.OpenPhysicalImage != null)
		{
			return context.OpenPhysicalImage();
		}
		if (!string.IsNullOrWhiteSpace(context.PhysicalInnerImagePath))
		{
			return new FileStream(context.PhysicalInnerImagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan);
		}
		if (!context.PhysicalInnerImage.IsEmpty)
		{
			if (MemoryMarshal.TryGetArray(context.PhysicalInnerImage, out var segment))
			{
				return new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false, publiclyVisible: true);
			}
			return new MemoryStream(context.PhysicalInnerImage.ToArray(), writable: false);
		}
		throw new InvalidDataException("NAPS obcc generation requires the physical pfs_image.dat bytes or file path.");
	}

	public static ulong ComputeInputChecksum(ReadOnlySpan<byte> input)
	{
		uint num = 0u;
		uint num2 = checked((uint)input.Length);
		ReadOnlySpan<byte> readOnlySpan = input;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			byte b = readOnlySpan[i];
			num += b;
			num2 += num;
		}
		return num | ((ulong)num2 << 32);
	}

	public static ulong ComputeRollingHash(ReadOnlySpan<byte> input)
	{
		ulong num = 0uL;
		ulong num2 = 0uL;
		int num3 = Math.Min(65536, input.Length);
		for (int i = 0; i < num3; i++)
		{
			num += input[i];
			num2 += num;
		}
		for (int j = num3; j < 65536; j++)
		{
			num2 += num;
		}
		return num ^ (num2 << 25);
	}
}
