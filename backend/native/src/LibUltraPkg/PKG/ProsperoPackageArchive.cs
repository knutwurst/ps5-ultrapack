// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibUltraPkg.GP5;
using LibUltraPkg.PFS;
using LibUltraPkg.PFS.Compression;
using LibUltraPkg.PlayGo;
using LibUltraPkg.Util;

namespace LibUltraPkg.PKG;

public static class ProsperoPackageArchive
{
	private readonly record struct InnerFileWorkItem(string FullName, string RelativePath, string TargetPath, long OutputLength);

	private sealed class PercentageProgress
	{
		private readonly Action<int>? callback;

		private readonly object sync = new object();

		private int last = -1;

		public PercentageProgress(Action<int>? callback)
		{
			this.callback = callback;
		}

		public void Report(long completed, long total)
		{
			int num = ((total == 0L) ? 100 : Math.Clamp((int)(completed * 100 / total), 0, 100));
			lock (sync)
			{
				if (num > last)
				{
					last = num;
					callback?.Invoke(num);
				}
			}
		}
	}

	private sealed class InnerPfsSession : IDisposable
	{
		private readonly FileStream input;

		private readonly LibUltraPkg.Util.StreamReader source;

		public Stream InnerStream { get; }

		public ProsperoNapsPlan Plan { get; }

		public Dictionary<string, PfsReader.File> Files { get; }

		public byte[] Buffer { get; set; } = new byte[262144];

		public InnerPfsSession(FileStream input, Stream innerStream, LibUltraPkg.Util.StreamReader source, PfsReader reader, ProsperoNapsPlan plan)
		{
			this.input = input;
			this.source = source;
			InnerStream = innerStream;
			Plan = plan;
			Files = reader.GetAllFiles().ToDictionary((PfsReader.File file) => file.FullName, StringComparer.Ordinal);
		}

		public void Dispose()
		{
			source.Dispose();
			InnerStream.Dispose();
			input.Dispose();
		}
	}

	private sealed class OuterPfsSession : IDisposable
	{
		private readonly FileStream input;

		public Stream Outer { get; }

		public byte[] LegacySignKey { get; }

		public byte[] NativeSignKey { get; }

		public byte[] Buffer { get; } = new byte[65536];

		public OuterPfsSession(FileStream input, Stream outer, byte[] legacySignKey, byte[] nativeSignKey)
		{
			this.input = input;
			Outer = outer;
			LegacySignKey = legacySignKey;
			NativeSignKey = nativeSignKey;
		}

		public void Dispose()
		{
			Outer.Dispose();
			input.Dispose();
		}
	}

	private sealed class DecryptedOuterPfsReadStream : Stream
	{
		private readonly Stream input;

		private readonly long offset;

		private readonly ProsperoOuterBlockKind[]? blockKinds;

		private readonly CancellationToken cancellationToken;

		private readonly byte[] block = new byte[65536];

		private readonly XtsBlockTransform? transform;

		private readonly ProsperoOuterBlockVerifier? verifier;

		private ulong[]? dataSectors;

		private int cachedBlockIndex = -1;

		private long position;

		private bool disposed;

		public override bool CanRead => !disposed;

		public override bool CanSeek => !disposed;

		public override bool CanWrite => false;

		public override long Length { get; }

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

		public DecryptedOuterPfsReadStream(Stream input, long offset, long length, ProsperoOuterBlockKind[]? blockKinds, byte[]? tweakKey, byte[]? dataKey, CancellationToken cancellationToken, ProsperoOuterBlockVerifier? verifier = null)
		{
			this.verifier = verifier;
			this.input = input;
			this.offset = offset;
			Length = length;
			this.blockKinds = blockKinds;
			this.cancellationToken = cancellationToken;
			if (blockKinds != null)
			{
				if (tweakKey == null || tweakKey.Length != 16 || dataKey == null || dataKey.Length != 16)
				{
					throw new ArgumentException("Native outer-PFS access requires 16-byte XTS keys.");
				}
				transform = new XtsBlockTransform(dataKey, tweakKey);
			}
		}

		public override int Read(byte[] buffer, int bufferOffset, int count)
		{
			ArgumentNullException.ThrowIfNull(buffer, "buffer");
			if (bufferOffset < 0 || count < 0 || bufferOffset > buffer.Length - count)
			{
				throw new ArgumentOutOfRangeException("count");
			}
			return Read(buffer.AsSpan(bufferOffset, count));
		}

		public override int Read(Span<byte> buffer)
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (buffer.IsEmpty || position >= Length)
			{
				return 0;
			}
			int i;
			int num2;
			for (i = 0; i < buffer.Length; i += num2)
			{
				if (position >= Length)
				{
					break;
				}
				cancellationToken.ThrowIfCancellationRequested();
				checked
				{
					int blockIndex = (int)unchecked(position / 65536);
					LoadBlock(blockIndex);
					int num = (int)unchecked(position % 65536);
					num2 = (int)Math.Min(unchecked(Length - position), Math.Min(65536 - num, buffer.Length - i));
					block.AsSpan(num, num2).CopyTo(buffer.Slice(i, num2));
				}
				position += num2;
			}
			return i;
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
				throw new IOException("Cannot seek before the beginning of the outer PFS.");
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
			if (disposing)
			{
				transform?.Dispose();
			}
			disposed = true;
			base.Dispose(disposing);
		}

		public void ConfigureNapsDataSectors(PfsReader.File packedImage, ProsperoNapsPlan plan)
		{
			ArgumentNullException.ThrowIfNull(packedImage, "packedImage");
			ArgumentNullException.ThrowIfNull(plan, "plan");
			if (blockKinds == null)
			{
				return;
			}
			if (packedImage.blockSize != 65536)
			{
				throw new InvalidDataException("pfs_image.dat uses an unexpected outer-PFS block size.");
			}
			if (packedImage.offset % 65536 != 0L)
			{
				throw new InvalidDataException("pfs_image.dat is not aligned to an outer-PFS block.");
			}
			ulong[] array = Enumerable.Repeat(ulong.MaxValue, blockKinds.Length).ToArray();
			foreach (ProsperoNapsSpan span in plan.Spans)
			{
				if (span.CompressedLength <= 0 || span.CompressedOffset < 0 || span.CompressedOffset > packedImage.size || span.CompressedLength > packedImage.size - span.CompressedOffset)
				{
					throw new InvalidDataException($"NAPS span {span.Index} lies outside pfs_image.dat.");
				}
				long num = span.CompressedOffset / 65536;
				long num2 = checked(span.CompressedOffset + span.CompressedLength - 1) / 65536;
				for (long num3 = num; num3 <= num2; num3++)
				{
					checked
					{
						int num4 = (int)num3;
						int num5 = ((packedImage.blocks == null) ? ((int)(unchecked(packedImage.offset / 65536) + num3)) : packedImage.blocks[num4]);
						if (unchecked((uint)num5 >= (uint)blockKinds.Length) || blockKinds[num5] != ProsperoOuterBlockKind.Data)
						{
							throw new InvalidDataException($"NAPS physical block {num3} maps outside outer-PFS data blocks.");
						}
						ulong num6 = span.TweakIndex + (ulong)(num3 - num);
						if (array[num5] != ulong.MaxValue && array[num5] != num6)
						{
							throw new InvalidDataException($"NAPS assigns conflicting XTS sectors to outer block {num5}: 0x{array[num5]:X}/0x{num6:X}.");
						}
						array[num5] = num6;
					}
				}
			}
			dataSectors = array;
			cachedBlockIndex = -1;
		}

