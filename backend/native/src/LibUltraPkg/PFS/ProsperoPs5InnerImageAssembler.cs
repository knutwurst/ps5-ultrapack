// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibUltraPkg.PFS.Compression;
using LibUltraPkg.PFS.Compression.Oodle;
using LibUltraPkg.PKG;
using LibUltraPkg.Util;

namespace LibUltraPkg.PFS;

public sealed class ProsperoPs5InnerImageAssembler
{
	private readonly record struct CompressionCacheKey(int Length, ProsperoPfsShufflePattern Pattern, bool Analyze, bool AllowCompression, ulong Digest0, ulong Digest1, ulong Digest2, ulong Digest3)
	{
		internal static CompressionCacheKey Create(ProsperoInnerPlaintextIntegrityBlock integrity, ProsperoPfsShufflePattern pattern, bool analyze, bool allowCompression)
		{
			return new CompressionCacheKey(integrity.PlaintextSize, (!analyze) ? pattern : ProsperoPfsShufflePattern.None, analyze, allowCompression, BinaryPrimitives.ReadUInt64LittleEndian(integrity.Digest.AsSpan(0, 8)), BinaryPrimitives.ReadUInt64LittleEndian(integrity.Digest.AsSpan(8, 8)), BinaryPrimitives.ReadUInt64LittleEndian(integrity.Digest.AsSpan(16, 8)), BinaryPrimitives.ReadUInt64LittleEndian(integrity.Digest.AsSpan(24, 8)));
		}
	}

	private sealed class Dir
	{
		public string Name = "";

		public string FullPath = "";

		public Dir? Parent;

		public readonly List<Dir> SubDirs = new List<Dir>();

		public readonly List<FileNode> Files = new List<FileNode>();

		public uint Inode;

		public int DirentOffsetInParent = -1;

		public readonly List<PfsDirent> Dirents = new List<PfsDirent>();
	}

	private sealed class FileNode
	{
		public string Name = "";

		public string FullPath = "";

		public ProsperoPs5InnerFile Source;

		public byte[]? BufferedData;

		public long Length;

		public bool IsExecutable;

		public Dir Parent;

		public uint Inode;

		public uint Afid;

		public bool StoreRaw;

		public long LogicalOffset;

		public int DirentOffsetInParent = -1;

		public long OnDiskOffset;

		public long OnDiskSize;

		public byte[]? OnDiskData;

		public IReadOnlyList<ProsperoInnerDataBlockChunk> CompressionBlocks = Array.Empty<ProsperoInnerDataBlockChunk>();

		public IReadOnlyList<ProsperoInnerPlaintextIntegrityBlock> PlaintextIntegrityBlocks = Array.Empty<ProsperoInnerPlaintextIntegrityBlock>();

		public bool SceSys;

		public bool WholeBlockRaw;
	}

