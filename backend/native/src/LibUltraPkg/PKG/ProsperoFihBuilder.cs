// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LibUltraPkg.PlayGo;
using LibUltraPkg.Util;

namespace LibUltraPkg.PKG;

public static class ProsperoFihBuilder
{
	private const int CntPfsImageOffsetField = 1040;

	private const int CntPfsImageSizeField = 1048;

	public static IReadOnlyList<string> BuildFromCnt(string cntPath, string fihOutputPath, ProsperoFihVariant variant = ProsperoFihVariant.Debug, Action<string>? logger = null, byte[]? siArchive = null, Func<byte[], byte[]>? siArchiveFactory = null, Func<Stream, byte[]>? siArchiveStreamFactory = null, byte[]? nestedImageDigest = null, long nestedImageSize = 0L, long nestedMetaBaseBlocks = 0L, uint nwonlyContentVersionHi = 0u, int nwonlyNapsFileCount = 0, int nwonlyAppFileCount = 0, int nwonlySparseAfidCount = 0, int nwonlyEmptyFileCount = 0, int outerSuperblockIndex = -1, IProsperoRetailFinalizationProvider? retailFinalizationProvider = null, CancellationToken cancellationToken = default(CancellationToken), string? externalPfsImagePath = null, long externalPfsImageOffset = 0L, bool pfsImageAlreadyInOutput = false, byte[]? precomputedPfsBlockCrc32C = null, Func<Stream, byte[], byte[]>? siArchiveStreamWithChunkCrcFactory = null, long nwonlyNdblock = 0L)
	{
		ArgumentException.ThrowIfNullOrEmpty(cntPath, "cntPath");
		ArgumentException.ThrowIfNullOrEmpty(fihOutputPath, "fihOutputPath");
		if (variant == ProsperoFihVariant.Official && retailFinalizationProvider == null)
		{
			throw new InvalidOperationException("Official FIH generation requires a Retail finalization provider. Writing signed byte 0x80 without protected FIH material is refused.");
		}
		Action<string> action = logger ?? ((Action<string>)((string _) =>
		{
		}));
		List<string> list = new List<string>();
		cancellationToken.ThrowIfCancellationRequested();
		string fullPath = Path.GetFullPath(cntPath);
		string fullPath2 = Path.GetFullPath(fihOutputPath);
		if (string.Equals(fullPath, fullPath2, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
		{
			throw new ArgumentException("CNT input and FIH output paths must be different.");
		}
		using FileStream fileStream = BuildFileIO.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.RandomAccess);
		byte[] array = ReadStreamRange(fileStream, 0L, 1440);
		if (array[0] != ProsperoPkgLayout.CntMagic[0] || array[1] != ProsperoPkgLayout.CntMagic[1] || array[2] != ProsperoPkgLayout.CntMagic[2] || array[3] != ProsperoPkgLayout.CntMagic[3])
		{
			throw new InvalidDataException("Input is not a PS5 CNT metadata package.");
		}
		ulong num = BinaryPrimitives.ReadUInt64BigEndian(array.AsSpan(1040));
		ulong num2 = BinaryPrimitives.ReadUInt64BigEndian(array.AsSpan(1048));
		string text = (string.IsNullOrWhiteSpace(externalPfsImagePath) ? null : Path.GetFullPath(externalPfsImagePath));
		bool flag = text != null && num == (ulong)fileStream.Length;
		if (num == 0L || num2 == 0L || num > (ulong)fileStream.Length || (!flag && num2 > (ulong)(fileStream.Length - (long)num)))
		{
			throw new InvalidDataException("CNT package has no embedded PFS image to finalize.");
		}
		if (num > int.MaxValue)
		{
			throw new InvalidDataException("CNT metadata preceding the PFS image exceeds the supported 2-GiB metadata limit.");
		}
		bool flag2 = text != null && string.Equals(text, fullPath2, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
		if (flag2 && !pfsImageAlreadyInOutput)
		{
			throw new ArgumentException("External PFS input and FIH output paths must be different.", "externalPfsImagePath");
		}
		if (pfsImageAlreadyInOutput && (!flag2 || externalPfsImageOffset != 65536))
		{
			throw new ArgumentException("A prepositioned PFS must use the FIH output at offset 0x10000.", "externalPfsImagePath");
		}
		if (externalPfsImageOffset < 0)
		{
			throw new ArgumentOutOfRangeException("externalPfsImageOffset");
		}
		checked
		{
			using FileStream fileStream2 = ((text == null) ? null : BuildFileIO.Open(text, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, (pfsImageAlreadyInOutput || outerSuperblockIndex >= 0) ? FileOptions.RandomAccess : FileOptions.SequentialScan));
			Stream stream = fileStream2 ?? fileStream;
			long num3 = ((fileStream2 == null) ? ((long)num) : externalPfsImageOffset);
			long num4 = num3 + (long)num2;
			if (fileStream2 != null && (fileStream2.Length < num4 || (!pfsImageAlreadyInOutput && (externalPfsImageOffset != 0L || fileStream2.Length != num4))))
			{
				throw new InvalidDataException($"External PFS image is {fileStream2.Length:N0} bytes; the CNT requires {num2:N0} bytes at offset 0x{externalPfsImageOffset:X}.");
			}
			byte[] array2 = ReadStreamRange(fileStream, 0L, (int)num);
			BinaryPrimitives.WriteUInt64BigEndian(array2.AsSpan(1040), 65536uL);
			ulong num5 = unchecked(65536 + num2);
			var (sbOffsetInImage, gameDigest, imageDigest) = AnalyzeImageRange(stream, num3, (long)num2, outerSuperblockIndex, cancellationToken, action);
			if (pfsImageAlreadyInOutput)
			{
				fileStream2.Dispose();
			}
			cancellationToken.ThrowIfCancellationRequested();
			byte[] array3 = BuildFihHeaderBlock(variant, num2, num5, sbOffsetInImage, gameDigest, imageDigest, list, nestedImageDigest, nestedImageSize, nestedMetaBaseBlocks, nwonlyContentVersionHi, nwonlyNapsFileCount, nwonlyAppFileCount, nwonlySparseAfidCount, nwonlyEmptyFileCount, nwonlyNdblock);
			if (variant == ProsperoFihVariant.Official)
			{
				ApplyOfficialDigestSlots(array3, array2);
			}
			action($"Writing finalized {((variant == ProsperoFihVariant.Debug) ? "debug" : "official")} (FIH) image: image=0x{num2:X} @0x{65536:X}, CNT @0x{num5:X}.");
			byte[] array4 = siArchive;
			if (variant == ProsperoFihVariant.Official)
			{
				ProsperoRetailFinalizationResult prosperoRetailFinalizationResult = retailFinalizationProvider.FinalizeFih(new ProsperoRetailFinalizationRequest
				{
					FihHeader = array3
				}) ?? throw new InvalidOperationException("The Retail finalization provider returned null.");
				if (prosperoRetailFinalizationResult.FihFinalizationMaterial == null || prosperoRetailFinalizationResult.FihFinalizationMaterial.Length != 768)
				{
					throw new InvalidDataException($"The Retail FIH finalization material must contain exactly 0x{768:X} bytes.");
				}
				if (IsAllZero(prosperoRetailFinalizationResult.FihFinalizationMaterial))
				{
					throw new InvalidDataException("The Retail FIH finalization material is all zero.");
				}
				prosperoRetailFinalizationResult.FihFinalizationMaterial.CopyTo(array3, 61440);
				array4 = prosperoRetailFinalizationResult.SupplementalData ?? throw new InvalidDataException("The Retail finalization provider returned null supplemental data.");
				ResealOfficialCnt(array2, array3, retailFinalizationProvider);
				action($"Applied Retail finalization: FIH+0x{61440:X} size=0x{768:X}, CNT authentication=0x{384:X}, supplemental=0x{array4.Length:X}.");
			}
			long num6 = array3.LongLength + (long)num2 + array2.LongLength;
			ProsperoChunkCrcAccumulator prosperoChunkCrcAccumulator = ((variant == ProsperoFihVariant.Debug && array4 == null && siArchiveStreamWithChunkCrcFactory != null) ? new ProsperoChunkCrcAccumulator(num6) : null);
			if (pfsImageAlreadyInOutput && prosperoChunkCrcAccumulator != null)
			{
				long num7 = (long)num2;
				long num8 = unchecked(num7 / 65536) * 4;
				if (unchecked(num7 % 65536) != 0L || num8 > int.MaxValue || precomputedPfsBlockCrc32C == null || precomputedPfsBlockCrc32C.LongLength != num8)
				{
					throw new InvalidDataException("In-place FIH finalization requires one precomputed CRC32C value per complete outer-PFS block.");
				}
			}
			using (FileStream fileStream3 = BuildFileIO.Open(fullPath2, pfsImageAlreadyInOutput ? FileMode.Open : FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1048576, FileOptions.SequentialScan))
			{
				fileStream3.SetLength(num6);
				fileStream3.Position = 0L;
				fileStream3.Write(array3, 0, array3.Length);
				prosperoChunkCrcAccumulator?.Append(array3);
				if (pfsImageAlreadyInOutput)
				{
					prosperoChunkCrcAccumulator?.AppendCompletedBlockCrcs(precomputedPfsBlockCrc32C, (long)num2);
					action($"Reused prepositioned PFS image at 0x{65536:X}; " + "no outer-image copy was required.");
				}
				else
				{
					CopyStreamRange(stream, fileStream3, num3, (long)num2, cancellationToken, action, "Copying PFS image into finalized FIH", prosperoChunkCrcAccumulator);
				}
				fileStream3.Position = (long)num5;
				fileStream3.Write(array2, 0, array2.Length);
				prosperoChunkCrcAccumulator?.Append(array2);
				action("Flushing finalized FIH image to disk: started.");
				fileStream3.Flush();
				action("Flushing finalized FIH image to disk: complete.");
				if (variant == ProsperoFihVariant.Debug && array4 == null && siArchiveStreamWithChunkCrcFactory != null)
				{
					fileStream3.Position = 0L;
					byte[] array5 = prosperoChunkCrcAccumulator.Complete();
					action($"PlayGo CRC table accumulated during FIH copy: {unchecked(array5.Length / 4):N0} blocks; no image reread required.");
					array4 = siArchiveStreamWithChunkCrcFactory(fileStream3, array5);
				}
				else if (variant == ProsperoFihVariant.Debug && array4 == null && siArchiveStreamFactory != null)
				{
					fileStream3.Position = 0L;
					array4 = siArchiveStreamFactory(fileStream3);
				}
				else if (variant == ProsperoFihVariant.Debug && array4 == null && siArchiveFactory != null)
				{
					if (fileStream3.Length > int.MaxValue)
					{
						throw new InvalidOperationException("The byte-array SI factory cannot process a mount image larger than 2 GiB. Use siArchiveStreamFactory.");
					}
					fileStream3.Position = 0L;
					byte[] array6 = new byte[(int)fileStream3.Length];
					fileStream3.ReadExactly(array6);
					array4 = siArchiveFactory(array6);
				}
				if (array4 != null && array4.Length > 0)
				{
					fileStream3.Position = fileStream3.Length;
					fileStream3.Write(array4, 0, array4.Length);
					action($"Appended SI segment: 0x{array4.Length:X} bytes after the embedded CNT.");
				}
			}
			action("INFO: FIH/CNT structural SHA3 digests and per-entry digest table were populated; " + ((nestedImageDigest != null && nestedImageDigest.Length == 32) ? "the nested NAPS layout digest was recorded." : "a standalone outer-image digest fallback was used.") + ((variant == ProsperoFihVariant.Debug) ? " Target: debug-mode console." : " Retail finalization material was supplied by the configured provider."));
			action("Done (FIH).");
			return list;
		}
	}

	internal static byte[] BuildFihHeaderBlock(ProsperoFihVariant variant, ulong pfsImageSize, ulong embeddedCntOffset, byte[] image, List<string>? warnings = null, byte[]? nestedImageDigest = null, long nestedImageSize = 0L, long nestedMetaBaseBlocks = 0L, uint nwonlyContentVersionHi = 0u, int nwonlyNapsFileCount = 0, int nwonlyAppFileCount = 0, int nwonlySparseAfidCount = 0, int nwonlyEmptyFileCount = 0, long nwonlyNdblock = 0L)
	{
		(int Offset, byte[]? Digest) tuple = ProsperoImageDigests.ComputeSblockDigestFromImage(image);
		int item = tuple.Offset;
		byte[] item2 = tuple.Digest;
		byte[] imageDigest = item2 ?? ProsperoImageDigests.Sha3_256(image);
		return BuildFihHeaderBlock(variant, pfsImageSize, embeddedCntOffset, item, item2, imageDigest, warnings, nestedImageDigest, nestedImageSize, nestedMetaBaseBlocks, nwonlyContentVersionHi, nwonlyNapsFileCount, nwonlyAppFileCount, nwonlySparseAfidCount, nwonlyEmptyFileCount, nwonlyNdblock);
	}

	internal static byte[] BuildFihHeaderBlock(ProsperoFihVariant variant, ulong pfsImageSize, ulong embeddedCntOffset, long sbOffsetInImage, byte[]? gameDigest, byte[] imageDigest, List<string>? warnings = null, byte[]? nestedImageDigest = null, long nestedImageSize = 0L, long nestedMetaBaseBlocks = 0L, uint nwonlyContentVersionHi = 0u, int nwonlyNapsFileCount = 0, int nwonlyAppFileCount = 0, int nwonlySparseAfidCount = 0, int nwonlyEmptyFileCount = 0, long nwonlyNdblock = 0L)
	{
		ArgumentNullException.ThrowIfNull(imageDigest, "imageDigest");
		if (imageDigest.Length != 32)
		{
			throw new ArgumentException("Image digest must contain exactly 32 bytes.", "imageDigest");
		}
		byte[] array = new byte[65536];
		array[0] = ProsperoPkgLayout.FihMagic[0];
		array[1] = ProsperoPkgLayout.FihMagic[1];
		array[2] = ProsperoPkgLayout.FihMagic[2];
		array[3] = ProsperoPkgLayout.FihMagic[3];
		array[4] = 1;
		array[5] = (byte)((variant == ProsperoFihVariant.Official) ? 128u : 0u);
		array[6] = 3;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), 1u);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(16), 65536uL);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(24), pfsImageSize);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(40), 65536uL);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(88), embeddedCntOffset);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(96), 65536uL);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(104), 140737488355328uL);
		if (nestedMetaBaseBlocks > 0)
		{
			BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(80), (ulong)nestedMetaBaseBlocks);
		}
		if (sbOffsetInImage >= 0 && gameDigest != null)
		{
			ulong value = (ulong)(65536 + sbOffsetInImage);
			BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(32), value);
			BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(40), 65536uL);
			CopyDigest(array, 48, gameDigest);
			CopyDigest(array, 112, gameDigest);
			CopyDigest(array, 208, gameDigest);
			int num = 65536;
			long num2 = sbOffsetInImage / num;
			long num3 = (long)pfsImageSize / (long)num;
			if (num2 >= 1 && sbOffsetInImage % num == 0L && (long)pfsImageSize % (long)num == 0L && num3 > num2)
			{
				bool flag = nwonlyNapsFileCount > 0;
				long num4 = ((flag && nestedImageSize > 0) ? (checked(nestedImageSize + num - 1) / num) : 1);
				if (num4 <= 0 || num4 > num2)
				{
					throw new InvalidDataException("The NAPS layout extent crosses the outer-PFS superblock.");
				}
				uint num5 = checked((uint)(num2 - num4));
				uint num6 = (uint)(flag ? nwonlyNapsFileCount : (num3 - num5));
				uint value2 = (flag ? checked(num6 + (uint)nwonlyEmptyFileCount) : num6);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(144), num5);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(148), num6);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(152), value2);
				BinaryPrimitives.WriteUInt64LittleEndian(value: (nwonlyNdblock > 0) ? checked((ulong)nwonlyNdblock * (ulong)num) : ((ulong)(num5 * num)), destination: array.AsSpan(160));
				if (nwonlyContentVersionHi != 0)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(156), nwonlyContentVersionHi);
				}
				if (nestedImageSize > 0)
				{
					BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(168), (ulong)nestedImageSize);
				}
				uint value3 = ((!flag || nwonlyAppFileCount <= 0) ? 1u : ((uint)nwonlyAppFileCount));
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(240), value3);
				checked
				{
					if (flag)
					{
						BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(244), (uint)nwonlySparseAfidCount);
						BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(252), (uint)nwonlyEmptyFileCount);
					}
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(248), 2u);
				}
			}
		}
		else
		{
			CopyDigest(array, 48, imageDigest);
			CopyDigest(array, 112, imageDigest);
			CopyDigest(array, 208, imageDigest);
			warnings?.Add("FIH game-digest filled best-effort: no plaintext outer superblock was found in the image (the SHA3-256(superblock) path applies to the nwonly outer-PFS image).");
		}
		CopyDigest(array, 176, (nestedImageDigest != null && nestedImageDigest.Length == 32) ? nestedImageDigest : imageDigest);
		return array;
	}

	private static void CopyDigest(byte[] dst, int offset, byte[] digest32)
	{
		Array.Copy(digest32, 0, dst, offset, Math.Min(32, digest32.Length));
	}

	private static bool IsAllZero(ReadOnlySpan<byte> value)
	{
		ReadOnlySpan<byte> readOnlySpan = value;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			if (readOnlySpan[i] != 0)
			{
				return false;
			}
		}
		return true;
	}

	private static void ApplyOfficialDigestSlots(byte[] fih, byte[] cnt)
	{
		ProsperoPkgEntry? prosperoPkgEntry = ReadMetadataPackage(cnt).Entries.FirstOrDefault((ProsperoPkgEntry entry) => entry.RawId == 128) ?? throw new InvalidDataException("Official CNT has no GeneralDigests entry.");
		int num;
		int num2;
		checked
		{
			num = (int)prosperoPkgEntry.DataOffset;
			num2 = (int)prosperoPkgEntry.DataSize;
		}
		if (num < 0 || num2 < 416 || num > cnt.Length - num2)
		{
			throw new InvalidDataException("CNT GeneralDigests payload is outside the metadata region.");
		}
		cnt.AsSpan(num + 64, 32).CopyTo(fih.AsSpan(112, 32));
		cnt.AsSpan(num + 384, 32).CopyTo(fih.AsSpan(208, 32));
	}

	private static void ResealOfficialCnt(byte[] cnt, byte[] finalizedFih, IProsperoRetailFinalizationProvider provider)
	{
		if (cnt.Length < 4480)
		{
			throw new InvalidDataException("CNT metadata is too short for the header authentication block.");
		}
		ProsperoImageDigests.ComputeFixedInfoDigest(finalizedFih).CopyTo(cnt, 1120);
		ProsperoImageDigests.ComputeCntHeaderRollupDigest(cnt).CopyTo(cnt, 256);
		ProsperoImageDigests.ComputePackageDigest(cnt).CopyTo(cnt, 4064);
		byte[] array = provider.FinalizeCntHeader(new ProsperoRetailCntFinalizationRequest
		{
			CntHeader = cnt.AsMemory(0, 4096)
		}) ?? throw new InvalidOperationException("The Retail finalization provider returned null CNT authentication material.");
		if (array.Length != 384 || IsAllZero(array))
		{
			throw new InvalidDataException($"The Retail CNT authentication material must contain exactly 0x{384:X} non-zero bytes.");
		}
		array.CopyTo(cnt, 4096);
	}

	private static ProsperoPkg ReadMetadataPackage(byte[] cnt)
	{
		using MemoryStream stream = new MemoryStream(cnt, writable: false);
		ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(stream);
		if (prosperoPkg.Type != ProsperoPkgType.Meta)
		{
			throw new InvalidDataException("Embedded metadata is not a CNT package.");
		}
		return prosperoPkg;
	}

	private static (long SuperblockOffset, byte[]? GameDigest, byte[] ImageDigest) AnalyzeImageRange(Stream stream, long offset, long size, int knownSuperblockIndex, CancellationToken cancellationToken, Action<string>? progressLogger)
	{
		cancellationToken.ThrowIfCancellationRequested();
		scoped Span<byte> span;
		checked
		{
			if (knownSuperblockIndex >= 0)
			{
				long num = unchecked((long)knownSuperblockIndex) * 65536L;
				if (num > unchecked(size - 65536))
				{
					throw new InvalidDataException("Known outer superblock index is outside the PFS image.");
				}
				byte[] array = ReadStreamRange(stream, offset + num, 65536);
				if (BinaryPrimitives.ReadUInt64LittleEndian(array) != 2 || array[8] != 11 || array[9] != 42 || array[10] != 51 || array[11] != 1)
				{
					throw new InvalidDataException("Known outer superblock index does not point to a PFS superblock.");
				}
				byte[] array2 = ProsperoImageDigests.ComputeSblockDigest(array);
				return (SuperblockOffset: num, GameDigest: array2, ImageDigest: array2);
			}
			span = stackalloc byte[12];
		}
		long totalUnits = Math.Max(0L, size / 65536);
		ProsperoProgressReporter prosperoProgressReporter = new ProsperoProgressReporter(progressLogger, "Scanning PFS image for its superblock", totalUnits, 65536L);
		long num2 = 0L;
		for (long num3 = 0L; num3 <= size - 65536; num3 += 65536)
		{
			cancellationToken.ThrowIfCancellationRequested();
			stream.Position = checked(offset + num3);
			stream.ReadExactly(span);
			prosperoProgressReporter.Report(++num2);
			if (BinaryPrimitives.ReadUInt64LittleEndian(span) == 2 && span[8] == 11 && span[9] == 42 && span[10] == 51 && span[11] == 1)
			{
				byte[] array3 = ProsperoImageDigests.ComputeSblockDigest(ReadStreamRange(stream, checked(offset + num3), 65536));
				return (SuperblockOffset: num3, GameDigest: array3, ImageDigest: array3);
			}
		}
		using ProsperoSha3.Incremental incremental = new ProsperoSha3.Incremental();
		byte[] array4 = new byte[1048576];
		stream.Position = offset;
		long num4 = size;
		ProsperoProgressReporter prosperoProgressReporter2 = new ProsperoProgressReporter(progressLogger, "Hashing fallback PFS image", size, 1L);
		while (num4 != 0L)
		{
			cancellationToken.ThrowIfCancellationRequested();
			int count = (int)Math.Min(array4.Length, num4);
			int num5 = stream.Read(array4, 0, count);
			if (num5 == 0)
			{
				throw new EndOfStreamException();
			}
			incremental.AppendData(array4.AsSpan(0, num5));
			num4 -= num5;
			prosperoProgressReporter2.Report(size - num4);
		}
		return (SuperblockOffset: -1L, GameDigest: null, ImageDigest: incremental.GetHashAndReset());
	}

	private static byte[] ReadStreamRange(Stream stream, long offset, int size)
	{
		if (offset < 0 || size < 0 || offset > stream.Length || size > stream.Length - offset)
		{
			throw new InvalidDataException("Requested CNT range is outside the input stream.");
		}
		byte[] array = new byte[size];
		stream.Position = offset;
		stream.ReadExactly(array);
		return array;
	}

	private static void CopyStreamRange(Stream input, Stream output, long offset, long size, CancellationToken cancellationToken, Action<string>? progressLogger = null, string progressOperation = "Copying stream range", ProsperoChunkCrcAccumulator? chunkCrc = null)
	{
		if (offset < 0 || size < 0 || offset > input.Length || size > input.Length - offset)
		{
			throw new InvalidDataException("Requested PFS range is outside the CNT input.");
		}
		input.Position = offset;
		byte[] array = new byte[1048576];
		long totalUnits = size;
		long num = 0L;
		ProsperoProgressReporter prosperoProgressReporter = new ProsperoProgressReporter(progressLogger, progressOperation, totalUnits, 1L);
		while (size != 0L)
		{
			cancellationToken.ThrowIfCancellationRequested();
			int count = (int)Math.Min(array.Length, size);
			int num2 = input.Read(array, 0, count);
			if (num2 == 0)
			{
				throw new EndOfStreamException();
			}
			output.Write(array, 0, num2);
			chunkCrc?.Append(array.AsSpan(0, num2));
			size -= num2;
			num += num2;
			prosperoProgressReporter.Report(num);
		}
	}
}