		private void LoadBlock(int blockIndex)
		{
			checked
			{
				if (cachedBlockIndex != blockIndex)
				{
					input.Position = offset + unchecked((long)blockIndex) * 65536L;
					input.ReadExactly(block);
					if (transform != null && blockKinds[blockIndex] != ProsperoOuterBlockKind.Plaintext)
					{
						ProsperoOuterBlockKind prosperoOuterBlockKind = blockKinds[blockIndex];
						ulong sectorNum = ((prosperoOuterBlockKind == ProsperoOuterBlockKind.Data && dataSectors != null && dataSectors[blockIndex] != ulong.MaxValue) ? dataSectors[blockIndex] : ProsperoOuterPfsSignature.BlockSector(blockIndex, prosperoOuterBlockKind == ProsperoOuterBlockKind.Signed));
						transform.CryptSector(block, sectorNum);
					}
					verifier?.Check(blockIndex, block);
					cachedBlockIndex = blockIndex;
				}
			}
		}
	}

	private sealed class OwnedReadStream : Stream
	{
		private readonly Stream stream;

		private readonly IDisposable[] ownedDependencies;

		public override bool CanRead => stream.CanRead;

		public override bool CanSeek => stream.CanSeek;

		public override bool CanWrite => false;

		public override long Length => stream.Length;

		public override long Position
		{
			get
			{
				return stream.Position;
			}
			set
			{
				stream.Position = value;
			}
		}

		public OwnedReadStream(Stream stream, params IDisposable[] ownedDependencies)
		{
			this.stream = stream;
			this.ownedDependencies = ownedDependencies;
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			return stream.Read(buffer, offset, count);
		}

		public override int Read(Span<byte> buffer)
		{
			return stream.Read(buffer);
		}

		public override int ReadByte()
		{
			return stream.ReadByte();
		}

		public override long Seek(long offset, SeekOrigin origin)
		{
			return stream.Seek(offset, origin);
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
			if (disposing)
			{
				stream.Dispose();
				IDisposable[] array = ownedDependencies;
				for (int i = 0; i < array.Length; i++)
				{
					array[i].Dispose();
				}
			}
			base.Dispose(disposing);
		}
	}

	public const int OuterBlockSize = 65536;

	public static bool VerifyCntMetadataSignature(string packagePath)
	{
		checked
		{
			using FileStream fileStream = File.OpenRead(packagePath);
			ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(fileStream);
			long num = ((prosperoPkg.Fih == null) ? 0 : ((long)prosperoPkg.Fih.EmbeddedCntOffset));
			byte[] array = ReadRange(fileStream, num, 4096);
			byte[] array2 = ReadRange(fileStream, num + 4096, 384);
			ulong num2 = BinaryPrimitives.ReadUInt64BigEndian(array.AsSpan(1040, 8));
			if (num2 != 0L && num2 != 65536)
			{
				BinaryPrimitives.WriteUInt64BigEndian(array.AsSpan(1040, 8), 65536uL);
			}
			return ProsperoPublisherRsa.VerifyCntHeaderWrap(array, array2);
		}
	}

	public static byte[]? TryReadCntEntry(string packagePath, string passcode, uint rawId)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		if (passcode == null || passcode.Length != 32)
		{
			throw new ArgumentException("Passcode must be exactly 32 characters.", "passcode");
		}
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(fileStream);
		ProsperoPkgHeader header = prosperoPkg.Header ?? throw new InvalidDataException("Package has no CNT header.");
		ProsperoPkgEntry prosperoPkgEntry = prosperoPkg.Entries.FirstOrDefault((ProsperoPkgEntry candidate) => candidate.RawId == rawId);
		if (prosperoPkgEntry == null)
		{
			return null;
		}
		long cntBase = ((prosperoPkg.Fih == null) ? 0 : checked((long)prosperoPkg.Fih.EmbeddedCntOffset));
		bool publisherProfile = prosperoPkg.Entries.Any((ProsperoPkgEntry candidate) => candidate.RawId == 16 && candidate.DataSize >= 2944);
		return ReadCntEntryData(fileStream, header, cntBase, prosperoPkgEntry, passcode, publisherProfile);
	}

	public static ProsperoCntIntegrityResult VerifyCntEntryDigests(string packagePath, string passcode, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		if (passcode == null || passcode.Length != 32)
		{
			throw new ArgumentException("Passcode must be exactly 32 characters.", "passcode");
		}
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(fileStream);
		ProsperoPkgHeader header = prosperoPkg.Header ?? throw new InvalidDataException("Package has no CNT header.");
		int num = prosperoPkg.Entries.ToList().FindIndex((ProsperoPkgEntry entry) => entry.RawId == 1);
		if (num < 0)
		{
			throw new InvalidDataException("Package has no CNT per-entry digest table.");
		}
		long num2;
		bool publisherProfile;
		byte[] array;
		List<ProsperoCntIntegrityMismatch> list;
		checked
		{
			num2 = ((prosperoPkg.Fih == null) ? 0 : ((long)prosperoPkg.Fih.EmbeddedCntOffset));
			publisherProfile = prosperoPkg.Entries.Any((ProsperoPkgEntry entry) => entry.RawId == 16 && entry.DataSize >= 2944);
			array = ReadCntEntryData(fileStream, header, num2, prosperoPkg.Entries[num], passcode, publisherProfile);
			if (array.Length < prosperoPkg.Entries.Count * 32)
			{
				throw new InvalidDataException("CNT per-entry digest table is truncated.");
			}
			list = new List<ProsperoCntIntegrityMismatch>();
			progress?.Invoke(0);
		}
		for (int num3 = 0; num3 < prosperoPkg.Entries.Count; num3++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			ProsperoPkgEntry prosperoPkgEntry = prosperoPkg.Entries[num3];
			ReadOnlySpan<byte> span = array.AsSpan(num3 * 32, 32);
			checked
			{
				bool flag;
				if (prosperoPkgEntry.RawId == 1)
				{
					flag = span.IndexOfAnyExcept((byte)0) < 0;
				}
				else
				{
					byte[] array2 = ReadCntEntryData(fileStream, header, num2, prosperoPkgEntry, passcode, publisherProfile);
					flag = span.SequenceEqual(ProsperoImageDigests.Sha3_256(array2));
					if (!flag)
					{
						int size = (prosperoPkgEntry.Encrypted ? ((int)((prosperoPkgEntry.DataSize + 15) & 0xFFFFFFF0u)) : ((int)prosperoPkgEntry.DataSize));
						byte[] array3 = ReadRange(fileStream, num2 + prosperoPkgEntry.DataOffset, size);
						flag = span.SequenceEqual(ProsperoImageDigests.Sha3_256(array3));
					}
				}
				if (!flag)
				{
					list.Add(new ProsperoCntIntegrityMismatch(prosperoPkgEntry.RawId, EntryDisplayName(prosperoPkgEntry)));
				}
			}
			progress?.Invoke((prosperoPkg.Entries.Count == 0) ? 100 : (checked((num3 + 1) * 100) / prosperoPkg.Entries.Count));
		}
		return new ProsperoCntIntegrityResult
		{
			HeaderWrapValid = VerifyCntMetadataSignature(packagePath),
			CheckedEntryCount = prosperoPkg.Entries.Count,
			Mismatches = list
		};
	}

	public static ProsperoPackageVerificationResult VerifyPackageQuick(string packagePath, string passcode, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null, Action<string>? report = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		ValidatePasscode(passcode);
		Stopwatch stopwatch = Stopwatch.StartNew();
		List<string> checks = new List<string>();
		List<ProsperoPackageVerificationIssue> issues = new List<ProsperoPackageVerificationIssue>();
		int cntEntries = 0;
		int num = 0;
		int napsChunks = 0;
		int fileCount = 0;
		int compressedFiles = 0;
		long storedBytes = 0L;
		long unpackedBytes = 0L;
		ProsperoPackageMap map;
		checked
		{
			try
			{
				cancellationToken.ThrowIfCancellationRequested();
				map = Inspect(packagePath);
				num = ((map.OuterPfsSize > 0) ? ((int)unchecked(map.OuterPfsSize / 65536)) : 0);
				Passed("Package segment ranges and CNT structure are valid.");
				progress?.Invoke(15);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception exception)
			{
				Failed("Package structure", exception);
				stopwatch.Stop();
				return CreateVerificationResult(full: false, stopwatch.Elapsed, checks, issues, 0, 0, 0, 0, 0, 0, 0, 0, 0L, 0L);
			}
		}
		if (map.FihSize > 0)
		{
			try
			{
				int count = issues.Count;
				VerifyFihAndCntMetadata(packagePath, map, issues);
				if (issues.Count == count)
				{
					Passed("FIH/CNT cross-references, rollup, package, descriptor, and game-image digests are valid.");
				}
				else
				{
					report?.Invoke($"FIH/CNT metadata verification found {issues.Count - count:N0} problem(s).");
				}
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception exception2)
			{
				Failed("FIH/CNT metadata", exception2);
			}
		}
		try
		{
			ProsperoCntIntegrityResult prosperoCntIntegrityResult = VerifyCntEntryDigests(packagePath, passcode, cancellationToken, (int num2) =>
			{
				progress?.Invoke(15 + num2 * 35 / 100);
			});
			cntEntries = prosperoCntIntegrityResult.CheckedEntryCount;
			if (!prosperoCntIntegrityResult.HeaderWrapValid)
			{
				issues.Add(new ProsperoPackageVerificationIssue("CNT header", "RSA-3072 header wrap is invalid."));
			}
			foreach (ProsperoCntIntegrityMismatch mismatch in prosperoCntIntegrityResult.Mismatches)
			{
				issues.Add(new ProsperoPackageVerificationIssue("CNT entry digest", $"0x{mismatch.Id:X8} {mismatch.Name}"));
			}
			if (prosperoCntIntegrityResult.HeaderWrapValid && prosperoCntIntegrityResult.Mismatches.Count == 0)
			{
				Passed($"CNT header and {prosperoCntIntegrityResult.CheckedEntryCount:N0} entry digests are valid.");
			}
			else
			{
				report?.Invoke($"CNT verification found {prosperoCntIntegrityResult.Mismatches.Count + ((!prosperoCntIntegrityResult.HeaderWrapValid) ? 1 : 0):N0} problem(s).");
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception exception3)
		{
			Failed("CNT integrity", exception3);
		}
		try
		{
			ProsperoPlayGoLayoutInfo? prosperoPlayGoLayoutInfo = VerifyPlayGoLayout(packagePath, passcode, map, cancellationToken);
			if (prosperoPlayGoLayoutInfo.HasValue)
			{
				ProsperoPlayGoLayoutInfo valueOrDefault = prosperoPlayGoLayoutInfo.GetValueOrDefault();
				Passed($"PlayGo layout is valid ({valueOrDefault.ChunkCount:N0} chunks, {valueOrDefault.ScenarioCount:N0} scenarios, {valueOrDefault.ExtentCount:N0} extents, {valueOrDefault.FileCount:N0} file mappings).");
			}
			else
			{
				Passed("No PlayGo layout is present.");
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception exception4)
		{
			Failed("PlayGo layout", exception4);
		}
		if (map.OuterPfsSize > 0)
		{
			try
			{
				using InnerPfsSession innerPfsSession = OpenInnerPfsSession(packagePath, passcode, cancellationToken);
				PfsReader.File[] array = innerPfsSession.Files.Values.ToArray();
				fileCount = array.Length;
				compressedFiles = array.Count((PfsReader.File file) => file.flags.HasFlag(InodeFlags.compressed));
				storedBytes = array.Sum((PfsReader.File file) => file.size);
				unpackedBytes = array.Sum((PfsReader.File file) => (!file.flags.HasFlag(InodeFlags.compressed)) ? file.size : file.compressed_size);
				napsChunks = innerPfsSession.Plan.Spans.Count;
				Passed("Outer-PFS superblock ICV, NAPS layout, and inner-PFS inode metadata are valid.");
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception exception5)
			{
				Failed("Nested image metadata", exception5);
			}
		}
		progress?.Invoke(85);
		if (map.SupplementSize > 0)
		{
			try
			{
				using FileStream s = File.OpenRead(packagePath);
				using SubStream stream = new SubStream(s, map.SupplementOffset, map.SupplementSize);
				using ZipArchive zipArchive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
				int value = Enumerable.Count(zipArchive.Entries, (ZipArchiveEntry entry) => !string.IsNullOrEmpty(entry.Name));
				Passed($"SI central directory is valid ({value:N0} files).");
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception exception6)
			{
				Failed("SI metadata", exception6);
			}
		}
		else
		{
			Passed("No SI supplement is present.");
		}
		progress?.Invoke(100);
		stopwatch.Stop();
		return CreateVerificationResult(full: false, stopwatch.Elapsed, checks, issues, cntEntries, num, 0, napsChunks, 0, fileCount, 0, compressedFiles, storedBytes, unpackedBytes);
		void Failed(string stage, Exception ex7)
		{
			issues.Add(new ProsperoPackageVerificationIssue(stage, ex7.Message));
			report?.Invoke(stage + ": " + ex7.Message);
		}
		void Passed(string text)
		{
			checks.Add(text);
			report?.Invoke(text);
		}
	}

	public static ProsperoPackageVerificationResult VerifyPackageFull(string packagePath, string passcode, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null, Action<string>? report = null, int maxDegreeOfParallelism = 0)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		ValidatePasscode(passcode);
		Stopwatch stopwatch = Stopwatch.StartNew();
		ProsperoPackageVerificationResult prosperoPackageVerificationResult = VerifyPackageQuick(packagePath, passcode, cancellationToken, (int value) =>
		{
			progress?.Invoke(value * 15 / 100);
		}, report);
		List<string> list = prosperoPackageVerificationResult.Checks.ToList();
		List<ProsperoPackageVerificationIssue> list2 = prosperoPackageVerificationResult.Issues.ToList();
		if (!prosperoPackageVerificationResult.IsValid || prosperoPackageVerificationResult.OuterBlockCount == 0)
		{
			if (!prosperoPackageVerificationResult.IsValid)
			{
				report?.Invoke("Full payload verification was skipped because a quick check failed.");
			}
			stopwatch.Stop();
			progress?.Invoke(100);
			return CreateVerificationResult(full: true, stopwatch.Elapsed, list, list2, prosperoPackageVerificationResult.CntEntriesChecked, prosperoPackageVerificationResult.OuterBlockCount, 0, prosperoPackageVerificationResult.NapsChunkCount, 0, prosperoPackageVerificationResult.FileCount, 0, prosperoPackageVerificationResult.CompressedFileCount, prosperoPackageVerificationResult.StoredBytes, prosperoPackageVerificationResult.UnpackedBytes);
		}
		int num = ResolveParallelism(maxDegreeOfParallelism);
		report?.Invoke($"Full verification is using {num:N0} worker(s); decoded data stays in memory.");
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		try
		{
			num2 = VerifyOuterImageDigests(packagePath, passcode, num, cancellationToken, (int value) =>
			{
				progress?.Invoke(15 + value * 30 / 100);
			}, list2);
			if (num2 == prosperoPackageVerificationResult.OuterBlockCount)
			{
				string text = $"All {num2:N0} outer-PFS block checksums match imagedigs.dat.";
				list.Add(text);
				report?.Invoke(text);
			}
			num3 = DecodeAllNapsChunks(packagePath, passcode, num, cancellationToken, (int value) =>
			{
				progress?.Invoke(45 + value * 25 / 100);
			}, list2);
			if (num3 == prosperoPackageVerificationResult.NapsChunkCount)
			{
				string text2 = $"All {num3:N0} NAPS chunks decode successfully.";
				list.Add(text2);
				report?.Invoke(text2);
			}
			num4 = DecodeAllInnerFiles(packagePath, passcode, num, cancellationToken, (int value) =>
			{
				progress?.Invoke(70 + value * 25 / 100);
			}, list2);
			if (num4 == prosperoPackageVerificationResult.FileCount)
			{
				string text3 = $"All {num4:N0} inner files were read and compressed files were decoded in memory.";
				list.Add(text3);
				report?.Invoke(text3);
			}
			int num5 = VerifyPlayGoChunkCrc(packagePath, cancellationToken);
			if (num5 > 0)
			{
				string text4 = $"All {num5:N0} PlayGo mount-image CRC32C values match the package bytes.";
				list.Add(text4);
				report?.Invoke(text4);
			}
			progress?.Invoke(100);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex2)
		{
			list2.Add(new ProsperoPackageVerificationIssue("Full verification", ex2.Message));
			report?.Invoke("Full verification: " + ex2.Message);
		}
		progress?.Invoke(100);
		stopwatch.Stop();
		return CreateVerificationResult(full: true, stopwatch.Elapsed, list, list2, prosperoPackageVerificationResult.CntEntriesChecked, prosperoPackageVerificationResult.OuterBlockCount, num2, prosperoPackageVerificationResult.NapsChunkCount, num3, prosperoPackageVerificationResult.FileCount, num4, prosperoPackageVerificationResult.CompressedFileCount, prosperoPackageVerificationResult.StoredBytes, prosperoPackageVerificationResult.UnpackedBytes);
	}

	private static int VerifyPlayGoChunkCrc(string packagePath, CancellationToken cancellationToken)
	{
		ProsperoPackageMap prosperoPackageMap = Inspect(packagePath);
		if (prosperoPackageMap.SupplementSize <= 0)
		{
			return 0;
		}
		byte[] array2;
		using (FileStream s = File.OpenRead(packagePath))
		{
			using SubStream stream = new SubStream(s, prosperoPackageMap.SupplementOffset, prosperoPackageMap.SupplementSize);
			using ZipArchive zipArchive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
			ZipArchiveEntry[] array = zipArchive.Entries.Where((ZipArchiveEntry entry) => entry.FullName.EndsWith("/playgo-chunk.crc", StringComparison.OrdinalIgnoreCase)).ToArray();
			if (array.Length == 0)
			{
				return 0;
			}
			if (array.Length != 1)
			{
				throw new InvalidDataException("SI contains more than one PlayGo chunk CRC table.");
			}
			if (array[0].Length > int.MaxValue)
			{
				throw new InvalidDataException("SI PlayGo chunk CRC table is too large.");
			}
			using Stream stream2 = array[0].Open();
			using MemoryStream memoryStream = new MemoryStream(checked((int)array[0].Length));
			stream2.CopyTo(memoryStream);
			array2 = memoryStream.ToArray();
		}
		using FileStream finalizedMountImage = File.OpenRead(packagePath);
		byte[] array3 = ProsperoPlayGo.BuildChunkCrc(finalizedMountImage, prosperoPackageMap.SupplementOffset, cancellationToken);
		if (!array2.AsSpan().SequenceEqual(array3))
		{
			if (array2.Length != array3.Length)
			{
				throw new InvalidDataException($"SI PlayGo CRC table is {array2.Length:N0} bytes; the mount image requires {array3.Length:N0} bytes.");
			}
			int num;
			for (num = 0; num < array2.Length && array2[num] == array3[num]; num++)
			{
			}
			throw new InvalidDataException($"SI PlayGo CRC32C mismatch at mount block {num / 4:N0}.");
		}
		return array3.Length / 4;
	}

	public static ProsperoPackageMap Inspect(string path)
	{
		using FileStream input = File.OpenRead(path);
		return Inspect(input);
	}

	public static ProsperoPackageMap Inspect(Stream input)
	{
		ArgumentNullException.ThrowIfNull(input, "input");
		if (!input.CanRead || !input.CanSeek)
		{
			throw new ArgumentException("Package stream must be readable and seekable.", "input");
		}
		ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(input);
		ProsperoPkgHeader prosperoPkgHeader = prosperoPkg.Header ?? throw new InvalidDataException("CNT header is unavailable.");
		long val = 1440L;
		checked
		{
			val = Math.Max(val, prosperoPkgHeader.EntryTableOffset + prosperoPkg.Entries.Count * 32);
			if (prosperoPkgHeader.BodyOffset > long.MaxValue || prosperoPkgHeader.BodySize > long.MaxValue)
			{
				throw new InvalidDataException("CNT body range exceeds Int64.");
			}
			val = Math.Max(val, (long)prosperoPkgHeader.BodyOffset + (long)prosperoPkgHeader.BodySize);
			foreach (ProsperoPkgEntry entry in prosperoPkg.Entries)
			{
				val = Math.Max(val, unchecked((long)entry.DataOffset) + unchecked((long)entry.DataSize));
			}
			val = AlignUp(val, 16);
		}
		if (prosperoPkg.Fih == null)
		{
			RequireRange(input.Length, 0L, val, "CNT");
			return new ProsperoPackageMap(0L, 0L, 0L, 0L, 0L, val, val, input.Length - val, -1);
		}
		ProsperoFihHeader fih = prosperoPkg.Fih;
		if (fih.PfsImageOffset > long.MaxValue || fih.PfsImageSize > long.MaxValue || fih.EmbeddedCntOffset > long.MaxValue)
		{
			throw new InvalidDataException("Package ranges exceed Int64.");
		}
		long pfsImageOffset = (long)fih.PfsImageOffset;
		long pfsImageSize = (long)fih.PfsImageSize;
		long embeddedCntOffset = (long)fih.EmbeddedCntOffset;
		RequireRange(input.Length, pfsImageOffset, pfsImageSize, "outer PFS");
		long num;
		int outerSuperblockIndex;
		checked
		{
			if (embeddedCntOffset != pfsImageOffset + pfsImageSize)
			{
				throw new InvalidDataException("FIH CNT offset does not immediately follow the outer PFS image.");
			}
			RequireRange(input.Length, embeddedCntOffset, val, "CNT");
			num = embeddedCntOffset + val;
			outerSuperblockIndex = ResolveSuperblockIndex(fih, (int)unchecked(pfsImageSize / 65536));
		}
		return new ProsperoPackageMap(0L, pfsImageOffset, pfsImageOffset, pfsImageSize, embeddedCntOffset, val, num, input.Length - num, outerSuperblockIndex);
	}

	public static void Split(Stream input, Stream outerPfs, Stream cnt, Stream? supplement = null)
	{
		ProsperoPackageMap prosperoPackageMap = Inspect(input);
		CopyRange(input, outerPfs, prosperoPackageMap.OuterPfsOffset, prosperoPackageMap.OuterPfsSize);
		CopyRange(input, cnt, prosperoPackageMap.CntOffset, prosperoPackageMap.CntSize);
		if (supplement != null)
		{
			CopyRange(input, supplement, prosperoPackageMap.SupplementOffset, prosperoPackageMap.SupplementSize);
		}
	}

	public static byte[] DecryptOuterPfs(string packagePath, string passcode)
	{
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPkg package = ProsperoPkgReader.Read(fileStream);
		ProsperoPackageMap map = Inspect(fileStream);
		if (map.OuterPfsSize > int.MaxValue)
		{
			throw new InvalidDataException("Outer PFS is too large for the in-memory decryptor.");
		}
		using MemoryStream memoryStream = new MemoryStream(checked((int)map.OuterPfsSize));
		DecryptOuterPfs(fileStream, memoryStream, package, map, passcode);
		return memoryStream.ToArray();
	}

	public static void DecryptOuterPfs(string packagePath, string outputPath, string passcode)
	{
		DecryptOuterPfs(packagePath, outputPath, passcode, CancellationToken.None, null);
	}

	public static void DecryptOuterPfs(string packagePath, string outputPath, string passcode, CancellationToken cancellationToken, Action<int>? progress)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		EnsureDistinctPaths(packagePath, outputPath);
		string fullPath = Path.GetFullPath(outputPath);
		string? obj = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
		Directory.CreateDirectory(obj);
		string text = Path.Combine(obj, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
		try
		{
			using FileStream fileStream = File.OpenRead(packagePath);
			ProsperoPkg package = ProsperoPkgReader.Read(fileStream);
			ProsperoPackageMap map = Inspect(fileStream);
			using (FileStream output = new FileStream(text, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1048576, FileOptions.SequentialScan))
			{
				DecryptOuterPfs(fileStream, output, package, map, passcode, cancellationToken, progress);
			}
			File.Move(text, fullPath, overwrite: true);
		}
		finally
		{
			TryDelete(text);
		}
	}

	public static IReadOnlyList<string> ExtractOuterFiles(string packagePath, string outputDirectory, string passcode, bool decompress = false)
	{
		RejectReparsePoints(outputDirectory);
		Directory.CreateDirectory(outputDirectory);
		string text = Path.Combine(Path.GetFullPath(outputDirectory), ".libprospero-outer-" + Guid.NewGuid().ToString("N") + ".tmp");
		try
		{
			DecryptOuterPfs(packagePath, text, passcode);
			ProsperoPackageMap prosperoPackageMap = Inspect(packagePath);
			using FileStream s = new FileStream(text, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.RandomAccess);
			using LibUltraPkg.Util.StreamReader r = new LibUltraPkg.Util.StreamReader(s, 0L);
			PfsReader pfsReader = new PfsReader(r, 0uL, null, null, null, (long)prosperoPackageMap.OuterSuperblockIndex * 65536L, encryptedDataAlreadyDecrypted: true);
			List<string> list = new List<string>();
			foreach (PfsReader.File allFile in pfsReader.GetAllFiles())
			{
				string text2 = NormalizeRelativePath(allFile.FullName);
				string path = SafeTarget(outputDirectory, text2);
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				allFile.Save(path, decompress);
				list.Add(text2);
			}
			return list;
		}
		finally
		{
			TryDelete(text);
		}
	}

	public static byte[] DecodeInnerPfs(string packagePath, string passcode)
	{
		byte[] array = DecryptOuterPfs(packagePath, passcode);
		int outerSuperblockIndex = ResolveSuperblockIndex(ProsperoPkgReader.Read(packagePath).Fih, array.Length / 65536);
		using MemoryStream outerImage = new MemoryStream(array, writable: false);
		using MemoryStream memoryStream = new MemoryStream();
		DecodeInnerPfs(outerImage, outerSuperblockIndex, memoryStream);
		return memoryStream.ToArray();
	}

	public static void DecodeInnerPfs(string packagePath, string outputPath, string passcode)
	{
		DecodeInnerPfs(packagePath, outputPath, passcode, CancellationToken.None, null);
	}

	public static void DecodeInnerPfs(string packagePath, string outputPath, string passcode, CancellationToken cancellationToken, Action<int>? progress)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		EnsureDistinctPaths(packagePath, outputPath);
		string fullPath = Path.GetFullPath(outputPath);
		string? obj = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
		Directory.CreateDirectory(obj);
		string text = Path.Combine(obj, ".libprospero-outer-" + Guid.NewGuid().ToString("N") + ".tmp");
		string text2 = Path.Combine(obj, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
		try
		{
			DecryptOuterPfs(packagePath, text, passcode, cancellationToken, (int value) =>
			{
				progress?.Invoke(value / 2);
			});
			ProsperoPackageMap prosperoPackageMap = Inspect(packagePath);
			using FileStream outerImage = new FileStream(text, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.RandomAccess);
			using (FileStream destination = new FileStream(text2, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1048576, FileOptions.RandomAccess))
			{
				DecodeInnerPfs(outerImage, prosperoPackageMap.OuterSuperblockIndex, destination, cancellationToken, (int value) =>
				{
					progress?.Invoke(50 + value / 2);
				});
			}
			File.Move(text2, fullPath, overwrite: true);
		}
		finally
		{
			TryDelete(text2);
			TryDelete(text);
		}
	}

	public static byte[] DecodePlaintextInnerPfsRange(string packagePath, long offset, int length)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPackageMap map = Inspect(fileStream);
		RequirePlaintextNoAuthOuter(fileStream, map, "Bounded direct decoding requires a plaintext/no-auth outer PFS.");
		using SubStream s = new SubStream(fileStream, map.OuterPfsOffset, map.OuterPfsSize);
		using LibUltraPkg.Util.StreamReader r = new LibUltraPkg.Util.StreamReader(s, 0L);
		PfsReader pfs = new PfsReader(r, 0uL, null, null, null, (long)map.OuterSuperblockIndex * 65536L, encryptedDataAlreadyDecrypted: true);
		PfsReader.File file = FindFile(pfs, "pfs_image.dat");
		NapsLayoutDocument layout = ProsperoNapsLayout.Parse(FindFile(pfs, "naps_pkg_layout.dat").ReadAllBytes());
		using IMemoryReader r2 = file.GetView();
		using StreamWrapper pfsImage = new StreamWrapper(r2, file.size);
		return ProsperoNapsImage.DecompressRange(pfsImage, layout, offset, length);
	}

	public static NapsLayoutDocument ReadPlaintextNapsLayout(string packagePath)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPackageMap map = Inspect(fileStream);
		RequirePlaintextNoAuthOuter(fileStream, map, "Direct NAPS-layout access requires a plaintext/no-auth outer PFS.");
		using SubStream s = new SubStream(fileStream, map.OuterPfsOffset, map.OuterPfsSize);
		using LibUltraPkg.Util.StreamReader r = new LibUltraPkg.Util.StreamReader(s, 0L);
		return ProsperoNapsLayout.Parse(FindFile(new PfsReader(r, 0uL, null, null, null, (long)map.OuterSuperblockIndex * 65536L, encryptedDataAlreadyDecrypted: true), "naps_pkg_layout.dat").ReadAllBytes());
	}

	private static void RequirePlaintextNoAuthOuter(Stream input, ProsperoPackageMap map, string errorMessage)
	{
		byte[] array;
		ushort num;
		PfsMode pfsMode;
		checked
		{
			array = ReadRange(input, map.OuterPfsOffset + unchecked((long)map.OuterSuperblockIndex) * 65536L, 65536);
			num = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(28, 2));
			pfsMode = PfsMode.Signed | PfsMode.Encrypted | PfsMode.UnknownFlagAlwaysSet;
		}
		if ((uint)num != (uint)pfsMode || !array.AsSpan(880, 16).SequenceEqual(ProsperoOuterPfsBuilder.PlaintextNoAuthSeedMarker))
		{
			throw new InvalidDataException(errorMessage);
		}
	}

	public static IReadOnlyList<string> ExtractInnerFiles(string packagePath, string outputDirectory, string passcode, bool decompressFiles = true)
	{
		return ExtractInnerFiles(packagePath, outputDirectory, passcode, decompressFiles, CancellationToken.None, null, null);
	}

	public static IReadOnlyList<string> ExtractInnerFiles(string packagePath, string outputDirectory, string passcode, bool decompressFiles, CancellationToken cancellationToken, Action<int>? progress, Action<string>? fileExtracted)
	{
		return ExtractInnerFiles(packagePath, outputDirectory, passcode, decompressFiles, cancellationToken, progress, fileExtracted, null);
	}

	public static IReadOnlyList<string> ExtractInnerFiles(string packagePath, string outputDirectory, string passcode, bool decompressFiles, CancellationToken cancellationToken, Action<int>? progress, Action<string>? fileExtracted, Predicate<string>? fileFilter)
	{
		cancellationToken.ThrowIfCancellationRequested();
		RejectReparsePoints(outputDirectory);
		Directory.CreateDirectory(outputDirectory);
		ValidatePasscode(passcode);
		long totalBytes;
		long completedBytes;
		PercentageProgress extractionProgress;
		using (InnerPfsSession innerPfsSession = OpenInnerPfsSession(packagePath, passcode, cancellationToken))
		{
			InnerFileWorkItem[] array = (from file in innerPfsSession.Files.Values
				select (File: file, Relative: InnerExtractionPath(file.FullName)) into item
				where fileFilter == null || fileFilter(item.Relative)
				select item).Select(((PfsReader.File File, string Relative) item) =>
			{
				var (file, text) = item;
				return new InnerFileWorkItem(file.FullName, text, SafeTarget(outputDirectory, text), (file.flags.HasFlag(InodeFlags.compressed) & decompressFiles) ? file.compressed_size : file.size);
			}).OrderBy((InnerFileWorkItem item) => item.RelativePath, StringComparer.Ordinal).ToArray();
			cancellationToken.ThrowIfCancellationRequested();
			totalBytes = array.Sum((InnerFileWorkItem file) => file.OutputLength);
			completedBytes = 0L;
			extractionProgress = new PercentageProgress(progress);
			if (array.Length == 1)
			{
				ExtractFile(array[0], innerPfsSession);
			}
			else if (array.Length > 1)
			{
				ParallelOptions parallelOptions = new ParallelOptions
				{
					CancellationToken = cancellationToken,
					MaxDegreeOfParallelism = Math.Min(array.Length, ResolveParallelism(0))
				};
				Parallel.ForEach(array, parallelOptions, () => OpenInnerPfsSession(packagePath, passcode, cancellationToken), (InnerFileWorkItem item, ParallelLoopState _, InnerPfsSession session) =>
				{
					ExtractFile(item, session);
					return session;
				}, (InnerPfsSession session) =>
				{
					session.Dispose();
				});
			}
			cancellationToken.ThrowIfCancellationRequested();
			progress?.Invoke(100);
			return array.Select((InnerFileWorkItem file) => file.RelativePath).ToArray();
		}
		void ExtractFile(InnerFileWorkItem item, InnerPfsSession session)
		{
			cancellationToken.ThrowIfCancellationRequested();
			Directory.CreateDirectory(Path.GetDirectoryName(item.TargetPath));
			PfsReader.File file = session.Files[item.FullName];
			long lastReported = 0L;
			try
			{
				file.Save(item.TargetPath, decompressFiles, cancellationToken, (long done, long _) =>
				{
					long value = done - lastReported;
					lastReported = done;
					long completed = Interlocked.Add(ref completedBytes, value);
					extractionProgress.Report(completed, totalBytes);
				});
			}
			catch (InvalidDataException ex)
			{
				throw new InvalidDataException(item.RelativePath + ": " + ex.Message, ex);
			}
			fileExtracted?.Invoke(item.RelativePath);
		}
	}

	private static string InnerExtractionPath(string fullName)
	{
		string text = NormalizeRelativePath(fullName);
		if (!text.StartsWith("uroot/", StringComparison.Ordinal))
		{
			return text;
		}
		string text2 = text;
		int length = "uroot/".Length;
		return text2.Substring(length, text2.Length - length);
	}

	public static IReadOnlyList<ProsperoExtractionFile> ListExtractionFiles(string packagePath, string passcode, CancellationToken cancellationToken = default(CancellationToken))
	{
		ValidatePasscode(passcode);
		cancellationToken.ThrowIfCancellationRequested();
		ProsperoPackageMap prosperoPackageMap = Inspect(packagePath);
		Dictionary<string, ProsperoExtractionFile> dictionary = new Dictionary<string, ProsperoExtractionFile>(StringComparer.Ordinal);
		if (prosperoPackageMap.OuterPfsSize > 0)
		{
			using InnerPfsSession innerPfsSession = OpenInnerPfsSession(packagePath, passcode, cancellationToken);
			foreach (PfsReader.File value in innerPfsSession.Files.Values)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string text = InnerExtractionPath(value.FullName);
				dictionary[text] = new ProsperoExtractionFile(text, value.flags.HasFlag(InodeFlags.compressed) ? value.compressed_size : value.size);
			}
		}
		foreach (ProsperoPkgEntry entry in ProsperoPkgReader.Read(packagePath).Entries)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string text2 = RebuildSourcePath(entry);
			if (text2 != null)
			{
				dictionary[text2] = new ProsperoExtractionFile(text2, entry.DataSize);
			}
		}
		return dictionary.Values.OrderBy((ProsperoExtractionFile file) => file.RelativePath, StringComparer.Ordinal).ToArray();
	}

	public static ProsperoInnerFileStatistics AnalyzeInnerFiles(string packagePath, string passcode, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		if (passcode == null || passcode.Length != 32)
		{
			throw new ArgumentException("Passcode must be exactly 32 characters.", "passcode");
		}
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPkg package = ProsperoPkgReader.Read(fileStream);
		ProsperoPackageMap map = Inspect(fileStream);
		if (map.OuterPfsSize <= 0)
		{
			return new ProsperoInnerFileStatistics(0, 0L, 0L);
		}
		progress?.Invoke(0);
		ProsperoNapsPlan plan;
		using Stream stream = OpenLogicalInnerPfs(fileStream, package, map, passcode, cancellationToken, out plan);
		long num = LocateSuperblock(stream, plan);
		if (num < 0)
		{
			throw new InvalidDataException("The NAPS logical stream does not contain an inner PPR-PFS superblock.");
		}
		using LibUltraPkg.Util.StreamReader r = new LibUltraPkg.Util.StreamReader(stream, 0L);
		PfsReader.File[] array = new PfsReader(r, 0uL, null, null, null, num, encryptedDataAlreadyDecrypted: true).GetAllFiles().ToArray();
		long num2 = 0L;
		long num3 = 0L;
		for (int i = 0; i < array.Length; i++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			PfsReader.File file = array[i];
			checked
			{
				num2 += file.size;
				num3 += (file.flags.HasFlag(InodeFlags.compressed) ? file.compressed_size : file.size);
			}
			progress?.Invoke((array.Length == 0) ? 100 : (checked((i + 1) * 100) / array.Length));
		}
		return new ProsperoInnerFileStatistics(array.Length, num2, num3);
	}

	public static IReadOnlyList<string> ExtractCntEntries(string packagePath, string outputDirectory, bool includeEncrypted = true)
	{
		return ExtractCntEntriesCore(packagePath, outputDirectory, null, includeEncrypted);
	}

	public static IReadOnlyList<string> ExtractCntEntries(string packagePath, string outputDirectory, string passcode, bool includeEncrypted = true)
	{
		if (passcode == null || passcode.Length != 32)
		{
			throw new ArgumentException("Passcode must be exactly 32 characters.", "passcode");
		}
		return ExtractCntEntriesCore(packagePath, outputDirectory, passcode, includeEncrypted);
	}

	public static IReadOnlyList<string> ExtractCntEntries(string packagePath, string outputDirectory, string passcode, bool includeEncrypted, CancellationToken cancellationToken, Action<int>? progress, Action<string>? fileExtracted)
	{
		if (passcode == null || passcode.Length != 32)
		{
			throw new ArgumentException("Passcode must be exactly 32 characters.", "passcode");
		}
		return ExtractCntEntriesCore(packagePath, outputDirectory, passcode, includeEncrypted, cancellationToken, progress, fileExtracted);
	}

	private static IReadOnlyList<string> ExtractCntEntriesCore(string packagePath, string outputDirectory, string? passcode, bool includeEncrypted, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null, Action<string>? fileExtracted = null)
	{
		RejectReparsePoints(outputDirectory);
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(fileStream);
		ProsperoPkgHeader header = prosperoPkg.Header ?? throw new InvalidDataException("Package has no CNT header.");
		long cntBase = ((prosperoPkg.Fih == null) ? 0 : checked((long)prosperoPkg.Fih.EmbeddedCntOffset));
		bool publisherProfile = prosperoPkg.Entries.Any((ProsperoPkgEntry e) => e.RawId == 16 && e.DataSize >= 2944);
		Directory.CreateDirectory(outputDirectory);
		List<string> list = new List<string>();
		int num = 0;
		progress?.Invoke(0);
		foreach (ProsperoPkgEntry entry in prosperoPkg.Entries)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (includeEncrypted || !entry.Encrypted)
			{
				string value = KnownCntEntryName(entry.RawId);
				string text;
				if (string.IsNullOrWhiteSpace(entry.Name))
				{
					text = ((!string.IsNullOrWhiteSpace(value)) ? NormalizeRelativePath(value) : $"entry-{entry.RawId:x8}.bin");
				}
				else
				{
					text = NormalizeRelativePath(entry.Name);
				}
				string path = SafeTarget(outputDirectory, text);
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				byte[] bytes = ReadCntEntryData(fileStream, header, cntBase, entry, passcode, publisherProfile);
				File.WriteAllBytes(path, bytes);
				list.Add(text);
				fileExtracted?.Invoke(text);
				num++;
				progress?.Invoke((prosperoPkg.Entries.Count == 0) ? 100 : (checked(num * 100) / prosperoPkg.Entries.Count));
			}
		}
		progress?.Invoke(100);
		return list;
	}

	public static IReadOnlyList<string> ExtractRebuildSourceFiles(string packagePath, string outputDirectory, string passcode, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null, Action<string>? fileExtracted = null)
	{
		return ExtractRebuildSourceFiles(packagePath, outputDirectory, passcode, cancellationToken, progress, fileExtracted, null);
	}

	public static IReadOnlyList<string> ExtractRebuildSourceFiles(string packagePath, string outputDirectory, string passcode, CancellationToken cancellationToken, Action<int>? progress, Action<string>? fileExtracted, Predicate<string>? fileFilter)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		ValidatePasscode(passcode);
		RejectReparsePoints(outputDirectory);
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(fileStream);
		ProsperoPkgHeader header = prosperoPkg.Header ?? throw new InvalidDataException("Package has no CNT header.");
		long cntBase = ((prosperoPkg.Fih == null) ? 0 : checked((long)prosperoPkg.Fih.EmbeddedCntOffset));
		bool publisherProfile = prosperoPkg.Entries.Any((ProsperoPkgEntry entry) => entry.RawId == 16 && entry.DataSize >= 2944);
		(ProsperoPkgEntry, string)[] array = (from entry in prosperoPkg.Entries
			select (Entry: entry, Path: RebuildSourcePath(entry)) into tuple2
			where tuple2.Path != null && (fileFilter == null || fileFilter(tuple2.Path))
			select (Entry: tuple2.Entry, tuple2.Path)).OrderBy(((ProsperoPkgEntry Entry, string) tuple2) => tuple2.Item2, StringComparer.Ordinal).ToArray();
		cancellationToken.ThrowIfCancellationRequested();
		Directory.CreateDirectory(outputDirectory);
		List<string> list = new List<string>(array.Length);
		progress?.Invoke(0);
		for (int num = 0; num < array.Length; num++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			(ProsperoPkgEntry, string) tuple = array[num];
			ProsperoPkgEntry item = tuple.Item1;
			string item2 = tuple.Item2;
			string path = SafeTarget(outputDirectory, item2);
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			byte[] bytes = ReadCntEntryData(fileStream, header, cntBase, item, passcode, publisherProfile);
			File.WriteAllBytes(path, bytes);
			list.Add(item2);
			fileExtracted?.Invoke(item2);
			progress?.Invoke((num + 1) * 100 / array.Length);
		}
		cancellationToken.ThrowIfCancellationRequested();
		progress?.Invoke(100);
		return list;
	}

	public static IReadOnlyList<string> ExportAdditionalContentTemplate(string packagePath, string outputDirectory, string passcode, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null, Action<string>? fileExported = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(packagePath, "packagePath");
		ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory, "outputDirectory");
		ValidatePasscode(passcode);
		RejectReparsePoints(outputDirectory);
		using (FileStream stream = File.OpenRead(packagePath))
		{
			if ((ProsperoPkgReader.Read(stream).Header ?? throw new InvalidDataException("Package has no CNT header.")).ContentType != 33)
			{
				throw new InvalidOperationException("Template export is available only for data-bearing additional-content (AC) packages.");
			}
		}
		string fullPath = Path.GetFullPath(outputDirectory);
		if (Directory.Exists(fullPath) && Directory.EnumerateFileSystemEntries(fullPath).Any())
		{
			throw new IOException("The additional-content template folder must be empty.");
		}
		IReadOnlyList<string> first = ExtractRebuildSourceFiles(packagePath, fullPath, passcode, cancellationToken, (int value) =>
		{
			progress?.Invoke(value * 85 / 100);
		}, fileExported);
		cancellationToken.ThrowIfCancellationRequested();
		ProsperoPkgHeader header = ProsperoPkgReader.Read(packagePath).Header;
		string entitlementKey = TryReadExportedEntitlementKey(fullPath);
		byte[] array = TryReadCntEntry(packagePath, passcode, 4097u) ?? TryReadCntEntry(packagePath, passcode, 4104u);
		ProsperoPlayGo.Counts? counts = ((array == null) ? ((ProsperoPlayGo.Counts?)null) : new ProsperoPlayGo.Counts?(ProsperoPlayGo.ReadChunkCounts(array)));
		Gp5Project gp5Project = new Gp5Project
		{
			GlobalExclude = "*.gp5",
			RootDir = new Gp5RootDir
			{
				SourcePath = "."
			}
		};
		Gp5Volume gp5Volume = new Gp5Volume
		{
			Type = Gp5VolumeType.prospero_ac,
			Package = new Gp5Package
			{
				ContentId = header.ContentId,
				Passcode = passcode,
				EntitlementKey = entitlementKey,
				CreationDate = TryReadParamCreationDate(fullPath)
			}
		};
		object chunkInfo;
		if (counts.HasValue)
		{
			ProsperoPlayGo.Counts valueOrDefault = counts.GetValueOrDefault();
			chunkInfo = BuildTemplateChunkInfo(valueOrDefault, array);
		}
		else
		{
			chunkInfo = null;
		}
		gp5Volume.ChunkInfo = (Gp5ChunkInfo?)chunkInfo;
		gp5Project.Volume = gp5Volume;
		string text = header.ContentId + ".gp5";
		string path = SafeTarget(fullPath, text);
		Gp5Project.WriteTo(gp5Project, path);
		progress?.Invoke(100);
		fileExported?.Invoke(text);
		return first.Concat([text]).ToArray();
	}

	private static string? TryReadExportedEntitlementKey(string outputDirectory)
	{
		string path = Path.Combine(outputDirectory, "sce_sys", "license.info");
		if (!File.Exists(path))
		{
			return null;
		}
		byte[] array = File.ReadAllBytes(path);
		if (array.Length < 64)
		{
			return null;
		}
		return Convert.ToHexString(array.AsSpan(48, 16));
	}

	private static string? TryReadParamCreationDate(string outputDirectory)
	{
		string path = Path.Combine(outputDirectory, "sce_sys", "param.json");
		if (!File.Exists(path))
		{
			return null;
		}
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllBytes(path));
			JsonElement value;
			JsonElement value2;
			return (jsonDocument.RootElement.TryGetProperty("pubtools", out value) && value.ValueKind == JsonValueKind.Object && value.TryGetProperty("creationDate", out value2) && value2.ValueKind == JsonValueKind.String) ? value2.GetString() : null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static Gp5ChunkInfo BuildTemplateChunkInfo(ProsperoPlayGo.Counts counts, ReadOnlySpan<byte> playGoBytes)
	{
		ulong languageMask = ((playGoBytes.Length >= 64) ? BinaryPrimitives.ReadUInt64LittleEndian(playGoBytes.Slice(56, 8)) : ulong.MaxValue);
		if (languageMask != ulong.MaxValue)
		{
			languageMask &= 18446744065119617024uL;
			if (languageMask == 0L)
			{
				languageMask = ulong.MaxValue;
			}
		}
		string supportedLanguages = string.Join(' ', from language in ProsperoPlayGoLanguages.Supported
			where (language.Mask & languageMask) != 0
			select language.Code);
		string allChunks = string.Join(' ', Enumerable.Range(0, counts.ChunkCount));
		return new Gp5ChunkInfo
		{
			ChunkCount = counts.ChunkCount,
			ScenarioCount = counts.ScenarioCount,
			ChunkSet = new Gp5Chunks
			{
				SupportedLanguages = supportedLanguages,
				DefaultLanguage = ProsperoPlayGoLanguages.DefaultLanguage(languageMask).Code,
				Items = (from index in Enumerable.Range(0, counts.ChunkCount)
					select new Gp5Chunk
					{
						Id = index,
						Label = $"Chunk #{index}"
					}).ToList()
			},
			Scenarios = new Gp5Scenarios
			{
				DefaultId = 0,
				Items = (from index in Enumerable.Range(0, counts.ScenarioCount)
					select new Gp5Scenario
					{
						Id = index,
						InitialChunkCount = counts.ChunkCount,
						Label = $"Scenario #{index}",
						Chunks = allChunks
					}).ToList()
			}
		};
	}

	private static string? RebuildSourcePath(ProsperoPkgEntry entry)
	{
		if (entry.RawId == 8192)
		{
			return "sce_sys/param.json";
		}
		bool flag;
		switch (entry.RawId)
		{
		case 1u:
		case 16u:
		case 32u:
		case 128u:
		case 256u:
		case 512u:
		case 1034u:
		case 4096u:
		case 4098u:
		case 4099u:
		case 4103u:
		case 4104u:
		case 4105u:
		case 4106u:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			return null;
		}
		if (!EntryNames.IdToName.TryGetValue((EntryId)entry.RawId, out var value))
		{
			return null;
		}
		return "sce_sys/" + NormalizeRelativePath(value);
	}

	public static IReadOnlyList<string> ExtractSiEntries(string packagePath, string outputDirectory)
	{
		return ExtractSiEntries(packagePath, outputDirectory, CancellationToken.None, null, null);
	}

	public static IReadOnlyList<string> ExtractSiEntries(string packagePath, string outputDirectory, CancellationToken cancellationToken, Action<int>? progress, Action<string>? fileExtracted)
	{
		RejectReparsePoints(outputDirectory);
		using FileStream fileStream = File.OpenRead(packagePath);
		ProsperoPackageMap prosperoPackageMap = Inspect(fileStream);
		if (prosperoPackageMap.SupplementSize <= 0)
		{
			return Array.Empty<string>();
		}
		using SubStream stream = new SubStream(fileStream, prosperoPackageMap.SupplementOffset, prosperoPackageMap.SupplementSize);
		using ZipArchive zipArchive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
		Directory.CreateDirectory(outputDirectory);
		List<string> list = new List<string>();
		int num = 0;
		int num2 = Enumerable.Count(zipArchive.Entries, (ZipArchiveEntry entry) => !string.IsNullOrEmpty(entry.Name));
		byte[] array = new byte[131072];
		progress?.Invoke(0);
		foreach (ZipArchiveEntry entry in zipArchive.Entries)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (string.IsNullOrEmpty(entry.Name))
			{
				continue;
			}
			string text = NormalizeRelativePath(entry.FullName);
			string path = SafeTarget(outputDirectory, text);
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			using Stream stream2 = entry.Open();
			using FileStream fileStream2 = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
			while (true)
			{
				cancellationToken.ThrowIfCancellationRequested();
				int num3 = stream2.Read(array, 0, array.Length);
				if (num3 == 0)
				{
					break;
				}
				fileStream2.Write(array, 0, num3);
			}
			list.Add(text);
			fileExtracted?.Invoke(text);
			num++;
			progress?.Invoke((num2 == 0) ? 100 : (num * 100 / num2));
		}
		progress?.Invoke(100);
		return list;
	}

	private static byte[] ReadCntEntryData(Stream input, ProsperoPkgHeader header, long cntBase, ProsperoPkgEntry entry, string? passcode, bool publisherProfile)
	{
		checked
		{
			int size = (entry.Encrypted ? ((int)((entry.DataSize + 15) & 0xFFFFFFF0u)) : ((int)entry.DataSize));
			byte[] array = ReadRange(input, cntBase + entry.DataOffset, size);
			if (entry.Encrypted && passcode != null)
			{
				return Entry.Decrypt(array, header.ContentId, passcode, ToMetaEntry(entry), publisherProfile);
			}
			if (array.Length != entry.DataSize)
			{
				Array.Resize(ref array, (int)entry.DataSize);
			}
			return array;
		}
	}

	private static MetaEntry ToMetaEntry(ProsperoPkgEntry entry)
	{
		return new MetaEntry
		{
			id = (EntryId)entry.RawId,
			NameTableOffset = entry.NameTableOffset,
			Flags1 = entry.Flags1,
			Flags2 = entry.Flags2,
			DataOffset = entry.DataOffset,
			DataSize = entry.DataSize
		};
	}

	private static string EntryDisplayName(ProsperoPkgEntry entry)
	{
		if (!string.IsNullOrWhiteSpace(entry.Name))
		{
			return entry.Name;
		}
		return KnownCntEntryName(entry.RawId) ?? $"entry-{entry.RawId:x8}.bin";
	}

	private static string? KnownCntEntryName(uint rawId)
	{
		if (rawId == 8192)
		{
			return "param.json";
		}
		if (!EntryNames.IdToName.TryGetValue((EntryId)rawId, out var value))
		{
			return null;
		}
		return value;
	}

	private static ProsperoPlayGoLayoutInfo? VerifyPlayGoLayout(string packagePath, string passcode, ProsperoPackageMap map, CancellationToken cancellationToken)
	{
		FileStream input = File.OpenRead(packagePath);
		ProsperoPkg package;
		ProsperoPkgHeader header;
		bool publisherProfile;
		long cntBase;
		checked
		{
			try
			{
				package = ProsperoPkgReader.Read(input);
				header = package.Header ?? throw new InvalidDataException("Package has no CNT header.");
				uint[] playGoIds = new uint[4] { 4097u, 8208u, 8209u, 12288u };
				if (!package.Entries.Any((ProsperoPkgEntry entry) => Enumerable.Contains(playGoIds, entry.RawId)))
				{
					return null;
				}
				publisherProfile = package.Entries.Any((ProsperoPkgEntry entry) => entry.RawId == 16 && entry.DataSize >= 2944);
				cntBase = ((package.Fih == null) ? 0 : ((long)package.Fih.EmbeddedCntOffset));
				byte[] array = Read(4097u, "playgo-chunk.dat");
				byte[] array2 = Read(8208u, "playgo-hash-table.dat");
				byte[] array3 = Read(8209u, "playgo-ficm.dat");
				ProsperoPkgEntry prosperoPkgEntry = package.Entries.SingleOrDefault((ProsperoPkgEntry entry) => entry.RawId == 12288);
				byte[] array4 = ((prosperoPkgEntry == null) ? Array.Empty<byte>() : ReadCntEntryData(input, header, cntBase, prosperoPkgEntry, passcode, publisherProfile));
				return ProsperoPlayGo.ValidateLayout(expectedMountSize: (map.OuterPfsSize > 0) ? new ulong?((ulong)map.CntOffset) : ((ulong?)null), chunkData: array, ficmData: array3, hashTableData: array2, scenarioJson: array4, expectedContentId: header.ContentId);
			}
			finally
			{
				if (input != null)
				{
					((IDisposable)input).Dispose();
				}
			}
		}
		byte[] Read(uint id, string name)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return ReadCntEntryData(input, header, cntBase, Required(id, name), passcode, publisherProfile);
		}
		ProsperoPkgEntry Required(uint id, string name)
		{
			ProsperoPkgEntry[] array5 = package.Entries.Where((ProsperoPkgEntry entry) => entry.RawId == id).Take(2).ToArray();
			return array5.Length switch
			{
				1 => array5[0], 
				0 => throw new InvalidDataException("PlayGo CNT entry " + name + " is missing."), 
				_ => throw new InvalidDataException("PlayGo CNT entry " + name + " is duplicated."), 
			};
		}
	}

	private static ProsperoPackageVerificationResult CreateVerificationResult(bool full, TimeSpan elapsed, IReadOnlyList<string> checks, IReadOnlyList<ProsperoPackageVerificationIssue> issues, int cntEntries = 0, int outerBlocks = 0, int outerVerified = 0, int napsChunks = 0, int napsDecoded = 0, int fileCount = 0, int filesDecoded = 0, int compressedFiles = 0, long storedBytes = 0L, long unpackedBytes = 0L)
	{
		return new ProsperoPackageVerificationResult
		{
			IsFull = full,
			Elapsed = elapsed,
			Checks = checks.ToArray(),
			Issues = issues.ToArray(),
			CntEntriesChecked = cntEntries,
			OuterBlockCount = outerBlocks,
			OuterBlocksVerified = outerVerified,
			NapsChunkCount = napsChunks,
			NapsChunksDecoded = napsDecoded,
			FileCount = fileCount,
			FilesDecoded = filesDecoded,
			CompressedFileCount = compressedFiles,
			StoredBytes = storedBytes,
			UnpackedBytes = unpackedBytes
		};
	}

	private static void ValidatePasscode(string passcode)
	{
		if (passcode == null || passcode.Length != 32)
		{
			throw new ArgumentException("Passcode must be exactly 32 characters.", "passcode");
		}
	}

	private static int ResolveParallelism(int requested)
	{
		if (requested <= 0)
		{
			return Math.Max(1, Math.Min(Environment.ProcessorCount, 8));
		}
		return requested;
	}

	private static void VerifyFihAndCntMetadata(string packagePath, ProsperoPackageMap map, List<ProsperoPackageVerificationIssue> issues)
	{
		using (FileStream input = File.OpenRead(packagePath))
		{
			byte[] array3;
			uint num3;
			uint num4;
			uint num5;
			uint num6;
			checked
			{
				byte[] array = ReadRange(input, map.FihOffset, (int)map.FihSize);
				byte[] array2 = ReadRange(input, map.OuterPfsOffset + unchecked((long)map.OuterSuperblockIndex) * 65536L, 65536);
				array3 = ReadRange(input, map.CntOffset, 4096);
				byte[] array4 = ProsperoImageDigests.ComputeGameDigest(array2);
				Check(array4.AsSpan().SequenceEqual(array.AsSpan(48, 32)), "FIH game digest", "FIH game digest does not match the outer superblock.");
				Check(array4.AsSpan().SequenceEqual(array3.AsSpan(1088, 32)), "CNT PFS digest", "CNT PFS digest does not match the outer superblock.");
				Check(ProsperoImageDigests.ComputeFixedInfoDigest(array).AsSpan().SequenceEqual(array3.AsSpan(1120, 32)), "CNT fixed-info digest", "CNT fixed-info digest does not match FIH.");
				Check(ProsperoImageDigests.ComputePackageDigest(array3).AsSpan().SequenceEqual(array3.AsSpan(4064, 32)), "CNT package digest", "CNT package digest is invalid.");
				Check(array3.AsSpan(1184, 16).SequenceEqual(array2.AsSpan(880, 16)), "PFS image seed", "CNT and outer-PFS seeds differ.");
				ulong num = BinaryPrimitives.ReadUInt64BigEndian(array3.AsSpan(32, 8));
				uint num2 = BinaryPrimitives.ReadUInt32BigEndian(array3.AsSpan(28, 4));
				if (unchecked(num > (ulong)map.CntSize || (ulong)num2 > (ulong)(map.CntSize - (long)num)))
				{
					issues.Add(new ProsperoPackageVerificationIssue("CNT rollup", "CNT rollup range is outside the CNT segment."));
				}
				else
				{
					Check(ProsperoImageDigests.Sha3_256(ReadRange(input, map.CntOffset + (long)num, (int)num2)).AsSpan().SequenceEqual(array3.AsSpan(256, 32)), "CNT rollup", "CNT rollup digest is invalid.");
				}
				num3 = BinaryPrimitives.ReadUInt32BigEndian(array3.AsSpan(1296, 4));
				num4 = BinaryPrimitives.ReadUInt32BigEndian(array3.AsSpan(1300, 4));
				num5 = BinaryPrimitives.ReadUInt32BigEndian(array3.AsSpan(1304, 4));
				num6 = BinaryPrimitives.ReadUInt32BigEndian(array3.AsSpan(1308, 4));
			}
			bool num7 = num3 <= map.CntSize && num4 <= map.CntSize - num3 && num5 <= map.CntSize && num6 <= map.CntSize - num5;
			Check(num7, "CNT descriptor ranges", "CNT descriptor range is outside the CNT segment.");
			if (num7)
			{
				byte[] array6;
				scoped Span<byte> span;
				checked
				{
					byte[] array5 = ReadRange(input, map.CntOffset + num3, (int)num4);
					array6 = ReadRange(input, map.CntOffset + num5, (int)num6);
					span = stackalloc byte[64];
					ProsperoImageDigests.Sha3_256(array5).CopyTo(span);
				}
				ProsperoImageDigests.Sha3_256(array6).CopyTo(span.Slice(32, span.Length - 32));
				Check(span.SequenceEqual(array3.AsSpan(1312, 64)), "CNT descriptor digest", "CNT image-key or mandatory descriptor digest is invalid.");
			}
		}
		void Check(bool valid, string stage, string message)
		{
			if (!valid)
			{
				issues.Add(new ProsperoPackageVerificationIssue(stage, message));
			}
		}
	}

	private static int VerifyOuterImageDigests(string packagePath, string passcode, int workers, CancellationToken cancellationToken, Action<int>? progress, List<ProsperoPackageVerificationIssue> issues)
	{
		checked
		{
			using FileStream input = File.OpenRead(packagePath);
			int blockCount = (int)unchecked(Inspect(input).OuterPfsSize / 65536);
			byte[] expected = TryReadCntEntry(packagePath, passcode, 1034u) ?? throw new InvalidDataException("CNT entry imagedigs.dat is missing.");
			int num = blockCount * 32;
			if (expected.Length != num)
			{
				throw new InvalidDataException($"imagedigs.dat is {expected.Length:N0} bytes; expected {num:N0}.");
			}
			int matched = 0;
			int completed = 0;
			ConcurrentBag<ProsperoPackageVerificationIssue> failures = new ConcurrentBag<ProsperoPackageVerificationIssue>();
			ParallelOptions parallelOptions = new ParallelOptions
			{
				CancellationToken = cancellationToken,
				MaxDegreeOfParallelism = workers
			};
			PercentageProgress phaseProgress = new PercentageProgress(progress);
			progress?.Invoke(0);
			Parallel.For(0, blockCount, parallelOptions, () => OpenOuterPfsSession(packagePath, passcode, cancellationToken), (int index, ParallelLoopState _, OuterPfsSession session) =>
			{
				try
				{
					cancellationToken.ThrowIfCancellationRequested();
					session.Outer.Position = unchecked((long)index) * 65536L;
					session.Outer.ReadExactly(session.Buffer, 0, 65536);
					byte[] array = ProsperoImageDigests.Sha3_256(session.Buffer);
					Array.Reverse(array);
					ReadOnlySpan<byte> other = expected.AsSpan(unchecked(index * 32), 32);
					bool flag = array.AsSpan().SequenceEqual(other);
					if (!flag)
					{
						byte[] array2 = HMACSHA256.HashData(session.LegacySignKey, session.Buffer);
						Array.Reverse(array2);
						flag = array2.AsSpan().SequenceEqual(other);
					}
					if (!flag)
					{
						byte[] array3 = HMACSHA256.HashData(session.NativeSignKey, session.Buffer);
						Array.Reverse(array3);
						flag = array3.AsSpan().SequenceEqual(other);
					}
					if (flag)
					{
						Interlocked.Increment(ref matched);
					}
					else
					{
						failures.Add(new ProsperoPackageVerificationIssue("Outer image checksum", $"Block {index:N0} does not match imagedigs.dat."));
					}
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch (Exception ex2)
				{
					failures.Add(new ProsperoPackageVerificationIssue("Outer image block", $"Block {index:N0}: {ex2.Message}"));
				}
				int num2 = Interlocked.Increment(ref completed);
				phaseProgress.Report(num2, blockCount);
				return session;
			}, (OuterPfsSession session) =>
			{
				session.Dispose();
			});
			issues.AddRange(failures.OrderBy((ProsperoPackageVerificationIssue issue) => issue.Message, StringComparer.Ordinal));
			progress?.Invoke(100);
			return matched;
		}
	}

	private static int DecodeAllNapsChunks(string packagePath, string passcode, int workers, CancellationToken cancellationToken, Action<int>? progress, List<ProsperoPackageVerificationIssue> issues)
	{
		using InnerPfsSession innerPfsSession = OpenInnerPfsSession(packagePath, passcode, cancellationToken);
		int chunkCount = innerPfsSession.Plan.Spans.Count;
		int decoded = 0;
		int completed = 0;
		ConcurrentBag<ProsperoPackageVerificationIssue> failures = new ConcurrentBag<ProsperoPackageVerificationIssue>();
		ParallelOptions parallelOptions = new ParallelOptions
		{
			CancellationToken = cancellationToken,
			MaxDegreeOfParallelism = workers
		};
		PercentageProgress phaseProgress = new PercentageProgress(progress);
		progress?.Invoke(0);
		Parallel.For(0, chunkCount, parallelOptions, () => OpenInnerPfsSession(packagePath, passcode, cancellationToken), (int index, ParallelLoopState _, InnerPfsSession session) =>
		{
			try
			{
				cancellationToken.ThrowIfCancellationRequested();
				ProsperoNapsSpan prosperoNapsSpan = session.Plan.Spans[index];
				byte[] array = session.Buffer;
				if (array.Length < prosperoNapsSpan.UncompressedLength)
				{
					array = (session.Buffer = new byte[prosperoNapsSpan.UncompressedLength]);
				}
				session.InnerStream.Position = prosperoNapsSpan.UncompressedOffset;
				session.InnerStream.ReadExactly(array, 0, prosperoNapsSpan.UncompressedLength);
				Interlocked.Increment(ref decoded);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex2)
			{
				failures.Add(new ProsperoPackageVerificationIssue("NAPS chunk", $"Chunk {index:N0}: {ex2.Message}"));
			}
			int num = Interlocked.Increment(ref completed);
			phaseProgress.Report(num, chunkCount);
			return session;
		}, (InnerPfsSession session) =>
		{
			session.Dispose();
		});
		issues.AddRange(failures.OrderBy((ProsperoPackageVerificationIssue issue) => issue.Message, StringComparer.Ordinal));
		progress?.Invoke(100);
		return decoded;
	}

	private static int DecodeAllInnerFiles(string packagePath, string passcode, int workers, CancellationToken cancellationToken, Action<int>? progress, List<ProsperoPackageVerificationIssue> issues)
	{
		using InnerPfsSession innerPfsSession = OpenInnerPfsSession(packagePath, passcode, cancellationToken);
		string[] names = innerPfsSession.Files.Keys.OrderBy((string name) => name, StringComparer.Ordinal).ToArray();
		int decoded = 0;
		int completed = 0;
		ConcurrentBag<ProsperoPackageVerificationIssue> failures = new ConcurrentBag<ProsperoPackageVerificationIssue>();
		ParallelOptions parallelOptions = new ParallelOptions
		{
			CancellationToken = cancellationToken,
			MaxDegreeOfParallelism = workers
		};
		PercentageProgress phaseProgress = new PercentageProgress(progress);
		progress?.Invoke(0);
		Parallel.ForEach(names, parallelOptions, () => OpenInnerPfsSession(packagePath, passcode, cancellationToken), (string name, ParallelLoopState _, InnerPfsSession session) =>
		{
			try
			{
				cancellationToken.ThrowIfCancellationRequested();
				session.Files[name].CopyTo(Stream.Null, decompress: true, cancellationToken, null);
				Interlocked.Increment(ref decoded);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex2)
			{
				failures.Add(new ProsperoPackageVerificationIssue("Inner file", name + ": " + ex2.Message));
			}
			int num = Interlocked.Increment(ref completed);
			phaseProgress.Report(num, names.Length);
			return session;
		}, (InnerPfsSession session) =>
		{
			session.Dispose();
		});
		issues.AddRange(failures.OrderBy((ProsperoPackageVerificationIssue issue) => issue.Message, StringComparer.Ordinal));
		progress?.Invoke(100);
		return decoded;
	}

	private static InnerPfsSession OpenInnerPfsSession(string packagePath, string passcode, CancellationToken cancellationToken)
	{
		FileStream fileStream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.RandomAccess);
		Stream stream = null;
		LibUltraPkg.Util.StreamReader streamReader = null;
		try
		{
			ProsperoPkg package = ProsperoPkgReader.Read(fileStream);
			ProsperoPackageMap map = Inspect(fileStream);
			if (map.OuterPfsSize <= 0)
			{
				throw new InvalidDataException("Package has no nested game image.");
			}
			stream = OpenLogicalInnerPfs(fileStream, package, map, passcode, cancellationToken, out ProsperoNapsPlan plan);
			long num = LocateSuperblock(stream, plan);
			if (num < 0)
			{
				throw new InvalidDataException("The NAPS logical stream does not contain an inner PPR-PFS superblock.");
			}
			streamReader = new LibUltraPkg.Util.StreamReader(stream, 0L);
			PfsReader reader = new PfsReader(streamReader, 0uL, null, null, null, num, encryptedDataAlreadyDecrypted: true);
			return new InnerPfsSession(fileStream, stream, streamReader, reader, plan);
		}
		catch
		{
			streamReader?.Dispose();
			stream?.Dispose();
			fileStream.Dispose();
			throw;
		}
	}

	private static OuterPfsSession OpenOuterPfsSession(string packagePath, string passcode, CancellationToken cancellationToken)
	{
		FileStream fileStream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.RandomAccess);
		checked
		{
			try
			{
				ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(fileStream);
				ProsperoPackageMap map = Inspect(fileStream);
				Stream stream = OpenDecryptedOuterPfs(fileStream, prosperoPkg, map, passcode, cancellationToken);
				byte[] array = new byte[65536];
				stream.Position = unchecked((long)map.OuterSuperblockIndex) * 65536L;
				stream.ReadExactly(array);
				byte[] seed = array.AsSpan(880, 16).ToArray();
				byte[] ekpfs = ProsperoPfsKeys.DeriveEkpfs(prosperoPkg.Header?.ContentId ?? throw new InvalidDataException("CNT content ID is unavailable."), passcode);
				return new OuterPfsSession(fileStream, stream, Crypto.PfsGenSignKey(ekpfs, seed), Crypto.PfsGenSignKey(ekpfs, seed, newCrypt: true));
			}
			catch
			{
				fileStream.Dispose();
				throw;
			}
		}
	}

	private static Stream OpenLogicalInnerPfs(Stream input, ProsperoPkg package, ProsperoPackageMap map, string passcode, CancellationToken cancellationToken)
	{
		ProsperoNapsPlan plan;
		return OpenLogicalInnerPfs(input, package, map, passcode, cancellationToken, out plan);
	}

	private static Stream OpenLogicalInnerPfs(Stream input, ProsperoPkg package, ProsperoPackageMap map, string passcode, CancellationToken cancellationToken, out ProsperoNapsPlan plan)
	{
		plan = null;
		Stream stream = OpenDecryptedOuterPfs(input, package, map, passcode, cancellationToken, verify: true);
		IMemoryReader memoryReader = null;
		Stream stream2 = null;
		try
		{
			PfsReader pfs = new PfsReader(new LibUltraPkg.Util.StreamReader(stream, 0L), 0uL, null, null, null, (long)map.OuterSuperblockIndex * 65536L, encryptedDataAlreadyDecrypted: true);
			PfsReader.File file = FindFile(pfs, "pfs_image.dat");
			NapsLayoutDocument layout = ProsperoNapsLayout.Parse(FindFile(pfs, "naps_pkg_layout.dat").ReadAllBytes());
			plan = ProsperoNapsImage.BuildPlan(layout);
			if (stream is DecryptedOuterPfsReadStream decryptedOuterPfsReadStream)
			{
				decryptedOuterPfsReadStream.ConfigureNapsDataSectors(file, plan);
			}
			memoryReader = file.GetView();
			stream2 = new StreamWrapper(memoryReader, file.size);
			return new OwnedReadStream(ProsperoNapsImage.OpenRead(stream2, layout, cancellationToken), stream2, memoryReader, stream);
		}
		catch
		{
			stream2?.Dispose();
			memoryReader?.Dispose();
			stream.Dispose();
			throw;
		}
	}

	private static Stream OpenDecryptedOuterPfs(Stream input, ProsperoPkg package, ProsperoPackageMap map, string passcode, CancellationToken cancellationToken, bool verify = false)
	{
		if (!input.CanRead || !input.CanSeek)
		{
			throw new ArgumentException("Package stream must be readable and seekable.", "input");
		}
		ProsperoFihHeader fih = package.Fih ?? throw new InvalidDataException("A finalized FIH package is required.");
		ProsperoPkgHeader prosperoPkgHeader = package.Header ?? throw new InvalidDataException("Embedded CNT header is unavailable.");
		if (map.OuterPfsSize <= 0 || map.OuterPfsSize % 65536 != 0L)
		{
			throw new InvalidDataException("Outer PFS is empty or not block aligned.");
		}
		long num = map.OuterPfsSize / 65536;
		if (num > int.MaxValue)
		{
			throw new InvalidDataException("Outer PFS block count exceeds Int32.");
		}
		int blocks = (int)num;
		int outerSuperblockIndex = map.OuterSuperblockIndex;
		byte[] array;
		checked
		{
			array = ReadRange(input, map.OuterPfsOffset + unchecked((long)outerSuperblockIndex) * 65536L, 65536);
			ValidateSuperblockShape(array, blocks);
			byte[] array2 = array.AsSpan(896, 32).ToArray();
			if (!MemoryExtensions.SequenceEqual(other: ProsperoOuterPfsSignature.ComputeSuperblockIcv(array), span: array2.AsSpan()))
			{
				throw new InvalidDataException("Outer PFS superblock ICV mismatch.");
			}
		}
		PfsMode pfsMode = (PfsMode)BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(28, 2));
		PfsMode pfsMode2 = PfsMode.Signed | PfsMode.Encrypted | PfsMode.UnknownFlagAlwaysSet;
		byte[] array3 = array.AsSpan(880, 16).ToArray();
		ProsperoOuterBlockVerifier verifier = null;
		if (verify)
		{
			ProsperoPkgEntry digestEntry = package.Entries.FirstOrDefault((ProsperoPkgEntry candidate) => candidate.RawId == 1034);
			byte[] imageDigests = (digestEntry == null) ? null : ReadCntEntryData(input, prosperoPkgHeader, checked((long)fih.EmbeddedCntOffset), digestEntry, passcode, package.Entries.Any((ProsperoPkgEntry candidate) => candidate.RawId == 16 && candidate.DataSize >= 2944));
			verifier = ProsperoOuterBlockVerifier.Create(imageDigests, package, map, passcode, array);
		}
		if (pfsMode == pfsMode2 && array3.AsSpan().SequenceEqual(ProsperoOuterPfsBuilder.PlaintextNoAuthSeedMarker))
		{
			return new DecryptedOuterPfsReadStream(input, map.OuterPfsOffset, map.OuterPfsSize, null, null, null, cancellationToken, verifier);
		}
		if (pfsMode != pfsMode2)
		{
			throw new InvalidDataException($"Unsupported outer PFS mode 0x{(ushort)pfsMode:X4}; expected 0x000D.");
		}
		var (tweakKey, dataKey) = ProsperoPfsKeys.DeriveImageEncryptionKeys(ProsperoPfsKeys.DeriveEkpfs(prosperoPkgHeader.ContentId, passcode), array3);
		return new DecryptedOuterPfsReadStream(input, map.OuterPfsOffset, map.OuterPfsSize, InferBlockKinds(fih, blocks, outerSuperblockIndex), tweakKey, dataKey, cancellationToken, verifier);
	}

	private static void DecryptOuterPfs(Stream input, Stream output, ProsperoPkg package, ProsperoPackageMap map, string passcode, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null)
	{
		if (!input.CanRead || !input.CanSeek)
		{
			throw new ArgumentException("Package stream must be readable and seekable.", "input");
		}
		if (!output.CanWrite)
		{
			throw new ArgumentException("Decrypted output stream must be writable.", "output");
		}
		ProsperoFihHeader fih = package.Fih ?? throw new InvalidDataException("A finalized FIH package is required.");
		ProsperoPkgHeader prosperoPkgHeader = package.Header ?? throw new InvalidDataException("Embedded CNT header is unavailable.");
		if (map.OuterPfsSize <= 0 || map.OuterPfsSize % 65536 != 0L)
		{
			throw new InvalidDataException("Outer PFS is empty or not block aligned.");
		}
		long num = map.OuterPfsSize / 65536;
		if (num > int.MaxValue)
		{
			throw new InvalidDataException("Outer PFS block count exceeds Int32.");
		}
		int blocks = (int)num;
		int outerSuperblockIndex = map.OuterSuperblockIndex;
		byte[] array;
		checked
		{
			array = ReadRange(input, map.OuterPfsOffset + unchecked((long)outerSuperblockIndex) * 65536L, 65536);
			ValidateSuperblockShape(array, blocks);
			byte[] array2 = array.AsSpan(896, 32).ToArray();
			if (!MemoryExtensions.SequenceEqual(other: ProsperoOuterPfsSignature.ComputeSuperblockIcv(array), span: array2.AsSpan()))
			{
				throw new InvalidDataException("Outer PFS superblock ICV mismatch.");
			}
		}
		PfsMode pfsMode = (PfsMode)BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(28, 2));
		PfsMode pfsMode2 = PfsMode.Signed | PfsMode.Encrypted | PfsMode.UnknownFlagAlwaysSet;
		byte[] array3 = array.AsSpan(880, 16).ToArray();
		if (pfsMode == pfsMode2 && array3.AsSpan().SequenceEqual(ProsperoOuterPfsBuilder.PlaintextNoAuthSeedMarker))
		{
			CopyRange(input, output, map.OuterPfsOffset, map.OuterPfsSize, cancellationToken, progress);
			output.Flush();
			return;
		}
		if (pfsMode != pfsMode2)
		{
			throw new InvalidDataException($"Unsupported outer PFS mode 0x{(ushort)pfsMode:X4}; expected 0x000D.");
		}
		(byte[] TweakKey, byte[] DataKey) tuple = ProsperoPfsKeys.DeriveImageEncryptionKeys(ProsperoPfsKeys.DeriveEkpfs(prosperoPkgHeader.ContentId, passcode), array3);
		byte[] item = tuple.TweakKey;
		byte[] item2 = tuple.DataKey;
		ProsperoOuterBlockKind[] blockKinds = InferBlockKinds(fih, blocks, outerSuperblockIndex);
		using DecryptedOuterPfsReadStream decryptedOuterPfsReadStream = new DecryptedOuterPfsReadStream(input, map.OuterPfsOffset, map.OuterPfsSize, blockKinds, item, item2, cancellationToken);
		ConfigureNapsDataSectors(decryptedOuterPfsReadStream, map);
		CopyRange(decryptedOuterPfsReadStream, output, 0L, map.OuterPfsSize, cancellationToken, progress);
		output.Flush();
	}

	private static void DecodeInnerPfs(Stream outerImage, int outerSuperblockIndex, Stream destination, CancellationToken cancellationToken = default(CancellationToken), Action<int>? progress = null)
	{
		if (!outerImage.CanRead || !outerImage.CanSeek)
		{
			throw new ArgumentException("Decrypted outer-PFS stream must be readable and seekable.", "outerImage");
		}
		using LibUltraPkg.Util.StreamReader r = new LibUltraPkg.Util.StreamReader(outerImage, 0L);
		PfsReader pfs = new PfsReader(r, 0uL, null, null, null, (long)outerSuperblockIndex * 65536L, encryptedDataAlreadyDecrypted: true);
		PfsReader.File file = FindFile(pfs, "pfs_image.dat");
		NapsLayoutDocument layout = ProsperoNapsLayout.Parse(FindFile(pfs, "naps_pkg_layout.dat").ReadAllBytes());
		using IMemoryReader r2 = file.GetView();
		using StreamWrapper pfsImage = new StreamWrapper(r2, file.size);
		ProsperoNapsImage.Decompress(pfsImage, layout, destination, cancellationToken, progress);
	}

	private static long LocateSuperblock(Stream input, ProsperoNapsPlan? plan = null, int blockSize = 65536)
	{
		if (!input.CanRead || !input.CanSeek)
		{
			throw new ArgumentException("PFS stream must be readable and seekable.", "input");
		}
		if (blockSize <= 16)
		{
			throw new ArgumentOutOfRangeException("blockSize");
		}
		long position = input.Position;
		try
		{
			byte[] identity = new byte[12];
			HashSet<long> hashSet = new HashSet<long>();
			if (plan != null)
			{
				foreach (long item in new long[1] { 4194304L }.Concat(from file in plan.Files.Reverse()
					select file.UncompressedOffset))
				{
					if (item % blockSize == 0L && item >= 0 && item <= input.Length - blockSize && hashSet.Add(item) && IsSuperblock(item))
					{
						return item;
					}
				}
			}
			for (long num = 0L; num <= input.Length - blockSize; num += blockSize)
			{
				if (hashSet.Add(num) && IsSuperblock(num))
				{
					return num;
				}
			}
			return -1L;
			bool IsSuperblock(long offset)
			{
				input.Position = offset;
				input.ReadExactly(identity);
				if (BinaryPrimitives.ReadUInt64LittleEndian(identity) == 2 && identity[8] == 11 && identity[9] == 42 && identity[10] == 51)
				{
					return identity[11] == 1;
				}
				return false;
			}
		}
		finally
		{
			input.Position = position;
		}
	}

	private static ProsperoOuterBlockKind[] InferBlockKinds(ProsperoFihHeader fih, int blocks, int superblock)
	{
		ProsperoOuterBlockKind[] array = Enumerable.Repeat(ProsperoOuterBlockKind.Signed, blocks).ToArray();
		int num = checked((int)fih.InnerImageBlockCount);
		if (num > superblock)
		{
			throw new InvalidDataException("FIH inner-image block count crosses the superblock.");
		}
		for (int i = 0; i < num; i++)
		{
			array[i] = ProsperoOuterBlockKind.Data;
		}
		array[superblock] = ProsperoOuterBlockKind.Plaintext;
		return array;
	}

	private static void ConfigureNapsDataSectors(DecryptedOuterPfsReadStream outer, ProsperoPackageMap map)
	{
		using LibUltraPkg.Util.StreamReader r = new LibUltraPkg.Util.StreamReader(outer, 0L);
		PfsReader pfsReader = new PfsReader(r, 0uL, null, null, null, (long)map.OuterSuperblockIndex * 65536L, encryptedDataAlreadyDecrypted: true);
		PfsReader.File file = pfsReader.GetAllFiles().FirstOrDefault((PfsReader.File file3) => string.Equals(Path.GetFileName(file3.FullName), "pfs_image.dat", StringComparison.Ordinal));
		PfsReader.File file2 = pfsReader.GetAllFiles().FirstOrDefault((PfsReader.File file3) => string.Equals(Path.GetFileName(file3.FullName), "naps_pkg_layout.dat", StringComparison.Ordinal));
		if (file != null || file2 != null)
		{
			if (file == null || file2 == null)
			{
				throw new InvalidDataException("Outer PFS has an incomplete NAPS pfs_image.dat/layout pair.");
			}
			NapsLayoutDocument layout = ProsperoNapsLayout.Parse(file2.ReadAllBytes());
			outer.ConfigureNapsDataSectors(file, ProsperoNapsImage.BuildPlan(layout));
		}
	}

	private static int ResolveSuperblockIndex(ProsperoFihHeader fih, int blocks)
	{
		long num = checked((long)fih.NapsLayoutSize + 65536 - 1) / 65536;
		long num2 = checked(fih.InnerImageBlockCount + num);
		if (num2 < 0 || num2 >= blocks)
		{
			throw new InvalidDataException("FIH-derived outer superblock index is out of range.");
		}
		return (int)num2;
	}

	private static PfsReader.File FindFile(PfsReader pfs, string name)
	{
		return pfs.GetAllFiles().FirstOrDefault((PfsReader.File file) => string.Equals(Path.GetFileName(file.FullName), name, StringComparison.Ordinal)) ?? throw new InvalidDataException("Outer PFS does not contain " + name + ".");
	}

	private static void ValidateSuperblockShape(ReadOnlySpan<byte> sb, int blocks)
	{
		ulong num = BinaryPrimitives.ReadUInt64LittleEndian(sb);
		ulong num2 = BinaryPrimitives.ReadUInt64LittleEndian(sb[8..]);
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(sb[32..]);
		ulong num4 = BinaryPrimitives.ReadUInt64LittleEndian(sb[56..]);
		bool flag = ((num - 1 <= 1) ? true : false);
		if (!flag || num2 <= 20130314 || num3 != 65536 || num4 != (ulong)blocks)
		{
			throw new InvalidDataException("FIH-derived block is not a valid outer PPR-PFS superblock.");
		}
	}

	private static string NormalizeRelativePath(string value)
	{
		string text = value.Replace('\\', '/').TrimStart('/');
		if (OperatingSystem.IsWindows() && text.Contains(':'))
		{
			throw new InvalidDataException("Package paths cannot name alternate data streams.");
		}
		if (text.Length == 0 || text.Split('/').Any((string p) => ((p != null && p.Length == 0) || p == "." || p == "..") ? true : false))
		{
			throw new InvalidDataException("Unsafe package path: " + value);
		}
		return text;
	}

	private static string SafeTarget(string root, string relative)
	{
		string fullPath = Path.GetFullPath(root);
		string fullPath2 = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
		if (!ProsperoPath.IsSameOrDescendant(fullPath2, fullPath) || Path.GetRelativePath(fullPath, fullPath2) == ".")
		{
			throw new InvalidDataException("Package path escapes output directory: " + relative);
		}
		RejectReparsePoints(fullPath2);
		return fullPath2;
	}

	private static void RejectReparsePoints(string path)
	{
		for (string text = Path.GetFullPath(path); text != null; text = Path.GetDirectoryName(text))
		{
			try
			{
				if ((File.GetAttributes(text) & FileAttributes.ReparsePoint) != 0)
				{
					throw new InvalidDataException("Extraction path contains a symbolic link or junction: " + text);
				}
			}
			catch (FileNotFoundException)
			{
			}
			catch (DirectoryNotFoundException)
			{
			}
		}
	}

	private static byte[] ReadRange(Stream input, long offset, int size)
	{
		RequireRange(input.Length, offset, size, "stream range");
		byte[] array = new byte[size];
		input.Position = offset;
		input.ReadExactly(array);
		return array;
	}

	private static void CopyRange(Stream input, Stream output, long offset, long size)
	{
		CopyRange(input, output, offset, size, CancellationToken.None, null);
	}

	private static void CopyRange(Stream input, Stream output, long offset, long size, CancellationToken cancellationToken, Action<int>? progress)
	{
		RequireRange(input.Length, offset, size, "stream range");
		input.Position = offset;
		long num = size;
		long num2 = 0L;
		progress?.Invoke(0);
		byte[] array = new byte[1048576];
		while (size != 0L)
		{
			cancellationToken.ThrowIfCancellationRequested();
			int count = (int)Math.Min(array.Length, size);
			int num3 = input.Read(array, 0, count);
			if (num3 == 0)
			{
				throw new EndOfStreamException();
			}
			output.Write(array, 0, num3);
			size -= num3;
			num2 += num3;
			checked
			{
				progress?.Invoke((num == 0L) ? 100 : ((int)unchecked(checked(num2 * 100) / num)));
			}
		}
		progress?.Invoke(100);
	}

	private static void RequireRange(long length, long offset, long size, string name)
	{
		if (offset < 0 || size < 0 || offset > length || size > length - offset)
		{
			throw new InvalidDataException(name + " lies outside the package.");
		}
	}

	private static void EnsureDistinctPaths(string inputPath, string outputPath)
	{
		string fullPath = Path.GetFullPath(inputPath);
		string fullPath2 = Path.GetFullPath(outputPath);
		StringComparison comparisonType = (OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
		if (string.Equals(fullPath, fullPath2, comparisonType))
		{
			throw new ArgumentException("Input package and output image paths must be different.", "outputPath");
		}
	}

	private static void TryDelete(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch
		{
		}
	}

	private static long AlignUp(long value, int alignment)
	{
		checked
		{
			return unchecked(checked(value + alignment - 1) / alignment) * alignment;
		}
	}
}
