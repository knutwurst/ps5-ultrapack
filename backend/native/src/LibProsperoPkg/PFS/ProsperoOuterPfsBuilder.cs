// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
// Changed for PS5 UltraPack by Knutwurst (2026): the "ultrapack:" comments, see CHANGES.md.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibProsperoPkg.PFS.Compression;
using LibProsperoPkg.PKG;
using LibProsperoPkg.Util;

namespace LibProsperoPkg.PFS;

public static class ProsperoOuterPfsBuilder
{
	private sealed class IndirectNodePlan
	{
		public required int BlockIndex { get; init; }

		public required int Depth { get; init; }

		public required int FirstDataOffset { get; init; }

		public required int DataBlockCount { get; init; }

		public List<IndirectNodePlan> Children { get; } = new List<IndirectNodePlan>();
	}

	private sealed class IndirectTreePlan
	{
		public required int InodeLevel { get; init; }

		public required IndirectNodePlan Root { get; init; }
	}

	private delegate void CopyDigest(int blockIndex, Span<byte> destination);

	private sealed class OuterBlockWorker : IDisposable
	{
		private readonly ProsperoSha3.Incremental hasher = new ProsperoSha3.Incremental();

		private readonly XtsBlockTransform? encryptor;

		public OuterBlockWorker(byte[]? dataKey, byte[]? tweakKey)
		{
			if (dataKey != null && tweakKey != null)
			{
				encryptor = new XtsBlockTransform(dataKey, tweakKey);
			}
		}

		public void Process(byte[] block, int blockIndex, ProsperoOuterBlockKind kind, ulong sector, byte[] imageDigests)
		{
			ReadOnlySpan<byte> data = block.AsSpan(0, 65536);
			hasher.AppendData(data);
			hasher.GetHashAndReset(imageDigests.AsSpan(blockIndex * 32, 32));
			if (encryptor != null && kind != ProsperoOuterBlockKind.Plaintext)
			{
				encryptor.CryptSector(block, 65536, sector, encrypt: true);
			}
		}

		public void Dispose()
		{
			hasher.Dispose();
			encryptor?.Dispose();
		}
	}

	public const int BlockSize = 65536;

	private const string FlatPathTableName = "inode_flat_path_table";

	private const string UrootName = "uroot";

	private const int MetadataInodeCount = 3;

	private const ushort ModeDir = 16749;

	private const ushort ModeFile = 33133;

	private const uint FlagsInternalMeta = 131084u;

	private const uint FlagsDir = 12u;

	private const uint FlagsFile = 13u;

	private const ulong FltRoundConstant = 9223372039002292353uL;

	private const ulong FltSeed0 = 10577419142525243217uL;

	private const ulong FltSeed1 = 701355796979237965uL;

	private const uint FltVersion = 1u;

	private const uint FltHeaderSize = 16u;

	private const uint FltDataOffset = 64u;

	private static readonly byte[] FltMagic = new byte[4] { 127, 70, 76, 84 };

	private const int DirectBlockSlots = 12;

	private const int SignedPointerSize = 36;

	private const int IndirectLevelCount = 5;

	private const int IndirectEntriesPerBlock = 1820;

	public static ReadOnlySpan<byte> PlaintextNoAuthSeedMarker => "PPRPLAIN-NOAUTH!"u8;

	public static ProsperoOuterAddressingGeometry GetAddressingGeometry(long dataBlockCount)
	{
		if (dataBlockCount < 0)
		{
			throw new ArgumentOutOfRangeException("dataBlockCount");
		}
		long num = Math.Min(dataBlockCount, 12L);
		long num2 = dataBlockCount - num;
		long[] array = new long[5];
		long[] array2 = new long[5];
		int highestIndirectLevel = -1;
		for (int i = 0; i < 5; i++)
		{
			if (num2 <= 0)
			{
				break;
			}
			int num3 = i + 1;
			long val = SaturatingPow(1820L, num3);
			long num4 = (array[i] = Math.Min(num2, val));
			array2[i] = CountIndirectTreeBlocks(num4, num3);
			num2 -= num4;
			highestIndirectLevel = i;
		}
		if (num2 > 0)
		{
			throw new NotSupportedException($"A signed outer-PFS inode cannot address {dataBlockCount} data blocks with {5} indirect levels.");
		}
		if (dataBlockCount <= int.MaxValue)
		{
			IndirectTreePlan[][] array3 = PlanIndirectTrees(new int[1] { checked((int)dataBlockCount) }, 0, out var _);
			Array.Clear(array);
			Array.Clear(array2);
			highestIndirectLevel = -1;
			IndirectTreePlan[] array4 = array3[0];
			foreach (IndirectTreePlan indirectTreePlan in array4)
			{
				array[indirectTreePlan.InodeLevel] = indirectTreePlan.Root.DataBlockCount;
				array2[indirectTreePlan.InodeLevel] = CountIndirectNodes(indirectTreePlan.Root);
				highestIndirectLevel = indirectTreePlan.InodeLevel;
			}
		}
		return new ProsperoOuterAddressingGeometry
		{
			DataBlocks = dataBlockCount,
			DirectDataBlocks = num,
			DataBlocksByIndirectLevel = array,
			MetadataBlocksByIndirectLevel = array2,
			HighestIndirectLevel = highestIndirectLevel
		};
	}