	private readonly record struct InnerBlockDedupKey(int CompressedSize, int UncompressedSize, bool IsStored, bool IsMultiChunk, int FirstChunkCompressedSize, int BoundaryFlags, ProsperoPfsShufflePattern ShufflePattern, ulong Digest0, ulong Digest1, ulong Digest2, ulong Digest3)
	{
		public static InnerBlockDedupKey Create(ProsperoInnerDataBlockChunk chunk, ProsperoInnerPlaintextIntegrityBlock integrity)
		{
			if (integrity.PlaintextSize == chunk.UncompressedSize)
			{
				byte[] digest = integrity.Digest;
				if (digest != null && digest.Length == 32)
				{
					return new InnerBlockDedupKey(chunk.CompressedSize, chunk.UncompressedSize, chunk.IsStored, chunk.IsMultiChunk, chunk.FirstChunkCompressedSize, chunk.BoundaryFlags, chunk.ShufflePattern, BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, 8)), BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(8, 8)), BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(16, 8)), BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(24, 8)));
				}
			}
			throw new InvalidDataException("Inner block deduplication received inconsistent plaintext integrity data.");
		}
	}

	private sealed class InnerBlockDeduplicator
	{
		private readonly Dictionary<InnerBlockDedupKey, long> _physicalOffsets = new Dictionary<InnerBlockDedupKey, long>();

		private readonly Dictionary<long, int> _offsetChunk = new Dictionary<long, int>();

		private readonly HashSet<int> _owningChunks = new HashSet<int>();

		internal int CurrentChunk { get; set; } = -1;

		internal readonly BoundedBuildCache<CompressionCacheKey, CompressedInnerBlock> CompressionCache;

		public int ReusedBlockCount { get; private set; }

		public long ReusedBytes { get; private set; }

		public int LayoutLimitedBlockCount { get; private set; }

		internal InnerBlockDeduplicator(long cacheCapacity)
		{
			CompressionCache = new BoundedBuildCache<CompressionCacheKey, CompressedInnerBlock>(cacheCapacity);
		}

		public bool TryReuse(ProsperoInnerDataBlockChunk chunk, ProsperoInnerPlaintextIntegrityBlock integrity, out long onDiskOffset)
		{
			if (!_physicalOffsets.TryGetValue(InnerBlockDedupKey.Create(chunk, integrity), out onDiskOffset))
			{
				return false;
			}
			if (CurrentChunk >= 0 && !_owningChunks.Contains(CurrentChunk) && _offsetChunk.GetValueOrDefault(onDiskOffset, -1) != CurrentChunk)
			{
				onDiskOffset = -1L;
				return false;
			}
			ReusedBlockCount++;
			checked
			{
				ReusedBytes += chunk.CompressedSize;
				return true;
			}
		}

		public void Remember(ProsperoInnerDataBlockChunk chunk, ProsperoInnerPlaintextIntegrityBlock integrity, long onDiskOffset)
		{
			_physicalOffsets.TryAdd(InnerBlockDedupKey.Create(chunk, integrity), onDiskOffset);
			if (CurrentChunk >= 0)
			{
				_offsetChunk.TryAdd(onDiskOffset, CurrentChunk);
				_owningChunks.Add(CurrentChunk);
			}
		}

		public void SetFinalStatistics(int reusedBlocks, long reusedBytes, int layoutLimitedBlocks)
		{
			ReusedBlockCount = reusedBlocks;
			ReusedBytes = reusedBytes;
			LayoutLimitedBlockCount = layoutLimitedBlocks;
		}
	}

	private sealed record PlannedDedupBlock(ProsperoInnerDataBlockChunk SourceChunk, long LogicalOffset, long SourceOnDiskOffset, int SourceDataOffset, long PlannedOnDiskOffset, bool Materialize, int CandidateId);

	private sealed record PlannedDedupFile(FileNode File, long PlannedOnDiskOffset, IReadOnlyList<PlannedDedupBlock> Blocks);

	private sealed record DedupCandidate(int Id, long LogicalOffset, int CompressedSize);

	private sealed class AdaptiveDedupPlan
	{
		public required IReadOnlyList<PlannedDedupFile> Files { get; init; }

		public required IReadOnlyList<DedupCandidate> EnabledCandidates { get; init; }

		public required IReadOnlyList<NapsU2cCapacity> Capacity { get; init; }

		public required long EndOffset { get; init; }

		public required int ReusedBlockCount { get; init; }

		public required long ReusedBytes { get; init; }
	}

	private sealed record RenderedFsTree(IReadOnlyList<ProsperoPs5InnerFile> Files, IReadOnlyList<ProsperoPs5InnerDirectory> Directories);

	private sealed class InnerCompressionBatch : IDisposable
	{
		internal readonly byte[][] Raw;

		internal readonly int[] Lengths;

		internal readonly ProsperoPfsShufflePattern[] Patterns;

		internal readonly bool[] ExplicitlyHinted;

		internal readonly CompressedInnerBlock[] Results;

		internal int Count;

		internal InnerCompressionBatch(int workers, int blockSize)
		{
			Raw = new byte[workers][];
			Lengths = new int[workers];
			Patterns = new ProsperoPfsShufflePattern[workers];
			ExplicitlyHinted = new bool[workers];
			Results = new CompressedInnerBlock[workers];
			try
			{
				for (int i = 0; i < workers; i++)
				{
					Raw[i] = ArrayPool<byte>.Shared.Rent(blockSize);
				}
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		public void Dispose()
		{
			byte[][] raw = Raw;
			foreach (byte[] array in raw)
			{
				if (array != null)
				{
					ArrayPool<byte>.Shared.Return(array);
				}
			}
		}
	}

	private readonly record struct CompressedInnerBlock(byte[] Data, int UncompressedSize, bool IsStored, bool MultiChunk, int FirstChunkCompressedSize, int BoundaryFlags, ProsperoPfsShufflePattern ShufflePattern, ProsperoInnerPlaintextIntegrityBlock Integrity, bool ReturnDataToPool, bool WasAnalyzed, CompressionCacheKey? CacheKey = null, int CachedStoredSize = 0);

	private sealed record PhysicalLayoutPlan(string Name, long End, Dictionary<long, long> Offsets, PhysicalCopyExtent[] Extents, int MovedCount, long MovedBytes, AdaptiveDedupPlan? Dedup = null);

	public const int BlockSize = 65536;

	private const string SceSysDir = "sce_sys";

	private const int DefaultShufflePredictionCompressionLevel = 1;

	private readonly long _timeSec;

	private readonly uint _timeNsec;

	private readonly IReadOnlyDictionary<string, uint>? _explicitAfids;

	private bool _chunkOrdered;

	private bool _forceNoShare;

	private const int NapsMaxEntriesPerUblock = 32;

	private readonly Action<string> _log;

	private readonly CancellationToken _cancellationToken;

	private readonly int _compressionLevel;

	private readonly int _compressionMaxDegreeOfParallelism;

	private readonly int _compressionBlockSize;

	private readonly ProsperoPfsShufflePattern _preCompressionShufflePattern;

	private readonly IReadOnlyDictionary<string, IReadOnlyList<ProsperoPfsRegionHint>> _regionHintsByPath;

	private readonly bool _enableOuterBlockCoalescing;

	private readonly bool _enableRelocationAlignmentAdjustment;

	private readonly long _minimumLayoutSavingsBytes;

	private readonly double _minimumLayoutSavingsPercent;

	private readonly bool _enableShufflePatternAnalysis;

	private readonly int _shufflePredictionCompressionLevel;

	private readonly bool _skipInputDataAllowedCheck;

	private readonly ProsperoKrakenBackend _krakenBackend;

	private readonly string? _publishingToolsLibraryPath;

	private readonly bool _useReducedOodle;

	private readonly bool _useBuiltInKraken;

	private readonly List<ProsperoPfsRegionHint> _generatedRegionHints = new List<ProsperoPfsRegionHint>();

	private int _analyzedShuffleBlockCount;

	private const uint BlockInfoVersion = 4194307u;

	private const uint BlockInfoTemplate = 16580391u;

	private const uint BlockInfoBase = 2621436u;

	internal long CompressionCacheCapacityBytes { get; init; } = 67108864L;

	private bool CompressKernelBlocks
	{
		get
		{
			if (!_useReducedOodle)
			{
				return _useBuiltInKraken;
			}
			return true;
		}
	}

	public ProsperoPs5InnerImageAssembler(long buildTimeSec, uint buildTimeNsec, IReadOnlyDictionary<string, uint>? explicitAfids = null, Action<string>? logger = null, CancellationToken cancellationToken = default(CancellationToken), int compressionLevel = 7, int compressionMaxDegreeOfParallelism = 0, ProsperoKrakenBackend krakenBackend = ProsperoKrakenBackend.Automatic, string? publishingToolsLibraryPath = null, int compressionBlockSize = 262144, ProsperoPfsShufflePattern preCompressionShufflePattern = ProsperoPfsShufflePattern.None, IReadOnlyList<ProsperoPfsRegionHint>? regionHints = null, bool enableOuterBlockCoalescing = false, bool enableRelocationAlignmentAdjustment = false, bool enableShufflePatternAnalysis = false, int? shufflePredictionCompressionLevel = null, bool skipInputDataAllowedCheck = false, long minimumLayoutSavingsBytes = 0L, double minimumLayoutSavingsPercent = 0.0)
	{
		if (minimumLayoutSavingsBytes < 0)
		{
			throw new ArgumentOutOfRangeException("minimumLayoutSavingsBytes");
		}
		bool flag = !double.IsFinite(minimumLayoutSavingsPercent);
		if (!flag)
		{
			flag = ((minimumLayoutSavingsPercent < 0.0 || minimumLayoutSavingsPercent > 100.0) ? true : false);
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("minimumLayoutSavingsPercent");
		}
		_minimumLayoutSavingsBytes = minimumLayoutSavingsBytes;
		_minimumLayoutSavingsPercent = minimumLayoutSavingsPercent;
		if ((compressionLevel < -4 || compressionLevel > 9) ? true : false)
		{
			throw new ArgumentOutOfRangeException("compressionLevel");
		}
		if (compressionMaxDegreeOfParallelism < 0)
		{
			throw new ArgumentOutOfRangeException("compressionMaxDegreeOfParallelism", "Compression parallelism must be zero (automatic) or positive.");
		}
		if ((compressionBlockSize < 131072 || compressionBlockSize > 262144) ? true : false)
		{
			throw new ArgumentOutOfRangeException("compressionBlockSize", "Compression block size must be from 128 through 256 KiB.");
		}
		if (!Enum.IsDefined(krakenBackend))
		{
			throw new ArgumentOutOfRangeException("krakenBackend");
		}
		if (!Enum.IsDefined(preCompressionShufflePattern) || preCompressionShufflePattern == ProsperoPfsShufflePattern.Invalid)
		{
			throw new ArgumentOutOfRangeException("preCompressionShufflePattern");
		}
		int valueOrDefault = default;
		int num;
		if (shufflePredictionCompressionLevel.HasValue)
		{
			valueOrDefault = shufflePredictionCompressionLevel.GetValueOrDefault();
			num = 1;
		}
		else
		{
			num = 0;
		}
		flag = (byte)num != 0;
		if (flag)
		{
			flag = ((valueOrDefault < -4 || valueOrDefault > 9) ? true : false);
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("shufflePredictionCompressionLevel");
		}
		_timeSec = buildTimeSec;
		_timeNsec = buildTimeNsec;
		_explicitAfids = explicitAfids;
		_log = logger ?? ((Action<string>)((string _) =>
		{
		}));
		_cancellationToken = cancellationToken;
		_compressionLevel = compressionLevel;
		_compressionMaxDegreeOfParallelism = ((compressionMaxDegreeOfParallelism == 0) ? Math.Max(1, Environment.ProcessorCount) : compressionMaxDegreeOfParallelism);
		_compressionBlockSize = compressionBlockSize;
		_preCompressionShufflePattern = preCompressionShufflePattern;
		_regionHintsByPath = NormalizeRegionHints(regionHints);
		_enableOuterBlockCoalescing = enableOuterBlockCoalescing;
		_enableRelocationAlignmentAdjustment = enableRelocationAlignmentAdjustment;
		_enableShufflePatternAnalysis = enableShufflePatternAnalysis;
		_shufflePredictionCompressionLevel = shufflePredictionCompressionLevel ?? 1;
		_skipInputDataAllowedCheck = skipInputDataAllowedCheck;
		_krakenBackend = krakenBackend;
		_publishingToolsLibraryPath = (string.IsNullOrWhiteSpace(publishingToolsLibraryPath) ? null : Path.GetFullPath(publishingToolsLibraryPath));
		bool flag2 = ((krakenBackend == ProsperoKrakenBackend.Automatic || krakenBackend == ProsperoKrakenBackend.PublishingToolsRequired) ? true : false) && ProsperoReducedKrakenEncoder.IsAvailableAt(_publishingToolsLibraryPath);
		if (krakenBackend == ProsperoKrakenBackend.PublishingToolsRequired && !flag2)
		{
			throw new InvalidOperationException("Original Publishing Tools Oodle Reduced compression was required, but " + ProsperoReducedKrakenEncoder.DescribeAvailability(_publishingToolsLibraryPath) + ".");
		}
		_useReducedOodle = flag2;
		_useBuiltInKraken = krakenBackend switch
		{
			ProsperoKrakenBackend.Automatic => !flag2, 
			ProsperoKrakenBackend.BuiltIn => true, 
			_ => false, 
		};
	}

	private static IReadOnlyDictionary<string, IReadOnlyList<ProsperoPfsRegionHint>> NormalizeRegionHints(IReadOnlyList<ProsperoPfsRegionHint>? regionHints)
	{
		if (regionHints == null || regionHints.Count == 0)
		{
			return new Dictionary<string, IReadOnlyList<ProsperoPfsRegionHint>>(StringComparer.OrdinalIgnoreCase);
		}
		Dictionary<string, List<ProsperoPfsRegionHint>> dictionary = new Dictionary<string, List<ProsperoPfsRegionHint>>(StringComparer.OrdinalIgnoreCase);
		foreach (ProsperoPfsRegionHint regionHint in regionHints)
		{
			ArgumentNullException.ThrowIfNull(regionHint, "hint");
			ArgumentException.ThrowIfNullOrWhiteSpace(regionHint.Path, "hint.Path");
			if (regionHint.Offset < 0 || regionHint.Length <= 0 || regionHint.Offset > long.MaxValue - regionHint.Length)
			{
				throw new ArgumentOutOfRangeException("regionHints", "Region-hint offset/length is invalid.");
			}
			if (!Enum.IsDefined(regionHint.ShufflePattern) || regionHint.ShufflePattern == ProsperoPfsShufflePattern.Invalid)
			{
				throw new ArgumentOutOfRangeException("regionHints", "Region hint uses an unknown shuffle pattern.");
			}
			string text = NormalizePackagePath(regionHint.Path);
			if (!dictionary.TryGetValue(text, out var value))
			{
				value = new List<ProsperoPfsRegionHint>();
				dictionary.Add(text, value);
			}
			value.Add(regionHint with
			{
				Path = text
			});
		}
		return ((IEnumerable<KeyValuePair<string, List<ProsperoPfsRegionHint>>>)dictionary).ToDictionary((Func<KeyValuePair<string, List<ProsperoPfsRegionHint>>, string>)((KeyValuePair<string, List<ProsperoPfsRegionHint>> pair) => pair.Key), (Func<KeyValuePair<string, List<ProsperoPfsRegionHint>>, IReadOnlyList<ProsperoPfsRegionHint>>)((KeyValuePair<string, List<ProsperoPfsRegionHint>> pair) => pair.Value.OrderBy((ProsperoPfsRegionHint hint) => hint.Offset).ToArray()), (IEqualityComparer<string>?)StringComparer.OrdinalIgnoreCase);
	}

	private static string NormalizePackagePath(string path)
	{
		string text = path.Trim().Replace('\\', '/').Trim('/');
		return "/" + text;
	}

	public ProsperoPs5InnerImageResult BuildFromFsTree(FSDir uroot)
	{
		RenderedFsTree renderedFsTree = RenderFsTree(uroot);
		return Build(renderedFsTree.Files, renderedFsTree.Directories);
	}

	public ProsperoPs5InnerImageResult BuildFromFsTreeToFile(FSDir uroot, string outputPath)
	{
		RenderedFsTree renderedFsTree = RenderFsTree(uroot);
		return BuildToFile(renderedFsTree.Files, renderedFsTree.Directories, outputPath);
	}

	internal ProsperoPs5InnerImageResult BuildFromFsTreeToSpool(FSDir uroot, string spoolPath, bool requirePhysicalFile = false)
	{
		RenderedFsTree renderedFsTree = RenderFsTree(uroot);
		if (!requirePhysicalFile)
		{
			return BuildToSpool(renderedFsTree.Files, renderedFsTree.Directories, spoolPath);
		}
		return BuildToFile(renderedFsTree.Files, renderedFsTree.Directories, spoolPath);
	}

	internal ProsperoPs5InnerImageResult BuildToSpool(IReadOnlyList<ProsperoPs5InnerFile> files, IReadOnlyList<ProsperoPs5InnerDirectory>? directories, string spoolPath)
	{
		string fullPath = Path.GetFullPath(spoolPath);
		BuildFileIO.CreateDirectory(Path.GetDirectoryName(fullPath));
		try
		{
			return BuildCore(files, directories, fullPath, deferLayout: true);
		}
		catch
		{
			try
			{
				if (File.Exists(fullPath))
				{
					File.Delete(fullPath);
				}
			}
			catch
			{
			}
			throw;
		}
	}

	private RenderedFsTree RenderFsTree(FSDir uroot)
	{
		ArgumentNullException.ThrowIfNull(uroot, "uroot");
		List<(FSFile, string)> list = new List<(FSFile, string)>();
		foreach (FSFile allChildrenFile in uroot.GetAllChildrenFiles())
		{
			string text = allChildrenFile.FullPath();
			if (!IsExcludedFromInner(text))
			{
				list.Add((allChildrenFile, text));
			}
		}
		long value = list.Sum(((FSFile File, string Path) item) => item.File.Size);
		_log($"Preparing {list.Count:N0} inner files ({value:N0} bytes)...");
		List<ProsperoPs5InnerFile> list2 = new List<ProsperoPs5InnerFile>(list.Count);
		int num = -1;
		for (int num2 = 0; num2 < list.Count; num2++)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			var (fSFile, text2) = list[num2];
			if (fSFile.SourcePath != null)
			{
				list2.Add(new ProsperoPs5InnerFile
				{
					Path = text2,
					SourcePath = fSFile.SourcePath,
					KnownLength = fSFile.Size,
					ShufflePattern = _preCompressionShufflePattern
				});
			}
			else
			{
				if (fSFile.Size > Array.MaxLength)
				{
					throw new IOException($"Generated inner file '{text2}' is {fSFile.Size:N0} bytes and has no " + "file-backed source. Large generated streams cannot be buffered safely.");
				}
				using MemoryStream memoryStream = new MemoryStream(checked((int)fSFile.Size));
				fSFile.Write(memoryStream);
				list2.Add(new ProsperoPs5InnerFile
				{
					Path = text2,
					Data = memoryStream.ToArray(),
					ShufflePattern = _preCompressionShufflePattern
				});
			}
			int num3 = ((list.Count == 0) ? 100 : ((num2 + 1) * 100 / list.Count));
			if (list.Count <= 20 || num3 == 100 || num3 / 5 != num / 5)
			{
				num = num3;
				_log($"  read {num2 + 1:N0}/{list.Count:N0} ({num3,3}%): {text2} ({fSFile.Size:N0} bytes)");
			}
		}
		List<ProsperoPs5InnerDirectory> list3 = (from directory in uroot.GetAllChildrenDirs()
			select new ProsperoPs5InnerDirectory
			{
				Path = directory.FullPath()
			}).ToList();
		_log($"Prepared inner tree: {list2.Count:N0} files, {list3.Count:N0} directories.");
		return new RenderedFsTree(list2, list3);
	}

	private static bool IsExcludedFromInner(string fullPath)
	{
		if (!fullPath.StartsWith("/sce_sys/", StringComparison.Ordinal))
		{
			return false;
		}
		string text = fullPath.Substring("/sce_sys/".Length);
		if ((!(text == "param.json") && !(text == "pfs-region-hints.json")) || 1 == 0)
		{
			return EntryNames.NameToId.ContainsKey(text);
		}
		return true;
	}

	public ProsperoPs5InnerImageResult Build(IReadOnlyList<ProsperoPs5InnerFile> files)
	{
		return BuildCore(files, null, null);
	}

	public ProsperoPs5InnerImageResult Build(IReadOnlyList<ProsperoPs5InnerFile> files, IReadOnlyList<ProsperoPs5InnerDirectory> directories)
	{
		return BuildCore(files, directories, null);
	}

	public ProsperoPs5InnerImageResult BuildToFile(IReadOnlyList<ProsperoPs5InnerFile> files, string outputPath)
	{
		return BuildToFile(files, null, outputPath);
	}

	public ProsperoPs5InnerImageResult BuildToFile(IReadOnlyList<ProsperoPs5InnerFile> files, IReadOnlyList<ProsperoPs5InnerDirectory>? directories, string outputPath)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		string fullPath = Path.GetFullPath(outputPath);
		BuildFileIO.CreateDirectory(Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory());
		try
		{
			return BuildCore(files, directories, fullPath);
		}
		catch
		{
			try
			{
				if (File.Exists(fullPath))
				{
					File.Delete(fullPath);
				}
			}
			catch
			{
			}
			throw;
		}
	}

	private ProsperoPs5InnerImageResult BuildCore(IReadOnlyList<ProsperoPs5InnerFile> files, IReadOnlyList<ProsperoPs5InnerDirectory>? directories, string? outputPath, bool deferLayout = false)
	{
		ArgumentNullException.ThrowIfNull(files, "files");
		if (files.Count == 0)
		{
			throw new ArgumentException("At least one inner file is required.", "files");
		}
		_generatedRegionHints.Clear();
		_analyzedShuffleBlockCount = 0;
		ValidateRegionHintTargets(files);
		_cancellationToken.ThrowIfCancellationRequested();
		_log("Inner size planning: started.");
		long num = 0L;
		int num2 = -1;
		for (int i = 0; i < files.Count; i++)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			int num3;
			checked
			{
				num += files[i].Length;
				num3 = (int)unchecked(checked(unchecked((long)checked(i + 1)) * 100L) / files.Count);
			}
			if (num3 == 100 || num3 / 10 != num2 / 10)
			{
				num2 = num3;
				_log($"Inner size planning: {num3}% ({i + 1:N0}/{files.Count:N0} files).");
			}
		}
		_log("Inner size planning: complete.");
		_log($"Planning nwonly inner image: {files.Count:N0} files, {num:N0} uncompressed bytes.");
		if (_useReducedOodle)
		{
			_log("Using A53-compatible Oodle Reduced compression from " + ProsperoReducedKrakenEncoder.DescribeAvailability(_publishingToolsLibraryPath) + ".");
		}
		else if (_useBuiltInKraken)
		{
			_log("Using the built-in managed Kraken compressor; libScePubTools.dll is not required.");
		}
		else if (_krakenBackend == ProsperoKrakenBackend.Uncompressed)
		{
			_log("Kraken backend: uncompressed mode; kernel-facing blocks will be stored raw.");
		}
		if (_enableShufflePatternAnalysis)
		{
			if (!CompressKernelBlocks)
			{
				throw new InvalidOperationException("Automatic shuffle analysis requires an available Kraken compression backend.");
			}
			_log("Automatic shuffle analysis is enabled: all concrete patterns will be ranked during normal block compression.");
		}
		_log("Inode and AFID planning: started.");
		int lastPlanningPercent = 0;
		Dir dir = BuildTree(files, directories, ReportPlanningProgress);
		List<Dir> list = new List<Dir>();
		CollectDirsPreOrder(dir, list);
		uint num4 = 0u;
		uint superRootInode = num4++;
		uint inodeFltInode = num4++;
		uint aprFltInode = num4++;
		uint afidTableInode = num4++;
		int num5 = -1;
		for (int j = 0; j < list.Count; j++)
		{
			list[j].Inode = num4++;
			int num6 = ScaleProgress(j + 1, list.Count, 55, 60);
			if (num6 != num5)
			{
				num5 = num6;
				ReportPlanningProgress(num6, $"{j + 1:N0}/{list.Count:N0} directory inodes");
			}
		}
		List<Dir> list2 = new List<Dir>();
		CollectDirsPostOrder(dir, list2);
		List<FileNode> list3 = new List<FileNode>();
		int num7 = -1;
		foreach (Dir item in list2)
		{
			foreach (FileNode item2 in item.Files.OrderBy((FileNode f) => f.Name, StringComparer.Ordinal))
			{
				_cancellationToken.ThrowIfCancellationRequested();
				item2.Inode = num4++;
				list3.Add(item2);
				int num8 = ScaleProgress(list3.Count, files.Count, 60, 70);
				if (num8 != num7)
				{
					num7 = num8;
					ReportPlanningProgress(num8, $"{list3.Count:N0}/{files.Count:N0} file inodes");
				}
			}
		}
		ReportPlanningProgress(70, $"{list3.Count:N0} file inodes");
		List<FileNode> list4 = new List<FileNode>();
		int collectedAfidCandidates = 0;
		int lastAfidCollectionPercent = -1;
		Dir dir2 = dir.SubDirs.FirstOrDefault((Dir d) => d.Name == "sce_sys");
		if (dir2 != null)
		{
			List<FileNode> list5 = new List<FileNode>();
			CollectFilesPreOrder(dir2, list5, OnAfidCandidate);
			list4.AddRange(list5.OrderBy(SystemAfidRank).ThenBy((FileNode f) => f.FullPath, StringComparer.Ordinal));
		}
		CollectFilesEntryOrder(dir, dir2, list4, OnAfidCandidate);
		ReportPlanningProgress(82, $"{list4.Count:N0} AFID candidates");
		List<FileNode> list6 = list4.Where((FileNode file) => file.Length == 0).ToList();
		list4.RemoveAll((FileNode file) => file.Length == 0);
		List<FileNode> list7;
		_chunkOrdered = false;
		if (_explicitAfids == null && SourceHooks.DataChunk is { } dataChunk)
		{
			var keyed = list4.Select((FileNode f) => (f, c: dataChunk(f.FullPath.TrimStart('/')))).ToList();
			if (keyed.Any(k => k.c != 0))
			{
				list4 = keyed.OrderBy(k => k.c).Select(k => k.f).ToList();
				_chunkOrdered = true;
			}
		}
		if (_explicitAfids == null)
		{
			list7 = new List<FileNode>();
			long num9 = 0L;
			long num10 = -1L;
			int num11 = 0;
			bool flag = false;
			bool flag2 = true;
			int num12 = -1;
			for (int num13 = 0; num13 < list4.Count; num13++)
			{
				_cancellationToken.ThrowIfCancellationRequested();
				FileNode fileNode = list4[num13];
				bool flag3 = (fileNode.WholeBlockRaw = IsKeystone(fileNode.FullPath) || fileNode.IsExecutable);
				long num14 = num9 / 262144;
				if (num14 != num10)
				{
					num10 = num14;
					num11 = 0;
				}
				int num15 = ((num10 == 0L) ? 28 : 30);
				int num16 = ((flag2 || !(flag3 | flag)) ? 1 : 2);
				if (num11 + num16 > num15)
				{
					list7.Add(null);
					num9 = checked(num9 + 262144);
					num10 = num9 / 262144;
					num11 = 0;
				}
				checked
				{
					fileNode.Afid = (uint)list7.Count;
					list7.Add(fileNode);
					num9 += fileNode.Length;
				}
				num11 += num16;
				flag = flag3;
				flag2 = false;
				int num17 = ScaleProgress(num13 + 1, list4.Count, 82, 100);
				if (num17 == 100 || num17 != num12)
				{
					num12 = num17;
					ReportPlanningProgress(num17, $"{num13 + 1:N0}/{list4.Count:N0} AFIDs assigned");
				}
			}
		}
		else
		{
			Dictionary<string, uint> dictionary = new Dictionary<string, uint>(StringComparer.Ordinal);
			foreach (var (path, value) in _explicitAfids)
			{
				string text2 = NormalizeAfidPath(path);
				if (!dictionary.TryAdd(text2, value))
				{
					throw new InvalidDataException("The explicit AFID map contains duplicate path '" + text2 + "'.");
				}
			}
			if (dictionary.Count != list4.Count)
			{
				throw new InvalidDataException($"The explicit AFID map contains {dictionary.Count} paths but the inner image contains {list4.Count} files.");
			}
			uint num19 = 0u;
			int num20 = -1;
			for (int num21 = 0; num21 < list4.Count; num21++)
			{
				_cancellationToken.ThrowIfCancellationRequested();
				FileNode fileNode2 = list4[num21];
				if (!dictionary.TryGetValue(fileNode2.FullPath, out var value2))
				{
					throw new InvalidDataException("The explicit AFID map has no assignment for '" + fileNode2.FullPath + "'.");
				}
				fileNode2.Afid = value2;
				num19 = Math.Max(num19, value2);
				int num22 = ScaleProgress(num21 + 1, list4.Count, 82, 100);
				if (num22 == 100 || num22 != num20)
				{
					num20 = num22;
					ReportPlanningProgress(num22, $"{num21 + 1:N0}/{list4.Count:N0} explicit AFIDs assigned");
				}
			}
			if (list4.Count == 0)
			{
				list7 = new List<FileNode>();
			}
			else
			{
				if (num19 > 10000000)
				{
					throw new InvalidDataException($"The explicit AFID map requires slot {num19}, exceeding the supported {10000000u}-slot diagnostic limit.");
				}
				list7 = Enumerable.Repeat<FileNode>(null, checked((int)num19 + 1)).ToList();
				foreach (FileNode item3 in list4)
				{
					if (list7[(int)item3.Afid] != null)
					{
						throw new InvalidDataException($"The explicit AFID map assigns slot {item3.Afid} more than once.");
					}
					list7[(int)item3.Afid] = item3;
				}
			}
		}
		list4 = (from file in list7
			where file != null
			select (file)).ToList();
		uint num23 = checked((uint)list7.Count + 2);
		for (int num24 = 0; num24 < list6.Count; num24++)
		{
			list6[num24].Afid = checked(num23 + (uint)num24);
		}
		ReportPlanningProgress(100, $"{list4.Count:N0} data AFIDs planned");
		_log("Inode and AFID planning: complete.");
		_log($"AFID layout: {list4.Count:N0} data files, {list6.Count:N0} empty files, {Enumerable.Count(list7, (FileNode file) => file == null):N0} sparse slots.");
		long num25 = 0L;
		long num26 = 0L;
		InnerBlockDeduplicator innerBlockDeduplicator = new InnerBlockDeduplicator(CompressionCacheCapacityBytes);
		ProsperoCombinedWriteStream prosperoCombinedWriteStream = null;
		Stream stream = null;
		if (outputPath != null)
		{
			prosperoCombinedWriteStream = new ProsperoCombinedWriteStream(BuildFileIO.Open(outputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1048576, FileOptions.SequentialScan));
			stream = prosperoCombinedWriteStream;
		}
		long[] array = new long[list7.Count];
		List<ProsperoPs5SparseAfidHole> list8 = new List<ProsperoPs5SparseAfidHole>();
		long num27 = 0L;
		int num28 = 0;
		int num29 = -1;
		int coalescedBlockCount = 0;
		long coalescedBytes = 0L;
		int alignmentRelocatedExtentCount = 0;
		long alignmentRelocatedBytes = 0L;
		long alignmentBytesSaved = 0L;
		long num30 = 0L;
		long num31 = 0L;
		long num32 = 0L;
		using (_useReducedOodle ? ProsperoReducedKrakenEncoder.BeginCompressionSession() : null)
		{
			_log("Inner data compression and write: started.");
			_log(CompressKernelBlocks ? $"Compressing and writing AFID-ordered inner data with {_compressionMaxDegreeOfParallelism} {(_useBuiltInKraken ? "built-in Kraken" : "Oodle Reduced")} worker(s)..." : "Writing AFID-ordered inner data without Kraken compression...");
			try
			{
				for (int num33 = 0; num33 < list7.Count; num33++)
				{
					_cancellationToken.ThrowIfCancellationRequested();
					FileNode fileNode3 = list7[num33];
					array[num33] = num25;
					int num34;
					checked
					{
						if (fileNode3 == null)
						{
							list8.Add(new ProsperoPs5SparseAfidHole((uint)num33, num25, 262144L));
							num25 += 262144;
							continue;
						}
						fileNode3.LogicalOffset = num25;
						num25 += fileNode3.Length;
						if (fileNode3.Length >= 67108864)
						{
							_log($"  processing large file: {fileNode3.FullPath} ({fileNode3.Length:N0} bytes)");
						}
						fileNode3.SceSys = fileNode3.FullPath.StartsWith("/sce_sys/", StringComparison.Ordinal);
						fileNode3.WholeBlockRaw = IsKeystone(fileNode3.FullPath) || fileNode3.IsExecutable;
						if (stream != null)
						{
							if (fileNode3.WholeBlockRaw)
							{
								num26 = RoundUp(num26, 65536L);
							}
							fileNode3.OnDiskOffset = num26;
							stream.Position = num26;
							if (fileNode3.WholeBlockRaw)
							{
								fileNode3.StoreRaw = true;
								using Stream source = fileNode3.Source.OpenRead();
								fileNode3.PlaintextIntegrityBlocks = CopyToWithIntegrity(source, stream, fileNode3.Length);
								fileNode3.OnDiskSize = fileNode3.Length;
							}
							else if (!CompressKernelBlocks)
							{
								fileNode3.StoreRaw = true;
								IReadOnlyList<ProsperoInnerDataBlockChunk> readOnlyList = (fileNode3.CompressionBlocks = CompressToStream(fileNode3, stream, innerBlockDeduplicator));
								fileNode3.OnDiskOffset = readOnlyList[0].OnDiskOffset;
								fileNode3.OnDiskSize = ((IEnumerable<ProsperoInnerDataBlockChunk>)readOnlyList).Sum((Func<ProsperoInnerDataBlockChunk, long>)((ProsperoInnerDataBlockChunk block) => block.CompressedSize));
							}
							else
							{
								IReadOnlyList<ProsperoInnerDataBlockChunk> readOnlyList2 = CompressToStream(fileNode3, stream, innerBlockDeduplicator);
								fileNode3.StoreRaw = readOnlyList2.All((ProsperoInnerDataBlockChunk block) => block.IsStored);
								fileNode3.OnDiskOffset = readOnlyList2[0].OnDiskOffset;
								fileNode3.OnDiskSize = ((IEnumerable<ProsperoInnerDataBlockChunk>)readOnlyList2).Sum((Func<ProsperoInnerDataBlockChunk, long>)((ProsperoInnerDataBlockChunk block) => block.CompressedSize));
								fileNode3.CompressionBlocks = readOnlyList2;
							}
							num26 = stream.Position;
							if (fileNode3.WholeBlockRaw)
							{
								num26 = RoundUp(num26, 65536L);
							}
							fileNode3.OnDiskData = null;
							if (fileNode3.Source.SourcePath != null)
							{
								fileNode3.BufferedData = null;
							}
						}
						else
						{
							fileNode3.BufferedData = ReadAllBytes(fileNode3.Source);
							if (fileNode3.WholeBlockRaw)
							{
								fileNode3.StoreRaw = true;
								fileNode3.OnDiskData = fileNode3.BufferedData;
								fileNode3.PlaintextIntegrityBlocks = CapturePlaintextIntegrityBlocks(fileNode3.BufferedData, 262144);
							}
							else
							{
								using MemoryStream memoryStream = new MemoryStream();
								IReadOnlyList<ProsperoInnerDataBlockChunk> readOnlyList3 = CompressToStream(fileNode3, memoryStream, innerBlockDeduplicator, deduplicate: false);
								fileNode3.StoreRaw = readOnlyList3.All((ProsperoInnerDataBlockChunk block) => block.IsStored);
								fileNode3.OnDiskData = memoryStream.ToArray();
								fileNode3.OnDiskSize = fileNode3.OnDiskData.LongLength;
								fileNode3.CompressionBlocks = readOnlyList3;
							}
						}
						num28 = unchecked(num28 + 1);
						num27 += fileNode3.Length;
						num34 = ((num == 0L) ? 100 : ((int)Math.Min(100L, unchecked(checked(num27 * 100) / num))));
					}
					if (list4.Count <= 20 || num34 == 100 || num34 / 5 != num29 / 5 || fileNode3.Length >= 67108864)
					{
						num29 = num34;
						double value3 = ((fileNode3.Length == 0L) ? 1.0 : ((double)fileNode3.OnDiskSize / (double)fileNode3.Length));
						_log($"  data {num34,3}% ({num28:N0}/{list4.Count:N0}): {fileNode3.FullPath} -> {fileNode3.OnDiskSize:N0} bytes ({(fileNode3.StoreRaw ? "stored" : "Kraken")}, ratio {value3:P1})");
					}
				}
				foreach (FileNode item4 in list6)
				{
					item4.LogicalOffset = num25;
				}
			}
			finally
			{
				(long, long, long, long, long, long) statistics = innerBlockDeduplicator.CompressionCache.Statistics;
				innerBlockDeduplicator.CompressionCache.Clear();
				if (stream != null)
				{
					stream.SetLength(num26);
					stream.Dispose();
					num30 = prosperoCombinedWriteStream.InputWriteCount;
					num31 = prosperoCombinedWriteStream.PhysicalWriteCount;
					num32 = prosperoCombinedWriteStream.CombinedBytes;
					_log($"Large combined writes: {num30:N0} logical writes -> {num31:N0} physical writes ({num32:N0} buffered bytes, {4} MiB batches).");
				}
				_log($"Inner compression cache: {statistics.Item1:N0} reused block(s), {statistics.Item2:N0} miss(es), {statistics.Item4:N0} eviction(s), {statistics.Item3:N0} bypass(es); peak budget {ProsperoProgressReporter.FormatBytes(statistics.Item6)} / {ProsperoProgressReporter.FormatBytes(CompressionCacheCapacityBytes)}.");
			}
			long num35 = num26;
			PhysicalLayoutPlan physicalLayoutPlan = null;
			if (outputPath != null)
			{
				List<FileNode> padded = PlanU2cPads(list7, out int padCount, out int maxBefore, out int maxAfter);
				if (padCount > 0)
				{
					list7 = padded;
					num25 = 0L;
					list8.Clear();
					array = new long[list7.Count];
					for (int slot = 0; slot < list7.Count; slot++)
					{
						array[slot] = num25;
						if (list7[slot] == null)
						{
							list8.Add(new ProsperoPs5SparseAfidHole((uint)slot, num25, 262144L));
							num25 += 262144;
							continue;
						}
						list7[slot].Afid = (uint)slot;
						list7[slot].LogicalOffset = num25;
						num25 += list7[slot].Length;
					}
					uint emptyBase = checked((uint)list7.Count + 2);
					for (int e = 0; e < list6.Count; e++)
					{
						list6[e].Afid = checked(emptyBase + (uint)e);
						list6[e].LogicalOffset = num25;
					}
					_log($"NAPS: {padCount:N0} 256 KiB pad(s) keep a ublock at {NapsMaxEntriesPerUblock} block entries or fewer (at most {maxBefore} before, {maxAfter} after).");
				}
				_forceNoShare = maxAfter > NapsMaxEntriesPerUblock;
				if (_forceNoShare)
				{
					_log($"[WARN] Inner layout: a ublock still holds {maxAfter} block entries after the pads; every shared block is stored again.");
				}
				physicalLayoutPlan = SelectPhysicalLayout(list4, num25, num35, innerBlockDeduplicator);
				num26 = physicalLayoutPlan.End;
				if (physicalLayoutPlan.Name.Contains("coalescing", StringComparison.Ordinal))
				{
					coalescedBlockCount = physicalLayoutPlan.MovedCount;
					coalescedBytes = physicalLayoutPlan.MovedBytes;
				}
				if (physicalLayoutPlan.Name.Contains("alignment", StringComparison.Ordinal))
				{
					alignmentRelocatedExtentCount = physicalLayoutPlan.MovedCount;
					alignmentRelocatedBytes = physicalLayoutPlan.MovedBytes;
					alignmentBytesSaved = num35 - physicalLayoutPlan.End;
				}
			}
			_log("Inner data compression and write: complete.");
			long logicalDataBlocks = num25 / 262144 * 4;
			BuildDirents(dir);
			List<byte[]> list9 = BuildMetadataPayloads(list, list3, list7, list6, inodeFltInode, aprFltInode, afidTableInode, dir);
			_log($"Metadata tables prepared: {list.Count:N0} directories, {list3.Count:N0} file inodes, {list9.Count:N0} payloads.");
			List<ProsperoPs5MetaNode> nodes = BuildNodes(dir, list, list3, logicalDataBlocks, superRootInode, inodeFltInode, aprFltInode, afidTableInode, list9, out var ndblock, out var trailingMetadataBlocks);
			byte[] array2 = BuildMetadataPlaintext(nodes, list9, ndblock, trailingMetadataBlocks);
			byte[] image = BuildImage(list4, array2, num25, outputPath, num26, innerBlockDeduplicator, physicalLayoutPlan, num35, deferLayout, out Func<Stream> imageFactory, out long imageLength, out long blockInfoOnDisk, out long metadataOnDisk, out byte[] compressedMeta, out IReadOnlyList<ProsperoInnerMetaBlockChunk> metaBlocks);
			if (innerBlockDeduplicator.ReusedBlockCount != 0)
			{
				_log($"Inner block deduplication: reused {innerBlockDeduplicator.ReusedBlockCount:N0} blocks, omitted {innerBlockDeduplicator.ReusedBytes:N0} physical bytes.");
			}
			if (innerBlockDeduplicator.LayoutLimitedBlockCount != 0)
			{
				_log($"Inner block deduplication: stored {innerBlockDeduplicator.LayoutLimitedBlockCount:N0} repeated blocks separately " + "to preserve the one-byte NAPS U2C delta limit.");
			}
			_log($"Inner image assembled: {imageLength:N0} bytes, Ndblock={ndblock:N0}, metadata={array2.Length:N0}->{compressedMeta.Length:N0} bytes.");
			if (_enableShufflePatternAnalysis)
			{
				_log($"Automatic shuffle analysis: {_analyzedShuffleBlockCount:N0} block(s) evaluated, {_generatedRegionHints.Count:N0} non-identity range(s) selected.");
			}
			long metaBaseLogical = ndblock * 65536 - array2.Length;
			List<ProsperoPs5InnerPlacement> placements = list4.Select((FileNode f) => new ProsperoPs5InnerPlacement
			{
				Afid = f.Afid,
				OnDiskOffset = f.OnDiskOffset,
				LogicalOffset = f.LogicalOffset,
				OnDiskSize = f.OnDiskSize,
				UncompressedSize = f.Length,
				PlainData = (f.BufferedData ?? f.Source.Data ?? Array.Empty<byte>()),
				PlainDataPath = ((f.BufferedData == null) ? f.Source.SourcePath : null),
				StoreRaw = f.StoreRaw,
				CompressionBlocks = f.CompressionBlocks,
				PlaintextIntegrityBlocks = f.PlaintextIntegrityBlocks
			}).ToList();
			return new ProsperoPs5InnerImageResult
			{
				CompressionBlockSize = _compressionBlockSize,
				GeneratedCompressionRegionHints = _generatedRegionHints.ToArray(),
				AnalyzedShuffleBlockCount = _analyzedShuffleBlockCount,
				Image = image,
				ImagePath = outputPath,
				ImageStreamFactory = imageFactory,
				ImageLength = imageLength,
				MetadataPlaintext = array2,
				Nodes = nodes,
				Ndblock = ndblock,
				AfidLogicalOffsets = array,
				EmptyFileLogicalOffsets = list6.Select((FileNode file) => file.LogicalOffset).ToArray(),
				Placements = placements,
				SparseAfidHoles = list8,
				BlockInfoOnDiskOffset = blockInfoOnDisk,
				MetadataOnDiskOffset = metadataOnDisk,
				CompressedMetadata = compressedMeta,
				MetadataBlocks = metaBlocks,
				DataEndLogical = num25,
				MetaBaseLogical = metaBaseLogical,
				DeduplicatedBlockCount = innerBlockDeduplicator.ReusedBlockCount,
				DeduplicatedBytes = innerBlockDeduplicator.ReusedBytes,
				CoalescedBlockCount = coalescedBlockCount,
				CoalescedBytes = coalescedBytes,
				AlignmentRelocatedExtentCount = alignmentRelocatedExtentCount,
				AlignmentRelocatedBytes = alignmentRelocatedBytes,
				AlignmentBytesSaved = alignmentBytesSaved,
				PayloadInputWriteCount = num30,
				PayloadPhysicalWriteCount = num31,
				CombinedPayloadBytes = num32
			};
		}
		static string NormalizeAfidPath(string text3)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(text3, "path");
			string text4 = text3.Trim().Replace('\\', '/');
			if (!text4.StartsWith('/'))
			{
				return "/" + text4;
			}
			return text4;
		}
		void OnAfidCandidate(FileNode _)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			collectedAfidCandidates++;
			int num36 = ScaleProgress(collectedAfidCandidates, files.Count, 70, 82);
			if (num36 != lastAfidCollectionPercent)
			{
				lastAfidCollectionPercent = num36;
				ReportPlanningProgress(num36, $"{collectedAfidCandidates:N0}/{files.Count:N0} AFID candidates");
			}
		}
		void ReportPlanningProgress(int percentage, string detail)
		{
			percentage = Math.Clamp(percentage, 0, 100);
			if (percentage > lastPlanningPercent && (percentage >= 100 || percentage - lastPlanningPercent >= 5))
			{
				lastPlanningPercent = percentage;
				_log($"Inode and AFID planning: {percentage}% ({detail}).");
			}
		}
		static int SystemAfidRank(FileNode file)
		{
			if (IsKeystone(file.FullPath))
			{
				return 0;
			}
			if (file.IsExecutable)
			{
				return 1;
			}
			if (file.FullPath.Equals("/sce_sys/pfs-version.dat", StringComparison.Ordinal))
			{
				return 3;
			}
			return 2;
		}
	}

	private void ValidateRegionHintTargets(IReadOnlyList<ProsperoPs5InnerFile> files)
	{
		if (_regionHintsByPath.Count == 0)
		{
			return;
		}
		Dictionary<string, long> dictionary = files.ToDictionary((ProsperoPs5InnerFile file) => NormalizePackagePath(file.Path), (ProsperoPs5InnerFile file) => file.Length, StringComparer.OrdinalIgnoreCase);
		foreach (var (text2, readOnlyList2) in _regionHintsByPath)
		{
			if (!dictionary.TryGetValue(text2, out var value))
			{
				throw new InvalidDataException("Compression region hints target missing inner file '" + text2 + "'.");
			}
			long num = 0L;
			foreach (ProsperoPfsRegionHint item in readOnlyList2)
			{
				long num2 = checked(item.Offset + item.Length);
				if (item.Offset < num)
				{
					throw new InvalidDataException($"Region hints for '{text2}' overlap at 0x{item.Offset:X}.");
				}
				if (num2 > value)
				{
					throw new InvalidDataException($"Region hint [0x{item.Offset:X},0x{num2:X}) exceeds '{text2}' length 0x{value:X}.");
				}
				num = num2;
			}
		}
	}

	private Dir BuildTree(IReadOnlyList<ProsperoPs5InnerFile> files, IReadOnlyList<ProsperoPs5InnerDirectory>? directories, Action<int, string> reportProgress)
	{
		Dir dir = new Dir
		{
			Name = "uroot",
			FullPath = ""
		};
		Dictionary<string, Dir> dirLookup = new Dictionary<string, Dir>(StringComparer.Ordinal) { [""] = dir };
		int num = directories?.Count ?? 0;
		long namespaceEntryCount;
		long processedNamespaceEntries;
		int lastNamespacePercent;
		bool flag;
		checked
		{
			namespaceEntryCount = unchecked((long)num) + unchecked((long)files.Count);
			processedNamespaceEntries = 0L;
			lastNamespacePercent = -1;
			if (directories != null)
			{
				foreach (ProsperoPs5InnerDirectory directory in directories)
				{
					_cancellationToken.ThrowIfCancellationRequested();
					ArgumentException.ThrowIfNullOrWhiteSpace(directory.Path, "directory.Path");
					string text = directory.Path.Replace('\\', '/').Trim('/');
					if (text.Length != 0)
					{
						GetDir(text);
					}
					ReportNamespaceProgress();
				}
			}
			flag = false;
		}
		for (int i = 0; i < files.Count; i++)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			ProsperoPs5InnerFile prosperoPs5InnerFile = files[i];
			string text2 = prosperoPs5InnerFile.Path.Replace('\\', '/').TrimStart('/');
			string fullPath = "/" + text2;
			if (text2.Equals("eboot.bin", StringComparison.Ordinal))
			{
				flag = true;
			}
			int num2 = text2.LastIndexOf('/');
			string fullPath2 = ((num2 < 0) ? "" : text2.Substring(0, num2));
			string text4;
			if (num2 >= 0)
			{
				string text3 = text2;
				int num3 = num2 + 1;
				text4 = text3.Substring(num3, text3.Length - num3);
			}
			else
			{
				text4 = text2;
			}
			string name = text4;
			Dir dir2 = GetDir(fullPath2);
			dir2.Files.Add(new FileNode
			{
				Name = name,
				FullPath = fullPath,
				Source = prosperoPs5InnerFile,
				Length = prosperoPs5InnerFile.Length,
				IsExecutable = IsExecutableModule(prosperoPs5InnerFile),
				Parent = dir2
			});
			ReportNamespaceProgress();
		}
		if (!flag)
		{
			GetDir("data");
		}
		reportProgress(55, $"{namespaceEntryCount:N0} namespace entries");
		return dir;
		Dir GetDir(string text5)
		{
			if (dirLookup.TryGetValue(text5, out Dir value))
			{
				return value;
			}
			int num4 = text5.LastIndexOf('/');
			string fullPath3 = ((num4 <= 0) ? "" : text5.Substring(0, num4));
			int num5 = num4 + 1;
			string name2 = text5.Substring(num5, text5.Length - num5);
			Dir dir3 = GetDir(fullPath3);
			Dir dir4 = new Dir
			{
				Name = name2,
				FullPath = text5,
				Parent = dir3
			};
			dir3.SubDirs.Add(dir4);
			dirLookup[text5] = dir4;
			return dir4;
		}
		void ReportNamespaceProgress()
		{
			processedNamespaceEntries++;
			int num4 = ScaleProgress(processedNamespaceEntries, namespaceEntryCount, 0, 55);
			if (num4 != lastNamespacePercent)
			{
				lastNamespacePercent = num4;
				reportProgress(num4, $"{processedNamespaceEntries:N0}/{namespaceEntryCount:N0} namespace entries");
			}
		}
	}

	private static void CollectDirsPreOrder(Dir dir, List<Dir> outList)
	{
		outList.Add(dir);
		foreach (Dir item in dir.SubDirs.OrderBy((Dir d) => d.Name, StringComparer.Ordinal))
		{
			CollectDirsPreOrder(item, outList);
		}
	}

	private static void CollectDirsPostOrder(Dir dir, List<Dir> outList)
	{
		foreach (Dir item in dir.SubDirs.OrderBy((Dir d) => d.Name, StringComparer.Ordinal))
		{
			CollectDirsPostOrder(item, outList);
		}
		outList.Add(dir);
	}

	private static void CollectFilesPreOrder(Dir dir, List<FileNode> outList, Action<FileNode>? onFile = null)
	{
		foreach (FileNode item in dir.Files.OrderBy((FileNode f) => f.Name, StringComparer.Ordinal))
		{
			outList.Add(item);
			onFile?.Invoke(item);
		}
		foreach (Dir item2 in dir.SubDirs.OrderBy((Dir d) => d.Name, StringComparer.Ordinal))
		{
			CollectFilesPreOrder(item2, outList, onFile);
		}
	}

	private static void CollectFilesEntryOrder(Dir directory, Dir? excludedSubtree, List<FileNode> outList, Action<FileNode>? onFile = null)
	{
		foreach (var item3 in (from child in directory.SubDirs
			where child != excludedSubtree
			select ((string Name, Dir, FileNode))(Name: child.Name, child, null)).Concat(directory.Files.Select((FileNode file) => ((string Name, Dir, FileNode))(Name: file.Name, null, file))).OrderBy(((string Name, Dir, FileNode) entry) => entry.Name, StringComparer.Ordinal))
		{
			Dir item = item3.Item2;
			FileNode item2 = item3.Item3;
			if (item2 != null)
			{
				outList.Add(item2);
				onFile?.Invoke(item2);
			}
			else if (item != null)
			{
				CollectFilesEntryOrder(item, excludedSubtree, outList, onFile);
			}
		}
	}

	private static bool IsKeystone(string fullPath)
	{
		return string.Equals(fullPath, "/sce_sys/keystone", StringComparison.Ordinal);
	}

	private static bool IsExecutableModule(byte[] data)
	{
		if (data.Length < 4)
		{
			return false;
		}
		return (uint)(data[0] | (data[1] << 8) | (data[2] << 16) | (data[3] << 24)) == 4009038932u;
	}

	private static bool IsExecutableModule(ProsperoPs5InnerFile file)
	{
		byte[] data = file.Data;
		if (data != null)
		{
			return IsExecutableModule(data);
		}
		using Stream stream = file.OpenRead();
		Span<byte> buffer = stackalloc byte[4];
		if (stream.Read(buffer) < buffer.Length)
		{
			return false;
		}
		uint num = (uint)(buffer[0] | (buffer[1] << 8) | (buffer[2] << 16) | (buffer[3] << 24));
		return num == 4009038932u;
	}

	private static bool IsInputDataDisallowedForPfs(Stream source)
	{
		Span<byte> span = stackalloc byte[4];
		long position = source.Position;
		int i;
		int num2;
		for (i = 0; i < span.Length; i += num2)
		{
			int num = i;
			num2 = source.Read(span.Slice(num, span.Length - num));
			if (num2 == 0)
			{
				break;
			}
		}
		source.Position = position;
		if (i < span.Length)
		{
			return false;
		}
		switch (BinaryPrimitives.ReadUInt32LittleEndian(span))
		{
		case 4009038932u:
		case 490542415u:
		case 1129530960u:
		case 1179403647u:
			return true;
		default:
			return false;
		}
	}

	private IReadOnlyList<ProsperoInnerDataBlockChunk> CompressToStream(FileNode file, Stream destination, InnerBlockDeduplicator deduplicator, bool deduplicate = true)
	{
		deduplicator.CurrentChunk = _chunkOrdered && SourceHooks.DataChunk is { } dataChunkOf ? dataChunkOf(file.FullPath.TrimStart('/')) : -1;
		List<ProsperoInnerDataBlockChunk> blocks = new List<ProsperoInnerDataBlockChunk>();
		List<ProsperoInnerPlaintextIntegrityBlock> integrityBlocks = new List<ProsperoInnerPlaintextIntegrityBlock>();
		Stream source = file.Source.OpenRead();
		long remaining;
		long processed;
		int lastPercent;
		bool allowPfsCompression;
		IReadOnlyList<ProsperoPfsRegionHint> regionHints;
		int workers;
		try
		{
			remaining = file.Length;
			processed = 0L;
			lastPercent = -1;
			allowPfsCompression = _skipInputDataAllowedCheck || !IsInputDataDisallowedForPfs(source);
			IReadOnlyList<ProsperoPfsRegionHint> readOnlyList2;
			if (!allowPfsCompression)
			{
				IReadOnlyList<ProsperoPfsRegionHint> readOnlyList = Array.Empty<ProsperoPfsRegionHint>();
				readOnlyList2 = readOnlyList;
			}
			else
			{
				readOnlyList2 = GetRegionHints(file);
			}
			regionHints = readOnlyList2;
			workers = ((file.Length <= _compressionBlockSize) ? 1 : _compressionMaxDegreeOfParallelism);
			if (workers > 1 && file.Length >= 3L * (long)workers * _compressionBlockSize)
			{
				CompressPipelined();
				file.PlaintextIntegrityBlocks = integrityBlocks;
				return blocks;
			}
			byte[] array = ((workers == 1) ? ArrayPool<byte>.Shared.Rent(_compressionBlockSize) : null);
			Queue<Task<CompressedInnerBlock>> queue = new Queue<Task<CompressedInnerBlock>>(workers);
			try
			{
				while (remaining > 0)
				{
					_cancellationToken.ThrowIfCancellationRequested();
					int num;
					ProsperoPfsShufflePattern shufflePattern;
					bool explicitlyHinted;
					bool flag;
					byte[] array2;
					bool flag2;
					checked
					{
						num = (int)Math.Min(_compressionBlockSize, remaining);
						long inputOffset = file.Length - remaining;
						shufflePattern = ResolveShufflePattern(file, inputOffset, regionHints, num, out explicitlyHinted);
						if (!allowPfsCompression)
						{
							shufflePattern = ProsperoPfsShufflePattern.None;
						}
						flag = array == null;
						array2 = array ?? ArrayPool<byte>.Shared.Rent(_compressionBlockSize);
						flag2 = false;
					}
					try
					{
						int num2;
						for (int i = 0; i < num; i += num2)
						{
							_cancellationToken.ThrowIfCancellationRequested();
							num2 = source.Read(array2, i, num - i);
							if (num2 == 0)
							{
								throw new EndOfStreamException($"File '{file.FullPath}' ended after {processed + i:N0} of {file.Length:N0} bytes.");
							}
						}
						if (workers == 1)
						{
							WriteBlock(EncodeBlock(array2, num, pooled: false, shufflePattern, explicitlyHinted));
						}
						else
						{
							byte[] taskInput = array2;
							int taskCount = num;
							queue.Enqueue(Task.Run(() => EncodeBlock(taskInput, taskCount, pooled: true, shufflePattern, explicitlyHinted)));
							flag2 = true;
							if (queue.Count >= workers)
							{
								WriteBlock(queue.Dequeue().GetAwaiter().GetResult());
							}
						}
					}
					finally
					{
						if (flag && !flag2)
						{
							ArrayPool<byte>.Shared.Return(array2);
						}
					}
					remaining -= num;
				}
				while (queue.Count != 0)
				{
					_cancellationToken.ThrowIfCancellationRequested();
					WriteBlock(queue.Dequeue().GetAwaiter().GetResult());
				}
			}
			finally
			{
				while (queue.Count != 0)
				{
					try
					{
						ReturnBuffer(queue.Dequeue().GetAwaiter().GetResult());
					}
					catch
					{
					}
				}
				if (array != null)
				{
					ArrayPool<byte>.Shared.Return(array);
				}
			}
			file.PlaintextIntegrityBlocks = integrityBlocks;
			return blocks;
		}
		finally
		{
			if (source != null)
			{
				((IDisposable)source).Dispose();
			}
		}
		(ProsperoPfsShufflePattern Pattern, EncodedBlock? Encoded) AnalyzeShuffle(ReadOnlySpan<byte> input)
		{
			return ProsperoPfsShuffleAnalyzer.Analyze(input, _compressionLevel, _shufflePredictionCompressionLevel, EncodeKraken, _cancellationToken);
		}
		void CompressPipelined()
		{
			InnerCompressionBatch[] array3 = new InnerCompressionBatch[3];
			ParallelOptions parallel = new ParallelOptions
			{
				MaxDegreeOfParallelism = workers,
				CancellationToken = _cancellationToken
			};
			try
			{
				for (int j = 0; j < array3.Length; j++)
				{
					array3[j] = new InnerCompressionBatch(workers, _compressionBlockSize);
				}
				OrderedBatchPipeline.Run(array3, ReadBatch, CompressBatch, WriteBatch, _cancellationToken);
			}
			finally
			{
				InnerCompressionBatch[] array4 = array3;
				for (int k = 0; k < array4.Length; k++)
				{
					array4[k]?.Dispose();
				}
			}
			void CompressBatch(InnerCompressionBatch batch)
			{
				Parallel.For(0, batch.Count, parallel, (int num3) =>
				{
					batch.Results[num3] = EncodeBlock(batch.Raw[num3], batch.Lengths[num3], pooled: false, batch.Patterns[num3], batch.ExplicitlyHinted[num3]);
				});
			}
		}
		CompressedInnerBlock EncodeBlock(byte[] raw, int count, bool pooled, ProsperoPfsShufflePattern prosperoPfsShufflePattern, bool flag4)
		{
			bool flag3 = pooled;
			CompressedInnerBlock compressedInnerBlock2;
			try
			{
				_cancellationToken.ThrowIfCancellationRequested();
				ProsperoInnerPlaintextIntegrityBlock integrity = CapturePlaintextIntegrityBlock(raw.AsSpan(0, count));
				bool wasAnalyzed = allowPfsCompression && _enableShufflePatternAnalysis && !flag4 && count == _compressionBlockSize;
				if (!CompressKernelBlocks || !allowPfsCompression)
				{
					CompressedInnerBlock compressedInnerBlock = EncodeUncachedBlock(raw, count, prosperoPfsShufflePattern, wasAnalyzed, integrity);
					bool flag5 = pooled && compressedInnerBlock.Data == raw;
					if (flag5)
					{
						flag3 = false;
					}
					compressedInnerBlock2 = compressedInnerBlock with
					{
						ReturnDataToPool = flag5
					};
				}
				else
				{
					CompressionCacheKey key = CompressionCacheKey.Create(integrity, prosperoPfsShufflePattern, wasAnalyzed, allowPfsCompression);
					CompressedInnerBlock orAdd = deduplicator.CompressionCache.GetOrAdd(key, count, (bool retain) =>
					{
						CompressedInnerBlock compressedInnerBlock3 = EncodeUncachedBlock(raw, count, prosperoPfsShufflePattern, wasAnalyzed, integrity);
						if (retain)
						{
							if (compressedInnerBlock3.Data == raw)
							{
								compressedInnerBlock3 = compressedInnerBlock3 with
								{
									Data = raw.AsSpan(0, count).ToArray()
								};
							}
							return compressedInnerBlock3 with
							{
								CacheKey = key
							};
						}
						return compressedInnerBlock3 with
						{
							ReturnDataToPool = (pooled && compressedInnerBlock3.Data == raw)
						};
					}, _cancellationToken);
					if (orAdd.ReturnDataToPool)
					{
						flag3 = false;
					}
					compressedInnerBlock2 = orAdd;
				}
			}
			finally
			{
				if (flag3)
				{
					ArrayPool<byte>.Shared.Return(raw);
				}
			}
			return compressedInnerBlock2;
		}
		EncodedBlock? EncodeKraken(ReadOnlySpan<byte> input, int level)
		{
			if (SourceHooks.TryReuse(input, level, out EncodedBlock? reused))
			{
				return reused;
			}
			if (!_useBuiltInKraken)
			{
				return ProsperoReducedKrakenEncoder.EncodeBlock(input, level, _publishingToolsLibraryPath);
			}
			return OodleKrakenEncoder.EncodeBlock(input, useHuffmanArrays: true, level, allowSubLiterals: true, allowStoredHalves: true);
		}
		CompressedInnerBlock EncodeUncachedBlock(byte[] raw, int count, ProsperoPfsShufflePattern prosperoPfsShufflePattern, bool wasAnalyzed, ProsperoInnerPlaintextIntegrityBlock integrity)
		{
			ReadOnlySpan<byte> readOnlySpan = raw.AsSpan(0, count);
			byte[] array3 = null;
			EncodedBlock? encodedBlock;
			if (wasAnalyzed)
			{
				(prosperoPfsShufflePattern, encodedBlock) = AnalyzeShuffle(readOnlySpan);
			}
			else
			{
				if (ProsperoPfsShuffle.IsPredictive(prosperoPfsShufflePattern))
				{
					prosperoPfsShufflePattern = PredictShuffle(readOnlySpan, prosperoPfsShufflePattern);
				}
				if (readOnlySpan.Length != _compressionBlockSize || !ProsperoPfsShuffle.IsBlockLengthCompatible(prosperoPfsShufflePattern, readOnlySpan.Length))
				{
					prosperoPfsShufflePattern = ProsperoPfsShufflePattern.None;
				}
				array3 = ((prosperoPfsShufflePattern == ProsperoPfsShufflePattern.None) ? null : ProsperoPfsShuffle.ShufflePfsBlock(readOnlySpan, prosperoPfsShufflePattern));
				EncodedBlock? encodedBlock2;
				if (!(CompressKernelBlocks & allowPfsCompression))
				{
					encodedBlock2 = null;
				}
				else
				{
					byte[] array4 = array3;
					encodedBlock2 = EncodeKraken((array4 != null) ? ((ReadOnlySpan<byte>)array4) : readOnlySpan, _compressionLevel);
				}
				encodedBlock = encodedBlock2;
			}
			if (count > 256 && encodedBlock.HasValue && ProsperoCompressedPfsFileWriter.KeepSdkCompressedPayload(encodedBlock.Value.Payload.Length, count))
			{
				EncodedBlock value = encodedBlock.Value;
				return new CompressedInnerBlock(value.Payload, count, IsStored: false, value.MultiChunk, value.FirstChunkCompSize, value.BoundaryFlags, prosperoPfsShufflePattern, integrity, ReturnDataToPool: false, wasAnalyzed);
			}
			return new CompressedInnerBlock(array3 ?? raw, count, IsStored: true, MultiChunk: false, 0, (count > 131072) ? 204 : 12, prosperoPfsShufflePattern, integrity, ReturnDataToPool: false, wasAnalyzed);
		}
		ProsperoPfsShufflePattern PredictShuffle(ReadOnlySpan<byte> input, ProsperoPfsShufflePattern predictiveAlias)
		{
			if (!CompressKernelBlocks || _shufflePredictionCompressionLevel == 0 || input.Length != _compressionBlockSize)
			{
				return ProsperoPfsShufflePattern.None;
			}
			ProsperoPfsShufflePattern result = ProsperoPfsShufflePattern.None;
			int num3 = input.Length;
			ReadOnlySpan<ProsperoPfsShufflePattern> readOnlySpan = ProsperoPfsShuffle.PredictionCandidates(predictiveAlias);
			for (int j = 0; j < readOnlySpan.Length; j++)
			{
				ProsperoPfsShufflePattern prosperoPfsShufflePattern = readOnlySpan[j];
				if (ProsperoPfsShuffle.IsBlockLengthCompatible(prosperoPfsShufflePattern, input.Length))
				{
					_cancellationToken.ThrowIfCancellationRequested();
					byte[] array3 = ((prosperoPfsShufflePattern == ProsperoPfsShufflePattern.None) ? null : ProsperoPfsShuffle.ShufflePfsBlock(input, prosperoPfsShufflePattern));
					ReadOnlySpan<byte> input2 = ((array3 != null) ? ((ReadOnlySpan<byte>)array3) : input);
					int num4 = EncodeKraken(input2, _shufflePredictionCompressionLevel)?.Payload.Length ?? input.Length;
					if (num4 < num3)
					{
						num3 = num4;
						result = prosperoPfsShufflePattern;
					}
				}
			}
			return result;
		}
		bool ReadBatch(InnerCompressionBatch batch)
		{
			batch.Count = 0;
			int num3;
			for (; remaining > 0; remaining -= num3)
			{
				if (batch.Count >= workers)
				{
					break;
				}
				_cancellationToken.ThrowIfCancellationRequested();
				int count = batch.Count;
				num3 = (int)Math.Min(_compressionBlockSize, remaining);
				long num4 = file.Length - remaining;
				batch.Patterns[count] = ResolveShufflePattern(file, num4, regionHints, num3, out batch.ExplicitlyHinted[count]);
				if (!allowPfsCompression)
				{
					batch.Patterns[count] = ProsperoPfsShufflePattern.None;
				}
				int num5;
				for (int j = 0; j < num3; j += num5)
				{
					_cancellationToken.ThrowIfCancellationRequested();
					num5 = source.Read(batch.Raw[count], j, num3 - j);
					if (num5 == 0)
					{
						throw new EndOfStreamException($"File '{file.FullPath}' ended after {num4 + j:N0} of {file.Length:N0} bytes.");
					}
				}
				batch.Lengths[count] = num3;
				batch.Count++;
			}
			return batch.Count != 0;
		}
		static void ReturnBuffer(CompressedInnerBlock result)
		{
			if (result.ReturnDataToPool)
			{
				ArrayPool<byte>.Shared.Return(result.Data);
			}
		}
		void WriteBatch(InnerCompressionBatch batch)
		{
			for (int j = 0; j < batch.Count; j++)
			{
				WriteBlock(batch.Results[j]);
				batch.Results[j] = default;
			}
		}
		void WriteBlock(CompressedInnerBlock result)
		{
			try
			{
				_cancellationToken.ThrowIfCancellationRequested();
				int num3;
				if (result.CachedStoredSize != 0)
				{
					num3 = result.CachedStoredSize;
				}
				else
				{
					num3 = (result.IsStored ? result.UncompressedSize : result.Data.Length);
				}
				ProsperoInnerDataBlockChunk prosperoInnerDataBlockChunk = new ProsperoInnerDataBlockChunk(num3, result.UncompressedSize, result.IsStored, result.MultiChunk, result.FirstChunkCompressedSize, result.BoundaryFlags, -1L, result.ShufflePattern);
				long onDiskOffset;
				if (!deduplicate)
				{
					onDiskOffset = -1L;
					destination.Write(result.Data, 0, num3);
				}
				else if (SourceHooks.NoDedup || !deduplicator.TryReuse(prosperoInnerDataBlockChunk, result.Integrity, out onDiskOffset))
				{
					if (result.Data.Length < num3)
					{
						throw new InvalidDataException("Cached block has no canonical physical extent.");
					}
					onDiskOffset = destination.Position;
					destination.Write(result.Data, 0, num3);
					deduplicator.Remember(prosperoInnerDataBlockChunk, result.Integrity, onDiskOffset);
				}
				if (deduplicate && !SourceHooks.NoDedup && deduplicator.CurrentChunk < 0)
				{
					CompressionCacheKey? cacheKey = result.CacheKey;
					if (cacheKey.HasValue)
					{
						CompressionCacheKey valueOrDefault = cacheKey.GetValueOrDefault();
						deduplicator.CompressionCache.Compact(valueOrDefault, result with
						{
							Data = Array.Empty<byte>(),
							CachedStoredSize = num3,
							ReturnDataToPool = false
						});
					}
				}
				blocks.Add(prosperoInnerDataBlockChunk with
				{
					OnDiskOffset = onDiskOffset
				});
				integrityBlocks.Add(result.Integrity);
				if (result.WasAnalyzed)
				{
					RecordGeneratedRegionHint(file.FullPath, processed, result.UncompressedSize, result.ShufflePattern);
					_analyzedShuffleBlockCount++;
				}
				processed += result.UncompressedSize;
				if (file.Length >= 268435456)
				{
					int num4;
					checked
					{
						num4 = (int)unchecked(checked(processed * 100) / file.Length);
					}
					if (num4 == 100 || num4 / 10 != lastPercent / 10)
					{
						lastPercent = num4;
						_log($"    Kraken level {_compressionLevel}: {num4,3}% of {file.FullPath}");
					}
				}
			}
			finally
			{
				ReturnBuffer(result);
			}
		}
	}

	private void RecordGeneratedRegionHint(string path, long offset, long length, ProsperoPfsShufflePattern pattern)
	{
		if (pattern == ProsperoPfsShufflePattern.None)
		{
			return;
		}
		string text = NormalizePackagePath(path);
		if (_generatedRegionHints.Count != 0)
		{
			List<ProsperoPfsRegionHint> generatedRegionHints = _generatedRegionHints;
			ProsperoPfsRegionHint prosperoPfsRegionHint = generatedRegionHints[generatedRegionHints.Count - 1];
			if (prosperoPfsRegionHint.Path.Equals(text, StringComparison.OrdinalIgnoreCase) && prosperoPfsRegionHint.ShufflePattern == pattern && checked(prosperoPfsRegionHint.Offset + prosperoPfsRegionHint.Length) == offset)
			{
				List<ProsperoPfsRegionHint> generatedRegionHints2 = _generatedRegionHints;
				generatedRegionHints2[generatedRegionHints2.Count - 1] = prosperoPfsRegionHint with
				{
					Length = checked(prosperoPfsRegionHint.Length + length)
				};
				return;
			}
		}
		_generatedRegionHints.Add(new ProsperoPfsRegionHint
		{
			Path = text,
			Offset = offset,
			Length = length,
			ShufflePattern = pattern
		});
	}

	private IReadOnlyList<ProsperoPfsRegionHint> GetRegionHints(FileNode file)
	{
		if (!_regionHintsByPath.TryGetValue(NormalizePackagePath(file.FullPath), out IReadOnlyList<ProsperoPfsRegionHint> value))
		{
			return Array.Empty<ProsperoPfsRegionHint>();
		}
		long num = 0L;
		foreach (ProsperoPfsRegionHint item in value)
		{
			long num2 = checked(item.Offset + item.Length);
			if (item.Offset < num)
			{
				throw new InvalidDataException($"Region hints for '{file.FullPath}' overlap at 0x{item.Offset:X}.");
			}
			if (num2 > file.Length)
			{
				throw new InvalidDataException($"Region hint [0x{item.Offset:X},0x{num2:X}) exceeds '{file.FullPath}' length 0x{file.Length:X}.");
			}
			num = num2;
		}
		return value;
	}

	private ProsperoPfsShufflePattern ResolveShufflePattern(FileNode file, long inputOffset, IReadOnlyList<ProsperoPfsRegionHint> regionHints, int blockLength, out bool explicitlyHinted)
	{
		explicitlyHinted = false;
		if (!CompressKernelBlocks || file.WholeBlockRaw)
		{
			return ProsperoPfsShufflePattern.None;
		}
		bool flag = blockLength == _compressionBlockSize;
		ProsperoPfsShufflePattern prosperoPfsShufflePattern = (flag ? ((file.Source.ShufflePattern == ProsperoPfsShufflePattern.None) ? _preCompressionShufflePattern : file.Source.ShufflePattern) : ProsperoPfsShufflePattern.None);
		explicitlyHinted = prosperoPfsShufflePattern != ProsperoPfsShufflePattern.None;
		checked
		{
			long num = inputOffset + blockLength;
			foreach (ProsperoPfsRegionHint regionHint in regionHints)
			{
				long num2 = regionHint.Offset + regionHint.Length;
				if (num <= regionHint.Offset)
				{
					break;
				}
				if (inputOffset < num2)
				{
					explicitlyHinted = true;
					if (flag && inputOffset >= regionHint.Offset && num <= num2)
					{
						return regionHint.ShufflePattern;
					}
					return ProsperoPfsShufflePattern.None;
				}
			}
			return prosperoPfsShufflePattern;
		}
	}

	private AdaptiveDedupPlan CreateAdaptiveDedupPlan(IReadOnlyList<FileNode> files, long logicalDataEnd, IReadOnlySet<int> materializedCandidates)
	{
		Dictionary<InnerBlockDedupKey, long> dictionary = new Dictionary<InnerBlockDedupKey, long>();
		List<PlannedDedupFile> list = new List<PlannedDedupFile>(files.Count);
		List<DedupCandidate> list2 = new List<DedupCandidate>();
		long num = 0L;
		int num2 = 0;
		int num3 = 0;
		long num4 = 0L;
		foreach (FileNode file in files)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			if (file.WholeBlockRaw)
			{
				num = RoundUp(num, 65536L);
				long plannedOnDiskOffset = num;
				num = RoundUp(checked(num + file.Length), 65536L);
				list.Add(new PlannedDedupFile(file, plannedOnDiskOffset, Array.Empty<PlannedDedupBlock>()));
				continue;
			}
			if (file.CompressionBlocks.Count != file.PlaintextIntegrityBlocks.Count)
			{
				throw new InvalidDataException("File '" + file.FullPath + "' has inconsistent compression and integrity block counts.");
			}
			List<PlannedDedupBlock> list3 = new List<PlannedDedupBlock>(file.CompressionBlocks.Count);
			long num5 = file.LogicalOffset;
			int num6 = 0;
			for (int i = 0; i < file.CompressionBlocks.Count; i++)
			{
				ProsperoInnerDataBlockChunk prosperoInnerDataBlockChunk = file.CompressionBlocks[i];
				InnerBlockDedupKey key = InnerBlockDedupKey.Create(prosperoInnerDataBlockChunk, file.PlaintextIntegrityBlocks[i]);
				bool flag = dictionary.TryGetValue(key, out var value);
				int num7 = (flag ? num2++ : (-1));
				bool flag2 = !flag || materializedCandidates.Contains(num7);
				checked
				{
					long num8;
					if (flag2)
					{
						num8 = num;
						num += prosperoInnerDataBlockChunk.CompressedSize;
						if (!flag)
						{
							dictionary.Add(key, num8);
						}
					}
					else
					{
						num8 = value;
						list2.Add(new DedupCandidate(num7, num5, prosperoInnerDataBlockChunk.CompressedSize));
						num3 = unchecked(num3 + 1);
						num4 += prosperoInnerDataBlockChunk.CompressedSize;
					}
					list3.Add(new PlannedDedupBlock(prosperoInnerDataBlockChunk, num5, prosperoInnerDataBlockChunk.OnDiskOffset, num6, num8, flag2, num7));
					num5 += prosperoInnerDataBlockChunk.UncompressedSize;
					if (file.OnDiskData != null)
					{
						num6 += prosperoInnerDataBlockChunk.CompressedSize;
					}
				}
			}
			long plannedOnDiskOffset2 = ((list3.Count == 0) ? num : list3[0].PlannedOnDiskOffset);
			list.Add(new PlannedDedupFile(file, plannedOnDiskOffset2, list3));
		}
		NapsFilePlacement[] array = list.Select((PlannedDedupFile planned) => new NapsFilePlacement
		{
			OnDiskOffset = planned.PlannedOnDiskOffset,
			LogicalOffset = planned.File.LogicalOffset,
			OnDiskSize = planned.File.OnDiskSize,
			UncompressedSize = planned.File.Length,
			StoreRaw = planned.File.StoreRaw,
			CompressedKde = 2,
			CompressionBlocks = ((planned.Blocks.Count == 0) ? Array.Empty<ProsperoInnerDataBlockChunk>() : planned.Blocks.Select((PlannedDedupBlock block) => block.SourceChunk with
			{
				OnDiskOffset = block.PlannedOnDiskOffset
			}).ToArray())
		}).ToArray();
		List<NapsCblockPlanEntry> blocks = (from block in ProsperoNapsLayoutBuilder.DeriveDataRegionBlocks(shuffleIndexes: BuildCapacityShuffleIndexes(array), files: array, runStartOnDiskOffsets: Array.Empty<long>())
			orderby block.LogicalOffset
			select block).ToList();
		int numUBlocks = AppendDedupCapacityTail(blocks, logicalDataEnd, num);
		IReadOnlyList<NapsU2cCapacity> capacity = ProsperoNapsLayoutBuilder.MeasureU2cCapacity(blocks, numUBlocks);
		return new AdaptiveDedupPlan
		{
			Files = list,
			EnabledCandidates = list2,
			Capacity = capacity,
			EndOffset = num,
			ReusedBlockCount = num3,
			ReusedBytes = num4
		};
	}

	private AdaptiveDedupPlan OptimizeAdaptiveDedupPlan(IReadOnlyList<FileNode> files, long logicalDataEnd)
	{
		HashSet<int> hashSet = new HashSet<int>();
		AdaptiveDedupPlan adaptiveDedupPlan = CreateAdaptiveDedupPlan(files, logicalDataEnd, hashSet);
		NapsU2cCapacity[] array = adaptiveDedupPlan.Capacity.Where((NapsU2cCapacity group) => group.MaximumDelta > 255).ToArray();
		if (array.Length == 0 && !_forceNoShare)
		{
			return adaptiveDedupPlan;
		}
		hashSet.UnionWith(adaptiveDedupPlan.EnabledCandidates.Select((DedupCandidate candidate) => candidate.Id));
		_log(_forceNoShare
			? $"[WARN] Inner layout: all {hashSet.Count:N0} shared blocks are stored again, the package is built without deduplication."
			: $"[WARN] Inner layout: shared blocks overflow {array.Length:N0} NAPS U2C group(s); all {hashSet.Count:N0} shared blocks are stored again, the package is built without deduplication.");
		adaptiveDedupPlan = CreateAdaptiveDedupPlan(files, logicalDataEnd, hashSet);
		array = adaptiveDedupPlan.Capacity.Where((NapsU2cCapacity group) => group.MaximumDelta > 255).ToArray();
		if (array.Length == 0)
		{
			return adaptiveDedupPlan;
		}
		string text = string.Join(", ", array.Select((NapsU2cCapacity group) => $"group {group.GroupIndex}: {group.MaximumDelta}"));
		throw new NotSupportedException("The NAPS U2C layout exceeds its single-byte delta capacity even with no remaining deduplication candidates (" + text + ").");
	}

	private List<FileNode> PlanU2cPads(List<FileNode> slots, out int padCount, out int maxBefore, out int maxAfter)
	{
		List<FileNode> files = slots.Where((FileNode f) => f != null && f.Length > 0).ToList();
		NapsFilePlacement[] placements = files.Select((FileNode file) => new NapsFilePlacement
		{
			OnDiskOffset = file.OnDiskOffset,
			LogicalOffset = file.LogicalOffset,
			OnDiskSize = file.OnDiskSize,
			UncompressedSize = file.Length,
			StoreRaw = file.StoreRaw,
			CompressedKde = 2,
			CompressionBlocks = file.CompressionBlocks
		}).ToArray();
		List<NapsCblockPlanEntry> blocks = ProsperoNapsLayoutBuilder.DeriveDataRegionBlocks(placements, Array.Empty<long>(), BuildCapacityShuffleIndexes(placements))
			.OrderBy((NapsCblockPlanEntry b) => b.LogicalOffset).ToList();
		int[] costs = ProsperoNapsLayoutBuilder.EntryCosts(blocks);
		var perFile = new Dictionary<FileNode, List<(long Logical, int Cost)>>();
		int bi = 0;
		foreach (FileNode file in files.OrderBy((FileNode f) => f.LogicalOffset))
		{
			var own = new List<(long, int)>();
			while (bi < blocks.Count && blocks[bi].LogicalOffset < file.LogicalOffset)
			{
				bi++;
			}
			while (bi < blocks.Count && blocks[bi].LogicalOffset < file.LogicalOffset + file.Length)
			{
				own.Add((blocks[bi].LogicalOffset, costs[bi]));
				bi++;
			}
			perFile[file] = own;
		}
		int Count(Func<FileNode, long> shiftOf, out int worst)
		{
			var count = new Dictionary<long, int>();
			foreach (var (file, own) in perFile)
			{
				long shift = shiftOf(file);
				foreach (var (logical, cost) in own)
				{
					long u = (logical + shift) >> 18;
					count[u] = count.GetValueOrDefault(u) + cost;
				}
			}
			worst = count.Count == 0 ? 0 : count.Values.Max();
			return count.Values.Count((int c) => c > NapsMaxEntriesPerUblock);
		}
		Count((FileNode _) => 0L, out maxBefore);
		padCount = 0;
		maxAfter = maxBefore;
		if (maxBefore <= NapsMaxEntriesPerUblock)
		{
			return slots;
		}
		var result = new List<FileNode>(slots.Count + 64);
		var shiftOfFile = new Dictionary<FileNode, long>();
		var used = new Dictionary<long, int>();
		long shiftNow = 0L;
		foreach (FileNode slot in slots)
		{
			if (slot == null || slot.Length == 0 || !perFile.TryGetValue(slot, out var own))
			{
				result.Add(slot);
				continue;
			}
			long start = slot.LogicalOffset + shiftNow;
			long u0 = start >> 18;
			int here = own.Where(((long Logical, int Cost) r) => ((r.Logical + shiftNow) >> 18) == u0).Sum(((long Logical, int Cost) r) => r.Cost);
			if (used.GetValueOrDefault(u0) + here > NapsMaxEntriesPerUblock && (start & 0x3FFFF) != 0)
			{
				result.Add(null);
				shiftNow += 262144;
				padCount++;
			}
			shiftOfFile[slot] = shiftNow;
			foreach (var (logical, cost) in own)
			{
				long u = (logical + shiftNow) >> 18;
				used[u] = used.GetValueOrDefault(u) + cost;
			}
			result.Add(slot);
		}
		Count((FileNode f) => shiftOfFile.GetValueOrDefault(f), out maxAfter);
		return padCount > 0 ? result : slots;
	}

	private IReadOnlyList<NapsU2cCapacity> MeasureCurrentDataU2cCapacity(IReadOnlyList<FileNode> files, long logicalDataEnd, long physicalDataEnd)
	{
		NapsFilePlacement[] array = files.Select((FileNode file) => new NapsFilePlacement
		{
			OnDiskOffset = file.OnDiskOffset,
			LogicalOffset = file.LogicalOffset,
			OnDiskSize = file.OnDiskSize,
			UncompressedSize = file.Length,
			StoreRaw = file.StoreRaw,
			CompressedKde = 2,
			CompressionBlocks = file.CompressionBlocks
		}).ToArray();
		List<NapsCblockPlanEntry> blocks = (from block in ProsperoNapsLayoutBuilder.DeriveDataRegionBlocks(shuffleIndexes: BuildCapacityShuffleIndexes(array), files: array, runStartOnDiskOffsets: Array.Empty<long>())
			orderby block.LogicalOffset
			select block).ToList();
		int numUBlocks = AppendDedupCapacityTail(blocks, logicalDataEnd, physicalDataEnd);
		return ProsperoNapsLayoutBuilder.MeasureU2cCapacity(blocks, numUBlocks);
	}

	private static int AppendDedupCapacityTail(List<NapsCblockPlanEntry> blocks, long logicalDataEnd, long physicalDataEnd)
	{
		checked
		{
			for (int i = 0; i < 16; i = unchecked(i + 1))
			{
				blocks.Add(new NapsCblockPlanEntry
				{
					StartRun = (i == 0),
					OnDiskOffset = physicalDataEnd,
					LogicalOffset = logicalDataEnd + unchecked((long)i) * 262144L,
					EvenChunkCompressedLength = 8L,
					StreamLength = 16L,
					Even = 1,
					Odd = 1
				});
			}
			long num = logicalDataEnd + 4194304;
			blocks.Add(new NapsCblockPlanEntry
			{
				StartRun = true,
				OnDiskOffset = physicalDataEnd,
				LogicalOffset = num,
				EvenChunkCompressedLength = 1L,
				StreamLength = 0L,
				Terminator = true
			});
			return (int)Math.Max(1L, unchecked(checked(num + 262144 - 1) / 262144) + 1);
		}
	}

	private static IReadOnlyDictionary<ProsperoPfsShufflePattern, byte> BuildCapacityShuffleIndexes(IReadOnlyList<NapsFilePlacement> placements)
	{
		ProsperoPfsShufflePattern[] array = (from pattern in (from block in placements.SelectMany((NapsFilePlacement placement) => placement.CompressionBlocks)
				select block.ShufflePattern into pattern
				where pattern != ProsperoPfsShufflePattern.None
				select pattern).Distinct()
			orderby pattern
			select pattern).ToArray();
		if (array.Length == 0)
		{
			return new Dictionary<ProsperoPfsShufflePattern, byte>();
		}
		return new ProsperoPfsShufflePattern[1].Concat(array).Select((ProsperoPfsShufflePattern pattern, int index) => (pattern: pattern, index: checked((byte)index))).ToDictionary(((ProsperoPfsShufflePattern pattern, byte index) item) => item.pattern, ((ProsperoPfsShufflePattern pattern, byte index) item) => item.index);
	}

	private void ApplyAdaptiveDedupPlanToMemory(MemoryStream destination, AdaptiveDedupPlan plan)
	{
		destination.SetLength(plan.EndOffset);
		foreach (PlannedDedupFile file2 in plan.Files)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			FileNode file = file2.File;
			if (file.OnDiskData == null)
			{
				throw new InvalidOperationException("The in-memory assembler cannot materialize '" + file.FullPath + "'.");
			}
			if (file.WholeBlockRaw)
			{
				destination.Position = file2.PlannedOnDiskOffset;
				destination.Write(file.OnDiskData);
				continue;
			}
			foreach (PlannedDedupBlock block in file2.Blocks)
			{
				if (block.Materialize)
				{
					destination.Position = block.PlannedOnDiskOffset;
					destination.Write(file.OnDiskData.AsSpan(block.SourceDataOffset, block.SourceChunk.CompressedSize));
				}
			}
		}
		ApplyAdaptiveDedupOffsets(plan);
	}

	private static void ApplyAdaptiveDedupOffsets(AdaptiveDedupPlan plan)
	{
		foreach (PlannedDedupFile file2 in plan.Files)
		{
			FileNode file = file2.File;
			file.OnDiskOffset = file2.PlannedOnDiskOffset;
			if (file.WholeBlockRaw)
			{
				file.OnDiskSize = file.Length;
				continue;
			}
			file.CompressionBlocks = file2.Blocks.Select((PlannedDedupBlock block) => block.SourceChunk with
			{
				OnDiskOffset = block.PlannedOnDiskOffset
			}).ToArray();
			file.OnDiskOffset = ((file.CompressionBlocks.Count == 0) ? file2.PlannedOnDiskOffset : file.CompressionBlocks[0].OnDiskOffset);
			file.OnDiskSize = ((IEnumerable<ProsperoInnerDataBlockChunk>)file.CompressionBlocks).Sum((Func<ProsperoInnerDataBlockChunk, long>)((ProsperoInnerDataBlockChunk block) => block.CompressedSize));
		}
	}

	private byte[] ReadAllBytes(ProsperoPs5InnerFile file)
	{
		byte[] data = file.Data;
		if (data != null)
		{
			return data;
		}
		if (file.Length > int.MaxValue)
		{
			throw new IOException($"File '{file.Path}' is too large to buffer ({file.Length:N0} bytes).");
		}
		byte[] array = new byte[checked((int)file.Length)];
		using Stream stream = file.OpenRead();
		int num;
		for (int i = 0; i < array.Length; i += num)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			num = stream.Read(array, i, Math.Min(1048576, array.Length - i));
			if (num == 0)
			{
				throw new EndOfStreamException($"File '{file.Path}' ended after {i:N0} of {array.Length:N0} bytes.");
			}
		}
		return array;
	}

	private IReadOnlyList<ProsperoInnerPlaintextIntegrityBlock> CopyToWithIntegrity(Stream source, Stream destination, long length)
	{
		List<ProsperoInnerPlaintextIntegrityBlock> list = new List<ProsperoInnerPlaintextIntegrityBlock>();
		byte[] array = new byte[262144];
		long num = length;
		while (num != 0L)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			int num2 = checked((int)Math.Min(array.Length, num));
			int num3;
			for (int i = 0; i < num2; i += num3)
			{
				_cancellationToken.ThrowIfCancellationRequested();
				num3 = source.Read(array, i, num2 - i);
				if (num3 == 0)
				{
					throw new EndOfStreamException($"Plaintext source ended with {num:N0} bytes remaining.");
				}
			}
			ReadOnlySpan<byte> readOnlySpan = array.AsSpan(0, num2);
			list.Add(CapturePlaintextIntegrityBlock(readOnlySpan));
			destination.Write(readOnlySpan);
			num -= num2;
		}
		return list;
	}

	private static IReadOnlyList<ProsperoInnerPlaintextIntegrityBlock> CapturePlaintextIntegrityBlocks(ReadOnlySpan<byte> plaintext, int blockSize)
	{
		List<ProsperoInnerPlaintextIntegrityBlock> list = new List<ProsperoInnerPlaintextIntegrityBlock>();
		int num;
		for (int i = 0; i < plaintext.Length; i += num)
		{
			num = Math.Min(blockSize, plaintext.Length - i);
			list.Add(CapturePlaintextIntegrityBlock(plaintext.Slice(i, num)));
		}
		return list;
	}

	private static ProsperoInnerPlaintextIntegrityBlock CapturePlaintextIntegrityBlock(ReadOnlySpan<byte> plaintext)
	{
		byte[] digest = ProsperoSha3.HashData(plaintext);
		ProsperoNapsMeta.ComputeInputReductions(plaintext, out var inputChecksum, out var rollingHash);
		return new ProsperoInnerPlaintextIntegrityBlock(plaintext.Length, digest, inputChecksum, rollingHash);
	}

	private void CopyToWithCancellation(Stream source, Stream destination)
	{
		byte[] array = new byte[1048576];
		while (true)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			int num = source.Read(array, 0, array.Length);
			if (num != 0)
			{
				destination.Write(array, 0, num);
				continue;
			}
			break;
		}
	}

	private static void BuildDirents(Dir uroot)
	{
		BuildDirentsRecursive(uroot, isUroot: true);
	}

	private static void BuildDirentsRecursive(Dir dir, bool isUroot)
	{
		dir.Dirents.Clear();
		dir.Dirents.Add(new PfsDirent
		{
			Name = ".",
			InodeNumber = dir.Inode,
			Type = DirentType.Dot
		});
		uint inodeNumber = dir.Parent?.Inode ?? dir.Inode;
		dir.Dirents.Add(new PfsDirent
		{
			Name = "..",
			InodeNumber = inodeNumber,
			Type = DirentType.DotDot
		});
		foreach (Dir item in dir.SubDirs.OrderBy((Dir d) => d.Name, StringComparer.Ordinal))
		{
			dir.Dirents.Add(new PfsDirent
			{
				Name = item.Name,
				InodeNumber = item.Inode,
				Type = DirentType.Directory
			});
		}
		foreach (FileNode item2 in dir.Files.OrderBy((FileNode f) => f.Name, StringComparer.Ordinal))
		{
			dir.Dirents.Add(new PfsDirent
			{
				Name = item2.Name,
				InodeNumber = item2.Inode,
				Type = DirentType.File
			});
		}
		int num = 0;
		Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.Ordinal);
		for (int num2 = 0; num2 < dir.Dirents.Count; num2++)
		{
			PfsDirent pfsDirent = dir.Dirents[num2];
			int num3 = num % 65536;
			int num4 = 65536 - num3;
			checked
			{
				if (num3 != 0 && pfsDirent.EntSize > num4)
				{
					if (num2 == 0)
					{
						throw new InvalidDataException("The first directory entry exceeds one block.");
					}
					dir.Dirents[unchecked(num2 - 1)].EntSize = dir.Dirents[num2 - 1].EntSize + num4;
					num += num4;
				}
				dictionary[pfsDirent.Name] = num;
				num += pfsDirent.EntSize;
			}
		}
		foreach (Dir subDir in dir.SubDirs)
		{
			subDir.DirentOffsetInParent = dictionary[subDir.Name];
		}
		foreach (FileNode file in dir.Files)
		{
			file.DirentOffsetInParent = dictionary[file.Name];
		}
		foreach (Dir item3 in dir.SubDirs.OrderBy((Dir d) => d.Name, StringComparer.Ordinal))
		{
			BuildDirentsRecursive(item3, isUroot: false);
		}
	}

	private List<ProsperoPs5MetaNode> BuildNodes(Dir uroot, List<Dir> dirsPreOrder, List<FileNode> fileNodes, long logicalDataBlocks, uint superRootInode, uint inodeFltInode, uint aprFltInode, uint afidTableInode, IReadOnlyList<byte[]> metadataPayloads, out long ndblock, out int trailingMetadataBlocks)
	{
		if (metadataPayloads.Count != 4 + dirsPreOrder.Count)
		{
			throw new InvalidDataException("Inner metadata payload count does not match the filesystem tree.");
		}
		int num = ((IEnumerable<byte[]>)metadataPayloads).Sum((Func<byte[], int>)PayloadBlocks);
		int num2 = checked(4 + dirsPreOrder.Count + fileNodes.Count + 390 - 1) / 390;
		int num3;
		int num4;
		checked
		{
			num3 = 1 + num2 + num;
			num4 = (num3 + 1) & -2;
		}
		trailingMetadataBlocks = num4 - num3;
		long num5 = logicalDataBlocks + 64;
		long num6 = (num5 + 1 + num2) * 65536;
		ndblock = num5 + num4;
		long[] array = new long[metadataPayloads.Count];
		long num7 = num6;
		for (int i = 0; i < metadataPayloads.Count; i++)
		{
			array[i] = num7;
			checked
			{
				num7 += unchecked((long)PayloadBlocks(metadataPayloads[i])) * 65536L;
			}
		}
		List<ProsperoPs5MetaNode> list = new List<ProsperoPs5MetaNode>();
		list.Add(new ProsperoPs5MetaNode
		{
			Name = "",
			Inode = superRootInode,
			IsDirectory = true,
			Mode = 16749,
			Nlink = 1,
			Flags = 131088u,
			Size = (long)PayloadBlocks(metadataPayloads[0]) * 65536L,
			LogicalOffset = (ulong)array[0],
			ParentInode = -1,
			DirentOffset = -1
		});
		list.Add(MetaFileNode(inodeFltInode, (ulong)array[1], metadataPayloads[1].LongLength, 131088u, "inode_flat_path_table"));
		list.Add(MetaFileNode(aprFltInode, (ulong)array[2], metadataPayloads[2].LongLength, 131088u, "apr_flat_path_table"));
		list.Add(MetaFileNode(afidTableInode, (ulong)array[3], metadataPayloads[3].LongLength, 131088u, "afid_to_ino_table"));
		for (int j = 0; j < dirsPreOrder.Count; j++)
		{
			Dir dir = dirsPreOrder[j];
			bool flag = dir == uroot;
			bool flag2 = dir.FullPath.Equals("sce_sys", StringComparison.Ordinal) || dir.FullPath.StartsWith("sce_sys/", StringComparison.Ordinal);
			list.Add(new ProsperoPs5MetaNode
			{
				Name = dir.Name,
				FullPath = dir.FullPath,
				Inode = dir.Inode,
				IsDirectory = true,
				Mode = (ushort)((flag || !flag2) ? 16749u : 16744u),
				Nlink = (ushort)((uint)(2 + dir.SubDirs.Count) + (flag ? 1u : 0u)),
				Flags = ((flag || !flag2) ? 16u : 131088u),
				Size = (long)PayloadBlocks(metadataPayloads[4 + j]) * 65536L,
				LogicalOffset = (ulong)array[4 + j],
				ParentInode = (flag ? (-1) : ((int)dir.Parent.Inode)),
				DirentOffset = (flag ? (-1) : dir.DirentOffsetInParent)
			});
		}
		foreach (FileNode fileNode in fileNodes)
		{
			bool flag3 = fileNode.FullPath.StartsWith("/sce_sys/", StringComparison.Ordinal);
			bool isExecutable = fileNode.IsExecutable;
			list.Add(new ProsperoPs5MetaNode
			{
				Name = fileNode.Name,
				FullPath = fileNode.FullPath,
				Inode = fileNode.Inode,
				IsDirectory = false,
				Mode = (ushort)(flag3 ? 33128u : 33133u),
				Nlink = 1,
				Flags = (uint)(0x10 | (isExecutable ? 64 : 32) | (flag3 ? 131072 : 0)),
				Afid = fileNode.Afid,
				Size = fileNode.Length,
				LogicalOffset = (ulong)fileNode.LogicalOffset,
				ParentInode = (int)fileNode.Parent.Inode,
				DirentOffset = fileNode.DirentOffsetInParent
			});
		}
		return list.OrderBy((ProsperoPs5MetaNode n) => n.Inode).ToList();
		static int PayloadBlocks(byte[] payload)
		{
			return Math.Max(1, checked(payload.Length + 65536 - 1) / 65536);
		}
	}

	private ProsperoPs5MetaNode MetaFileNode(uint inode, ulong logOff, long size, uint flags, string name = "")
	{
		return new ProsperoPs5MetaNode
		{
			Name = name,
			Inode = inode,
			IsDirectory = false,
			Mode = 33133,
			Nlink = 1,
			Flags = flags,
			Size = size,
			LogicalOffset = logOff,
			ParentInode = -1,
			DirentOffset = -1
		};
	}

	private static long RoundUp(long value, long granularity)
	{
		return (value + granularity - 1) / granularity * granularity;
	}

	private static int ScaleProgress(long completed, long total, int start, int end)
	{
		if (total <= 0)
		{
			return end;
		}
		completed = Math.Clamp(completed, 0L, total);
		long num = completed * (end - start) / total;
		if (completed > 0 && num == 0L && end > start)
		{
			num = 1L;
		}
		return checked(start + (int)num);
	}

	private List<byte[]> BuildMetadataPayloads(List<Dir> dirsPreOrder, List<FileNode> fileNodes, IReadOnlyList<FileNode?> afidSlots, IReadOnlyList<FileNode> emptyFiles, uint inodeFltInode, uint aprFltInode, uint afidTableInode, Dir uroot)
	{
		List<ProsperoPs5FlatPathTable.Entry> inodeFlt = new List<ProsperoPs5FlatPathTable.Entry>();
		List<ProsperoPs5FlatPathTable.Entry> aprFlt = new List<ProsperoPs5FlatPathTable.Entry>();
		foreach (Dir item3 in dirsPreOrder)
		{
			if (item3 != uroot)
			{
				bool subtreeApr = !item3.FullPath.Equals("sce_sys", StringComparison.Ordinal) && !item3.FullPath.StartsWith("sce_sys/", StringComparison.Ordinal);
				FI(item3.FullPath, item3.Inode, dir: true, subtreeApr, 0u);
			}
		}
		foreach (FileNode fileNode in fileNodes)
		{
			bool flag = !fileNode.FullPath.StartsWith("/sce_sys/", StringComparison.Ordinal);
			FI(fileNode.FullPath, fileNode.Inode, dir: false, flag, fileNode.Afid, fileNode.Length == 0);
			if (flag)
			{
				FA(fileNode.FullPath, fileNode.Length, fileNode.Afid);
			}
		}
		byte[] item = ProsperoPs5FlatPathTable.ToBytes(inodeFlt);
		byte[] item2 = ProsperoPs5FlatPathTable.ToBytes(aprFlt);
		int num = checked(afidSlots.Count + 2 + emptyFiles.Count);
		List<int> list = new List<int>(num + 1) { num };
		checked
		{
			foreach (FileNode afidSlot in afidSlots)
			{
				list.Add((afidSlot == null) ? (-1) : ((int)afidSlot.Inode));
			}
			list.Add(-1);
			list.Add(-1);
			foreach (FileNode emptyFile in emptyFiles)
			{
				list.Add((int)emptyFile.Inode);
			}
		}
		byte[] array = new byte[list.Count * 4];
		for (int i = 0; i < list.Count; i++)
		{
			BitConverter.GetBytes(list[i]).CopyTo(array, i * 4);
		}
		List<byte[]> list2 = new List<byte[]>
		{
			DirentBytes(SuperRootDirents(inodeFltInode, aprFltInode, afidTableInode, uroot.Inode)),
			item,
			item2,
			array
		};
		foreach (Dir item4 in dirsPreOrder)
		{
			list2.Add(DirentBytes(item4.Dirents));
		}
		return list2;
		void FA(string path, long size, uint afid)
		{
			aprFlt.Add(new ProsperoPs5FlatPathTable.Entry(ProsperoPs5FlatPathTable.HashPath(path), ProsperoPs5FlatPathTable.PackAprEntry(size, afid)));
		}
		void FI(string path, uint inode, bool dir, bool flag2, uint afid, bool empty = false)
		{
			inodeFlt.Add(new ProsperoPs5FlatPathTable.Entry(ProsperoPs5FlatPathTable.HashPath(path), ProsperoPs5FlatPathTable.PackInodeEntry(inode, dir, !flag2, afid, empty)));
		}
	}

	private byte[] BuildMetadataPlaintext(List<ProsperoPs5MetaNode> nodes, List<byte[]> metadataPayloads, long ndblock, int trailingMetadataBlocks)
	{
		if ((trailingMetadataBlocks < 0 || trailingMetadataBlocks > 1) ? true : false)
		{
			throw new InvalidDataException("Publisher metadata padding must be zero or one block.");
		}
		List<byte[]> list = new List<byte[]>(metadataPayloads);
		if (trailingMetadataBlocks != 0)
		{
			list.Add(Array.Empty<byte>());
		}
		return new ProsperoPs5InnerMetadata(_timeSec, _timeNsec).Build(nodes, ndblock, list);
	}

	private static IEnumerable<PfsDirent> SuperRootDirents(uint inodeFlt, uint aprFlt, uint afid, uint uroot)
	{
		return new PfsDirent[4]
		{
			new PfsDirent
			{
				InodeNumber = inodeFlt,
				Name = "inode_flat_path_table",
				Type = DirentType.File
			},
			new PfsDirent
			{
				InodeNumber = aprFlt,
				Name = "apr_flat_path_table",
				Type = DirentType.File
			},
			new PfsDirent
			{
				InodeNumber = afid,
				Name = "afid_to_ino_table",
				Type = DirentType.File
			},
			new PfsDirent
			{
				InodeNumber = uroot,
				Name = "uroot",
				Type = DirentType.Directory
			}
		};
	}

	private static byte[] DirentBytes(IEnumerable<PfsDirent> dirents)
	{
		using MemoryStream memoryStream = new MemoryStream();
		foreach (PfsDirent dirent in dirents)
		{
			dirent.WriteToStream(memoryStream);
		}
		return memoryStream.ToArray();
	}

	private byte[] BuildImage(List<FileNode> afidOrder, byte[] metaPlain, long logicalDataEnd, string? outputPath, long prewrittenDataEnd, InnerBlockDeduplicator deduplicator, PhysicalLayoutPlan? layout, long spoolDataEnd, bool deferLayout, out Func<Stream>? imageFactory, out long imageLength, out long blockInfoOnDisk, out long metadataOnDisk, out byte[] compressedMeta, out IReadOnlyList<ProsperoInnerMetaBlockChunk> metaBlocks)
	{
		imageFactory = null;
		long v = ((outputPath == null) ? 0 : prewrittenDataEnd);
		MemoryStream memoryStream = ((outputPath == null) ? new MemoryStream() : null);
		if (outputPath == null)
		{
			AdaptiveDedupPlan adaptiveDedupPlan = OptimizeAdaptiveDedupPlan(afidOrder, logicalDataEnd);
			ApplyAdaptiveDedupPlanToMemory(memoryStream, adaptiveDedupPlan);
			v = adaptiveDedupPlan.EndOffset;
			int num = adaptiveDedupPlan.ReusedBlockCount + adaptiveDedupPlan.Files.Sum((PlannedDedupFile file) => Enumerable.Count(file.Blocks, (PlannedDedupBlock block) => block.CandidateId >= 0 && block.Materialize));
			deduplicator.SetFinalStatistics(adaptiveDedupPlan.ReusedBlockCount, adaptiveDedupPlan.ReusedBytes, Math.Max(0, num - adaptiveDedupPlan.ReusedBlockCount));
		}
		byte[] array = BuildBlockInfoTable(logicalDataEnd);
		v = (blockInfoOnDisk = AlignUp(v, 65536L)) + array.Length;
		if (outputPath == null)
		{
			memoryStream.Position = blockInfoOnDisk;
			memoryStream.Write(array);
		}
		compressedMeta = ProsperoPs5InnerImageBuilder.CompressPayload(metaPlain, storeRaw: false, out ProsperoCompressedPfsFile compressedFile, _compressionLevel, _useReducedOodle, _useBuiltInKraken, _publishingToolsLibraryPath, _compressionBlockSize);
		checked
		{
			metaBlocks = ((compressedFile == null) ? Enumerable.Range(0, (int)unchecked(checked(metaPlain.LongLength + _compressionBlockSize - 1) / _compressionBlockSize)).Select((int index) =>
			{
				int num5 = Math.Min(_compressionBlockSize, unchecked(metaPlain.Length - index * _compressionBlockSize));
				return new ProsperoInnerMetaBlockChunk(num5, num5, num5 > 131072, Math.Min(num5, 131072));
			}).ToList() : compressedFile.Blocks.Select((ProsperoPfsBlock b) => new ProsperoInnerMetaBlockChunk(b.CompressedSize, b.UncompressedSize, b.IsMultiChunk, b.FirstChunkCompressedSize, b.Flags)).ToList());
			v = AlignUp(v, 65536L);
			metadataOnDisk = v;
			if (outputPath == null)
			{
				memoryStream.Position = metadataOnDisk;
				memoryStream.Write(compressedMeta);
			}
			if (outputPath == null)
			{
				long v2 = metadataOnDisk + compressedMeta.LongLength;
				imageLength = AlignUp(v2, 65536L);
				memoryStream.SetLength(imageLength);
				return memoryStream.ToArray();
			}
			bool flag = (object)layout != null && (layout.MovedCount != 0 || layout.End != spoolDataEnd);
			long num2 = (flag ? AlignUp(spoolDataEnd, 65536L) : blockInfoOnDisk);
			long num3 = (flag ? AlignUp(unchecked(num2 + array.Length), 65536L) : metadataOnDisk);
			long num4 = AlignUp(num3 + compressedMeta.LongLength, 65536L);
			imageLength = AlignUp(metadataOnDisk + compressedMeta.LongLength, 65536L);
			using (FileStream fileStream = BuildFileIO.Open(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1048576, FileOptions.SequentialScan))
			{
				fileStream.Position = num2;
				fileStream.Write(array);
				fileStream.Position = num3;
				fileStream.Write(compressedMeta);
				fileStream.SetLength(num4);
			}
			if (flag)
			{
				PhysicalCopyExtent[] ranges = PhysicalLayoutStream.Normalize(layout.Extents.Concat([
					new PhysicalCopyExtent(num2, blockInfoOnDisk, array.Length),
					new PhysicalCopyExtent(num3, metadataOnDisk, compressedMeta.LongLength)
				]), num4, imageLength);
				long finalLength = imageLength;
				imageFactory = () => new PhysicalLayoutStream(BuildFileIO.Open(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.RandomAccess), ranges, finalLength);
				if (deferLayout)
				{
					_log("Inner layout write: deferred to final outer-PFS write (no intermediate repack).");
				}
				else
				{
					MaterializePhysicalLayout(outputPath, imageFactory, imageLength);
					imageFactory = null;
				}
			}
			else
			{
				_log("Inner layout write: skipped (original placement retained).");
			}
			return Array.Empty<byte>();
		}
		static long AlignUp(long num5, long a)
		{
			return (num5 + a - 1) & ~(a - 1);
		}
	}

	private static byte[] BuildBlockInfoTable(long afidDataEnd)
	{
		uint num = checked((uint)((afidDataEnd & 0xFFFF) * 4));
		uint num2 = (2621436 - num) & 0xFFFFFF;
		uint entryValue = ((num2 & 0xFF) << 16) | (num2 & 0xFF00) | ((num2 >> 16) & 0xFF);
		byte[] array = new byte[256];
		for (int i = 0; i < 31; i++)
		{
			WriteBlockInfoEntry(array, i * 8, 16580391u);
		}
		WriteBlockInfoEntry(array, 248, entryValue);
		return array;
		static void WriteBlockInfoEntry(byte[] buffer, int offset, uint value)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), value);
			BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 4), 4194307u);
		}
	}

	private void MaterializePhysicalLayout(string path, Func<Stream> open, long length)
	{
		string text = path + "." + Guid.NewGuid().ToString("N") + ".layout.tmp";
		byte[] array = ArrayPool<byte>.Shared.Rent(4194304);
		Stopwatch stopwatch = Stopwatch.StartNew();
		long num = 0L;
		long num2 = 0L;
		int num3 = -1;
		_log($"Inner layout write: started ({length:N0} bytes, one sequential pass).");
		try
		{
			using (Stream stream = open())
			{
				using FileStream fileStream = BuildFileIO.Open(text, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.SequentialScan);
				while (num < length)
				{
					_cancellationToken.ThrowIfCancellationRequested();
					int num4 = (int)Math.Min(array.Length, length - num);
					stream.ReadExactly(array.AsSpan(0, num4));
					fileStream.Write(array, 0, num4);
					num += num4;
					int num5 = (int)((decimal)num * 100m / (decimal)length);
					if (num5 == 100 || num5 / 5 != num3 / 5 || stopwatch.ElapsedMilliseconds - num2 >= 2000)
					{
						_log($"Inner layout write: {num5}% ({num:N0}/{length:N0} bytes; {(double)num / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001) / 1048576.0:F1} MiB/s).");
						num3 = num5;
						num2 = stopwatch.ElapsedMilliseconds;
					}
				}
			}
			_cancellationToken.ThrowIfCancellationRequested();
			BuildFileIO.Move(text, path, overwrite: true);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(array);
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}

	private PhysicalLayoutPlan SelectPhysicalLayout(IReadOnlyList<FileNode> files, long logicalEnd, long originalEnd, InnerBlockDeduplicator deduplicator)
	{
		_log("Inner layout planning: 0% (collecting physical extents).");
		Dictionary<long, int> movable = new Dictionary<long, int>();
		FileNode[] fixedFiles = (from f in files
			where f.WholeBlockRaw
			orderby f.OnDiskOffset
			select f).ToArray();
		foreach (FileNode item in files.Where((FileNode f) => !f.WholeBlockRaw))
		{
			foreach (ProsperoInnerDataBlockChunk compressionBlock in item.CompressionBlocks)
			{
				_cancellationToken.ThrowIfCancellationRequested();
				if (movable.TryGetValue(compressionBlock.OnDiskOffset, out var value) && value != compressionBlock.CompressedSize)
				{
					throw new InvalidDataException("Shared physical extents disagree about their size.");
				}
				movable[compressionBlock.OnDiskOffset] = compressionBlock.CompressedSize;
			}
		}
		Dictionary<long, long> identity = movable.Keys.ToDictionary((long p) => p, (long p) => p);
		FileNode[] array = fixedFiles;
		foreach (FileNode fileNode in array)
		{
			identity.Add(fileNode.OnDiskOffset, fileNode.OnDiskOffset);
		}
		PhysicalLayoutPlan physicalLayoutPlan = MakePlan("original", identity, originalEnd);
		List<PhysicalLayoutPlan> list = new List<PhysicalLayoutPlan>();
		long num2 = Math.Max(_minimumLayoutSavingsBytes, (long)Math.Ceiling((decimal)originalEnd * (decimal)_minimumLayoutSavingsPercent / 100m));
		long value2 = ((IEnumerable<int>)movable.Values).Sum((Func<int, long>)((int v) => v)) + fixedFiles.Sum((FileNode f) => f.Length);
		long num3 = RoundUp(originalEnd, 65536L) - RoundUp(value2, 65536L);
		int num4;
		if (num3 > 0)
		{
			num4 = ((num3 >= num2) ? 1 : 0);
			if (num4 != 0)
			{
				goto IL_034d;
			}
		}
		else
		{
			num4 = 0;
		}
		_log($"Inner layout candidates: skipped; maximum possible savings {num3:N0} bytes, minimum {num2:N0} bytes.");
		goto IL_034d;
		IL_034d:
		_log("Inner layout planning: 20% (calculating coalescing and alignment candidates).");
		if (_chunkOrdered)
		{
			_log("Inner layout candidates: skipped; the file data stays in PlayGo chunk order.");
		}
		if (num4 != 0 && !_chunkOrdered && _enableOuterBlockCoalescing && fixedFiles.Length != 0)
		{
			list.Add(Coalesce());
		}
		if (num4 != 0 && !_chunkOrdered && _enableRelocationAlignmentAdjustment && fixedFiles.Length != 0)
		{
			list.Add(Relocate(physicalLayoutPlan));
			if (list.Count > 1)
			{
				list.Add(Relocate(list[0]));
			}
		}
		_log("Inner layout planning: 50% (validating NAPS/U2C capacity).");
		bool flag = !_forceNoShare && Fits(physicalLayoutPlan);
		PhysicalLayoutPlan selected = (flag ? physicalLayoutPlan : null);
		if (_forceNoShare)
		{
			list.Clear();
		}
		foreach (PhysicalLayoutPlan item2 in from p in list
			orderby p.End, p.MovedBytes
			select p)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			long num5 = RoundUp(originalEnd, 65536L) - RoundUp(item2.End, 65536L);
			if (item2.End > originalEnd || (flag && (num5 <= 0 || num5 < num2)))
			{
				_log($"Inner layout candidate {item2.Name}: skipped; saves {num5:N0} bytes, minimum {num2:N0}, moves {item2.MovedBytes:N0} bytes.");
			}
			else
			{
				if (Fits(item2))
				{
					selected = item2;
					break;
				}
				_log("Inner layout candidate " + item2.Name + ": rejected by NAPS/U2C capacity.");
			}
		}
		if ((object)selected == null)
		{
			_log("Inner layout planning: 75% (repairing deduplication capacity).");
			int reusedBlockCount = deduplicator.ReusedBlockCount;
			AdaptiveDedupPlan adaptiveDedupPlan = OptimizeAdaptiveDedupPlan(files, logicalEnd);
			List<PhysicalCopyExtent> list2 = new List<PhysicalCopyExtent>();
			foreach (PlannedDedupFile file in adaptiveDedupPlan.Files)
			{
				if (file.File.WholeBlockRaw)
				{
					list2.Add(new PhysicalCopyExtent(file.File.OnDiskOffset, file.PlannedOnDiskOffset, file.File.Length));
					continue;
				}
				foreach (PlannedDedupBlock item3 in file.Blocks.Where((PlannedDedupBlock b) => b.Materialize))
				{
					list2.Add(new PhysicalCopyExtent(item3.SourceOnDiskOffset, item3.PlannedOnDiskOffset, item3.SourceChunk.CompressedSize));
				}
			}
			PhysicalCopyExtent[] extents = PhysicalLayoutStream.Normalize(list2, originalEnd, adaptiveDedupPlan.EndOffset);
			selected = new PhysicalLayoutPlan("adaptive deduplication", adaptiveDedupPlan.EndOffset, new Dictionary<long, long>(), extents, Enumerable.Count(list2, (PhysicalCopyExtent e) => e.Source != e.Destination), list2.Where((PhysicalCopyExtent e) => e.Source != e.Destination).Sum((PhysicalCopyExtent e) => e.Length), adaptiveDedupPlan);
			deduplicator.SetFinalStatistics(adaptiveDedupPlan.ReusedBlockCount, adaptiveDedupPlan.ReusedBytes, Math.Max(0, reusedBlockCount - adaptiveDedupPlan.ReusedBlockCount));
		}
		_log($"Inner layout planning: 100% (selected {selected.Name}; {originalEnd:N0}->{selected.End:N0} bytes; {selected.Extents.Length:N0} copy ranges; {selected.MovedBytes:N0} moved bytes).");
		if (selected.Dedup != null)
		{
			ApplyAdaptiveDedupOffsets(selected.Dedup);
		}
		else
		{
			foreach (FileNode file2 in files)
			{
				_cancellationToken.ThrowIfCancellationRequested();
				if (file2.WholeBlockRaw)
				{
					file2.OnDiskOffset = selected.Offsets[file2.OnDiskOffset];
					continue;
				}
				file2.CompressionBlocks = file2.CompressionBlocks.Select((ProsperoInnerDataBlockChunk b) => b with
				{
					OnDiskOffset = selected.Offsets[b.OnDiskOffset]
				}).ToArray();
				if (file2.CompressionBlocks.Count != 0)
				{
					file2.OnDiskOffset = file2.CompressionBlocks[0].OnDiskOffset;
				}
			}
		}
		return selected;
		PhysicalLayoutPlan Coalesce()
		{
			Dictionary<long, long> dictionary = new Dictionary<long, long>(identity);
			SortedSet<(long, long)> sortedSet = new SortedSet<(long, long)>();
			long num6 = 0L;
			FileNode[] array2 = fixedFiles;
			foreach (FileNode fileNode2 in array2)
			{
				if (fileNode2.OnDiskOffset < num6)
				{
					throw new InvalidDataException("Fixed extents overlap.");
				}
				if (fileNode2.OnDiskOffset > num6)
				{
					sortedSet.Add((fileNode2.OnDiskOffset - num6, num6));
				}
				num6 = RoundUp(checked(fileNode2.OnDiskOffset + fileNode2.Length), 65536L);
			}
			ProsperoProgressReporter prosperoProgressReporter = new ProsperoProgressReporter(_log, "Inner layout coalescing", movable.Count, 0L, 5);
			int num7 = 0;
			foreach (KeyValuePair<long, int> item4 in from p in movable
				orderby p.Value descending, p.Key
				select p)
			{
				_cancellationToken.ThrowIfCancellationRequested();
				(long, long) min = sortedSet.GetViewBetween((item4.Value, long.MinValue), (long.MaxValue, long.MaxValue)).Min;
				if (min.Item1 != 0L)
				{
					dictionary[item4.Key] = min.Item2;
					sortedSet.Remove(min);
					if (min.Item1 != item4.Value)
					{
						sortedSet.Add((min.Item1 - item4.Value, min.Item2 + item4.Value));
					}
				}
				else
				{
					dictionary[item4.Key] = num6;
					num6 = checked(num6 + item4.Value);
				}
				prosperoProgressReporter.Report(++num7);
			}
			return MakePlan("coalescing", dictionary, num6);
		}
		bool Fits(PhysicalLayoutPlan plan)
		{
			_log("Inner layout validation: started (" + plan.Name + ").");
			_cancellationToken.ThrowIfCancellationRequested();
			NapsFilePlacement[] array2 = files.Select((FileNode file) => new NapsFilePlacement
			{
				OnDiskOffset = plan.Offsets.GetValueOrDefault(file.OnDiskOffset, file.OnDiskOffset),
				LogicalOffset = file.LogicalOffset,
				OnDiskSize = file.OnDiskSize,
				UncompressedSize = file.Length,
				StoreRaw = file.StoreRaw,
				CompressedKde = 2,
				CompressionBlocks = file.CompressionBlocks.Select((ProsperoInnerDataBlockChunk b) => b with
				{
					OnDiskOffset = plan.Offsets[b.OnDiskOffset]
				}).ToArray()
			}).ToArray();
			List<NapsCblockPlanEntry> blocks = (from b in ProsperoNapsLayoutBuilder.DeriveDataRegionBlocks(array2, Array.Empty<long>(), BuildCapacityShuffleIndexes(array2))
				orderby b.LogicalOffset
				select b).ToList();
			int numUBlocks = AppendDedupCapacityTail(blocks, logicalEnd, plan.End);
			bool flag2 = ProsperoNapsLayoutBuilder.MeasureU2cCapacity(blocks, numUBlocks).All((NapsU2cCapacity g) => g.MaximumDelta <= 255);
			_cancellationToken.ThrowIfCancellationRequested();
			_log($"Inner layout validation: 100% ({plan.Name}; {(flag2 ? "valid" : "U2C overflow")}).");
			return flag2;
		}
		PhysicalLayoutPlan MakePlan(string name, Dictionary<long, long> offsets, long end)
		{
			PhysicalCopyExtent[] source = movable.Select((KeyValuePair<long, int> p) => new PhysicalCopyExtent(p.Key, offsets[p.Key], p.Value)).Concat(fixedFiles.Select((FileNode f) => new PhysicalCopyExtent(f.OnDiskOffset, offsets[f.OnDiskOffset], f.Length))).ToArray();
			return new PhysicalLayoutPlan(name, end, offsets, PhysicalLayoutStream.Normalize(source, originalEnd, end), source.Count((PhysicalCopyExtent e) => e.Source != e.Destination), source.Where((PhysicalCopyExtent e) => e.Source != e.Destination).Sum((PhysicalCopyExtent e) => e.Length));
		}
		PhysicalLayoutPlan Relocate(PhysicalLayoutPlan seed)
		{
			Dictionary<long, long> dictionary = new Dictionary<long, long>(identity.Count);
			long num6 = 0L;
			checked
			{
				foreach (KeyValuePair<long, int> item5 in movable.OrderBy((KeyValuePair<long, int> p) => seed.Offsets[p.Key]))
				{
					_cancellationToken.ThrowIfCancellationRequested();
					dictionary[item5.Key] = num6;
					num6 += item5.Value;
				}
				foreach (FileNode item6 in fixedFiles.OrderBy((FileNode f) => seed.Offsets[f.OnDiskOffset]))
				{
					_cancellationToken.ThrowIfCancellationRequested();
					num6 = RoundUp(num6, 65536L);
					dictionary[item6.OnDiskOffset] = num6;
					num6 = RoundUp(num6 + item6.Length, 65536L);
				}
				return MakePlan((seed.Name == "original") ? "alignment" : "coalescing + alignment", dictionary, num6);
			}
		}
	}
}