	internal static ProsperoOuterAddressingSerializationProbe BuildAddressingSerializationProbe(long dataBlockCount, int inodeLevel)
	{
		if (dataBlockCount < 0 || dataBlockCount > int.MaxValue)
		{
			throw new ArgumentOutOfRangeException("dataBlockCount");
		}
		if ((uint)inodeLevel >= 5u)
		{
			throw new ArgumentOutOfRangeException("inodeLevel");
		}
		checked
		{
			int num = (int)dataBlockCount;
			int firstMetadataBlock = num + 4;
			IndirectTreePlan[][] array = PlanIndirectTrees(new int[1] { num }, firstMetadataBlock, out var _);
			IndirectTreePlan indirectTreePlan = null;
			IndirectTreePlan[] array2 = array[0];
			foreach (IndirectTreePlan indirectTreePlan2 in array2)
			{
				if (indirectTreePlan2.InodeLevel == inodeLevel)
				{
					indirectTreePlan = indirectTreePlan2;
					break;
				}
			}
			if (indirectTreePlan == null)
			{
				throw new ArgumentException($"A {dataBlockCount}-block inode does not use ib[{inodeLevel}].", "inodeLevel");
			}
			Dictionary<int, byte[]> serialized = new Dictionary<int, byte[]>();
			byte[] rootHash = WriteIndirectTree(indirectTreePlan.Root, 0, (int dataBlock, Span<byte> destination) =>
			{
				destination.Clear();
				BinaryPrimitives.WriteInt32LittleEndian(destination, dataBlock);
				BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(28, 4), ~dataBlock);
			}, (int blockIndex, byte[] block) =>
			{
				serialized.Add(blockIndex, (byte[])block.Clone());
			});
			return new ProsperoOuterAddressingSerializationProbe
			{
				InodeLevel = indirectTreePlan.InodeLevel,
				RootBlockIndex = indirectTreePlan.Root.BlockIndex,
				FirstDataOffset = indirectTreePlan.Root.FirstDataOffset,
				DataBlockCount = indirectTreePlan.Root.DataBlockCount,
				RootHash = rootHash,
				MetadataBlocks = serialized
			};
		}
	}

	private static long SaturatingPow(long value, int exponent)
	{
		long num = 1L;
		for (int i = 0; i < exponent; i++)
		{
			if (num > long.MaxValue / value)
			{
				return long.MaxValue;
			}
			num *= value;
		}
		return num;
	}

	private static long CountIndirectTreeBlocks(long dataBlocks, int depth)
	{
		long num = 0L;
		long num2 = 1L;
		for (int i = 0; i < depth; i++)
		{
			num2 = ((num2 <= 5067786833436690L) ? (num2 * 1820) : long.MaxValue);
			long num3 = dataBlocks / num2 + ((dataBlocks % num2 != 0) ? 1 : 0);
			num = checked(num + num3);
		}
		return num;
	}

	private static IndirectTreePlan[][] PlanIndirectTrees(int[] fileBlockCounts, int firstMetadataBlock, out int nextMetadataBlock)
	{
		IndirectTreePlan[][] array = new IndirectTreePlan[fileBlockCounts.Length][];
		int nextBlock = firstMetadataBlock;
		for (int i = 0; i < fileBlockCounts.Length; i++)
		{
			int num = Math.Max(0, fileBlockCounts[i] - 12);
			int num2 = 12;
			List<IndirectTreePlan> list = new List<IndirectTreePlan>(5);
			for (int j = 0; j < 5; j++)
			{
				if (num <= 0)
				{
					break;
				}
				int num3 = j + 1;
				long val = SaturatingPow(1820L, num3);
				int num4;
				checked
				{
					num4 = (int)Math.Min(num, val);
					IndirectNodePlan root = AllocateIndirectNode(num3, num2, num4, ref nextBlock);
					list.Add(new IndirectTreePlan
					{
						InodeLevel = j,
						Root = root
					});
					num2 += num4;
				}
				num -= num4;
			}
			if (num > 0)
			{
				throw new NotSupportedException($"Outer file {i} spans {fileBlockCounts[i]} blocks and exceeds the five-level signed inode address space.");
			}
			array[i] = list.ToArray();
		}
		nextMetadataBlock = nextBlock;
		return array;
	}

	private static IndirectNodePlan AllocateIndirectNode(int depth, int firstDataOffset, int dataBlockCount, ref int nextBlock)
	{
		IndirectNodePlan indirectNodePlan = new IndirectNodePlan
		{
			BlockIndex = nextBlock,
			Depth = depth,
			FirstDataOffset = firstDataOffset,
			DataBlockCount = dataBlockCount
		};
		checked
		{
			nextBlock++;
			if (depth == 1)
			{
				return indirectNodePlan;
			}
		}
		long val = SaturatingPow(1820L, depth - 1);
		int num = dataBlockCount;
		int num2 = firstDataOffset;
		while (num > 0)
		{
			int num3 = checked((int)Math.Min(num, val));
			indirectNodePlan.Children.Add(AllocateIndirectNode(depth - 1, num2, num3, ref nextBlock));
			num2 = checked(num2 + num3);
			num -= num3;
		}
		return indirectNodePlan;
	}

	private static void MarkIndirectBlocksSigned(ProsperoOuterBlockKind[] kinds, IndirectTreePlan[][] plans)
	{
		foreach (IndirectTreePlan[] array in plans)
		{
			foreach (IndirectTreePlan indirectTreePlan in array)
			{
				MarkIndirectNodeSigned(kinds, indirectTreePlan.Root);
			}
		}
	}

	private static void MarkIndirectNodeSigned(ProsperoOuterBlockKind[] kinds, IndirectNodePlan node)
	{
		kinds[node.BlockIndex] = ProsperoOuterBlockKind.Signed;
		foreach (IndirectNodePlan child in node.Children)
		{
			MarkIndirectNodeSigned(kinds, child);
		}
	}

	private static long CountIndirectNodes(IndirectNodePlan node)
	{
		long num = 1L;
		foreach (IndirectNodePlan child in node.Children)
		{
			num = checked(num + CountIndirectNodes(child));
		}
		return num;
	}

	private static byte[] WriteIndirectTree(IndirectNodePlan node, int fileFirstBlock, CopyDigest copyDataDigest, Action<int, byte[]> writeBlock)
	{
		byte[] array = new byte[65536];
		if (node.Depth == 1)
		{
			for (int i = 0; i < node.DataBlockCount; i++)
			{
				int num = checked(fileFirstBlock + node.FirstDataOffset + i);
				int num2 = i * 36;
				copyDataDigest(num, array.AsSpan(num2, 32));
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num2 + 32, 4), num);
			}
		}
		else
		{
			for (int j = 0; j < node.Children.Count; j++)
			{
				IndirectNodePlan indirectNodePlan = node.Children[j];
				byte[] array2 = WriteIndirectTree(indirectNodePlan, fileFirstBlock, copyDataDigest, writeBlock);
				int num3 = j * 36;
				array2.CopyTo(array, num3);
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num3 + 32, 4), indirectNodePlan.BlockIndex);
			}
		}
		byte[] result = ProsperoOuterPfsSignature.ComputeBlockHash(array);
		writeBlock(node.BlockIndex, array);
		return result;
	}

	public static ProsperoOuterPfsBuildResult BuildPlaintext(IReadOnlyList<ProsperoOuterFile> files, ProsperoOuterPfsBuildParameters parameters)
	{
		ArgumentNullException.ThrowIfNull(files, "files");
		ArgumentNullException.ThrowIfNull(parameters, "parameters");
		ValidateImageMode(parameters.ImageMode, "parameters");
		ValidateImageSeed(parameters, "parameters");
		if (files.Count == 0)
		{
			throw new ArgumentException("At least one outer file is required.", "files");
		}
		int num = 0;
		int[] array = new int[files.Count];
		int[] array2 = new int[files.Count];
		for (int i = 0; i < files.Count; i++)
		{
			ProsperoOuterFile prosperoOuterFile = files[i];
			ArgumentNullException.ThrowIfNull(prosperoOuterFile, "f");
			int num2 = Math.Max(1, (prosperoOuterFile.Data.Length + 65536 - 1) / 65536);
			array[i] = num;
			array2[i] = num2;
			num += num2;
		}
		int num3 = num;
		int num4 = num + 1;
		int num5 = num + 2;
		int num6 = num + 3;
		int firstMetadataBlock = num6 + 1;
		IndirectTreePlan[][] array3 = PlanIndirectTrees(array2, firstMetadataBlock, out var nextMetadataBlock);
		int num7 = nextMetadataBlock;
		int num8 = num7 + 1;
		byte[] array4 = new byte[(long)num8 * 65536L];
		for (int j = 0; j < files.Count; j++)
		{
			byte[] data = files[j].Data;
			Buffer.BlockCopy(data, 0, array4, array[j] * 65536, data.Length);
		}
		BuildSuperRootDirents(array4.AsSpan(num5 * 65536, 65536));
		BuildFlatPathTable(array4.AsSpan(num6 * 65536, 65536), files);
		BuildUrootDirents(array4.AsSpan(num7 * 65536, 65536), files);
		BuildInodeTable(array4, num4, parameters, files, array, array2, array3, num5, num6, num7);
		byte[] inodeTableHash = ProsperoOuterPfsSignature.ComputeBlockHash(array4.AsSpan(num4 * 65536, 65536));
		BuildSuperblock(array4.AsSpan(num3 * 65536, 65536), parameters, files.Count, num8, num4, inodeTableHash);
		ProsperoOuterBlockKind[] array5 = new ProsperoOuterBlockKind[num8];
		for (int k = 0; k < files.Count; k++)
		{
			ProsperoOuterBlockKind prosperoOuterBlockKind = (files[k].Signed ? ProsperoOuterBlockKind.Signed : ProsperoOuterBlockKind.Data);
			for (int l = 0; l < array2[k]; l++)
			{
				array5[array[k] + l] = prosperoOuterBlockKind;
			}
		}
		array5[num3] = ProsperoOuterBlockKind.Plaintext;
		array5[num4] = ProsperoOuterBlockKind.Signed;
		array5[num5] = ProsperoOuterBlockKind.Signed;
		array5[num6] = ProsperoOuterBlockKind.Signed;
		MarkIndirectBlocksSigned(array5, array3);
		array5[num7] = ProsperoOuterBlockKind.Signed;
		ulong[] blockSectors = BuildBlockSectors(num8, array5, files.Select((ProsperoOuterFile file) => file.Name).ToArray(), array, array2, files.Select((ProsperoOuterFile file) => file.Data.LongLength).ToArray(), (int index) => files[index].Data);
		return new ProsperoOuterPfsBuildResult
		{
			Plaintext = array4,
			BlockKinds = array5,
			BlockSectors = blockSectors,
			SuperblockIndex = num3,
			FileFirstBlock = array,
			FileBlockCount = array2,
			InodeTableIndex = num4,
			SuperRootDirentIndex = num5,
			FltIndex = num6,
			UrootDirentIndex = num7
		};
	}

	public static void Encrypt(ProsperoOuterPfsBuildResult build, ReadOnlySpan<byte> tweakKey, ReadOnlySpan<byte> dataKey)
	{
		ArgumentNullException.ThrowIfNull(build, "build");
		ProsperoOuterPfsImage.Transform(build.Plaintext, tweakKey, dataKey, 65536, build.BlockKinds, build.BlockSectors, encrypt: true);
	}

	public static byte[] BuildEncrypted(IReadOnlyList<ProsperoOuterFile> files, ProsperoOuterPfsBuildParameters parameters, string contentId, string passcode)
	{
		ArgumentNullException.ThrowIfNull(parameters, "parameters");
		if (parameters.ImageMode != ProsperoPublisherImageMode.Native)
		{
			throw new ArgumentException("BuildEncrypted requires the native publisher image mode.", "parameters");
		}
		byte[] seed = parameters.Seed;
		if (seed == null || seed.Length != 16)
		{
			throw new ArgumentException("A 16-byte build seed is required to encrypt the image.", "parameters");
		}
		ProsperoOuterPfsBuildResult prosperoOuterPfsBuildResult = BuildPlaintext(files, parameters);
		(byte[] TweakKey, byte[] DataKey) tuple = ProsperoPfsKeys.DeriveImageEncryptionKeys(ProsperoPfsKeys.DeriveEkpfs(contentId, passcode), parameters.Seed);
		var (array, _) = tuple;
		Encrypt(dataKey: tuple.DataKey, build: prosperoOuterPfsBuildResult, tweakKey: array);
		return prosperoOuterPfsBuildResult.Plaintext;
	}

	public static ProsperoOuterPackageImage BuildForPackage(IReadOnlyList<ProsperoOuterFile> files, ProsperoOuterPfsBuildParameters parameters, byte[] ekpfs)
	{
		ArgumentNullException.ThrowIfNull(parameters, "parameters");
		if (parameters.ImageMode != ProsperoPublisherImageMode.Native)
		{
			throw new ArgumentException("BuildForPackage requires the native publisher image mode; use BuildForPackageToFile with encryptOutput=false for plaintext/no-auth images.", "parameters");
		}
		ArgumentNullException.ThrowIfNull(ekpfs, "ekpfs");
		byte[] array = parameters.Seed ?? new byte[16];
		if (array.Length != 16)
		{
			throw new ArgumentException("A 16-byte build seed is required.", "parameters");
		}
		ProsperoOuterPfsBuildResult prosperoOuterPfsBuildResult = BuildPlaintext(files, parameters);
		int blockCount = prosperoOuterPfsBuildResult.BlockCount;
		byte[] array2 = new byte[blockCount * 32];
		using ProsperoSha3.Incremental incremental = new ProsperoSha3.Incremental();
		for (int i = 0; i < blockCount; i++)
		{
			incremental.AppendData(prosperoOuterPfsBuildResult.Plaintext.AsSpan(i * 65536, 65536));
			incremental.GetHashAndReset(array2.AsSpan(i * 32, 32));
		}
		byte[] superblockIcv = ProsperoOuterPfsSignature.ComputeSuperblockIcv(prosperoOuterPfsBuildResult.Plaintext.AsSpan(prosperoOuterPfsBuildResult.SuperblockIndex * 65536, 65536));
		ProsperoPfsImageTreeInfo tree = BuildTreeInfo(prosperoOuterPfsBuildResult, files, array, superblockIcv);
		var (array3, array4) = ProsperoPfsKeys.DeriveImageEncryptionKeys(ekpfs, array);
		Encrypt(prosperoOuterPfsBuildResult, array3, array4);
		return new ProsperoOuterPackageImage
		{
			Ciphertext = prosperoOuterPfsBuildResult.Plaintext,
			PfsSize = prosperoOuterPfsBuildResult.Plaintext.LongLength,
			ImageDigests = array2,
			SuperblockIcv = superblockIcv,
			SuperblockIndex = prosperoOuterPfsBuildResult.SuperblockIndex,
			Tree = tree
		};
	}

	public static ProsperoOuterPackageFileResult BuildForPackageToFile(IReadOnlyList<ProsperoOuterFileSource> files, ProsperoOuterPfsBuildParameters parameters, byte[]? ekpfs, string outputPath, bool encryptOutput = true, CancellationToken cancellationToken = default(CancellationToken), Action<string>? progressLogger = null, int maxDegreeOfParallelism = 1, long outputOffset = 0L, bool captureBlockCrc32C = false)
	{
		ArgumentNullException.ThrowIfNull(files, "files");
		ArgumentNullException.ThrowIfNull(parameters, "parameters");
		ValidateImageMode(parameters.ImageMode, "parameters");
		ValidateImageSeed(parameters, "parameters");
		if (encryptOutput)
		{
			ArgumentNullException.ThrowIfNull(ekpfs, "ekpfs");
		}
		if (encryptOutput && parameters.ImageMode == ProsperoPublisherImageMode.PlaintextNoAuth)
		{
			throw new ArgumentException("PLAINTEXT_NOAUTH cannot be combined with AES-XTS output encryption.", "parameters");
		}
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		if (files.Count == 0)
		{
			throw new ArgumentException("At least one outer file is required.", "files");
		}
		if (maxDegreeOfParallelism < 0)
		{
			throw new ArgumentOutOfRangeException("maxDegreeOfParallelism", "Parallelism must be zero (automatic) or positive.");
		}
		if (outputOffset < 0 || outputOffset % 65536 != 0L)
		{
			throw new ArgumentOutOfRangeException("outputOffset", "The outer-PFS output offset must be block-aligned.");
		}
		int num = ((maxDegreeOfParallelism == 0) ? Math.Max(1, Environment.ProcessorCount) : maxDegreeOfParallelism);
		cancellationToken.ThrowIfCancellationRequested();
		byte[] array = parameters.Seed ?? new byte[16];
		if (array.Length != 16)
		{
			throw new ArgumentException("A 16-byte build seed is required.", "parameters");
		}
		byte[] seed = ((parameters.ImageMode == ProsperoPublisherImageMode.PlaintextNoAuth) ? PlaintextNoAuthSeedMarker.ToArray() : array);
		long[] lengths = new long[files.Count];
		int[] array2 = new int[files.Count];
		int[] array3 = new int[files.Count];
		int num2 = 0;
		for (int i = 0; i < files.Count; i++)
		{
			ProsperoOuterFileSource prosperoOuterFileSource = files[i] ?? throw new ArgumentException($"Outer file {i} is null.", "files");
			ArgumentException.ThrowIfNullOrWhiteSpace(prosperoOuterFileSource.Name, "file.Name");
			ArgumentException.ThrowIfNullOrWhiteSpace(prosperoOuterFileSource.Path, "file.Path");
			if (prosperoOuterFileSource.OpenStream == null != !prosperoOuterFileSource.StreamLength.HasValue || prosperoOuterFileSource.StreamLength < 0)
			{
				throw new ArgumentException("Mapped outer-PFS sources require a nonnegative length and a stream factory.", "files");
			}
			// ultrapack: sizes through SourceHooks
			lengths[i] = prosperoOuterFileSource.StreamLength ?? SourceHooks.LengthOf(new FileInfo(prosperoOuterFileSource.Path));
			long num3 = Math.Max(1L, checked(lengths[i] + 65536 - 1) / 65536);
			checked
			{
				array3[i] = (int)num3;
				array2[i] = num2;
				num2 += array3[i];
			}
		}
		int num4 = num2;
		int num5;
		int num6;
		int num7;
		IndirectTreePlan[][] array4;
		int num8;
		int num9;
		long num10;
		ProsperoOuterBlockKind[] kinds;
		checked
		{
			num5 = num2 + 1;
			num6 = num2 + 2;
			num7 = num2 + 3;
			int firstMetadataBlock = num7 + 1;
			array4 = PlanIndirectTrees(array3, firstMetadataBlock, out var nextMetadataBlock);
			num8 = nextMetadataBlock;
			num9 = num8 + 1;
			num10 = unchecked((long)num9) * 65536L;
			kinds = new ProsperoOuterBlockKind[num9];
		}
		for (int j = 0; j < files.Count; j++)
		{
			ProsperoOuterBlockKind prosperoOuterBlockKind = (files[j].Signed ? ProsperoOuterBlockKind.Signed : ProsperoOuterBlockKind.Data);
			for (int k = 0; k < array3[j]; k++)
			{
				kinds[array2[j] + k] = prosperoOuterBlockKind;
			}
		}
		MarkIndirectBlocksSigned(kinds, array4);
		kinds[num4] = ProsperoOuterBlockKind.Plaintext;
		kinds[num5] = ProsperoOuterBlockKind.Signed;
		kinds[num6] = ProsperoOuterBlockKind.Signed;
		kinds[num7] = ProsperoOuterBlockKind.Signed;
		kinds[num8] = ProsperoOuterBlockKind.Signed;
		ulong[] blockSectors = BuildBlockSectors(num9, kinds, files.Select((ProsperoOuterFileSource file) => file.Name).ToArray(), array2, array3, lengths, (int index) => ReadOuterSource(files[index], lengths[index]));
		string fullPath = Path.GetFullPath(outputPath);
		string text = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
		BuildFileIO.CreateDirectory(text);
		StringComparison comparisonType = (OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
		foreach (ProsperoOuterFileSource file in files)
		{
			if (string.Equals(Path.GetFullPath(file.Path), fullPath, comparisonType))
			{
				throw new ArgumentException("An outer-PFS source cannot also be the output file.", "outputPath");
			}
		}
		string text2 = Guid.NewGuid().ToString("N");
		string text3 = Path.Combine(text, ".libprospero-outer-plain-" + text2 + ".tmp");
		string text4 = Path.Combine(text, ".libprospero-outer-cipher-" + text2 + ".tmp");
		bool flag = outputOffset != 0;
		string text5;
		if (flag)
		{
			text5 = fullPath;
		}
		else
		{
			text5 = (encryptOutput ? text4 : text3);
		}
		byte[] imageDigests;
		byte[] blockCrc32C;
		checked
		{
			imageDigests = new byte[num9 * 32];
			blockCrc32C = (captureBlockCrc32C ? new byte[num9 * 4] : Array.Empty<byte>());
			XtsBlockTransform outputEncryptor = null;
			byte[] encryptedBlock = null;
			if (encryptOutput)
			{
				(byte[] TweakKey, byte[] DataKey) tuple = ProsperoPfsKeys.DeriveImageEncryptionKeys(ekpfs, array);
				byte[] item = tuple.TweakKey;
				byte[] item2 = tuple.DataKey;
				encryptedBlock = new byte[65536];
				outputEncryptor = new XtsBlockTransform(item2, item);
			}
			try
			{
				byte[] superblockIcv;
				using (outputEncryptor)
				{
					FileStream image = BuildFileIO.Open(text5, (!flag) ? FileMode.CreateNew : FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1048576, FileOptions.RandomAccess);
					ProsperoSha3.Incremental blockHasher;
					try
					{
						image.SetLength(outputOffset + num10);
						byte[] array5 = new byte[65536];
						blockHasher = new ProsperoSha3.Incremental();
						unchecked
						{
							try
							{
								if (files.Any((ProsperoOuterFileSource file) => file.OpenStream != null))
								{
									progressLogger?.Invoke("Final inner layout: writing directly into outer PFS; no intermediate repack.");
								}
								ProsperoProgressReporter dataProgress = new ProsperoProgressReporter(progressLogger, encryptOutput ? $"Writing, hashing and AES-XTS encrypting outer-PFS data ({num} worker(s))" : $"Writing and hashing outer-PFS data ({num} worker(s))", num2, 65536L, 100, 10);
								byte[][] batchBlocks;
								int[] batchIndexes;
								int[] batchLocalIndexes;
								Action<int, ReadOnlyMemory<byte>>?[] batchObservers;
								int batchCount;
								ThreadLocal<OuterBlockWorker> workers;
								ParallelOptions parallelOptions;
								if (num == 1 || num2 == 1)
								{
									for (int num11 = 0; num11 < files.Count; num11++)
									{
										using Stream stream = files[num11].OpenRead();
										long num12 = lengths[num11];
										for (int num13 = 0; num13 < array3[num11]; num13++)
										{
											cancellationToken.ThrowIfCancellationRequested();
											Array.Clear(array5);
											int num14 = checked((int)Math.Min(65536L, num12));
											if (num14 != 0)
											{
												stream.ReadExactly(array5.AsSpan(0, num14));
											}
											files[num11].PlaintextBlockObserver?.Invoke(num13, array5.AsMemory(0, 65536));
											int num15 = array2[num11] + num13;
											WriteBlock(num15, array5);
											dataProgress.Report((long)num15 + 1L);
											num12 -= num14;
										}
									}
								}
								else
								{
									int num16 = ((num >= 32) ? 256 : (num * 8));
									batchBlocks = new byte[num16][];
									batchIndexes = new int[num16];
									batchLocalIndexes = new int[num16];
									batchObservers = new Action<int, ReadOnlyMemory<byte>>[num16];
									batchCount = 0;
									byte[] workerDataKey = null;
									byte[] workerTweakKey = null;
									if (encryptOutput)
									{
										(workerTweakKey, workerDataKey) = ProsperoPfsKeys.DeriveImageEncryptionKeys(ekpfs, array);
									}
									workers = new ThreadLocal<OuterBlockWorker>(() => new OuterBlockWorker(workerDataKey, workerTweakKey), trackAllValues: true);
									try
									{
										parallelOptions = new ParallelOptions
										{
											MaxDegreeOfParallelism = num,
											CancellationToken = cancellationToken
										};
										try
										{
											for (int num17 = 0; num17 < files.Count; num17++)
											{
												using Stream stream2 = files[num17].OpenRead();
												long num18 = lengths[num17];
												for (int num19 = 0; num19 < array3[num17]; num19++)
												{
													cancellationToken.ThrowIfCancellationRequested();
													int num20 = checked((int)Math.Min(65536L, num18));
													byte[] array6 = ArrayPool<byte>.Shared.Rent(65536);
													bool flag2 = false;
													try
													{
														if (num20 != 0)
														{
															stream2.ReadExactly(array6.AsSpan(0, num20));
														}
														if (num20 != 65536)
														{
															array6.AsSpan(num20, 65536 - num20).Clear();
														}
														batchBlocks[batchCount] = array6;
														batchIndexes[batchCount] = array2[num17] + num19;
														batchLocalIndexes[batchCount] = num19;
														batchObservers[batchCount] = files[num17].PlaintextBlockObserver;
														batchCount++;
														flag2 = true;
													}
													finally
													{
														if (!flag2)
														{
															ArrayPool<byte>.Shared.Return(array6);
														}
													}
													if (batchCount == num16)
													{
														FlushDataBatch();
													}
													num18 -= num20;
												}
											}
											FlushDataBatch();
										}
										finally
										{
											ReturnDataBatch();
											foreach (OuterBlockWorker value in workers.Values)
											{
												value.Dispose();
											}
										}
									}
									finally
									{
										if (workers != null)
										{
											((IDisposable)workers).Dispose();
										}
									}
								}
								Array.Clear(array5);
								BuildSuperRootDirents(array5);
								WriteBlock(num6, array5);
								Array.Clear(array5);
								BuildFlatPathTable(array5, files.Count, (int index) => files[index].Name);
								WriteBlock(num7, array5);
								Array.Clear(array5);
								BuildUrootDirents(array5, files.Count, (int index) => files[index].Name);
								WriteBlock(num8, array5);
								List<DinodeS32> list = new List<DinodeS32>(3 + files.Count);
								list.Add(MakeMeta(16749, 1, 131084u, 65536L, num6));
								list.Add(MakeMeta(33133, 1, 131084u, 64 + (long)files.Count * 16L, num7));
								list.Add(MakeMeta(16749, 3, 12u, 65536L, num8));
								for (int num21 = 0; num21 < files.Count; num21++)
								{
									DinodeS32 dinodeS = new DinodeS32
									{
										Mode = (InodeMode.o_read | InodeMode.o_execute | InodeMode.g_read | InodeMode.g_execute | InodeMode.u_read | InodeMode.u_execute | InodeMode.file),
										Nlink = 1,
										Flags = (InodeFlags.compressed | InodeFlags.unk2 | InodeFlags.unk3),
										Size = lengths[num21],
										SizeCompressed = (files[num21].SizeCompressed ?? lengths[num21]),
										Blocks = checked((uint)array3[num21])
									};
									StampTime(dinodeS, parameters);
									int num22 = Math.Min(array3[num21], 12);
									for (int num23 = 0; num23 < num22; num23++)
									{
										int num24 = array2[num21] + num23;
										dinodeS.db[num23].sig = imageDigests.AsSpan(num24 * 32, 32).ToArray();
										dinodeS.db[num23].block = num24;
									}
									IndirectTreePlan[] array7 = array4[num21];
									foreach (IndirectTreePlan indirectTreePlan in array7)
									{
										byte[] sig = WriteIndirectTree(indirectTreePlan.Root, array2[num21], CopyStoredDigest, (int mapBlock, byte[] bytes) =>
										{
											WriteBlock(mapBlock, bytes);
										});
										dinodeS.ib[indirectTreePlan.InodeLevel].sig = sig;
										dinodeS.ib[indirectTreePlan.InodeLevel].block = indirectTreePlan.Root.BlockIndex;
									}
									list.Add(dinodeS);
								}
								Array.Clear(array5);
								using (MemoryStream s = new MemoryStream(array5, writable: true))
								{
									foreach (DinodeS32 item3 in list)
									{
										item3.WriteToStream(s);
									}
								}
								WriteBlock(num5, array5);
								Array.Clear(array5);
								BuildSuperblock(array5, parameters, files.Count, num9, num5, imageDigests.AsSpan(num5 * 32, 32).ToArray());
								WriteBlock(num4, array5);
								superblockIcv = array5.AsSpan(896, 32).ToArray();
								void FlushDataBatch()
								{
									if (batchCount == 0)
									{
										return;
									}
									try
									{
										Parallel.For(0, batchCount, parallelOptions, (int num30) =>
										{
											int num29 = batchIndexes[num30];
											batchObservers[num30]?.Invoke(batchLocalIndexes[num30], batchBlocks[num30].AsMemory(0, 65536));
											workers.Value.Process(batchBlocks[num30], num29, kinds[num29], blockSectors[num29], imageDigests);
										});
										for (int num26 = 0; num26 < batchCount; num26++)
										{
											int num27 = batchIndexes[num26];
											checked
											{
												long num28 = outputOffset + unchecked((long)num27) * 65536L;
												if (image.Position != num28)
												{
													image.Position = num28;
												}
												StoreBlockCrc(num27, batchBlocks[num26]);
												image.Write(batchBlocks[num26], 0, 65536);
											}
											dataProgress.Report((long)num27 + 1L);
										}
									}
									finally
									{
										ReturnDataBatch();
									}
								}
								void ReturnDataBatch()
								{
									for (int l = 0; l < batchCount; l++)
									{
										byte[] array8 = batchBlocks[l];
										if (array8 != null)
										{
											ArrayPool<byte>.Shared.Return(array8);
											batchBlocks[l] = null;
											batchObservers[l] = null;
										}
									}
									batchCount = 0;
								}
							}
							finally
							{
								if (blockHasher != null)
								{
									((IDisposable)blockHasher).Dispose();
								}
							}
						}
					}
					finally
					{
						if (image != null)
						{
							((IDisposable)image).Dispose();
						}
					}
					void StoreDigest(int blockIndex, ReadOnlySpan<byte> bytes)
					{
						blockHasher.AppendData(bytes);
						blockHasher.GetHashAndReset(imageDigests.AsSpan(unchecked(blockIndex * 32), 32));
					}
					void WriteBlock(int blockIndex, ReadOnlySpan<byte> bytes)
					{
						if (bytes.Length != 65536)
						{
							throw new ArgumentException("Structural outer-PFS blocks must be exactly 64 KiB.");
						}
						long num26 = outputOffset + unchecked((long)blockIndex) * 65536L;
						if (image.Position != num26)
						{
							image.Position = num26;
						}
						StoreDigest(blockIndex, bytes);
						ProsperoOuterBlockKind prosperoOuterBlockKind2 = kinds[blockIndex];
						if (outputEncryptor != null && prosperoOuterBlockKind2 != ProsperoOuterBlockKind.Plaintext)
						{
							bytes.CopyTo(encryptedBlock);
							ulong sectorNum = blockSectors[blockIndex];
							outputEncryptor.CryptSector(encryptedBlock, sectorNum, encrypt: true);
							StoreBlockCrc(blockIndex, encryptedBlock);
							image.Write(encryptedBlock);
						}
						else
						{
							StoreBlockCrc(blockIndex, bytes);
							image.Write(bytes);
						}
					}
				}
				if (!flag)
				{
					BuildFileIO.Move(text5, fullPath, overwrite: true);
				}
				ProsperoPfsImageTreeInfo tree = BuildTreeInfo(num9, num5, num6, num7, num8, array2, array3, files, lengths, seed, superblockIcv, parameters.ImageMode == ProsperoPublisherImageMode.Native);
				return new ProsperoOuterPackageFileResult
				{
					PfsSize = num10,
					ImageDigests = imageDigests,
					SuperblockIcv = superblockIcv,
					SuperblockIndex = num4,
					InodeTableIndex = num5,
					SuperRootDirentIndex = num6,
					FltIndex = num7,
					UrootDirentIndex = num8,
					FileFirstBlock = array2,
					FileBlockCount = array3,
					BlockKinds = kinds,
					BlockSectors = blockSectors,
					Tree = tree,
					BlockCrc32C = blockCrc32C
				};
			}
			finally
			{
				TryDeleteFile(text3);
				TryDeleteFile(text4);
			}
		}
		void CopyStoredDigest(int dataBlock, Span<byte> destination)
		{
			imageDigests.AsSpan(dataBlock * 32, 32).CopyTo(destination);
		}
		DinodeS32 MakeMeta(ushort mode, ushort nlink, uint flags, long size, int ownedBlock)
		{
			DinodeS32 dinodeS2 = new DinodeS32
			{
				Mode = (InodeMode)mode,
				Nlink = nlink,
				Flags = (InodeFlags)flags,
				Size = size,
				SizeCompressed = size,
				Blocks = 1u
			};
			StampTime(dinodeS2, parameters);
			dinodeS2.db[0].sig = imageDigests.AsSpan(ownedBlock * 32, 32).ToArray();
			dinodeS2.db[0].block = ownedBlock;
			return dinodeS2;
		}
		void StoreBlockCrc(int blockIndex, ReadOnlySpan<byte> bytes)
		{
			if (blockCrc32C.Length != 0)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(blockCrc32C.AsSpan(blockIndex * 4, 4), ProsperoCrc32C.Compute(bytes));
			}
		}
	}

	private static ulong[] BuildBlockSectors(int totalBlocks, IReadOnlyList<ProsperoOuterBlockKind> blockKinds, IReadOnlyList<string> names, IReadOnlyList<int> firstBlocks, IReadOnlyList<int> blockCounts, IReadOnlyList<long> lengths, Func<int, byte[]> readFile)
	{
		ulong[] array = new ulong[totalBlocks];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = ProsperoOuterPfsSignature.BlockSector(i, blockKinds[i] == ProsperoOuterBlockKind.Signed);
		}
		int num = FindUniqueOuterFile(names, "pfs_image.dat");
		int num2 = FindUniqueOuterFile(names, "naps_pkg_layout.dat");
		if (num < 0 || num2 < 0)
		{
			return array;
		}
		if (lengths[num] <= 0)
		{
			throw new InvalidDataException("NAPS pfs_image.dat is empty.");
		}
		int num3 = firstBlocks[num];
		int num4 = blockCounts[num];
		for (int j = 0; j < num4; j++)
		{
			if (blockKinds[num3 + j] != ProsperoOuterBlockKind.Data)
			{
				throw new InvalidDataException("NAPS pfs_image.dat must use plain data-block XTS classification.");
			}
		}
		ProsperoNapsPlan prosperoNapsPlan = ProsperoNapsImage.BuildPlan(ProsperoNapsLayout.Parse(readFile(num2)));
		ulong[] array2 = Enumerable.Repeat(ulong.MaxValue, num4).ToArray();
		foreach (ProsperoNapsSpan span in prosperoNapsPlan.Spans)
		{
			if (span.CompressedLength <= 0)
			{
				continue;
			}
			if (span.CompressedOffset < 0 || span.CompressedOffset > lengths[num] || span.CompressedLength > lengths[num] - span.CompressedOffset)
			{
				throw new InvalidDataException($"NAPS span {span.Index} lies outside pfs_image.dat.");
			}
			long num5 = span.CompressedOffset / 65536;
			long num6 = checked(span.CompressedOffset + span.CompressedLength - 1) / 65536;
			for (long num7 = num5; num7 <= num6; num7++)
			{
				int num8 = checked((int)num7);
				if ((uint)num8 >= (uint)array2.Length)
				{
					throw new InvalidDataException($"NAPS span {span.Index} maps outside pfs_image.dat blocks.");
				}
				ulong num9 = checked(span.TweakIndex + (ulong)(num7 - num5));
				if (array2[num8] != ulong.MaxValue && array2[num8] != num9)
				{
					throw new InvalidDataException($"NAPS assigns conflicting XTS sectors to pfs_image.dat block {num8}: 0x{array2[num8]:X}/0x{num9:X}.");
				}
				array2[num8] = num9;
			}
		}
		for (int k = 0; k < array2.Length; k++)
		{
			if (array2[k] == ulong.MaxValue)
			{
				throw new InvalidDataException($"NAPS does not assign an XTS sector to pfs_image.dat block {k}.");
			}
			array[num3 + k] = array2[k];
		}
		return array;
	}

	private static int FindUniqueOuterFile(IReadOnlyList<string> names, string expectedName)
	{
		int num = -1;
		for (int i = 0; i < names.Count; i++)
		{
			if (string.Equals(names[i], expectedName, StringComparison.OrdinalIgnoreCase))
			{
				if (num >= 0)
				{
					throw new InvalidDataException("Outer PFS contains more than one " + expectedName + " entry.");
				}
				num = i;
			}
		}
		return num;
	}

	private static byte[] ReadOuterSource(ProsperoOuterFileSource source, long length)
	{
		if (length > int.MaxValue)
		{
			throw new InvalidDataException("Outer-PFS metadata file '" + source.Name + "' is too large to parse.");
		}
		byte[] array = GC.AllocateUninitializedArray<byte>(checked((int)length));
		using Stream stream = source.OpenRead();
		stream.ReadExactly(array);
		return array;
	}

	private static ProsperoPfsImageTreeInfo BuildTreeInfo(ProsperoOuterPfsBuildResult build, IReadOnlyList<ProsperoOuterFile> files, byte[] seed, byte[] superblockIcv)
	{
		long num = 64 + (long)files.Count * 16L;
		bool compressed = true;
		ProsperoPfsImageNode prosperoPfsImageNode = new ProsperoPfsImageNode
		{
			Name = "",
			IsDirectory = true,
			Internal = false,
			InodeNumber = 0u,
			StartBlock = build.SuperRootDirentIndex,
			Blocks = 1u,
			StoredSize = 65536L,
			PlainSize = 65536L,
			Flags = 131084u,
			Mode = 16749,
			Nlink = 1
		};
		prosperoPfsImageNode.Children.Add(new ProsperoPfsImageNode
		{
			Name = "inode_flat_path_table",
			IsDirectory = false,
			Internal = true,
			InodeNumber = 1u,
			StartBlock = build.FltIndex,
			Blocks = 1u,
			StoredSize = num,
			PlainSize = num,
			Flags = 131084u,
			Mode = 33133,
			Nlink = 1
		});
		ProsperoPfsImageNode prosperoPfsImageNode2 = new ProsperoPfsImageNode
		{
			Name = "uroot",
			IsDirectory = true,
			InodeNumber = 2u,
			StartBlock = build.UrootDirentIndex,
			Blocks = 1u,
			StoredSize = 65536L,
			PlainSize = 65536L,
			Flags = 12u,
			Mode = 16749,
			Nlink = 3
		};
		for (int i = 0; i < files.Count; i++)
		{
			ProsperoOuterFile prosperoOuterFile = files[i];
			prosperoPfsImageNode2.Children.Add(new ProsperoPfsImageNode
			{
				Name = prosperoOuterFile.Name,
				IsDirectory = false,
				InodeNumber = (uint)(3 + i),
				StartBlock = build.FileFirstBlock[i],
				Blocks = (uint)build.FileBlockCount[i],
				StoredSize = prosperoOuterFile.Data.Length,
				PlainSize = (prosperoOuterFile.SizeCompressed ?? prosperoOuterFile.Data.Length),
				Flags = 13u,
				Mode = 33133,
				Nlink = 1,
				Compressed = compressed
			});
		}
		prosperoPfsImageNode.Children.Add(prosperoPfsImageNode2);
		return new ProsperoPfsImageTreeInfo
		{
			BlockSize = 65536,
			ImageBlocks = build.BlockCount,
			InodeCount = 3 + files.Count,
			DinodeBlockCount = 1,
			RootInodeNumber = 0u,
			DinodeBlock = build.InodeTableIndex,
			DinodeSize = 65536L,
			DinodeFlags = 0u,
			Seed = seed,
			SuperblockIcv = superblockIcv,
			Signed = true,
			Encrypted = true,
			Root = prosperoPfsImageNode
		};
	}

	private static ProsperoPfsImageTreeInfo BuildTreeInfo(int imageBlocks, int inodeTableIndex, int superRootDirentIndex, int fltIndex, int urootDirentIndex, int[] firstBlocks, int[] blockCounts, IReadOnlyList<ProsperoOuterFileSource> files, long[] lengths, byte[] seed, byte[] superblockIcv, bool encrypted)
	{
		long num = 64 + (long)files.Count * 16L;
		bool compressed = true;
		ProsperoPfsImageNode prosperoPfsImageNode = new ProsperoPfsImageNode
		{
			Name = "",
			IsDirectory = true,
			Internal = false,
			InodeNumber = 0u,
			StartBlock = superRootDirentIndex,
			Blocks = 1u,
			StoredSize = 65536L,
			PlainSize = 65536L,
			Flags = 131084u,
			Mode = 16749,
			Nlink = 1
		};
		prosperoPfsImageNode.Children.Add(new ProsperoPfsImageNode
		{
			Name = "inode_flat_path_table",
			IsDirectory = false,
			Internal = true,
			InodeNumber = 1u,
			StartBlock = fltIndex,
			Blocks = 1u,
			StoredSize = num,
			PlainSize = num,
			Flags = 131084u,
			Mode = 33133,
			Nlink = 1
		});
		ProsperoPfsImageNode prosperoPfsImageNode2 = new ProsperoPfsImageNode
		{
			Name = "uroot",
			IsDirectory = true,
			InodeNumber = 2u,
			StartBlock = urootDirentIndex,
			Blocks = 1u,
			StoredSize = 65536L,
			PlainSize = 65536L,
			Flags = 12u,
			Mode = 16749,
			Nlink = 3
		};
		for (int i = 0; i < files.Count; i++)
		{
			prosperoPfsImageNode2.Children.Add(new ProsperoPfsImageNode
			{
				Name = files[i].Name,
				IsDirectory = false,
				InodeNumber = (uint)(3 + i),
				StartBlock = firstBlocks[i],
				Blocks = (uint)blockCounts[i],
				StoredSize = lengths[i],
				PlainSize = (files[i].SizeCompressed ?? lengths[i]),
				Flags = 13u,
				Mode = 33133,
				Nlink = 1,
				Compressed = compressed
			});
		}
		prosperoPfsImageNode.Children.Add(prosperoPfsImageNode2);
		return new ProsperoPfsImageTreeInfo
		{
			BlockSize = 65536,
			ImageBlocks = imageBlocks,
			InodeCount = 3 + files.Count,
			DinodeBlockCount = 1,
			RootInodeNumber = 0u,
			DinodeBlock = inodeTableIndex,
			DinodeSize = 65536L,
			DinodeFlags = 0u,
			Seed = seed,
			SuperblockIcv = superblockIcv,
			Signed = true,
			Encrypted = encrypted,
			Root = prosperoPfsImageNode
		};
	}

	private static void BuildSuperRootDirents(Span<byte> block)
	{
		using MemoryStream memoryStream = new MemoryStream(65536);
		PfsDirent pfsDirent = new PfsDirent();
		pfsDirent.InodeNumber = 1u;
		pfsDirent.Type = DirentType.File;
		pfsDirent.Name = "inode_flat_path_table";
		pfsDirent.WriteToStream(memoryStream);
		PfsDirent pfsDirent2 = new PfsDirent();
		pfsDirent2.InodeNumber = 2u;
		pfsDirent2.Type = DirentType.Directory;
		pfsDirent2.Name = "uroot";
		pfsDirent2.WriteToStream(memoryStream);
		CopyStream(memoryStream, block);
	}

	private static void BuildUrootDirents(Span<byte> block, IReadOnlyList<ProsperoOuterFile> files)
	{
		BuildUrootDirents(block, files.Count, (int i) => files[i].Name);
	}

	private static void BuildUrootDirents(Span<byte> block, int fileCount, Func<int, string> getName)
	{
		using MemoryStream memoryStream = new MemoryStream(65536);
		PfsDirent pfsDirent = new PfsDirent();
		pfsDirent.InodeNumber = 2u;
		pfsDirent.Type = DirentType.Dot;
		pfsDirent.Name = ".";
		pfsDirent.WriteToStream(memoryStream);
		PfsDirent pfsDirent2 = new PfsDirent();
		pfsDirent2.InodeNumber = 2u;
		pfsDirent2.Type = DirentType.DotDot;
		pfsDirent2.Name = "..";
		pfsDirent2.WriteToStream(memoryStream);
		for (int i = 0; i < fileCount; i++)
		{
			PfsDirent pfsDirent3 = new PfsDirent();
			pfsDirent3.InodeNumber = (uint)(3 + i);
			pfsDirent3.Type = DirentType.File;
			pfsDirent3.Name = getName(i);
			pfsDirent3.WriteToStream(memoryStream);
		}
		CopyStream(memoryStream, block);
	}

	private static void BuildFlatPathTable(Span<byte> block, IReadOnlyList<ProsperoOuterFile> files)
	{
		BuildFlatPathTable(block, files.Count, (int i) => files[i].Name);
	}

	private static void BuildFlatPathTable(Span<byte> block, int fileCount, Func<int, string> getName)
	{
		BinaryPrimitives.WriteUInt32LittleEndian(block, 1u);
		BinaryPrimitives.WriteUInt32LittleEndian(block[4..], 16u);
		BinaryPrimitives.WriteUInt32LittleEndian(block[8..], 64u);
		byte[] fltMagic = FltMagic;
		fltMagic.CopyTo(block[32..]);
		BinaryPrimitives.WriteUInt32LittleEndian(block[44..], (uint)fileCount);
		BinaryPrimitives.WriteUInt64LittleEndian(block[48..], 10577419142525243217uL);
		BinaryPrimitives.WriteUInt64LittleEndian(block[56..], 701355796979237965uL);
		int num = 64;
		for (int i = 0; i < fileCount; i++)
		{
			ulong value = (uint)(3 + i) | ((ulong)(uint)i << 40);
			int num2 = num;
			BinaryPrimitives.WriteUInt64LittleEndian(block[num2..], FltPathHash(getName(i)));
			num2 = num + 8;
			BinaryPrimitives.WriteUInt64LittleEndian(block[num2..], value);
			num += 16;
		}
	}

	private static void BuildInodeTable(byte[] image, int inodeTableIndex, ProsperoOuterPfsBuildParameters p, IReadOnlyList<ProsperoOuterFile> files, int[] fileFirstBlock, int[] fileBlockCount, IndirectTreePlan[][] indirectPlans, int superRootDirentIndex, int fltIndex, int urootDirentIndex)
	{
		List<DinodeS32> list = new List<DinodeS32>(3 + files.Count);
		list.Add(MakeMetaInode(16749, 1, 131084u, 65536L, p, image, new int[1] { superRootDirentIndex }));
		long size = 64 + (long)files.Count * 16L;
		list.Add(MakeMetaInode(33133, 1, 131084u, size, p, image, new int[1] { fltIndex }));
		list.Add(MakeMetaInode(16749, 3, 12u, 65536L, p, image, new int[1] { urootDirentIndex }));
		for (int i = 0; i < files.Count; i++)
		{
			ProsperoOuterFile prosperoOuterFile = files[i];
			int num = fileFirstBlock[i];
			int num2 = fileBlockCount[i];
			DinodeS32 dinodeS = new DinodeS32
			{
				Mode = (InodeMode.o_read | InodeMode.o_execute | InodeMode.g_read | InodeMode.g_execute | InodeMode.u_read | InodeMode.u_execute | InodeMode.file),
				Nlink = 1,
				Flags = (InodeFlags.compressed | InodeFlags.unk2 | InodeFlags.unk3),
				Size = prosperoOuterFile.Data.Length,
				SizeCompressed = (prosperoOuterFile.SizeCompressed ?? prosperoOuterFile.Data.Length),
				Blocks = (uint)num2
			};
			StampTime(dinodeS, p);
			int num3 = Math.Min(num2, dinodeS.db.Length);
			for (int j = 0; j < num3; j++)
			{
				int num4 = num + j;
				dinodeS.db[j].sig = ProsperoOuterPfsSignature.ComputeBlockHash(image.AsSpan(num4 * 65536, 65536));
				dinodeS.db[j].block = num4;
			}
			IndirectTreePlan[] array = indirectPlans[i];
			foreach (IndirectTreePlan indirectTreePlan in array)
			{
				byte[] sig = WriteIndirectTree(indirectTreePlan.Root, num, CopyImageDigest, StoreMapBlock);
				dinodeS.ib[indirectTreePlan.InodeLevel].sig = sig;
				dinodeS.ib[indirectTreePlan.InodeLevel].block = indirectTreePlan.Root.BlockIndex;
			}
			list.Add(dinodeS);
		}
		using (MemoryStream memoryStream = new MemoryStream(65536))
		{
			foreach (DinodeS32 item in list)
			{
				item.WriteToStream(memoryStream);
			}
			CopyStream(memoryStream, image.AsSpan(inodeTableIndex * 65536, 65536));
		}
		void CopyImageDigest(int dataBlock, Span<byte> destination)
		{
			ProsperoOuterPfsSignature.ComputeBlockHash(image.AsSpan(dataBlock * 65536, 65536)).CopyTo(destination);
		}
		void StoreMapBlock(int mapBlock, byte[] bytes)
		{
			bytes.CopyTo(image, mapBlock * 65536);
		}
	}

	private static DinodeS32 MakeMetaInode(ushort mode, ushort nlink, uint flags, long size, ProsperoOuterPfsBuildParameters p, byte[] image, int[] ownedBlocks)
	{
		DinodeS32 dinodeS = new DinodeS32
		{
			Mode = (InodeMode)mode,
			Nlink = nlink,
			Flags = (InodeFlags)flags,
			Size = size,
			SizeCompressed = size
		};
		StampTime(dinodeS, p);
		FillSignedBlocks(dinodeS, image, ownedBlocks);
		return dinodeS;
	}

	private static void StampTime(DinodeS32 di, ProsperoOuterPfsBuildParameters p)
	{
		di.Time1_sec = (di.Time2_sec = (di.Time3_sec = (di.Time4_sec = p.TimestampSeconds)));
		di.Time1_nsec = (di.Time2_nsec = (di.Time3_nsec = (di.Time4_nsec = p.TimestampNanoseconds)));
	}

	private static void FillSignedBlocks(DinodeS32 di, byte[] image, int[] blocks)
	{
		di.Blocks = (uint)blocks.Length;
		for (int i = 0; i < blocks.Length; i++)
		{
			int num = blocks[i];
			byte[] sig = ProsperoOuterPfsSignature.ComputeBlockHash(image.AsSpan(num * 65536, 65536));
			di.db[i].sig = sig;
			di.db[i].block = num;
		}
	}

	private static void BuildSuperblock(Span<byte> block, ProsperoOuterPfsBuildParameters p, int fileCount, int totalBlocks, int inodeTableIndex, byte[] inodeTableHash)
	{
		int num = 3 + fileCount;
		DinodeS64 dinodeS = new DinodeS64
		{
			Mode = (InodeMode)0,
			Nlink = 1,
			Flags = (InodeFlags)0u,
			Size = 65536L,
			SizeCompressed = 65536L,
			Blocks = 1u
		};
		dinodeS.Time1_sec = (dinodeS.Time2_sec = (dinodeS.Time3_sec = (dinodeS.Time4_sec = p.TimestampSeconds)));
		dinodeS.Time1_nsec = (dinodeS.Time2_nsec = (dinodeS.Time3_nsec = (dinodeS.Time4_nsec = p.TimestampNanoseconds)));
		dinodeS.db[0].sig = inodeTableHash;
		dinodeS.db[0].block = inodeTableIndex;
		PfsHeader pfsHeader = new PfsHeader
		{
			Version = 2L,
			ReadOnly = 1,
			Mode = (PfsMode.Signed | PfsMode.Encrypted | PfsMode.UnknownFlagAlwaysSet),
			BlockSize = 65536u,
			NBlock = 1L,
			DinodeCount = num,
			Ndblock = totalBlocks,
			DinodeBlockCount = 1L,
			UnknownIndex = 1,
			Seed = ((p.ImageMode == ProsperoPublisherImageMode.PlaintextNoAuth) ? PlaintextNoAuthSeedMarker.ToArray() : (p.Seed ?? new byte[16])),
			InodeBlockSig = dinodeS
		};
		using MemoryStream memoryStream = new MemoryStream(65536);
		pfsHeader.WriteToStream(memoryStream);
		CopyStream(memoryStream, block);
		ProsperoOuterPfsSignature.WriteSuperblockIcv(block);
	}

	private static void ValidateImageMode(ProsperoPublisherImageMode mode, string parameterName)
	{
		if (mode != ProsperoPublisherImageMode.Native && mode != ProsperoPublisherImageMode.PlaintextNoAuth)
		{
			throw new ArgumentOutOfRangeException(parameterName, mode, "Publisher image mode must be Native or PlaintextNoAuth.");
		}
	}

	private static void ValidateImageSeed(ProsperoOuterPfsBuildParameters parameters, string parameterName)
	{
		byte[] seed = parameters.Seed;
		if (seed != null && seed.Length != 16)
		{
			throw new ArgumentException("A build seed must contain exactly 16 bytes.", parameterName);
		}
		if (parameters.ImageMode == ProsperoPublisherImageMode.Native)
		{
			byte[] seed2 = parameters.Seed;
			if (seed2 != null && seed2.AsSpan().SequenceEqual(PlaintextNoAuthSeedMarker))
			{
				throw new ArgumentException("The PPRPLAIN-NOAUTH! seed marker is reserved for PLAINTEXT_NOAUTH.", parameterName);
			}
		}
	}

	private static ulong Rotl(ulong x, int n)
	{
		return (x << n) | (x >> 64 - n);
	}

	private static ulong Rotr(ulong x, int n)
	{
		return (x >> n) | (x << 64 - n);
	}

	internal static ulong FltPathHash(string name)
	{
		byte[] array = new byte[name.Length];
		for (int i = 0; i < name.Length; i++)
		{
			char c = name[i];
			if (c >= 'a' && c <= 'z')
			{
				c = (char)(c - 32);
			}
			array[i] = (byte)c;
		}
		int num = array.Length;
		ulong num2 = 10577419142525243217uL;
		ulong num3 = Rotl(10577419142525243217uL, 11);
		ulong num4 = Rotl(10577419142525243217uL, 23);
		ulong num5 = 0uL;
		if (num != 0)
		{
			int num6 = num - 1 >> 3;
			int num7 = 0;
			for (int j = 0; j < num6; j++)
			{
				ulong num8 = BinaryPrimitives.ReadUInt64LittleEndian(array.AsSpan(num7, 8));
				num2 ^= num8;
				ulong num9 = Rotr(Rotl(num4 ^ num3, 5) ^ num2, 11);
				ulong num10 = Rotl(Rotl(num4 ^ num2, 17) ^ num3, 11);
				ulong num11 = Rotr(Rotl(num3 ^ num2, 1) ^ num4, 5);
				num2 = (~num10 & num11) ^ num9 ^ 0x8000000080008081uL;
				num3 = (~num11 & num9) ^ num10;
				num4 = (~num9 & num10) ^ num11;
				num7 += 8;
			}
			int length = ((num - 1) & 7) + 1;
			Span<byte> span = stackalloc byte[8];
			span.Clear();
			array.AsSpan(num7, length).CopyTo(span);
			num5 = BinaryPrimitives.ReadUInt64LittleEndian(span);
		}
		ulong num12 = num3;
		ulong num13 = num4;
		ulong num14 = num5 ^ num2 ^ 0x9BBB761A41BC44DL;
		ulong x = Rotl(num13 ^ num12, 5) ^ num14;
		ulong x2 = Rotl(num13 ^ num14, 17) ^ num12;
		ulong x3 = Rotl(num12 ^ num14, 1) ^ num13;
		return (~Rotl(x2, 11) & Rotr(x3, 5)) ^ Rotr(x, 11) ^ 0x8000000080008081uL;
	}

	private static void CopyStream(MemoryStream ms, Span<byte> dest)
	{
		if (ms.Length > dest.Length)
		{
			throw new InvalidOperationException($"Serialized {ms.Length} bytes exceeds the {dest.Length}-byte block.");
		}
		ms.GetBuffer().AsSpan(0, (int)ms.Length).CopyTo(dest);
	}

	private static void TryDeleteFile(string path)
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
}
