// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using LibUltraPkg.Content;
using LibUltraPkg.GP5;
using LibUltraPkg.PFS;
using LibUltraPkg.PFS.Compression;
using LibUltraPkg.PlayGo;
using LibUltraPkg.Util;

namespace LibUltraPkg.PKG;

public static class ProsperoPkgBuilder
{
	public sealed record PlayGoSourceConfiguration(ProsperoPlayGo.Counts Counts, int DefaultScenarioId, byte[]? ScenarioJson, IReadOnlyList<string>? ScenarioLabels, ulong? ChunkLanguageMask, string? ChunkDefaultLanguage)
	{
		public bool PreservesScenarioPresentation => ScenarioJson != null;

		public bool HasSourceChunkCount { get; init; }

		public ProsperoPlayGo.SourceLayout? SourceLayout { get; init; }
	}

	private readonly record struct ParamJsonInfo(string ContentVersion, string MasterVersion, string SdkVersion, string RequiredSystemSoftwareVersion, string ApplicationDrmType, string TitleName);

	private const uint DrmTypePs5 = 16u;

	private const uint ContentTypeGd = 32u;

	private const uint ContentTypeAc = 33u;

	private const uint ContentTypeAl = 34u;

	private const uint HeaderProfileCodePs5 = 12u;

	private const uint FlagsPs5 = 131073u;

	private const ulong LegacyPfsFlags = 9223372036854776780uL;

	private const ulong PublisherPfsFlags = 11529215046068470540uL;

	private const ulong BodyOffset = 8192uL;

	private const ulong PfsImageOffset = 524288uL;

	private const int BlockSize = 65536;

	private const uint ImagedigsEntryId = 1034u;

	private const uint PlayGoChunkDatEntryId = 4097u;

	private const int PfsSeedOffset = 880;

	private static readonly uint[] SystemMediaIds = new uint[10] { 4102u, 4109u, 4608u, 4640u, 4672u, 4736u, 4768u, 4800u, 8256u, 8288u };

	private static readonly uint[] PlaygoIds = new uint[4] { 4097u, 8208u, 8209u, 12288u };

	private static readonly (string Name, uint Id)[] MediaFiles = new (string, uint)[6]
	{
		("icon0.png", 4608u),
		("pic0.png", 4640u),
		("pic1.png", 4102u),
		("pic2.png", 8256u),
		("snd0.at9", 4672u),
		("save_data.png", 4109u)
	};

	private static readonly (string Png, string Dds, uint Id)[] DdsMedia = new (string, string, uint)[4]
	{
		("icon0.png", "icon0.dds", 4736u),
		("pic0.png", "pic0.dds", 4768u),
		("pic1.png", "pic1.dds", 4800u),
		("pic2.png", "pic2.dds", 8288u)
	};

	private static readonly HashSet<uint> GeneratedEntryIds = new HashSet<uint> { 4096u };

	public static uint ContentTypeFor(ProsperoVolumeType type)
	{
		return type switch
		{
			ProsperoVolumeType.AdditionalContentData => 33u, 
			ProsperoVolumeType.AdditionalContentNoData => 34u, 
			_ => 32u, 
		};
	}

	private static bool IsScenarioImage(string name)
	{
		string fileName = Path.GetFileName(name);
		if (fileName.Length == 21 && fileName.StartsWith("playgo-scenario", StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(fileName[15]) && char.IsAsciiDigit(fileName[16]))
		{
			if (!fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
			{
				return fileName.EndsWith(".dds", StringComparison.OrdinalIgnoreCase);
			}
			return true;
		}
		return false;
	}

	private static bool IsNonGameCategory(byte[] paramJson)
	{
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(paramJson);
			return jsonDocument.RootElement.ValueKind == JsonValueKind.Object && jsonDocument.RootElement.TryGetProperty("applicationCategoryType", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var value2) && (value2 & -65536) != 0;
		}
		catch (JsonException)
		{
			return false;
		}
	}

	public static bool IsAdditionalContent(ProsperoVolumeType type)
	{
		if ((uint)(type - 1) <= 1u)
		{
			return true;
		}
		return false;
	}

	private static ContentFlags ContentFlagsFor(ProsperoVolumeType type)
	{
		return type switch
		{
			ProsperoVolumeType.AdditionalContentNoData => ContentFlags.UPGRADABLE_APPLICATION, 
			ProsperoVolumeType.AdditionalContentData => ContentFlags.GD_AC | ContentFlags.UPGRADABLE_APPLICATION, 
			_ => ContentFlags.GD_AC, 
		};
	}

	public static string Build(ProsperoPkgBuildProperties props, string outputPath, Action<string>? logger = null)
	{
		ArgumentNullException.ThrowIfNull(props, "props");
		if (props.DeferPublisherPfsEmbedding || props.PrepositionedFihOutputPath != null)
		{
			throw new ArgumentException("Deferred PFS embedding requires the high-level package builder.", "props");
		}
		ProsperoSiBuildInputs siInputs = null;
		try
		{
			byte[] nestedImageDigest;
			return Build(props, outputPath, out nestedImageDigest, out siInputs, logger);
		}
		finally
		{
			string text = siInputs?.TemporaryInnerImagePath;
			if (text != null)
			{
				TryDeleteTemp(text);
			}
			string text2 = siInputs?.TemporaryOuterImagePath;
			if (text2 != null)
			{
				TryDeleteTemp(text2);
			}
		}
	}

	internal static string Build(ProsperoPkgBuildProperties props, string outputPath, out byte[]? nestedImageDigest, out ProsperoSiBuildInputs? siInputs, Action<string>? logger = null)
	{
		nestedImageDigest = null;
		siInputs = null;
		ArgumentNullException.ThrowIfNull(props, "props");
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		Action<string> log = logger ?? ((Action<string>)((string _) =>
		{
		}));
		props.CancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrWhiteSpace(props.SourceFolder) || !Directory.Exists(props.SourceFolder))
		{
			throw new ArgumentException("Source folder does not exist.", "props");
		}
		if (!Enum.IsDefined(props.SourceMode))
		{
			throw new ArgumentOutOfRangeException("props", props.SourceMode, "Unknown source mode.");
		}
		if (props.SourceMode == ProsperoSourceMode.Gp5Project && (string.IsNullOrWhiteSpace(props.ProjectFilePath) || !File.Exists(props.ProjectFilePath)))
		{
			throw new ArgumentException("GP5 source mode requires an existing ProjectFilePath.", "props");
		}
		string contentId = props.ContentId;
		if (contentId == null || contentId.Length != 36)
		{
			throw new ArgumentException("Content id must be exactly 36 characters.", "props");
		}
		contentId = props.PrimaryId;
		if (contentId != null && contentId.Length != 36)
		{
			throw new ArgumentException("Primary id must be exactly 36 characters.", "props");
		}
		contentId = props.Passcode;
		if (contentId == null || contentId.Length != 32)
		{
			throw new ArgumentException("Passcode must be exactly 32 characters.", "props");
		}
		byte[] entitlementKey = props.EntitlementKey;
		if (entitlementKey != null && entitlementKey.Length != 16)
		{
			throw new ArgumentException("Entitlement key must contain exactly 16 bytes.", "props");
		}
		ProsperoAdditionalContentDrmType? additionalContentDrmTypeOverride = props.AdditionalContentDrmTypeOverride;
		if (additionalContentDrmTypeOverride.HasValue)
		{
			ProsperoAdditionalContentDrmType valueOrDefault = additionalContentDrmTypeOverride.GetValueOrDefault();
			if (!Enum.IsDefined(valueOrDefault))
			{
				throw new ArgumentOutOfRangeException("props", valueOrDefault, "Unknown additional-content DRM type.");
			}
		}
		int legacyZlibCompressionLevel = props.LegacyZlibCompressionLevel;
		if ((legacyZlibCompressionLevel < 0 || legacyZlibCompressionLevel > 9) ? true : false)
		{
			throw new ArgumentOutOfRangeException("props", "Legacy zlib compression level must be in the range 0..9.");
		}
		legacyZlibCompressionLevel = props.KrakenCompressionLevel;
		if ((legacyZlibCompressionLevel < -4 || legacyZlibCompressionLevel > 9) ? true : false)
		{
			throw new ArgumentOutOfRangeException("props", "Kraken compression level must be in the range -4..9.");
		}
		if (props.KrakenMaxDegreeOfParallelism < 0)
		{
			throw new ArgumentOutOfRangeException("props", "Kraken parallelism must be zero (automatic) or positive.");
		}
		legacyZlibCompressionLevel = props.KrakenCompressionBlockSize;
		if ((legacyZlibCompressionLevel < 131072 || legacyZlibCompressionLevel > 262144) ? true : false)
		{
			throw new ArgumentOutOfRangeException("props", "Kraken block size must be from 128 through 256 KiB.");
		}
		ProsperoPfsCompressionFormat pfsCompressionFormat = props.PfsCompressionFormat;
		if (pfsCompressionFormat != ProsperoPfsCompressionFormat.Version2 && pfsCompressionFormat != ProsperoPfsCompressionFormat.Version3)
		{
			throw new ArgumentOutOfRangeException("props", props.PfsCompressionFormat, "PFS compression format must be Version2 or Version3.");
		}
		if (!Enum.IsDefined(props.PreCompressionShufflePattern) || props.PreCompressionShufflePattern == ProsperoPfsShufflePattern.Invalid)
		{
			throw new ArgumentOutOfRangeException("props", "Unknown pre-compression shuffle pattern.");
		}
		int? shufflePredictionCompressionLevel = props.ShufflePredictionCompressionLevel;
		int valueOrDefault2 = default;
		int num;
		if (shufflePredictionCompressionLevel.HasValue)
		{
			valueOrDefault2 = shufflePredictionCompressionLevel.GetValueOrDefault();
			num = 1;
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
		if (flag)
		{
			bool flag2 = ((valueOrDefault2 < -4 || valueOrDefault2 > 9) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("props", "Shuffle prediction level must be automatic or in the range -4..9.");
		}
		if (props.LegacyZlibMaxDegreeOfParallelism < 0)
		{
			throw new ArgumentOutOfRangeException("props", "Legacy zlib parallelism must be zero (automatic) or positive.");
		}
		ProsperoPlayGoLanguages.Validate(props.PlayGoLanguageMask);
		legacyZlibCompressionLevel = props.PlayGoChunkCount;
		if ((legacyZlibCompressionLevel < 1 || legacyZlibCompressionLevel > 1000) ? true : false)
		{
			throw new ArgumentOutOfRangeException("props", "PlayGo chunk count must be in the range 1..1000.");
		}
		ProsperoPublisherImageMode publisherImageMode = props.PublisherImageMode;
		if (publisherImageMode != ProsperoPublisherImageMode.Native && publisherImageMode != ProsperoPublisherImageMode.PlaintextNoAuth)
		{
			throw new ArgumentOutOfRangeException("props", props.PublisherImageMode, "Publisher image mode must be Native or PlaintextNoAuth.");
		}
		entitlementKey = props.NapsOuterBlockCmacKey;
		if (entitlementKey != null && entitlementKey.Length != 16)
		{
			throw new ArgumentException("NAPS outer-block CMAC key must be exactly 16 bytes.", "props");
		}
		if (props.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth && (!props.UsePublisherPprNaps || props.VolumeType == ProsperoVolumeType.AdditionalContentNoData))
		{
			throw new ArgumentException("PLAINTEXT_NOAUTH requires a data-bearing publisher PPR-PFS/NAPS package.", "props");
		}
		if (props.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth && props.NapsOuterBlockCmacKey != null)
		{
			throw new ArgumentException("PLAINTEXT_NOAUTH cannot contain keyed NAPS outer-block authentication tags.", "props");
		}
		entitlementKey = props.NapsPfsImageKey;
		if (entitlementKey != null && entitlementKey.Length != 32)
		{
			throw new ArgumentException("NAPS pfs-image-key must contain exactly 32 bytes.", "props");
		}
		entitlementKey = props.NapsPfsImageSeed;
		if (entitlementKey != null && entitlementKey.Length != 16)
		{
			throw new ArgumentException("NAPS pfs-image-seed must contain exactly 16 bytes.", "props");
		}
		entitlementKey = props.PublisherImageKey;
		if (entitlementKey != null && entitlementKey.Length != 2048)
		{
			throw new ArgumentException("Publisher IMAGE_KEY must contain exactly 0x800 bytes.", "props");
		}
		entitlementKey = props.PublisherEntryKeys;
		if (entitlementKey != null && entitlementKey.Length != 2944)
		{
			throw new ArgumentException("Publisher ENTRY_KEYS must contain exactly 0xB80 bytes.", "props");
		}
		if (props.OuterPfsSeed != null && props.NapsPfsImageSeed != null && !props.OuterPfsSeed.AsSpan().SequenceEqual(props.NapsPfsImageSeed))
		{
			throw new ArgumentException("OuterPfsSeed and NapsPfsImageSeed identify the same publisher superblock seed and must match.", "props");
		}
		string sourceFolder = Path.GetFullPath(props.SourceFolder);
		byte[] ekpfs = ProsperoPfsKeys.DeriveEkpfs(props.ContentId, props.Passcode);
		string directoryName = Path.GetDirectoryName(Path.GetFullPath(outputPath));
		if (!string.IsNullOrEmpty(directoryName))
		{
			BuildFileIO.CreateDirectory(directoryName);
		}
		long fileTime = ToUnixSeconds(props.TimeStamp);
		byte[] capturedNestedDigest = null;
		ProsperoSiBuildInputs capturedSi = null;
		BuildImageOnce();
		nestedImageDigest = capturedNestedDigest;
		siInputs = capturedSi;
		log($"Done: {Path.GetFileName(outputPath)} ({new FileInfo(outputPath).Length:N0} bytes).");
		return outputPath;
		void BuildImageOnce()
		{
			props.CancellationToken.ThrowIfCancellationRequested();
			if (props.VolumeType == ProsperoVolumeType.AdditionalContentNoData)
			{
				BuildAdditionalContentNoData(props, ekpfs, sourceFolder, outputPath, log);
				capturedNestedDigest = null;
				capturedSi = null;
			}
			else
			{
				log("Preparing PS5 inner PFS (superblock version 2)...");
				FSDir fSDir = BuildInnerTree(sourceFolder, props.Passcode, props.VolumeType, props.SdkVersionOverride, props.SourceMode, props.ProjectFilePath, props.CancellationToken, log);
				List<FSFile> allChildrenFiles = fSDir.GetAllChildrenFiles();
				uint playgoFileCount = (uint)Math.Min(allChildrenFiles.Count, 1048576);
				Math.Max(0L, allChildrenFiles.Sum((FSFile f) => f.Size));
				if (!props.UsePublisherPprNaps)
				{
					PfsBuilder pfsBuilder = new PfsBuilder(new PfsProperties
					{
						root = fSDir,
						BlockSize = 65536u,
						MinBlocks = 0u,
						Version = 2L,
						Encrypt = false,
						Sign = false,
						FileTime = fileTime
					}, (string s) =>
					{
						log(" [inner] " + s);
					});
					ProsperoInnerCompression prosperoInnerCompression = ResolveInnerCompression(props);
					byte[] innerImageDigest = null;
					if (prosperoInnerCompression != ProsperoInnerCompression.Zlib)
					{
						long num2 = pfsBuilder.CalculatePfsSize();
						if (num2 > 0 && num2 <= Array.MaxLength)
						{
							using MemoryStream memoryStream = new MemoryStream(checked((int)num2));
							memoryStream.SetLength(num2);
							pfsBuilder.WriteImage(memoryStream);
							innerImageDigest = (memoryStream.TryGetBuffer(out var buffer) ? ProsperoImageDigests.Sha3_256(buffer.AsSpan(0, (int)num2)) : ProsperoImageDigests.Sha3_256(memoryStream.ToArray()));
						}
					}
					log("Preparing PS5 outer PFS (encrypted + signed)...");
					FSDir fSDir2 = new FSDir();
					string tmpRaw = null;
					string tmpPfsc = null;
					try
					{
						FSFile fSFile = prosperoInnerCompression switch
						{
							ProsperoInnerCompression.Zlib => BuildCompressedInnerFile(pfsBuilder, props.LegacyZlibCompressionLevel, props.LegacyZlibMaxDegreeOfParallelism, ResolveTemporaryDirectory(props.TemporaryDirectory), log, out tmpRaw, out tmpPfsc, out innerImageDigest), 
							ProsperoInnerCompression.Kraken => BuildKrakenInnerFile(pfsBuilder, props.PfsCompressionFormat, props.KrakenCompressionLevel, ResolveTemporaryDirectory(props.TemporaryDirectory), log, out tmpRaw, out tmpPfsc), 
							_ => new FSFile(pfsBuilder), 
						};
						capturedNestedDigest = innerImageDigest;
						fSFile.Parent = fSDir2;
						fSDir2.Files.Add(fSFile);
						long num3 = (fSFile.Size + 65536 - 1) / 65536 * 65536;
						PfsBuilder pfsBuilder2 = new PfsBuilder(new PfsProperties
						{
							root = fSDir2,
							BlockSize = 65536u,
							Version = 2L,
							Encrypt = true,
							Sign = true,
							EKPFS = ekpfs,
							Seed = new byte[16],
							FileTime = fileTime
						}, (string s) =>
						{
							log(" [outer] " + s);
						})
						{
							CaptureImageDigests = true,
							CaptureSuperblockIcv = true
						};
						long num4 = pfsBuilder2.CalculatePfsSize();
						int imagedigsSize;
						ulong num5;
						checked
						{
							imagedigsSize = (int)unchecked(num4 / 65536) * 32;
							num5 = 65536 + (ulong)num4;
						}
						ulong num6 = Math.Min((ulong)num3, num5);
						ulong mchunk1Size = num5 - num6;
						Pkg pkg = BuildContainer(props, ekpfs, sourceFolder, (ulong)num4, imagedigsSize, playgoFileCount, num6, mchunk1Size, null, publisherNwonly: false, null, log);
						GenericEntry genericEntry = (GenericEntry)pkg.Entries.First((Entry e) => e.Id == EntryId.IMAGEDIGS_DAT);
						long num7 = (long)(pkg.Header.body_offset + pkg.Header.body_size + pkg.Header.pfs_image_size);
						using FileStream fileStream = BuildFileIO.Open(outputPath, FileMode.Create);
						fileStream.SetLength(num7);
						log($"Writing outer PFS image at 0x{pkg.Header.pfs_image_offset:X} ({num4:N0} bytes)...");
						using (MemoryMappedFile file = MemoryMappedFile.CreateFromFile(fileStream, null, num7, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: true))
						{
							pfsBuilder2.WriteImage(file, (long)pkg.Header.pfs_image_offset);
						}
						fileStream.Flush();
						byte[] imageDigests = pfsBuilder2.ImageDigests;
						if (imageDigests != null && imageDigests.Length > 0 && imageDigests.Length == genericEntry.FileData.Length)
						{
							genericEntry.FileData = ProsperoImageDigests.ToStoredImageDigestTable(imageDigests);
						}
						ProsperoPfsImageXmlOptions prosperoPfsImageXmlOptions = FinishContainer(pkg, fileStream, props, innerImageDigest, log, 0L, 0L, 0u, 0, 0, 0, 0, -1, 0L);
						byte[] array = (pkg.Entries.FirstOrDefault((Entry e) => e.Id == EntryId.PLAYGO_CHUNK_DAT) as GenericEntry)?.FileData;
						long num8 = prosperoPfsImageXmlOptions.PfsImageOffset + prosperoPfsImageXmlOptions.PfsImageSize;
						prosperoPfsImageXmlOptions.OuterPfsTree = pfsBuilder2.CaptureImageTree();
						prosperoPfsImageXmlOptions.NestedPfsTree = pfsBuilder.CaptureImageTree();
						prosperoPfsImageXmlOptions.ChunkInfo = new ProsperoChunkInfoModel
						{
							PlayGoChunkDatSize = (array?.Length ?? 0),
							TotalSize = num8,
							Outer0Size = num3,
							Outer1Size = num8 - num3
						};
						capturedSi = new ProsperoSiBuildInputs
						{
							Xml = prosperoPfsImageXmlOptions,
							CreationTime = props.CreationTime,
							PlayGoChunkDat = array,
							InnerImageSize = num3,
							NapsLayoutSize = 0uL
						};
						return;
					}
					finally
					{
						TryDeleteTemp(tmpRaw);
						TryDeleteTemp(tmpPfsc);
					}
				}
				BuildPublisherImage(props, sourceFolder, outputPath, fSDir, log, out capturedNestedDigest, out capturedSi);
			}
		}
	}

	private static void BuildAdditionalContentNoData(ProsperoPkgBuildProperties props, byte[] ekpfs, string sourceFolder, string outputPath, Action<string> log)
	{
		log("Preparing PS5 Additional Content (PSAL) metadata-only CNT...");
		Pkg pkg = BuildContainer(props, ekpfs, sourceFolder, 0uL, 0, 0u, 0uL, 0uL, null, publisherNwonly: false, null, log);
		long num = checked((long)(pkg.Header.body_offset + pkg.Header.body_size));
		using FileStream fileStream = BuildFileIO.Open(outputPath, FileMode.Create);
		fileStream.SetLength(num);
		FinishAdditionalContentNoDataContainer(pkg, fileStream, props);
		fileStream.Position = 0L;
		byte[] array = new byte[num];
		fileStream.ReadExactly(array);
		byte[] array2 = ProsperoSiArchive.WriteZip(ProsperoSiArchive.BuildMembers(props.ContentId, null, null, null, null, null, array), props.CreationTime);
		fileStream.Position = num;
		fileStream.Write(array2);
		log($"Appended PSAL SI segment: 0x{array2.Length:X} bytes.");
	}

	internal static IReadOnlyList<ProsperoPfsRegionHint> ResolveCompressionRegionHints(ProsperoPkgBuildProperties props, Action<string> log, bool includeJson = true)
	{
		List<ProsperoPfsRegionHint> list = new List<ProsperoPfsRegionHint>();
		IReadOnlyList<ProsperoPfsRegionHint> compressionRegionHints = props.CompressionRegionHints;
		if (compressionRegionHints != null && compressionRegionHints.Count > 0)
		{
			list.AddRange(compressionRegionHints);
		}
		string text = ResolveGp5Project(props.SourceFolder, props.SourceMode, props.ProjectFilePath);
		if (text != null)
		{
			Gp5Project gp5Project = Gp5Project.ReadFrom(text);
			if (gp5Project.Layout == Gp5Layout.Flat)
			{
				AddGp5RegionHints(list, gp5Project.Files, "");
				foreach (Gp5Dir folder in gp5Project.Folders)
				{
					AddGp5RegionHints(list, folder, "");
				}
			}
			else
			{
				AddGp5RegionHints(list, gp5Project.RootDir.Files, "");
				foreach (Gp5Dir directory in gp5Project.RootDir.Directories)
				{
					AddGp5RegionHints(list, directory, "");
				}
			}
		}
		if (includeJson)
		{
			HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			string text2 = ResolveSourceFile(props.SourceFolder, "sce_sys/pfs-region-hints.json", props.SourceMode, props.ProjectFilePath);
			if (text2 != null)
			{
				hashSet.Add(Path.GetFullPath(text2));
			}
			string path = Path.Combine(props.SourceFolder, "sce_sys", "pfs-region-hints.json");
			if (File.Exists(path))
			{
				hashSet.Add(Path.GetFullPath(path));
			}
			if (text != null)
			{
				string path2 = Path.Combine(Path.GetDirectoryName(text), "pfs-region-hints.json");
				if (File.Exists(path2))
				{
					hashSet.Add(Path.GetFullPath(path2));
				}
			}
			foreach (string item in hashSet.OrderBy((string result) => result, StringComparer.Ordinal))
			{
				AddJsonRegionHints(list, item);
			}
		}
		if (list.Count != 0)
		{
			log($"Compression region hints: loaded {list.Count:N0} range(s) " + (includeJson ? "from API, GP5 cmp_hints and JSON inputs." : "from API and GP5 cmp_hints; JSON will be regenerated."));
		}
		return list;
	}

	private static void AddGp5RegionHints(List<ProsperoPfsRegionHint> output, IEnumerable<Gp5File> files, string destinationPrefix)
	{
		foreach (Gp5File file in files)
		{
			if (file.CompressionHints.Count == 0)
			{
				continue;
			}
			string text = CombineGp5Destination(destinationPrefix, file.DestinationPath);
			if (text.Length == 0)
			{
				throw new InvalidDataException("A GP5 file with cmp_hints must have a destination path.");
			}
			foreach (Gp5CompressionHint compressionHint in file.CompressionHints)
			{
				output.Add(new ProsperoPfsRegionHint
				{
					Path = "/" + text,
					Offset = ParseRegionHintInteger(compressionHint.Offset, "offset"),
					Length = ParseRegionHintInteger(compressionHint.Length, "length"),
					ShufflePattern = ParseRegionHintPattern(compressionHint.Shuffle)
				});
			}
		}
	}

	private static void AddGp5RegionHints(List<ProsperoPfsRegionHint> output, Gp5Dir directory, string destinationPrefix)
	{
		string destinationPrefix2 = CombineGp5Destination(destinationPrefix, directory.DestinationPath);
		AddGp5RegionHints(output, directory.Files, destinationPrefix2);
		foreach (Gp5Dir directory2 in directory.Directories)
		{
			AddGp5RegionHints(output, directory2, destinationPrefix2);
		}
	}

	private static string CombineGp5Destination(string prefix, string child)
	{
		return string.Join('/', from value in new string[2] { prefix, child }
			where !string.IsNullOrWhiteSpace(value)
			select value.Replace('\\', '/').Trim('/'));
	}

	private static void AddJsonRegionHints(List<ProsperoPfsRegionHint> output, string path)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
		JsonElement jsonElement = jsonDocument.RootElement;
		if (jsonElement.ValueKind == JsonValueKind.Object && jsonElement.TryGetProperty("hints", out var value))
		{
			jsonElement = value;
		}
		if (jsonElement.ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Region-hint file '" + path + "' must contain an array or an object with a hints array.");
		}
		foreach (JsonElement current in jsonElement.EnumerateArray())
		{
			if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty("path", out var value2) || value2.ValueKind != JsonValueKind.String || !current.TryGetProperty("offset", out var value3) || !current.TryGetProperty("length", out var value4))
			{
				throw new InvalidDataException("Region-hint file '" + path + "' contains an incomplete entry.");
			}
			if (!current.TryGetProperty("shuffle", out var value5) && !current.TryGetProperty("shufflePattern", out value5))
			{
				throw new InvalidDataException("Region-hint file '" + path + "' entry has no shuffle pattern.");
			}
			output.Add(new ProsperoPfsRegionHint
			{
				Path = value2.GetString(),
				Offset = ParseRegionHintInteger(value3, "offset"),
				Length = ParseRegionHintInteger(value4, "length"),
				ShufflePattern = value5.ValueKind switch
				{
					JsonValueKind.String => ParseRegionHintPattern(value5.GetString()),
					JsonValueKind.Number when value5.TryGetInt32(out var value6) && Enum.IsDefined((ProsperoPfsShufflePattern)value6) => (ProsperoPfsShufflePattern)value6,
					_ => throw new InvalidDataException("Region-hint file '" + path + "' contains an invalid shuffle pattern.")
				}
			});
		}
	}

	private static long ParseRegionHintInteger(JsonElement value, string field)
	{
		switch (value.ValueKind)
		{
		case JsonValueKind.Number:
		{
			if (value.TryGetInt64(out var value2))
			{
				return value2;
			}
			break;
		}
		case JsonValueKind.String:
			return ParseRegionHintInteger(value.GetString(), field);
		}
		throw new InvalidDataException("Region-hint " + field + " must be an integer or integer string.");
	}

	private static long ParseRegionHintInteger(string value, string field)
	{
		string text = value.Trim();
		if (!(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? long.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var result) : long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out result)))
		{
			throw new InvalidDataException($"Region-hint {field} '{value}' is not an integer.");
		}
		return result;
	}

	private static ProsperoPfsShufflePattern ParseRegionHintPattern(string value)
	{
		string text = value.Trim().ToUpperInvariant();
		if (text.StartsWith("SCE_PFS_SHUFFLE_PATTERN_", StringComparison.Ordinal))
		{
			string text2 = text;
			int length = "SCE_PFS_SHUFFLE_PATTERN_".Length;
			text = text2.Substring(length, text2.Length - length);
		}
		if (text.StartsWith("SHUFFLE", StringComparison.Ordinal))
		{
			string text2 = text;
			int length = "SHUFFLE".Length;
			text = text2.Substring(length, text2.Length - length);
		}
		switch (text)
		{
		case "NONE":
		case "OFF":
		case "0":
			return ProsperoPfsShufflePattern.None;
		case "44":
			return ProsperoPfsShufflePattern.Shuffle44;
		case "224":
			return ProsperoPfsShufflePattern.Shuffle224;
		case "116":
			return ProsperoPfsShufflePattern.Shuffle116;
		case "11111111":
			return ProsperoPfsShufflePattern.Shuffle11111111;
		case "8224":
			return ProsperoPfsShufflePattern.Shuffle8224;
		case "116224":
			return ProsperoPfsShufflePattern.Shuffle116224;
		case "116116":
			return ProsperoPfsShufflePattern.Shuffle116116;
		case "4444":
			return ProsperoPfsShufflePattern.Shuffle4444;
		case "88":
			return ProsperoPfsShufflePattern.Shuffle88;
		case "844":
			return ProsperoPfsShufflePattern.Shuffle844;
		case "26":
			return ProsperoPfsShufflePattern.Shuffle26;
		case "2626":
			return ProsperoPfsShufflePattern.Shuffle2626;
		case "BC1":
			return ProsperoPfsShufflePattern.Shuffle224;
		case "BC2":
			return ProsperoPfsShufflePattern.Shuffle8224;
		case "BC3":
			return ProsperoPfsShufflePattern.Shuffle116224;
		case "BC4":
			return ProsperoPfsShufflePattern.Shuffle116;
		case "BC5":
			return ProsperoPfsShufflePattern.Shuffle116116;
		case "PREDICT_FOR_STRUCTS":
		case "PREDICTFORSTRUCTS":
			return ProsperoPfsShufflePattern.PredictForStructs;
		case "PREDICT_FOR_BC1":
		case "PREDICTFORBC1":
			return ProsperoPfsShufflePattern.PredictForBc1;
		case "PREDICT_FOR_BC2":
		case "PREDICTFORBC2":
			return ProsperoPfsShufflePattern.PredictForBc2;
		case "PREDICT_FOR_BC3":
		case "PREDICTFORBC3":
			return ProsperoPfsShufflePattern.PredictForBc3;
		case "PREDICT_FOR_BC4":
		case "PREDICTFORBC4":
			return ProsperoPfsShufflePattern.PredictForBc4;
		case "PREDICT_FOR_BC5":
		case "PREDICTFORBC5":
			return ProsperoPfsShufflePattern.PredictForBc5;
		default:
			throw new InvalidDataException("Unsupported region-hint shuffle pattern '" + value + "'.");
		}
	}

	internal static string SaveGeneratedCompressionRegionHints(string sourceFolder, ProsperoSourceMode sourceMode, string? projectFilePath, int blockSize, IReadOnlyList<ProsperoPfsRegionHint> hints)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder, "sourceFolder");
		ArgumentNullException.ThrowIfNull(hints, "hints");
		string text = ResolveGp5Project(sourceFolder, sourceMode, projectFilePath);
		string path = ((text == null) ? Path.Combine(sourceFolder, "sce_sys", "pfs-region-hints.json") : Path.Combine(Path.GetDirectoryName(text), "pfs-region-hints.json"));
		path = Path.GetFullPath(path);
		BuildFileIO.CreateDirectory(Path.GetDirectoryName(path));
		string text2 = JsonSerializer.Serialize(new
		{
			version = 1,
			blockSize = blockSize,
			hints = (from hint in hints.OrderBy((ProsperoPfsRegionHint hint) => hint.Path, StringComparer.Ordinal).ThenBy((ProsperoPfsRegionHint hint) => hint.Offset)
				select new
				{
					path = hint.Path,
					offset = hint.Offset,
					length = hint.Length,
					shuffle = FormatRegionHintPattern(hint.ShufflePattern)
				}).ToArray()
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}) + Environment.NewLine;
		string text3 = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			BuildFileIO.WriteAllText(text3, text2, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			BuildFileIO.Move(text3, path, overwrite: true);
			return path;
		}
		finally
		{
			TryDeleteTemp(text3);
		}
	}

	private static string FormatRegionHintPattern(ProsperoPfsShufflePattern pattern)
	{
		return pattern switch
		{
			ProsperoPfsShufflePattern.None => "SCE_PFS_SHUFFLE_PATTERN_NONE", 
			ProsperoPfsShufflePattern.Shuffle44 => "SCE_PFS_SHUFFLE_PATTERN_44", 
			ProsperoPfsShufflePattern.Shuffle224 => "SCE_PFS_SHUFFLE_PATTERN_224", 
			ProsperoPfsShufflePattern.Shuffle116 => "SCE_PFS_SHUFFLE_PATTERN_116", 
			ProsperoPfsShufflePattern.Shuffle11111111 => "SCE_PFS_SHUFFLE_PATTERN_11111111", 
			ProsperoPfsShufflePattern.Shuffle8224 => "SCE_PFS_SHUFFLE_PATTERN_8224", 
			ProsperoPfsShufflePattern.Shuffle116224 => "SCE_PFS_SHUFFLE_PATTERN_116224", 
			ProsperoPfsShufflePattern.Shuffle116116 => "SCE_PFS_SHUFFLE_PATTERN_116116", 
			ProsperoPfsShufflePattern.Shuffle4444 => "SCE_PFS_SHUFFLE_PATTERN_4444", 
			ProsperoPfsShufflePattern.Shuffle88 => "SCE_PFS_SHUFFLE_PATTERN_88", 
			ProsperoPfsShufflePattern.Shuffle844 => "SCE_PFS_SHUFFLE_PATTERN_844", 
			ProsperoPfsShufflePattern.Shuffle26 => "SCE_PFS_SHUFFLE_PATTERN_26", 
			ProsperoPfsShufflePattern.Shuffle2626 => "SCE_PFS_SHUFFLE_PATTERN_2626", 
			_ => throw new ArgumentOutOfRangeException("pattern", pattern, "Only concrete shuffle patterns can be saved."), 
		};
	}

	private static void BuildPublisherImage(ProsperoPkgBuildProperties props, string sourceFolder, string outputPath, FSDir innerRoot, Action<string> log, out byte[] nestedImageDigest, out ProsperoSiBuildInputs? siInputs)
	{
		bool flag = props.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth;
		PlayGoSourceConfiguration playGoSourceConfiguration = ResolvePlayGoConfiguration(sourceFolder, props.PlayGoChunkCount, props.SourceMode, props.ProjectFilePath, props.PreserveSourcePlayGoLayout, (!props.OverrideSourcePlayGoLanguages && props.PlayGoLanguageMask == ulong.MaxValue) ? ((ulong?)null) : new ulong?(props.PlayGoLanguageMask));
		log(flag ? "Preparing PLAINTEXT_NOAUTH publisher PPR-PFS and NAPS image..." : "Preparing native publisher data-first PPR-PFS and NAPS image...");
		long num = ToUnixSeconds(props.TimeStamp);
		string text = Path.Combine(ResolveTemporaryDirectory(props.TemporaryDirectory), "libprospero-publisher-" + Guid.NewGuid().ToString("N"));
		string text2 = text + ".pfs_image.dat";
		string path = text + ".naps_pkg_layout.dat";
		bool flag2 = !string.IsNullOrWhiteSpace(props.PrepositionedFihOutputPath);
		if (flag2 && !props.DeferPublisherPfsEmbedding)
		{
			throw new InvalidOperationException("Direct FIH outer output requires deferred CNT embedding.");
		}
		string text3 = (flag2 ? Path.GetFullPath(props.PrepositionedFihOutputPath) : (text + ".outer.pfs"));
		if (flag2 && string.Equals(text3, Path.GetFullPath(outputPath), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
		{
			throw new ArgumentException("The prepositioned FIH output and intermediate CNT paths must be different.", "outputPath");
		}
		nestedImageDigest = Array.Empty<byte>();
		siInputs = null;
		bool flag3 = props.PfsCompressionFormat == ProsperoPfsCompressionFormat.Version3;
		int num2 = ResolveTargetSdkMajor(props, sourceFolder);
		bool flag4 = flag3 && props.EnableShufflePatternAnalysis;
		ProsperoPfsShufflePattern preCompressionShufflePattern = (flag3 ? props.PreCompressionShufflePattern : ProsperoPfsShufflePattern.None);
		IReadOnlyList<ProsperoPfsRegionHint> regionHints;
		if (!flag3)
		{
			regionHints = Array.Empty<ProsperoPfsRegionHint>();
			log("PFSv2 compression profile: extended options are disabled; API/GP5/JSON region hints, shuffle patterns, predictive aliases and the input-check override are ignored.");
		}
		else if (flag4)
		{
			regionHints = ResolveCompressionRegionHints(props, log, includeJson: false);
			log("Automatic shuffle analysis will preserve API/GP5 ranges and regenerate JSON for the remaining blocks.");
		}
		else
		{
			regionHints = ResolveCompressionRegionHints(props, log);
		}
		log($"PFS compression format: v{(int)props.PfsCompressionFormat}; target SDK={((num2 > 0) ? (num2 + ".00") : "unknown")}; shuffle features={(flag3 ? "enabled" : "disabled")}, shuffle analysis={(flag4 ? "enabled" : "disabled")}, input check={((flag3 && props.SkipPfsInputDataAllowedCheck) ? "skipped" : "enabled")}.");
		try
		{
			Stopwatch stopwatch = Stopwatch.StartNew();
			log("[stage 1/5] Building and compressing the inner pfs_image.dat...");
			ProsperoPs5InnerImageResult prosperoPs5InnerImageResult = new ProsperoPs5InnerImageAssembler(num, 0u, props.PublisherAfidAssignments, (string message) =>
			{
				log(" [inner] " + message);
			}, props.CancellationToken, props.KrakenCompressionLevel, props.KrakenMaxDegreeOfParallelism, props.KrakenBackend, props.PublishingToolsLibraryPath, props.KrakenCompressionBlockSize, preCompressionShufflePattern, regionHints, props.EnableOuterBlockCoalescing, props.EnableRelocationAlignmentAdjustment, flag4, flag3 ? props.ShufflePredictionCompressionLevel : new int?(0), flag3 && props.SkipPfsInputDataAllowedCheck, props.MinimumLayoutSavingsBytes, props.MinimumLayoutSavingsPercent).BuildFromFsTreeToSpool(innerRoot, text2, props.NapsIntegrityProvider != null);
			log($"[stage 1/5] Inner image complete: {prosperoPs5InnerImageResult.ImageLength:N0} bytes in {stopwatch.Elapsed:hh\\:mm\\:ss\\.fff}.");
			if (flag4)
			{
				string text4 = SaveGeneratedCompressionRegionHints(props.SourceFolder, props.SourceMode, props.ProjectFilePath, prosperoPs5InnerImageResult.CompressionBlockSize, prosperoPs5InnerImageResult.GeneratedCompressionRegionHints);
				log($"[stage 1/5] Saved {prosperoPs5InnerImageResult.GeneratedCompressionRegionHints.Count:N0} optimized shuffle range(s) from {prosperoPs5InnerImageResult.AnalyzedShuffleBlockCount:N0} analyzed block(s) to " + text4 + ".");
			}
			stopwatch.Restart();
			props.CancellationToken.ThrowIfCancellationRequested();
			log("[stage 2/5] Generating NAPS file, block and integrity tables...");
			byte[] array = ProsperoNwonlyNapsGenerator.Generate(prosperoPs5InnerImageResult, null, props.NapsOuterBlockCmacKey);
			log($"[stage 2/5] NAPS layout complete: {array.Length:N0} bytes in {stopwatch.Elapsed:hh\\:mm\\:ss\\.fff}.");
			nestedImageDigest = ProsperoImageDigests.Sha3_256(array);
			List<ProsperoPs5MetaNode> source = (from n in prosperoPs5InnerImageResult.Nodes
				where !n.IsDirectory && n.ParentInode >= 0
				orderby n.Afid
				select n).ToList();
			List<string> list = source.Select((ProsperoPs5MetaNode n) => n.FullPath).ToList();
			byte[] fileChunks = playGoSourceConfiguration.SourceLayout?.AssignFiles(list, log) ?? new byte[list.Count];
			Dictionary<uint, byte> afidChunks = ((playGoSourceConfiguration.SourceLayout == null) ? null : source.Select((ProsperoPs5MetaNode node, int index) => (Afid: node.Afid, Chunk: fileChunks[index])).ToDictionary(((uint Afid, byte Chunk) item) => item.Afid, ((uint Afid, byte Chunk) item) => item.Chunk));
			uint playgoFileCount;
			uint num3;
			int num4;
			uint num5;
			long nestedMetaBaseBlocks;
			byte[] array2;
			byte[] array3;
			byte[] array4;
			bool flag5;
			int num6;
			checked
			{
				playgoFileCount = (uint)list.Count * 2;
				num3 = (uint)ProsperoNapsLayout.Parse(array).Counts.NumFiles - 1;
				num4 = Enumerable.Count(prosperoPs5InnerImageResult.Nodes, (ProsperoPs5MetaNode n) => !n.IsDirectory && n.ParentInode >= 0 && n.Mode == 33133);
				num5 = ContentVersionHigh(ReadParamJsonInfo(sourceFolder, props.SourceMode, props.ProjectFilePath).ContentVersion);
				nestedMetaBaseBlocks = unchecked(prosperoPs5InnerImageResult.MetaBaseLogical / 65536);
				byte[] outerPfsSeed = props.OuterPfsSeed;
				if (outerPfsSeed != null && outerPfsSeed.Length != 16)
				{
					throw new ArgumentException("Outer PFS seed must contain exactly 16 bytes.", "props");
				}
				array2 = props.NapsPfsImageSeed?.AsSpan().ToArray() ?? props.OuterPfsSeed?.AsSpan().ToArray() ?? (props.DeterministicBuild ? DeriveDeterministicOuterSeed(props.ContentId, props.Passcode) : RandomNumberGenerator.GetBytes(16));
				array3 = ProsperoPfsKeys.DerivePublisherPfsImageKey(props.PrimaryId ?? props.ContentId, props.Passcode, array2);
				if (props.NapsPfsImageKey != null && !CryptographicOperations.FixedTimeEquals(props.NapsPfsImageKey, array3))
				{
					throw new InvalidDataException("The supplied NAPS pfs-image-key does not match primary id, passcode and the effective outer-PFS seed.");
				}
				array4 = ProsperoPfsKeys.DeriveEkpfs(props.ContentId, props.Passcode);
				BuildFileIO.WriteAllBytes(path, array);
				flag5 = false;
				num6 = (int)unchecked(prosperoPs5InnerImageResult.ImageLength / 65536);
			}
			using ProsperoNapsPhysicalIntegrityCollector prosperoNapsPhysicalIntegrityCollector = new ProsperoNapsPhysicalIntegrityCollector(num6, array3, array2);
			ProsperoOuterPackageFileResult prosperoOuterPackageFileResult;
			try
			{
				props.CancellationToken.ThrowIfCancellationRequested();
				stopwatch.Restart();
				log(flag ? "[stage 3/5] Building plaintext/no-auth outer PFS..." : "[stage 3/5] Building and AES-XTS encrypting outer PFS...");
				prosperoOuterPackageFileResult = ProsperoOuterPfsBuilder.BuildForPackageToFile([
					new ProsperoOuterFileSource
					{
						Name = "pfs_image.dat",
						Path = text2,
						OpenStream = prosperoPs5InnerImageResult.ImageStreamFactory,
						StreamLength = ((prosperoPs5InnerImageResult.ImageStreamFactory == null) ? ((long?)null) : new long?(prosperoPs5InnerImageResult.ImageLength)),
						SizeCompressed = prosperoPs5InnerImageResult.Ndblock * 65536,
						Signed = false,
						PlaintextBlockObserver = prosperoNapsPhysicalIntegrityCollector.Observe
					},
					new ProsperoOuterFileSource
					{
						Name = "naps_pkg_layout.dat",
						Path = path,
						Signed = true
					}
				], new ProsperoOuterPfsBuildParameters
				{
					TimestampSeconds = num,
					TimestampNanoseconds = 0u,
					Seed = array2,
					ImageMode = props.PublisherImageMode
				}, flag ? null : array4, text3, !flag, props.CancellationToken, (string message) =>
				{
					log("[stage 3/5] " + message);
				}, props.KrakenMaxDegreeOfParallelism, flag2 ? 65536 : 0, flag2);
				prosperoPs5InnerImageResult.PhysicalBlockDigests = prosperoOuterPackageFileResult.ImageDigests.AsSpan(0, checked(num6 * 32)).ToArray();
				prosperoPs5InnerImageResult.PhysicalBlockCheckCodes = prosperoNapsPhysicalIntegrityCollector.GetCheckCodes();
				flag5 = true;
				log($"[stage 3/5] Outer PFS complete: {prosperoOuterPackageFileResult.PfsSize:N0} bytes, {prosperoOuterPackageFileResult.ImageDigests.Length / 32:N0} digest blocks in {stopwatch.Elapsed:hh\\:mm\\:ss\\.fff}.");
			}
			finally
			{
				TryDeleteTemp(path);
				if (!flag5)
				{
					TryDeleteTemp(text2);
				}
			}
			ulong num7 = Align((ulong)prosperoPs5InnerImageResult.ImageLength, 65536uL);
			ulong num8 = checked(65536 + (ulong)prosperoOuterPackageFileResult.PfsSize);
			ulong num9 = Math.Min((num7 >= 65536) ? (num7 - 65536) : 0, num8);
			ulong mchunk1Size = num8 - num9;
			IReadOnlyList<ProsperoPlayGo.ChunkExtent> mappedExtents = ((playGoSourceConfiguration.SourceLayout == null) ? null : ProsperoPlayGo.BuildMappedExtents(prosperoPs5InnerImageResult, afidChunks, checked(65536 + (ulong)prosperoOuterPackageFileResult.FileFirstBlock[0] * 65536), num8));
			SourceHooks.CapturePlayGo(prosperoPs5InnerImageResult, checked(65536 + (ulong)prosperoOuterPackageFileResult.FileFirstBlock[0] * 65536), num8);
			Pkg pkg = BuildContainer(props, array4, sourceFolder, (ulong)prosperoOuterPackageFileResult.PfsSize, prosperoOuterPackageFileResult.ImageDigests.Length, playgoFileCount, num9, mchunk1Size, list, publisherNwonly: true, array3, log, playGoSourceConfiguration, mappedExtents, fileChunks);
			((GenericEntry)pkg.Entries.First((Entry e) => e.Id == EntryId.IMAGEDIGS_DAT)).FileData = ProsperoImageDigests.ToStoredImageDigestTable(prosperoOuterPackageFileResult.ImageDigests);
			bool flag6 = false;
			bool flag7 = false;
			try
			{
				props.CancellationToken.ThrowIfCancellationRequested();
				stopwatch.Restart();
				log($"[stage 4/5] Writing CNT bodies and outer image ({pkg.Entries.Count:N0} entries)...");
				long num11;
				checked
				{
					long num10 = (long)(pkg.Header.body_offset + pkg.Header.body_size + pkg.Header.pfs_image_size);
					num11 = (props.DeferPublisherPfsEmbedding ? ((long)pkg.Header.pfs_image_offset) : num10);
				}
				using FileStream fileStream = BuildFileIO.Open(outputPath, FileMode.Create);
				fileStream.SetLength(num11);
				byte[] array5 = null;
				if (props.DeferPublisherPfsEmbedding)
				{
					checked
					{
						long num12 = unchecked((long)prosperoOuterPackageFileResult.SuperblockIndex) * 65536L;
						using FileStream fileStream2 = BuildFileIO.Open(text3, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.RandomAccess);
						fileStream2.Position = num12 + (flag2 ? 65536 : 0);
						array5 = new byte[65536];
						fileStream2.ReadExactly(array5);
						log($"[stage 4/5] Compact intermediate CNT: {num11:N0} metadata bytes; {prosperoOuterPackageFileResult.PfsSize:N0}-byte external PFS range is not allocated.");
						log(flag2 ? ($"[stage 4/5] Outer PFS already occupies its final FIH range ({prosperoOuterPackageFileResult.PfsSize:N0} bytes at 0x{65536:X}); " + "no staging copy is required.") : ($"[stage 4/5] Deferred {prosperoOuterPackageFileResult.PfsSize:N0}-byte outer PFS embedding; " + "the FIH finalizer will consume the staged image directly."));
					}
				}
				else
				{
					fileStream.Position = (long)pkg.Header.pfs_image_offset;
					log($"Writing publisher outer PFS at 0x{pkg.Header.pfs_image_offset:X} ({prosperoOuterPackageFileResult.PfsSize:N0} bytes)...");
					using FileStream source2 = BuildFileIO.Open(text3, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan);
					CopyToWithCancellation(source2, fileStream, props.CancellationToken, (string message) =>
					{
						log("[stage 4/5] " + message);
					}, "Copying outer PFS into CNT");
				}
				ProsperoPfsImageXmlOptions prosperoPfsImageXmlOptions = FinishContainer(pkg, fileStream, props, nestedImageDigest, log, array.Length, nestedMetaBaseBlocks, num5, (int)num3, num4, prosperoPs5InnerImageResult.SparseAfidHoles.Count, prosperoPs5InnerImageResult.EmptyFileLogicalOffsets.Count, prosperoOuterPackageFileResult.SuperblockIndex, prosperoPs5InnerImageResult.Ndblock, array5);
				log($"[stage 4/5] CNT image complete: {num11:N0} bytes in {stopwatch.Elapsed:hh\\:mm\\:ss\\.fff}.");
				byte[] array6 = (pkg.Entries.FirstOrDefault((Entry e) => e.Id == EntryId.PLAYGO_CHUNK_DAT) as GenericEntry)?.FileData;
				long num13 = prosperoPfsImageXmlOptions.PfsImageOffset + prosperoPfsImageXmlOptions.PfsImageSize;
				prosperoPfsImageXmlOptions.OuterPfsTree = prosperoOuterPackageFileResult.Tree;
				prosperoPfsImageXmlOptions.ChunkInfo = new ProsperoChunkInfoModel
				{
					PlayGoChunkDatSize = (array6?.Length ?? 0),
					TotalSize = num13,
					Outer0Size = checked((long)num7),
					Outer1Size = num13 - (long)num7
				};
				List<(string, long)> list2 = (from n in prosperoPs5InnerImageResult.Nodes
					where !n.IsDirectory && n.ParentInode >= 0 && n.Size != 0
					orderby n.Afid
					select (Path: n.FullPath.TrimStart('/'), Size: n.Size)).ToList();
				list2.Add(("*PFSmetadata", prosperoOuterPackageFileResult.PfsSize));
				siInputs = new ProsperoSiBuildInputs
				{
					Xml = prosperoPfsImageXmlOptions,
					CreationTime = props.CreationTime,
					PlayGoChunkDat = array6,
					InnerImageSize = (long)num7,
					InnerNdblock = prosperoPs5InnerImageResult.Ndblock,
					NapsLayoutSize = (ulong)array.Length,
					FihNapsFileCount = num3,
					SparseAfidCount = prosperoPs5InnerImageResult.SparseAfidHoles.Count,
					EmptyFileCount = prosperoPs5InnerImageResult.EmptyFileLogicalOffsets.Count,
					NapsMeta18 = props.NapsMeta18,
					NapsIntegrityProvider = props.NapsIntegrityProvider,
					NapsPfsImageKey = array3,
					NapsPfsImageSeed = array2,
					IncludePfsImageXml = false,
					ContentFiles = list2,
					InnerImage = prosperoPs5InnerImageResult,
					TemporaryInnerImagePath = text2,
					TemporaryOuterImagePath = ((props.DeferPublisherPfsEmbedding && !flag2) ? text3 : null),
					PrepositionedOuterImagePath = (flag2 ? text3 : null),
					PrecomputedOuterBlockCrc32C = (flag2 ? prosperoOuterPackageFileResult.BlockCrc32C : null),
					NestedMetaBaseBlocks = nestedMetaBaseBlocks,
					ContentVersionHigh = num5,
					AppFileCount = num4,
					OuterSuperblockIndex = prosperoOuterPackageFileResult.SuperblockIndex
				};
				int value = ((array6 != null && array6.Length >= 12) ? BinaryPrimitives.ReadUInt16LittleEndian(array6.AsSpan(10, 2)) : 0);
				log($"[stage 5/5] Finalization inputs ready: {list2.Count:N0} content records, PlayGo={value} chunk(s), SI will be generated from the final mount image.");
				flag6 = true;
				flag7 = props.DeferPublisherPfsEmbedding;
			}
			finally
			{
				if (!flag7)
				{
					TryDeleteTemp(text3);
				}
				if (!flag6)
				{
					TryDeleteTemp(text2);
				}
			}
		}
		catch
		{
			TryDeleteTemp(path);
			TryDeleteTemp(text3);
			TryDeleteTemp(text2);
			throw;
		}
	}

	internal static int ResolveTargetSdkMajor(ProsperoPkgBuildProperties props, string sourceFolder)
	{
		ulong? sdkVersionOverride = props.SdkVersionOverride;
		ulong result;
		if (sdkVersionOverride.HasValue)
		{
			ulong valueOrDefault = sdkVersionOverride.GetValueOrDefault();
			result = ProsperoSdkVersions.ToPackageVersion(valueOrDefault);
		}
		else
		{
			string text = ReadParamJsonInfo(sourceFolder, props.SourceMode, props.ProjectFilePath).SdkVersion.Trim();
			if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			{
				string text2 = text;
				text = text2.Substring(2, text2.Length - 2);
			}
			if (!ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result))
			{
				return 0;
			}
		}
		byte b = checked((byte)(result >> 56));
		int num = b >> 4;
		int num2 = b & 0xF;
		if (num > 9 || num2 > 9)
		{
			return 0;
		}
		return num * 10 + num2;
	}

	private static IReadOnlyList<(string Path, long Size)> ReadPfsContentFiles(string imagePath)
	{
		using FileStream s = File.OpenRead(imagePath);
		using LibUltraPkg.Util.StreamReader r = new LibUltraPkg.Util.StreamReader(s, 0L);
		return new PfsReader(r, 0uL, null, null, null, 0L, encryptedDataAlreadyDecrypted: true).GetAllFiles().Select((PfsReader.File file) =>
		{
			string text = file.FullName.Replace('\\', '/').TrimStart('/');
			if (text.StartsWith("uroot/", StringComparison.Ordinal))
			{
				string text2 = text;
				text = text2.Substring(6, text2.Length - 6);
			}
			return (Path: text, Size: file.size);
		}).ToList();
	}

	private static ProsperoInnerCompression ResolveInnerCompression(ProsperoPkgBuildProperties props)
	{
		if (props.InnerCompression == ProsperoInnerCompression.None)
		{
			if (!props.CompressInnerImage)
			{
				return ProsperoInnerCompression.None;
			}
			return ProsperoInnerCompression.Zlib;
		}
		return props.InnerCompression;
	}

	private static FSFile BuildKrakenInnerFile(PfsBuilder innerPfs, ProsperoPfsCompressionFormat format, int compressionLevel, string temporaryDirectory, Action<string> log, out string? tmpRaw, out string? tmpKraken)
	{
		tmpRaw = null;
		tmpKraken = null;
		long num = innerPfs.CalculatePfsSize();
		if (num > Array.MaxLength)
		{
			log($"Inner image is {num:N0} bytes; too large for the in-memory Kraken packer — storing it raw.");
			return new FSFile(innerPfs);
		}
		string text = Path.Combine(temporaryDirectory, "psmt_pfs_" + Guid.NewGuid().ToString("N") + ".raw");
		string text2 = Path.Combine(temporaryDirectory, "psmt_pfs_" + Guid.NewGuid().ToString("N") + ".kpfs");
		log($"Compressing inner pfs_image.dat ({num:N0} bytes raw) with Kraken (PFSv{(int)format})...");
		byte[] array;
		using (FileStream fileStream = BuildFileIO.Open(text, FileMode.Create))
		{
			innerPfs.WriteImage(fileStream);
			tmpRaw = text;
			fileStream.Flush();
			long length = fileStream.Length;
			fileStream.Position = 0L;
			array = new byte[length];
			fileStream.ReadExactly(array, 0, array.Length);
		}
		byte[] array2 = ProsperoCompressedPfsImage.Pack(array, compressionLevel, 262144, format);
		byte[] array3 = CompressedPfsFile.Parse(array2).Decompress();
		bool flag = array3.Length == array.Length && array3.AsSpan().SequenceEqual(array);
		if (!flag || array2.Length >= array.Length)
		{
			log(flag ? "Inner image is incompressible with Kraken; storing it raw." : "Kraken round-trip validation failed; storing the inner image raw.");
			TryDeleteTemp(tmpRaw);
			tmpRaw = null;
			return new FSFile(innerPfs);
		}
		BuildFileIO.WriteAllBytes(text2, array2);
		tmpKraken = text2;
		TryDeleteTemp(tmpRaw);
		tmpRaw = null;
		log($"Inner pfs_image.dat Kraken-compressed to {array2.Length:N0} bytes ({(double)array2.Length / (double)array.Length:P1} of raw).");
		long size = array2.Length;
		string krakenPath = text2;
		return new FSFile((Stream s) =>
		{
			using FileStream fileStream2 = File.OpenRead(krakenPath);
			fileStream2.CopyTo(s);
		}, "pfs_image.dat", size);
	}

	private static FSFile BuildCompressedInnerFile(PfsBuilder innerPfs, int zlibLevel, int maxDegreeOfParallelism, string temporaryDirectory, Action<string> log, out string? tmpRaw, out string? tmpPfsc, out byte[] innerImageDigest)
	{
		tmpRaw = null;
		tmpPfsc = null;
		innerImageDigest = Array.Empty<byte>();
		long num = innerPfs.CalculatePfsSize();
		int num2 = ((maxDegreeOfParallelism == 0) ? Math.Max(1, Environment.ProcessorCount) : maxDegreeOfParallelism);
		string text = Path.Combine(temporaryDirectory, "psmt_pfs_" + Guid.NewGuid().ToString("N") + ".raw");
		string text2 = Path.Combine(temporaryDirectory, "psmt_pfs_" + Guid.NewGuid().ToString("N") + ".pfsc");
		log($"Compressing inner pfs_image.dat ({num:N0} bytes raw, zlib level {zlibLevel}, {num2} worker(s))...");
		using (FileStream fileStream = BuildFileIO.Open(text, FileMode.Create))
		{
			fileStream.SetLength(num);
			fileStream.Position = 0L;
			innerPfs.WriteImage(fileStream);
			tmpRaw = text;
			fileStream.Flush();
			innerImageDigest = Crypto.Sha3_256(fileStream);
			PfscEncodeStats pfscEncodeStats;
			using (FileStream output = BuildFileIO.Open(text2, FileMode.Create))
			{
				fileStream.Position = 0L;
				pfscEncodeStats = PfscEncoder.Encode(fileStream, num, output, new PfscEncoderOptions
				{
					BlockSize = 65536,
					ZlibLevel = zlibLevel,
					MaxDegreeOfParallelism = num2
				});
			}
			tmpPfsc = text2;
			long length = new FileInfo(text2).Length;
			if (pfscEncodeStats.StoredRaw || length >= num)
			{
				log("Inner image is incompressible; storing it raw (size-stable PFSC wrapper).");
				TryDeleteTemp(tmpPfsc);
				tmpPfsc = null;
				return BuildStoredInnerFile(text, num);
			}
			log($"Inner pfs_image.dat compressed to {length:N0} bytes ({(double)length / (double)num:P1} of raw, {pfscEncodeStats.CompressedBlocks}/{pfscEncodeStats.BlockCount} blocks).");
		}
		TryDeleteTemp(tmpRaw);
		tmpRaw = null;
		string pfscPath = text2;
		long length2 = new FileInfo(pfscPath).Length;
		return new FSFile((Stream s) =>
		{
			using FileStream fileStream2 = File.OpenRead(pfscPath);
			fileStream2.CopyTo(s);
		}, "pfs_image.dat", length2, num, compress: true);
	}

	private static FSFile BuildStoredInnerFile(string rawPath, long rawSize)
	{
		PFSCWriter pfsc = new PFSCWriter(rawSize);
		return new FSFile((Stream destination) =>
		{
			pfsc.WritePFSCHeader(destination);
			using FileStream fileStream = BuildFileIO.Open(rawPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan);
			fileStream.CopyTo(destination, 1048576);
		}, "pfs_image.dat", checked(rawSize + pfsc.HeaderSize), rawSize, compress: true);
	}

	private static void CopyToWithCancellation(Stream source, Stream destination, CancellationToken cancellationToken, Action<string>? progressLogger = null, string progressOperation = "Copying data")
	{
		byte[] array = new byte[1048576];
		long totalUnits = (source.CanSeek ? (source.Length - source.Position) : 0);
		long num = 0L;
		ProsperoProgressReporter prosperoProgressReporter = new ProsperoProgressReporter(progressLogger, progressOperation, totalUnits, 1L);
		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();
			int num2 = source.Read(array, 0, array.Length);
			if (num2 != 0)
			{
				destination.Write(array, 0, num2);
				num += num2;
				prosperoProgressReporter.Report(num);
				continue;
			}
			break;
		}
	}

	private static void TryDeleteTemp(string? path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return;
		}
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	private static void TryDeleteTempDirectory(string path)
	{
		try
		{
			string fullPath = Path.GetFullPath(path);
			string fullPath2 = Path.GetFullPath(Path.GetTempPath());
			if (fullPath.StartsWith(fullPath2, StringComparison.OrdinalIgnoreCase) && Directory.Exists(fullPath))
			{
				Directory.Delete(fullPath, recursive: true);
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	internal static FSDir BuildInnerTree(string sourceFolder, string passcode, ProsperoVolumeType volumeType, ulong? sdkVersionOverride = null, ProsperoSourceMode sourceMode = ProsperoSourceMode.Automatic, string? projectFilePath = null, CancellationToken cancellationToken = default(CancellationToken), Action<string>? logger = null)
	{
		FSDir fSDir = new FSDir();
		Dictionary<FSDir, Dictionary<string, FSDir>> mappedDirectoryIndexes = new Dictionary<FSDir, Dictionary<string, FSDir>>();
		Dictionary<FSDir, Dictionary<string, FSFile>> mappedFileIndexes = new Dictionary<FSDir, Dictionary<string, FSFile>>();
		long scannedFiles = 0L;
		long scannedBytes = 0L;
		logger?.Invoke("Source tree scan: started.");
		string text = ResolveGp5Project(sourceFolder, sourceMode, projectFilePath);
		if (text == null)
		{
			Populate(fSDir, sourceFolder, null, null, null, null, skipVirtualDecryptedRoot: true);
		}
		else
		{
			Gp5Project gp5Project = Gp5Project.ReadFrom(text);
			string directoryName = Path.GetDirectoryName(text);
			if (gp5Project.Layout == Gp5Layout.Flat)
			{
				foreach (Gp5File file in gp5Project.Files)
				{
					AddManifestFile(fSDir, file, directoryName, "");
				}
				foreach (Gp5Dir folder in gp5Project.Folders)
				{
					ApplyManifestDirectory(fSDir, folder, directoryName, "");
				}
			}
			else
			{
				string text2 = ResolveManifestPath(directoryName, gp5Project.RootDir.SourcePath, directoryName);
				if (!Directory.Exists(text2))
				{
					throw new DirectoryNotFoundException("GP5 rootdir source was not found: " + text2);
				}
				string[] dirExcludes = ParseExcludeMasks(gp5Project.RootDir.DirExclude);
				string[] fileExcludes = ParseExcludeMasks(gp5Project.RootDir.FileExclude);
				string[] globalExcludes = ParseExcludeMasks(gp5Project.GlobalExclude);
				Populate(fSDir, text2, text2, dirExcludes, fileExcludes, globalExcludes);
				foreach (Gp5Dir directory in gp5Project.RootDir.Directories)
				{
					ApplyManifestDirectory(fSDir, directory, directoryName, "");
				}
				foreach (Gp5File file2 in gp5Project.RootDir.Files)
				{
					AddManifestFile(fSDir, file2, directoryName, "", replaceExisting: true);
				}
			}
		}
		logger?.Invoke($"Source tree scan: complete. {scannedFiles:N0} files, {scannedBytes:N0} bytes.");
		string[] array = new string[2] { "entitlements.txt", "entitlement_key.dat" };
		foreach (string name in array)
		{
			if (fSDir.Files.RemoveAll((FSFile file) => file.name.Equals(name, StringComparison.OrdinalIgnoreCase)) > 0)
			{
				logger?.Invoke("Excluded /" + name + " from the package.");
			}
		}
		if (fSDir.Dirs.RemoveAll((FSDir directory) => directory.name.Equals("decrypted", StringComparison.OrdinalIgnoreCase)) > 0)
		{
			logger?.Invoke("Excluded /decrypted/ host decryption artifacts from the package.");
		}
		FilterFakeLibraryDirectory(fSDir);
		FSDir fSDir2 = fSDir.Dirs.FirstOrDefault((FSDir d) => d.name == "sce_sys");
		if (fSDir2 != null)
		{
			fSDir2.Files.RemoveAll((FSFile f) => f.name == "pfs-version.dat");
			byte[] bytes = Encoding.ASCII.GetBytes(NormalizePfsContentVersion(ReadParamJsonInfo(sourceFolder, sourceMode, projectFilePath).ContentVersion));
			AddFile(fSDir2, "pfs-version.dat", bytes);
			if (volumeType == ProsperoVolumeType.Application && !fSDir2.Files.Any((FSFile f) => f.name == "keystone"))
			{
				byte[] data = Crypto.CreateKeystone(passcode, 3);
				AddFile(fSDir2, "keystone", data);
			}
			if (volumeType == ProsperoVolumeType.Application)
			{
				EnsureAboutRightSprx(fSDir2);
			}
			EnsureUcpArchives(fSDir2);
		}
		if (volumeType == ProsperoVolumeType.Application)
		{
			ConvertLooseElfExecutables(fSDir, sdkVersionOverride, cancellationToken);
		}
		return fSDir;
		static void AddFile(FSDir dir, string name2, byte[] array2)
		{
			dir.Files.Add(new FSFile((Stream s) =>
			{
				s.Write(array2, 0, array2.Length);
			}, name2, array2.Length)
			{
				Parent = dir
			});
		}
		void AddManifestFile(FSDir rootDir, Gp5File file, string projectDirectory, string destinationPrefix, bool replaceExisting = false)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string text3 = CombineDestination(destinationPrefix, file.DestinationPath);
			if (!string.IsNullOrWhiteSpace(text3) && !IsHostArtifact(text3))
			{
				string text4 = ResolveManifestPath(projectDirectory, file.SourcePath, Path.Combine(projectDirectory, text3.Replace('/', Path.DirectorySeparatorChar)));
				if (!File.Exists(text4))
				{
					throw new FileNotFoundException("GP5 source file was not found for '" + text3 + "'.", text4);
				}
				FSFile fSFile = AddMappedFile(rootDir, text3, text4, replaceExisting);
				scannedFiles++;
				checked
				{
					scannedBytes += fSFile.Size;
					ReportScanProgress();
				}
			}
		}
		FSFile AddMappedFile(FSDir rootDir, string destination, string sourcePath, bool replaceExisting = false)
		{
			string[] array2 = SplitDestination(destination);
			if (array2.Length == 0)
			{
				throw new InvalidDataException("GP5 file destination must not be empty.");
			}
			FSDir fSDir3 = rootDir;
			for (int j = 0; j < array2.Length - 1; j++)
			{
				Dictionary<string, FSDir> dictionary = GetDirectoryIndex(fSDir3);
				dictionary.TryGetValue(array2[j], out var value);
				if (value == null)
				{
					value = new FSDir
					{
						name = array2[j],
						Parent = fSDir3
					};
					fSDir3.Dirs.Add(value);
					dictionary.Add(array2[j], value);
				}
				fSDir3 = value;
			}
			string text3 = array2[^1];
			Dictionary<string, FSFile> dictionary2 = GetFileIndex(fSDir3);
			dictionary2.TryGetValue(text3, out var value2);
			if (value2 != null && !replaceExisting)
			{
				throw new InvalidDataException("GP5 declares destination '" + destination + "' more than once.");
			}
			if (value2 != null)
			{
				fSDir3.Files.Remove(value2);
				dictionary2.Remove(text3);
			}
			FSFile fSFile = new FSFile(sourcePath)
			{
				name = text3,
				Parent = fSDir3
			};
			fSDir3.Files.Add(fSFile);
			dictionary2.Add(text3, fSFile);
			return fSFile;
		}
		void ApplyManifestDirectory(FSDir rootDir, Gp5Dir mapping, string projectDirectory, string destinationPrefix)
		{
			string text3 = CombineDestination(destinationPrefix, mapping.DestinationPath);
			if (IsHostArtifact(text3))
			{
				return;
			}
			FSDir fSDir3 = EnsureMappedDirectory(rootDir, text3, !mapping.Virtual);
			if (!string.IsNullOrWhiteSpace(mapping.SourcePath))
			{
				mappedDirectoryIndexes.Remove(fSDir3);
				mappedFileIndexes.Remove(fSDir3);
				string text4 = ResolveManifestPath(projectDirectory, mapping.SourcePath, projectDirectory);
				if (!Directory.Exists(text4))
				{
					throw new DirectoryNotFoundException("GP5 source directory was not found for '" + text3 + "': " + text4);
				}
				Populate(fSDir3, text4, text4, ParseExcludeMasks(mapping.DirExclude), ParseExcludeMasks(mapping.FileExclude));
			}
			foreach (Gp5Dir directory2 in mapping.Directories)
			{
				ApplyManifestDirectory(rootDir, directory2, projectDirectory, text3);
			}
			foreach (Gp5File file3 in mapping.Files)
			{
				AddManifestFile(rootDir, file3, projectDirectory, text3, replaceExisting: true);
			}
		}
		static FSFile? BuildNormalizedSelf(FSFile file, ulong? sdkVersion)
		{
			string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(file.name);
			if (string.IsNullOrEmpty(file.SourcePath))
			{
				byte[] array2 = BuildNormalizedSelfBytes(ReadNode(file), fileNameWithoutExtension, sdkVersion);
				if (array2 != null)
				{
					return CreateReplacement(file, array2);
				}
				return null;
			}
			string sourcePath = file.SourcePath;
			SelfRewritePlan plan;
			using (FileStream fileStream = OpenExecutableProbe(sourcePath))
			{
				if (!ProsperoFself.TryBuildSelfRewritePlan(fileStream, sdkVersion, out plan) || (object)plan == null)
				{
					return null;
				}
				if (sdkVersion.HasValue && !plan.HasVersionTrailer)
				{
					plan = plan with
					{
						PatchOffset = fileStream.Length,
						Patch = ProsperoFself.BuildSdkVersionRecord(fileNameWithoutExtension, sdkVersion.Value)
					};
				}
			}
			if (!plan.RequiresRewrite)
			{
				return null;
			}
			long size = ((plan.Patch.Length == 0) ? file.Size : checked(plan.PatchOffset + plan.Patch.LongLength));
			return new FSFile((Stream destination) =>
			{
				using FileStream fileStream2 = BuildFileIO.Open(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan);
				long length = ((plan.Patch.Length == 0) ? fileStream2.Length : plan.PatchOffset);
				CopySelfPrefix(fileStream2, destination, length, plan.RewriteMagic);
				if (plan.Patch.Length != 0)
				{
					destination.Write(plan.Patch, 0, plan.Patch.Length);
				}
			}, file.name, size)
			{
				Parent = file.Parent,
				LayoutPriority = file.LayoutPriority
			};
		}
		static byte[]? BuildNormalizedSelfBytes(byte[] image, string moduleName, ulong? sdkVersion)
		{
			checked
			{
				using MemoryStream image2 = new MemoryStream(image, writable: false);
				if (!ProsperoFself.TryBuildSelfRewritePlan(image2, sdkVersion, out SelfRewritePlan plan) || (object)plan == null)
				{
					return null;
				}
				if (sdkVersion.HasValue && !plan.HasVersionTrailer)
				{
					plan = plan with
					{
						PatchOffset = image.LongLength,
						Patch = ProsperoFself.BuildSdkVersionRecord(moduleName, sdkVersion.Value)
					};
				}
				if (!plan.RequiresRewrite)
				{
					return null;
				}
				byte[] array2;
				if (plan.Patch.Length == 0)
				{
					array2 = image.AsSpan().ToArray();
				}
				else
				{
					int num = (int)plan.PatchOffset;
					array2 = new byte[num + plan.Patch.Length];
					image.AsSpan(0, num).CopyTo(array2);
					plan.Patch.CopyTo(array2, num);
				}
				if (plan.RewriteMagic)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array2, 4009038932u);
				}
				return array2;
			}
		}
		static string CombineDestination(string prefix, string child)
		{
			return ProsperoPlayGo.NormalizeSourceDestination(prefix, child);
		}
		static void ConvertLooseElfExecutables(FSDir rootDir, ulong? sdkVersion, CancellationToken cancellationToken2)
		{
			object obj;
			if (sdkVersion.HasValue)
			{
				ulong valueOrDefault = sdkVersion.GetValueOrDefault();
				obj = ProsperoFself.BuildSdkVersionTuple(valueOrDefault);
			}
			else
			{
				obj = null;
			}
			byte[] applicationSceVersion = (byte[])obj;
			bool applicationSceVersionLoaded = sdkVersion.HasValue;
			byte[] cachedApplicationElf = null;
			bool? applicationIsLooseElf = null;
			FSFile executable = rootDir.Files.FirstOrDefault((FSFile file) => file.name.Equals("eboot.bin", StringComparison.Ordinal));
			if (executable != null)
			{
				cancellationToken2.ThrowIfCancellationRequested();
				applicationIsLooseElf = IsLooseElf(executable);
				if (applicationIsLooseElf.Value)
				{
					cachedApplicationElf = ReadNode(executable);
				}
			}
			HashSet<string> processedPaths = new HashSet<string>(StringComparer.Ordinal);
			ConvertPrxFiles(rootDir);
			int num = ((executable == null) ? (-1) : rootDir.Files.IndexOf(executable));
			if (num >= 0)
			{
				ConvertFile(rootDir, num, "/eboot.bin");
			}
			ConvertRootDirectory("fakelib");
			ConvertRootDirectory("sce_module");
			FSDir fSDir3 = rootDir.Dirs.FirstOrDefault((FSDir directory) => directory.name.Equals("sce_sys", StringComparison.Ordinal))?.Dirs.FirstOrDefault((FSDir directory) => directory.name.Equals("about", StringComparison.Ordinal));
			if (fSDir3 != null)
			{
				ConvertDirectory(fSDir3, "/sce_sys/about");
			}
			void ConvertDirectory(FSDir directory, string directoryPath)
			{
				cancellationToken2.ThrowIfCancellationRequested();
				for (int j = 0; j < directory.Files.Count; j++)
				{
					cancellationToken2.ThrowIfCancellationRequested();
					ConvertFile(directory, j, directoryPath + "/" + directory.Files[j].name);
				}
				foreach (FSDir dir in directory.Dirs)
				{
					ConvertDirectory(dir, directoryPath + "/" + dir.name);
				}
			}
			void ConvertFile(FSDir directory, int fileIndex, string path)
			{
				if (processedPaths.Add(path))
				{
					FSFile fSFile = directory.Files[fileIndex];
					if (!((fSFile == executable && applicationIsLooseElf.HasValue) ? applicationIsLooseElf.Value : IsLooseElf(fSFile)))
					{
						if (IsSelf(fSFile))
						{
							FSFile fSFile2 = BuildNormalizedSelf(fSFile, sdkVersion);
							if (fSFile2 != null)
							{
								directory.Files[fileIndex] = fSFile2;
							}
						}
					}
					else
					{
						byte[] array2 = ((fSFile == executable && cachedApplicationElf != null) ? cachedApplicationElf : ReadNode(fSFile));
						object obj2;
						if (sdkVersion.HasValue)
						{
							ulong valueOrDefault2 = sdkVersion.GetValueOrDefault();
							obj2 = new FselfOptions
							{
								SceVersionName = Path.GetFileNameWithoutExtension(fSFile.name),
								SceVersionRecord = applicationSceVersion,
								SdkVersionOverride = valueOrDefault2
							};
						}
						else
						{
							obj2 = null;
						}
						FselfOptions options = (FselfOptions)obj2;
						bool flag = !path.Equals("/eboot.bin", StringComparison.Ordinal);
						if ((!sdkVersion.HasValue & flag) && !ProsperoFself.TryGetSceVersionRecord(array2, out byte[] _))
						{
							byte[] array3 = GetApplicationSceVersion();
							if (array3 != null)
							{
								options = new FselfOptions
								{
									SceVersionName = Path.GetFileNameWithoutExtension(fSFile.name),
									SceVersionRecord = array3
								};
							}
						}
						byte[] fself = ProsperoFself.MakeFself(array2, options);
						directory.Files[fileIndex] = new FSFile((Stream output) =>
						{
							output.Write(fself, 0, fself.Length);
						}, fSFile.name, fself.Length)
						{
							Parent = directory,
							LayoutPriority = fSFile.LayoutPriority
						};
					}
				}
			}
			void ConvertPrxFiles(FSDir directory)
			{
				cancellationToken2.ThrowIfCancellationRequested();
				for (int j = 0; j < directory.Files.Count; j++)
				{
					cancellationToken2.ThrowIfCancellationRequested();
					FSFile fSFile = directory.Files[j];
					if (fSFile.name.EndsWith(".prx", StringComparison.OrdinalIgnoreCase))
					{
						ConvertFile(directory, j, fSFile.FullPath());
					}
				}
				foreach (FSDir dir2 in directory.Dirs)
				{
					ConvertPrxFiles(dir2);
				}
			}
			void ConvertRootDirectory(string text3)
			{
				FSDir fSDir4 = rootDir.Dirs.FirstOrDefault((FSDir child) => child.name.Equals(text3, StringComparison.Ordinal));
				if (fSDir4 != null)
				{
					ConvertDirectory(fSDir4, "/" + text3);
				}
			}
			byte[]? GetApplicationSceVersion()
			{
				if (applicationSceVersionLoaded)
				{
					return applicationSceVersion;
				}
				applicationSceVersionLoaded = true;
				if (executable == null)
				{
					return null;
				}
				if (cachedApplicationElf != null)
				{
					ProsperoFself.TryGetSceVersionRecord(cachedApplicationElf, out applicationSceVersion);
				}
				else if (!string.IsNullOrEmpty(executable.SourcePath))
				{
					using FileStream image = OpenExecutableProbe(executable.SourcePath);
					ProsperoFself.TryGetSceVersionRecord(image, out applicationSceVersion);
				}
				else
				{
					ProsperoFself.TryGetSceVersionRecord(ReadNode(executable), out applicationSceVersion);
				}
				if (applicationSceVersion.Length == 0)
				{
					applicationSceVersion = null;
				}
				return applicationSceVersion;
			}
		}
		static void CopyPrefix(Stream source, Stream destination, long length)
		{
			byte[] array2 = new byte[1048576];
			long num = length;
			while (num != 0L)
			{
				int num2 = source.Read(array2, 0, (int)Math.Min(array2.Length, num));
				if (num2 == 0)
				{
					throw new EndOfStreamException();
				}
				destination.Write(array2, 0, num2);
				num -= num2;
			}
		}
		static void CopySelfPrefix(Stream source, Stream destination, long length, bool rewriteMagic)
		{
			if (!rewriteMagic)
			{
				CopyPrefix(source, destination, length);
			}
			else
			{
				if (length < 4)
				{
					throw new InvalidDataException("SELF rewrite prefix is smaller than its magic.");
				}
				Span<byte> span = stackalloc byte[4];
				BinaryPrimitives.WriteUInt32LittleEndian(span, 4009038932u);
				destination.Write(span);
				source.Position = 4L;
				CopyPrefix(source, destination, length - 4);
			}
		}
		static FSFile CreateReplacement(FSFile original, byte[] array2)
		{
			return new FSFile((Stream destination) =>
			{
				destination.Write(array2, 0, array2.Length);
			}, original.name, array2.Length)
			{
				Parent = original.Parent,
				LayoutPriority = original.LayoutPriority
			};
		}
		FSDir EnsureMappedDirectory(FSDir rootDir, string destination, bool replaceLeaf)
		{
			string[] array2 = SplitDestination(destination);
			FSDir fSDir3 = rootDir;
			for (int j = 0; j < array2.Length; j++)
			{
				Dictionary<string, FSDir> dictionary = GetDirectoryIndex(fSDir3);
				dictionary.TryGetValue(array2[j], out var value);
				if (((value != null) & replaceLeaf) && j == array2.Length - 1)
				{
					fSDir3.Dirs.Remove(value);
					dictionary.Remove(array2[j]);
					value = null;
				}
				if (value == null)
				{
					value = new FSDir
					{
						name = array2[j],
						Parent = fSDir3
					};
					fSDir3.Dirs.Add(value);
					dictionary.Add(array2[j], value);
				}
				fSDir3 = value;
			}
			return fSDir3;
		}
		static void FilterFakeLibraryDirectory(FSDir rootDir)
		{
		}
		Dictionary<string, FSDir> GetDirectoryIndex(FSDir directory)
		{
			if (mappedDirectoryIndexes.TryGetValue(directory, out Dictionary<string, FSDir> value))
			{
				return value;
			}
			value = new Dictionary<string, FSDir>(StringComparer.Ordinal);
			foreach (FSDir dir3 in directory.Dirs)
			{
				if (!value.TryAdd(dir3.name, dir3))
				{
					throw new InvalidDataException("Source tree contains duplicate directory '" + dir3.name + "'.");
				}
			}
			mappedDirectoryIndexes.Add(directory, value);
			return value;
		}
		Dictionary<string, FSFile> GetFileIndex(FSDir directory)
		{
			if (mappedFileIndexes.TryGetValue(directory, out Dictionary<string, FSFile> value))
			{
				return value;
			}
			value = new Dictionary<string, FSFile>(StringComparer.Ordinal);
			foreach (FSFile file4 in directory.Files)
			{
				if (!value.TryAdd(file4.name, file4))
				{
					throw new InvalidDataException("Source tree contains duplicate file '" + file4.name + "'.");
				}
			}
			mappedFileIndexes.Add(directory, value);
			return value;
		}
		static bool IsExcluded(string text3, string relativePath, IReadOnlyList<string> masks)
		{
			string normalized = relativePath.Replace('\\', '/');
			return masks.Any((string mask) => FileSystemName.MatchesSimpleExpression(mask, text3) || FileSystemName.MatchesSimpleExpression(mask.Replace('\\', '/'), normalized));
		}
		static bool IsHostArtifact(string destination)
		{
			return ProsperoPlayGo.IsOmittedSourcePath(ProsperoPlayGo.NormalizeSourceDestination("", destination));
		}
		static bool IsLooseElf(FSFile file)
		{
			if (!string.IsNullOrEmpty(file.SourcePath))
			{
				using (FileStream image = OpenExecutableProbe(file.SourcePath))
				{
					return ProsperoFself.IsElf(image);
				}
			}
			return ProsperoFself.IsElf(ReadNode(file));
		}
		static bool IsSelf(FSFile file)
		{
			if (!string.IsNullOrEmpty(file.SourcePath))
			{
				using (FileStream fileStream = OpenExecutableProbe(file.SourcePath))
				{
					Span<byte> span = stackalloc byte[32];
					int j;
					int num2;
					for (j = 0; j < span.Length; j += num2)
					{
						int num = j;
						num2 = fileStream.Read(span.Slice(num, span.Length - num));
						if (num2 == 0)
						{
							break;
						}
					}
					return ProsperoFself.IsSelf(span.Slice(0, j));
				}
			}
			return ProsperoFself.IsSelf(ReadNode(file));
		}
		static FileStream OpenExecutableProbe(string path)
		{
			return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
		}
		static string[] ParseExcludeMasks(string? value)
		{
			if (!string.IsNullOrWhiteSpace(value))
			{
				return value.Split(new char[2] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			}
			return Array.Empty<string>();
		}
		void Populate(FSDir node, string path, string? sourceRoot = null, IReadOnlyList<string>? readOnlyList = null, IReadOnlyList<string>? readOnlyList2 = null, IReadOnlyList<string>? readOnlyList3 = null, bool skipVirtualDecryptedRoot = false)
		{
			if (sourceRoot == null)
			{
				sourceRoot = path;
			}
			if (readOnlyList == null)
			{
				readOnlyList = Array.Empty<string>();
			}
			if (readOnlyList2 == null)
			{
				readOnlyList2 = Array.Empty<string>();
			}
			if (readOnlyList3 == null)
			{
				readOnlyList3 = Array.Empty<string>();
			}
			foreach (FileSystemInfo item in new DirectoryInfo(path).EnumerateFileSystemInfos())
			{
				if (SourceHooks.IsJunk(item.Name))
				{
					continue;
				}
				cancellationToken.ThrowIfCancellationRequested();
				if (item is DirectoryInfo directoryInfo)
				{
					if (node.Parent != null || !directoryInfo.Name.Equals("decrypted", StringComparison.OrdinalIgnoreCase))
					{
						if (readOnlyList.Count != 0 || readOnlyList3.Count != 0)
						{
							string relativePath = Path.GetRelativePath(sourceRoot, directoryInfo.FullName);
							if (IsExcluded(directoryInfo.Name, relativePath, readOnlyList) || IsExcluded(directoryInfo.Name, relativePath, readOnlyList3))
							{
								continue;
							}
						}
						FSDir fSDir3 = new FSDir
						{
							name = directoryInfo.Name,
							Parent = node
						};
						node.Dirs.Add(fSDir3);
						Populate(fSDir3, directoryInfo.FullName, sourceRoot, readOnlyList, readOnlyList2, readOnlyList3, skipVirtualDecryptedRoot);
					}
				}
				else if (item is FileInfo fileInfo)
				{
					string name2 = fileInfo.Name;
					if ((node.Parent != null || !IsHostArtifact(name2)) && !name2.EndsWith(".gp4", StringComparison.OrdinalIgnoreCase) && !name2.EndsWith(".gp5", StringComparison.OrdinalIgnoreCase))
					{
						if (skipVirtualDecryptedRoot && name2.Equals("ext_info.dat", StringComparison.OrdinalIgnoreCase))
						{
							FSDir parent = node.Parent;
							if (parent != null && parent.Parent == null && string.Equals(node.name, "sce_sys", StringComparison.OrdinalIgnoreCase))
							{
								continue;
							}
						}
						if (readOnlyList2.Count != 0 || readOnlyList3.Count != 0)
						{
							string relativePath2 = Path.GetRelativePath(sourceRoot, fileInfo.FullName);
							if (IsExcluded(name2, relativePath2, readOnlyList2) || IsExcluded(name2, relativePath2, readOnlyList3))
							{
								continue;
							}
						}
						node.Files.Add(new FSFile(fileInfo.FullName, SourceHooks.LengthOf(fileInfo))
						{
							name = name2,
							Parent = node
						});
						scannedFiles++;
						checked
						{
							scannedBytes += SourceHooks.LengthOf(fileInfo);
							ReportScanProgress();
						}
					}
				}
			}
		}
		void ReportScanProgress()
		{
			if (scannedFiles % 10000 == 0L)
			{
				logger?.Invoke($"  scanning source: {scannedFiles:N0} files, {scannedBytes:N0} bytes...");
			}
		}
		static string ResolveManifestPath(string projectDirectory, string? source, string fallback)
		{
			string name2 = (string.IsNullOrWhiteSpace(source) ? fallback : source);
			name2 = Environment.ExpandEnvironmentVariables(name2);
			if (OperatingSystem.IsWindows() && name2.StartsWith('\\') && !name2.StartsWith("\\\\", StringComparison.Ordinal))
			{
				string text3 = name2;
				name2 = text3.Substring(1, text3.Length - 1);
			}
			name2 = name2.Replace('\\', Path.DirectorySeparatorChar);
			return Path.GetFullPath(Path.IsPathRooted(name2) ? name2 : Path.Combine(projectDirectory, name2));
		}
		static string[] SplitDestination(string destination)
		{
			return destination.Replace('\\', '/').Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
		}
	}

	private static void EnsureAboutRightSprx(FSDir sceSys)
	{
		FSDir fSDir = FindDir(sceSys, "about");
		if (fSDir != null && fSDir.Files.Any((FSFile f) => f.name == "right.sprx"))
		{
			return;
		}
		byte[] rightSprx = ProsperoPlayGo.GetRightSprx();
		if (rightSprx != null && rightSprx.Length > 0)
		{
			if (fSDir == null)
			{
				fSDir = new FSDir
				{
					name = "about",
					Parent = sceSys
				};
				sceSys.Dirs.Add(fSDir);
			}
			AddInMemoryFile(fSDir, "right.sprx", rightSprx);
		}
	}

	private static void EnsureUcpArchives(FSDir sceSys)
	{
		string[] array = new string[2] { "trophy2", "uds" };
		foreach (string name in array)
		{
			FSDir fSDir = FindDir(sceSys, name);
			if (fSDir == null)
			{
				continue;
			}
			for (int j = 0; j < fSDir.Files.Count; j++)
			{
				FSFile fSFile = fSDir.Files[j];
				if (!fSFile.name.EndsWith(".ucp", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				byte[] array2 = ReadNode(fSFile);
				if (ProsperoUcp.IsUcp(array2) && !ProsperoUcp.VerifyDigest(array2))
				{
					byte[] repaired = ProsperoUcp.WithRepairedDigest(array2);
					fSDir.Files[j] = new FSFile((Stream s) =>
					{
						s.Write(repaired, 0, repaired.Length);
					}, fSFile.name, repaired.Length)
					{
						Parent = fSDir
					};
				}
			}
		}
	}

	private static FSDir? FindDir(FSDir parent, string name)
	{
		return parent.Dirs.FirstOrDefault((FSDir d) => d.name == name);
	}

	private static void AddInMemoryFile(FSDir dir, string name, byte[] data)
	{
		dir.Files.Add(new FSFile((Stream s) =>
		{
			s.Write(data, 0, data.Length);
		}, name, data.Length)
		{
			Parent = dir
		});
	}

	private static byte[] ReadNode(FSFile file)
	{
		using MemoryStream memoryStream = new MemoryStream();
		file.Write(memoryStream);
		return memoryStream.ToArray();
	}

	private static Pkg BuildContainer(ProsperoPkgBuildProperties props, byte[] ekpfs, string sourceFolder, ulong pfsSize, int imagedigsSize, uint playgoFileCount, ulong mchunk0Size, ulong mchunk1Size, IReadOnlyList<string>? playgoPaths = null, bool publisherNwonly = false, byte[]? publisherPfsImageKey = null, Action<string>? logger = null, PlayGoSourceConfiguration? sourcePlayGo = null, IReadOnlyList<ProsperoPlayGo.ChunkExtent>? mappedExtents = null, IReadOnlyList<byte>? fileChunks = null)
	{
		bool flag = props.VolumeType == ProsperoVolumeType.AdditionalContentNoData;
		byte[] array = BuildPublisherParamJson(sourceFolder, props);
		string applicationDrmType = ReadParamJsonInfo(array).ApplicationDrmType;
		bool flag2 = props.VolumeType == ProsperoVolumeType.Application && applicationDrmType.Equals("upgradable", StringComparison.OrdinalIgnoreCase);
		bool flag3 = (props.VolumeType == ProsperoVolumeType.Application && applicationDrmType.Equals("free", StringComparison.OrdinalIgnoreCase)) || (props.VolumeType == ProsperoVolumeType.AdditionalContentData && props.AdditionalContentDrmTypeOverride == ProsperoAdditionalContentDrmType.Free);
		uint content_type = ContentTypeFor(props.VolumeType);
		Pkg pkg = new Pkg();
		Pkg pkg2 = pkg;
		Header header = new Header
		{
			CNTMagic = "\u007fCNT",
			flags = (PKGFlags)131073u,
			ps5_profile_marker = 2147483648u,
			header_profile_code = 12u,
			entry_count = 0u,
			sc_entry_count = (ushort)(flag ? 5u : 6u),
			entry_count_2 = 0,
			entry_table_offset = 0u,
			main_ent_data_size = 0u,
			body_offset = 8192uL,
			body_size = 0uL,
			content_id = props.ContentId,
			drm_type = ((!flag3) ? 16u : 0u),
			content_type = content_type,
			content_flags = (ContentFlags)((uint)ContentFlagsFor(props.VolumeType) | (uint)((props.UsePublisherPprNaps && !flag) ? 131072 : 0) | (uint)(flag2 ? 134217728 : 0) | (uint)((SourceHooks.StrictOfficial && IsNonGameCategory(array)) ? ContentFlags.NON_GAME : 0)),
			promote_size = 0u,
			version_date = 539231496u,
			version_hash = 152027073u,
			iro_tag = IROTag.None
		};
		ProsperoVolumeType volumeType = props.VolumeType;
		bool flag4 = ((volumeType == ProsperoVolumeType.Application || volumeType == ProsperoVolumeType.AdditionalContentNoData) ? true : false);
		header.ekc_version = ((!flag4 || flag2) ? 1u : 0u);
		header.sc_entries1_hash = new byte[32];
		header.sc_entries2_hash = new byte[32];
		header.digest_table_hash = new byte[32];
		header.body_digest = new byte[32];
		header.pfs_descriptor_presence = ((!flag) ? 1u : 0u);
		header.pfs_image_count = ((!flag) ? 1u : 0u);
		ulong pfs_flags;
		if (flag)
		{
			pfs_flags = 0uL;
		}
		else
		{
			pfs_flags = (props.UsePublisherPprNaps ? 11529215046068470540uL : 9223372036854776780uL);
		}
		header.pfs_flags = pfs_flags;
		header.pfs_image_offset = (ulong)(flag ? 0 : 524288);
		header.pfs_image_size = pfsSize;
		header.mount_image_offset = 0uL;
		header.mount_image_size = 0uL;
		header.package_size = (flag ? 0 : (524288 + pfsSize));
		header.pfs_signed_size = ((!flag) ? 65536u : 0u);
		header.pfs_cache_size = ((!flag) ? ((!props.UsePublisherPprNaps) ? 851968u : 0u) : 0u);
		header.pfs_image_digest = new byte[32];
		header.pfs_signed_digest = new byte[32];
		header.pfs_split_size_nth_0 = 0uL;
		header.pfs_split_size_nth_1 = 0uL;
		header.image_seed = new byte[16];
		header.cnt_region_offset = 0uL;
		header.cnt_region_size = 0uL;
		header.desc_digest = new byte[64];
		pkg2.Header = header;
		pkg.HeaderDigest = new byte[32];
		pkg.HeaderSignature = new byte[384];
		Pkg pkg3 = pkg;
		pkg3.EntryKeys = ((props.PublisherEntryKeys != null) ? KeysEntry.FromPublisherBytes(props.PublisherEntryKeys) : new KeysEntry(props.ContentId, props.Passcode, props.UsePublisherPprNaps, props.UsePublisherPprNaps || props.DeterministicBuild, props.PrimaryId));
		byte[] array2 = null;
		if (!flag && props.UsePublisherPprNaps)
		{
			if (publisherPfsImageKey == null || publisherPfsImageKey.Length != 32)
			{
				throw new InvalidDataException("The publisher IMAGE_KEY producer requires the derived 32-byte pfs-image-key.");
			}
			array2 = props.PublisherImageKey?.AsSpan().ToArray() ?? ProsperoPfsKeys.BuildPublisherImageKey(publisherPfsImageKey);
		}
		else if (!flag)
		{
			array2 = Crypto.RSA2048EncryptKey(RSAKeyset.FakeKeyset.Modulus, ekpfs);
		}
		if (array2 != null)
		{
			pkg3.ImageKey = new GenericEntry(EntryId.IMAGE_KEY)
			{
				FileData = array2
			};
		}
		pkg3.GeneralDigests = new GeneralDigestsEntry
		{
			type = 258
		};
		pkg3.Metas = new MetasEntry();
		pkg3.Digests = new GenericEntry(EntryId.DIGESTS);
		pkg3.EntryNames = new NameTableEntry();
		GenericEntry item = new GenericEntry(EntryId.PARAM_JSON, "param.json")
		{
			FileData = array
		};
		pkg3.Entries = new List<Entry> { pkg3.EntryKeys, pkg3.GeneralDigests, pkg3.Metas, pkg3.Digests, pkg3.EntryNames, item };
		if (pkg3.ImageKey != null)
		{
			pkg3.Entries.Insert(1, pkg3.ImageKey);
		}
		foreach (Entry media in CollectMediaEntries(sourceFolder, props.VolumeType, props.ContentId, props.EntitlementKey, props.LicenseProvider, applicationDrmType, flag3, !flag, props.TemporaryDirectory, logger, props.SourceMode, props.ProjectFilePath))
		{
			if (!pkg3.Entries.Any((Entry existing) => existing.Id == media.Id))
			{
				pkg3.Entries.Add(media);
			}
		}
		if (!flag)
		{
			PlayGoSourceConfiguration playGoSourceConfiguration = sourcePlayGo ?? ResolvePlayGoConfiguration(sourceFolder, props.PlayGoChunkCount, props.SourceMode, props.ProjectFilePath, preserveSourceLayout: false, (!props.OverrideSourcePlayGoLanguages && props.PlayGoLanguageMask == ulong.MaxValue) ? ((ulong?)null) : new ulong?(props.PlayGoLanguageMask));
			int chunkCount = playGoSourceConfiguration.Counts.ChunkCount;
			ulong num = playGoSourceConfiguration.ChunkLanguageMask ?? props.PlayGoLanguageMask;
			string chunkDefault = playGoSourceConfiguration.ChunkDefaultLanguage;
			int num2 = ((chunkDefault != null) ? ProsperoPlayGoLanguages.Supported.First((ProsperoPlayGoLanguages.Language language) => string.Equals(language.Code, chunkDefault, StringComparison.OrdinalIgnoreCase)).Id : ProsperoPlayGoLanguages.DefaultLanguage(num).Id);
			ProsperoPlayGo.LanguageChunkLayout languageChunkLayout = ProsperoPlayGo.BuildLanguageChunkLayout(mchunk0Size, chunkCount, num);
			int value = languageChunkLayout.MainChunkSizes.Skip(1).Count((ulong size) => size != 0);
			(byte[], byte[])? tuple = ((playgoPaths == null) ? (((byte[], byte[])?)null) : new (byte[], byte[])?(ProsperoPlayGo.BuildFileMap(playgoPaths, fileChunks ?? new byte[playgoPaths.Count])));
			byte[] array3;
			if (playGoSourceConfiguration.SourceLayout == null || mappedExtents == null)
			{
				string contentId = props.ContentId;
				IReadOnlyList<ulong> mainChunkSizes = languageChunkLayout.MainChunkSizes;
				bool publisherNwonly2 = publisherNwonly;
				bool includePublisherLabels = publisherNwonly && props.VolumeType == ProsperoVolumeType.Application;
				int scenarioCount = playGoSourceConfiguration.Counts.ScenarioCount;
				int initialChunkCount = chunkCount;
				array3 = ProsperoPlayGo.BuildMultiChunkDat(contentId, mainChunkSizes, mchunk1Size, publisherNwonly2, includePublisherLabels, num, scenarioCount, initialChunkCount, playGoSourceConfiguration.DefaultScenarioId, playGoSourceConfiguration.ScenarioLabels, languageChunkLayout.ChunkLanguageMasks, num2);
			}
			else
			{
				array3 = ProsperoPlayGo.BuildMappedChunkDat(props.ContentId, playGoSourceConfiguration.SourceLayout, mappedExtents, playGoSourceConfiguration.Counts.ScenarioCount, playGoSourceConfiguration.DefaultScenarioId, playGoSourceConfiguration.ScenarioLabels, num2);
			}
			byte[] item2 = array3;
			if (mappedExtents != null)
			{
				logger?.Invoke($"PlayGo: preserving source file assignments, labels and language masks; {mappedExtents.Count} physical extents rebuilt for the new image.");
			}
			logger?.Invoke($"PlayGo: regenerating {chunkCount} chunks / {playGoSourceConfiguration.Counts.ScenarioCount} scenarios; every scenario requires all chunks; " + ((mappedExtents == null) ? $"{value} generated language chunk(s) have non-zero extents; " : "") + (playGoSourceConfiguration.PreservesScenarioPresentation ? "source scenario names and localizations are preserved." : "generic scenario presentation is generated."));
			(uint, string, byte[])[] array4 = new (uint, string, byte[])[5]
			{
				(1034u, null, new byte[imagedigsSize]),
				(4097u, "playgo-chunk.dat", item2),
				(8208u, "playgo-hash-table.dat", tuple?.Item1 ?? ProsperoPlayGo.BuildHashTable(playgoFileCount / 2)),
				(8209u, "playgo-ficm.dat", tuple?.Item2 ?? (publisherNwonly ? ProsperoPlayGo.BuildFicm(new byte[checked((int)unchecked(playgoFileCount / 2))]) : ProsperoPlayGo.BuildFicm(playgoFileCount))),
				(12288u, "playgo-scenario.json", playGoSourceConfiguration.ScenarioJson ?? ProsperoPlayGo.BuildScenarioJson(playGoSourceConfiguration.Counts.ScenarioCount, num, playGoSourceConfiguration.DefaultScenarioId))
			};
			SourceHooks.ApplyPlayGo(array4);
			for (int initialChunkCount = 0; initialChunkCount < array4.Length; initialChunkCount++)
			{
				var (id, name, fileData) = array4[initialChunkCount];
				if (!pkg3.Entries.Any((Entry e) => e.Id == (EntryId)id))
				{
					pkg3.Entries.Add(new GenericEntry((EntryId)id, name)
					{
						FileData = fileData
					});
				}
			}
			if (playGoSourceConfiguration.Counts.ScenarioCount > 1)
			{
				byte[] array5 = ProsperoPlayGo.BuildScenarioPng();
				byte[] fileData2 = ProsperoDdsEncoder.EncodePngToDds(array5, props.TemporaryDirectory);
				for (int num3 = 0; num3 < playGoSourceConfiguration.Counts.ScenarioCount; num3++)
				{
					if (pkg3.Entries.Any((Entry e) => e.Id == (EntryId)(12304 + num3) || e.Id == (EntryId)(12368 + num3)))
					{
						continue;
					}
					pkg3.Entries.Add(new GenericEntry((EntryId)(12304 + num3), $"playgo-scenario{num3:d2}.png")
					{
						FileData = array5
					});
					pkg3.Entries.Add(new GenericEntry((EntryId)(12368 + num3), $"playgo-scenario{num3:d2}.dds")
					{
						FileData = fileData2
					});
				}
			}
		}
		Entry[] first = pkg3.Entries.Take(6).ToArray();
		Entry[] second = pkg3.Entries.Skip(6).OrderBy(PublisherBodyRank).ThenBy((Entry e) => (uint)e.Id)
			.ToArray();
		pkg3.Entries = first.Concat(second).ToList();
		pkg3.Digests.FileData = new byte[pkg3.Entries.Count * 32];
		LayOutEntries(pkg3, array, props.VolumeType, applicationDrmType);
		if (!flag)
		{
			Span<byte> span = ((GenericEntry)pkg3.Entries.First((Entry e) => e.Id == EntryId.PLAYGO_CHUNK_DAT)).FileData;
			int num6;
			ulong num7;
			ulong num8;
			int initialChunkCount;
			checked
			{
				int num4 = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[216..]);
				int num5 = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[220..]);
				num6 = num4 + num5 - 16;
				initialChunkCount = num6;
				num7 = BinaryPrimitives.ReadUInt64LittleEndian(span[initialChunkCount..]);
				num8 = pkg3.Header.pfs_image_size + 65536;
			}
			initialChunkCount = num6 + 8;
			BinaryPrimitives.WriteUInt64LittleEndian(span[initialChunkCount..], checked(num8 - num7));
		}
		return pkg3;
	}

	private static int PublisherBodyRank(Entry entry)
	{
		uint id = (uint)entry.Id;
		bool flag;
		switch (id)
		{
		case 8192u:
			return 0;
		case 1034u:
		case 4097u:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			return 2;
		}
		flag = id - 8208 <= 1;
		if (flag || (id >= 12288 && id < 12432))
		{
			return 4;
		}
		flag = id >= 4608 && id < 8192;
		if (!flag)
		{
			bool flag2 = ((id == 4102 || id == 4109) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return 3;
		}
		return 1;
	}

	private static void LayOutEntries(Pkg pkg, byte[] paramJson, ProsperoVolumeType volumeType, string applicationDrmType)
	{
		foreach (Entry item in pkg.Entries.OrderBy((Entry e) => (uint)e.Id))
		{
			if (ProsperoCntEntryPolicy.Resolve((uint)item.Id, volumeType, item.Name, applicationDrmType).IncludeName)
			{
				pkg.EntryNames.GetOffset(item.Name);
			}
		}
		ulong num = pkg.Header.body_offset;
		foreach (Entry entry in pkg.Entries)
		{
			ProsperoCntEntryProfile prosperoCntEntryProfile = ProsperoCntEntryPolicy.Resolve((uint)entry.Id, volumeType, entry.Name, applicationDrmType);
			MetaEntry metaEntry = new MetaEntry
			{
				id = entry.Id,
				NameTableOffset = (prosperoCntEntryProfile.IncludeName ? pkg.EntryNames.GetOffset(entry.Name) : 0u),
				DataOffset = (uint)num,
				DataSize = entry.Length,
				Flags1 = prosperoCntEntryProfile.Flags1,
				Flags2 = prosperoCntEntryProfile.Flags2
			};
			pkg.Metas.Metas.Add(metaEntry);
			if (entry == pkg.Metas)
			{
				metaEntry.DataSize = (uint)(pkg.Entries.Count * 32);
			}
			num = Align(num + metaEntry.DataSize, 16uL);
			entry.meta = metaEntry;
		}
		ulong num2 = num - pkg.Header.body_offset;
		pkg.Metas.Metas.Sort((MetaEntry a, MetaEntry b) => a.id.CompareTo(b.id));
		pkg.Header.entry_count = (uint)pkg.Entries.Count;
		pkg.Header.entry_count_2 = (ushort)pkg.Entries.Count;
		pkg.Header.entry_table_offset = pkg.Metas.meta.DataOffset;
		ulong align = (ulong)((pkg.EntryKeys.Length == 2944) ? 65536 : 524288);
		pkg.Header.body_size = Align(pkg.Header.body_offset + num2, align) - pkg.Header.body_offset;
		if (pkg.Header.content_type == 34)
		{
			pkg.Header.body_size = Math.Max(pkg.Header.body_size, 122880uL);
		}
		pkg.Header.main_ent_data_size = checked((uint)pkg.Entries.Take(pkg.Header.sc_entry_count - 1).Sum((Entry x) => x.Length));
		bool flag = pkg.Header.content_type == 34;
		pkg.Header.pfs_image_offset = (flag ? 0 : (pkg.Header.body_offset + pkg.Header.body_size));
		ulong pfs_image_offset = pkg.Header.pfs_image_offset;
		if (pkg.Header.content_type == 32)
		{
			pkg.Header.promote_size = checked((uint)pfs_image_offset);
		}
		bool flag2 = pkg.EntryKeys.Length == 2944;
		ulong num3 = (ulong)(flag2 ? 65536 : 0);
		pkg.Header.package_size = (pkg.Header.mount_image_size = (flag ? 0 : (num3 + pkg.Header.pfs_image_size + pfs_image_offset)));
		if (flag)
		{
			pkg.Header.mandatory_size = ((IEnumerable<MetaEntry>)(from m in pkg.Metas.Metas.Where((MetaEntry m) =>
				{
					uint id = (uint)m.id;
					return id >= 4096 && id < 8192;
				})
				orderby m.DataOffset
				select m)).Select((Func<MetaEntry, ulong>)((MetaEntry m) => m.DataOffset)).DefaultIfEmpty(pkg.Header.body_offset + pkg.Header.body_size).First();
		}
		else if (flag2)
		{
			MetaEntry metaEntry2 = pkg.Metas.Metas.First((MetaEntry m) => m.id == EntryId.IMAGEDIGS_DAT);
			pkg.Header.mandatory_size = metaEntry2.DataOffset;
			pkg.Header.cnt_region_offset = 65536 + pkg.Header.pfs_image_size;
			pkg.Header.cnt_region_size = pfs_image_offset;
			pkg.Header.desc_image_key_offset = pkg.ImageKey.meta.DataOffset;
			pkg.Header.desc_image_key_size = pkg.ImageKey.meta.DataSize;
			pkg.Header.desc_mandatory_offset = metaEntry2.DataOffset;
			pkg.Header.desc_mandatory_size = metaEntry2.DataSize;
		}
	}

	private static void FinishAdditionalContentNoDataContainer(Pkg pkg, Stream stream, ProsperoPkgBuildProperties props)
	{
		foreach (KeyValuePair<GeneralDigest, byte[]> item in ComputeGeneralDigests(pkg))
		{
			pkg.GeneralDigests.Set(item.Key, item.Value);
		}
		PkgWriter pkgWriter = new PkgWriter(stream);
		pkgWriter.WriteBody(pkg, props.ContentId, props.Passcode);
		CalcBodyDigests(pkg, stream);
		stream.Position = 0L;
		pkgWriter.WriteHeader(in pkg.Header);
		stream.Position = 0L;
		byte[] array = new byte[4064];
		stream.ReadExactly(array);
		pkg.HeaderDigest = ProsperoImageDigests.ComputePackageDigest(array);
		stream.Position = 4064L;
		stream.Write(pkg.HeaderDigest);
		stream.Position = 0L;
		byte[] array2 = new byte[4096];
		stream.ReadExactly(array2);
		pkg.HeaderSignature = ProsperoPublisherRsa.BuildCntHeaderWrap(array2);
		stream.Position = 4096L;
		stream.Write(pkg.HeaderSignature);
	}

	private static ProsperoPfsImageXmlOptions FinishContainer(Pkg pkg, Stream s, ProsperoPkgBuildProperties props, byte[]? nestedImageDigest, Action<string> log, long nestedImageSize = 0L, long nestedMetaBaseBlocks = 0L, uint nwonlyContentVersionHi = 0u, int nwonlyNapsFileCount = 0, int nwonlyAppFileCount = 0, int nwonlySparseAfidCount = 0, int nwonlyEmptyFileCount = 0, int knownOuterSuperblockIndex = -1, long nwonlyNdblock = 0L, byte[]? externalSuperblock = null)
	{
		log("Calculating PFS image digests (SHA3-256)...");
		long num2;
		byte[] array;
		byte[] array3;
		checked
		{
			long num = (long)pkg.Header.pfs_image_offset;
			long size = (long)pkg.Header.pfs_image_size;
			num2 = ((knownOuterSuperblockIndex >= 0) ? (unchecked((long)knownOuterSuperblockIndex) * 65536L) : LocateSuperblockInRange(s, num, size));
			array = null;
			if (num2 >= 0)
			{
				byte[] array2 = externalSuperblock ?? ReadStreamRange(s, num + num2, 65536);
				array = ProsperoImageDigests.ComputeSblockDigest(array2);
				array3 = array;
				pkg.Header.image_seed = array2.AsSpan(880, 16).ToArray();
			}
			else
			{
				array3 = HashStreamRange(s, num, size);
			}
			pkg.Header.pfs_image_digest = array3;
		}
		byte[] array4 = ProsperoFihBuilder.BuildFihHeaderBlock(ProsperoFihVariant.Debug, pkg.Header.pfs_image_size, 65536 + pkg.Header.pfs_image_size, num2, array, array3, null, nestedImageDigest, nestedImageSize, nestedMetaBaseBlocks, nwonlyContentVersionHi, nwonlyNapsFileCount, nwonlyAppFileCount, nwonlySparseAfidCount, nwonlyEmptyFileCount, nwonlyNdblock);
		pkg.Header.pfs_signed_digest = ProsperoImageDigests.ComputeFixedInfoDigest(array4);
		foreach (KeyValuePair<GeneralDigest, byte[]> item in ComputeGeneralDigests(pkg))
		{
			pkg.GeneralDigests.Set(item.Key, item.Value);
		}
		PkgWriter pkgWriter = new PkgWriter(s);
		pkgWriter.WriteBody(pkg, props.ContentId, props.Passcode);
		CalcBodyDigests(pkg, s);
		if (pkg.Header.desc_image_key_size != 0 && pkg.Header.desc_mandatory_size != 0)
		{
			pkg.Header.desc_digest = ComputeDescriptorDigest(s, in pkg.Header);
		}
		s.Position = 0L;
		pkgWriter.WriteHeader(in pkg.Header);
		s.Position = 0L;
		byte[] array5 = new byte[4064];
		s.ReadExactly(array5);
		BinaryPrimitives.WriteUInt64BigEndian(array5.AsSpan(1040, 8), 65536uL);
		pkg.HeaderDigest = ProsperoImageDigests.ComputePackageDigest(array5);
		s.Position = 4064L;
		s.Write(pkg.HeaderDigest, 0, pkg.HeaderDigest.Length);
		s.Position = 0L;
		byte[] array6 = new byte[4096];
		s.ReadExactly(array6);
		BinaryPrimitives.WriteUInt64BigEndian(array6.AsSpan(1040, 8), 65536uL);
		s.Position = 4096L;
		pkg.HeaderSignature = ProsperoPublisherRsa.BuildCntHeaderWrap(array6);
		s.Write(pkg.HeaderSignature, 0, pkg.HeaderSignature.Length);
		return BuildSiXmlOptions(pkg, pkg.Header.image_seed, Path.GetFullPath(props.SourceFolder), props.PrimaryId ?? props.ContentId);
	}

	private static byte[] ComputeDescriptorDigest(Stream stream, in Header header)
	{
		byte[] array = new byte[header.desc_image_key_size];
		stream.Position = header.desc_image_key_offset;
		stream.ReadExactly(array);
		byte[] array2 = new byte[header.desc_mandatory_size];
		stream.Position = header.desc_mandatory_offset;
		stream.ReadExactly(array2);
		byte[] array3 = new byte[64];
		ProsperoImageDigests.Sha3_256(array).CopyTo(array3, 0);
		ProsperoImageDigests.Sha3_256(array2).CopyTo(array3, 32);
		return array3;
	}

	private static ProsperoPfsImageXmlOptions BuildSiXmlOptions(Pkg pkg, byte[] imageSeed, string sourceFolder, string primaryId)
	{
		byte[] pfsImageSeed = ((imageSeed != null && imageSeed.Length == 16) ? imageSeed.ToArray() : new byte[16]);
		ParamJsonInfo paramJsonInfo = ReadParamJsonInfo((pkg.Entries.FirstOrDefault((Entry entry) => entry.Id == EntryId.PARAM_JSON) as GenericEntry)?.FileData ?? ReadParamJson(sourceFolder));
		long pfs_image_size = (long)pkg.Header.pfs_image_size;
		long pfs_image_offset = (long)pkg.Header.pfs_image_offset;
		long body_offset = (long)pkg.Header.body_offset;
		long mandatorySize = pkg.Metas.Metas.First((MetaEntry m) => m.id == EntryId.IMAGEDIGS_DAT).DataOffset;
		long packageSize = 65536 + pfs_image_size + pfs_image_offset;
		List<ProsperoPfsImageEntry> entries = (from m in pkg.Metas.Metas
			where m.id >= EntryId.LICENSE_DAT
			select new ProsperoPfsImageEntry(EntryDisplayName(pkg, m.id), m.DataOffset, m.DataSize) into e
			orderby e.Offset
			select e).ToList();
		return new ProsperoPfsImageXmlOptions
		{
			ContentId = pkg.Header.content_id,
			PrimaryId = primaryId,
			TitleName = paramJsonInfo.TitleName,
			ContentVersion = paramJsonInfo.ContentVersion,
			DrmType = "none",
			ApplicationDrmType = paramJsonInfo.ApplicationDrmType,
			ContentType = ContentTypeString(pkg.Header.content_type),
			ApplicationType = "free",
			MasterVersion = paramJsonInfo.MasterVersion,
			RequiredSystemSoftwareVersion = paramJsonInfo.RequiredSystemSoftwareVersion,
			SdkVersion = paramJsonInfo.SdkVersion,
			PackageSize = packageSize,
			PfsImageOffset = 65536L,
			PfsImageSize = pfs_image_size,
			PfsImageSeed = pfsImageSeed,
			ContainerSize = pfs_image_offset,
			MandatorySize = mandatorySize,
			BodyOffset = body_offset,
			SupplementalOffset = pfs_image_offset,
			Entries = entries,
			ContentDigest = Dig(GeneralDigest.ContentDigest),
			GameDigest = pkg.Header.pfs_image_digest,
			HeaderDigest = Dig(GeneralDigest.HeaderDigest),
			SystemDigest = Dig(GeneralDigest.SystemDigest),
			ParamDigest = Dig(GeneralDigest.ParamDigest),
			PackageDigest = pkg.HeaderDigest,
			BodyDigest = pkg.Header.body_digest,
			SblockDigest = pkg.Header.pfs_image_digest,
			FixedInfoDigest = pkg.Header.pfs_signed_digest
		};
		byte[]? Dig(GeneralDigest d)
		{
			if (!pkg.GeneralDigests.Digests.TryGetValue(d, out var value))
			{
				return null;
			}
			return value;
		}
	}

	private static long LocateSuperblockInRange(Stream stream, long offset, long size)
	{
		if (!stream.CanRead || !stream.CanSeek)
		{
			throw new ArgumentException("Image stream must be readable and seekable.", "stream");
		}
		Span<byte> span = stackalloc byte[12];
		for (long num = 0L; num <= size - 65536; num += 65536)
		{
			stream.Position = checked(offset + num);
			stream.ReadExactly(span);
			if (BinaryPrimitives.ReadUInt64LittleEndian(span) == 2 && span[8] == 11 && span[9] == 42 && span[10] == 51 && span[11] == 1)
			{
				return num;
			}
		}
		return -1L;
	}

	private static byte[] ReadStreamRange(Stream stream, long offset, int size)
	{
		if (offset < 0 || size < 0 || offset > stream.Length || size > stream.Length - offset)
		{
			throw new InvalidDataException("Requested image range is outside the stream.");
		}
		byte[] array = new byte[size];
		stream.Position = offset;
		stream.ReadExactly(array);
		return array;
	}

	private static byte[] HashStreamRange(Stream stream, long offset, long size)
	{
		if (offset < 0 || size < 0 || offset > stream.Length || size > stream.Length - offset)
		{
			throw new InvalidDataException("Requested image range is outside the stream.");
		}
		using ProsperoSha3.Incremental incremental = new ProsperoSha3.Incremental();
		byte[] array = new byte[1048576];
		stream.Position = offset;
		while (size != 0L)
		{
			int count = (int)Math.Min(array.Length, size);
			int num = stream.Read(array, 0, count);
			if (num == 0)
			{
				throw new EndOfStreamException();
			}
			incremental.AppendData(array.AsSpan(0, num));
			size -= num;
		}
		return incremental.GetHashAndReset();
	}

	private static string ContentTypeString(uint contentType)
	{
		return contentType switch
		{
			33u => "PS5AC", 
			34u => "PS5AL", 
			_ => "PS5GD", 
		};
	}

	private static string EntryDisplayName(Pkg pkg, EntryId id)
	{
		if (id == EntryId.IMAGEDIGS_DAT)
		{
			return "imagedigs.dat";
		}
		string text = pkg.Entries.FirstOrDefault((Entry x) => x.Id == id)?.Name;
		if (text != null && text.Length > 0)
		{
			return text;
		}
		if (!EntryNames.IdToName.TryGetValue(id, out var value))
		{
			return $"0x{(uint)id:x4}.bin";
		}
		return value;
	}

	private static uint ContentVersionHigh(string contentVersion)
	{
		if (string.IsNullOrWhiteSpace(contentVersion))
		{
			return 0u;
		}
		string text = string.Concat(contentVersion.Where(char.IsDigit));
		if (text.Length != 8)
		{
			return 0u;
		}
		uint num = 0u;
		string text2 = text;
		foreach (char c in text2)
		{
			num = (num << 4) | (uint)(c - 48);
		}
		return num;
	}

	private static string NormalizePfsContentVersion(string? contentVersion)
	{
		if (string.IsNullOrWhiteSpace(contentVersion))
		{
			return "01.000.000";
		}
		string[] array = contentVersion.Trim().Split('.');
		int result = 0;
		int num = array.Length;
		bool flag = ((num < 2 || num > 3) ? true : false);
		int result2 = default;
		int result3 = default;
		bool flag2 = flag || !int.TryParse(array[0], out result2) || !int.TryParse(array[1], out result3) || (array.Length == 3 && !int.TryParse(array[2], out result));
		if (!flag2)
		{
			bool flag3 = ((result2 < 0 || result2 > 99) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2;
		if (!flag4)
		{
			bool flag3 = ((result3 < 0 || result3 > 999) ? true : false);
			flag4 = flag3;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			bool flag3 = ((result < 0 || result > 999) ? true : false);
			flag5 = flag3;
		}
		if (flag5)
		{
			return "01.000.000";
		}
		return $"{result2:00}.{result3:000}.{result:000}";
	}

	private static ParamJsonInfo ReadParamJsonInfo(string sourceFolder, ProsperoSourceMode sourceMode = ProsperoSourceMode.Automatic, string? projectFilePath = null)
	{
		return ReadParamJsonInfo(ReadParamJson(sourceFolder, sourceMode, projectFilePath));
	}

	private static ParamJsonInfo ReadParamJsonInfo(byte[] paramJson)
	{
		string text = "01.000.000";
		string text2 = "01.00";
		string text3 = "0x0000000000000000";
		string text4 = "0x0000000000000000";
		string text5 = "free";
		string titleName = "";
		try
		{
			if (paramJson.Length != 0)
			{
				using JsonDocument jsonDocument = JsonDocument.Parse(paramJson);
				JsonElement rootElement = jsonDocument.RootElement;
				JsonElement value;
				if (rootElement.ValueKind == JsonValueKind.Object)
				{
					text = Str(rootElement, "contentVersion") ?? text;
					text2 = Str(rootElement, "masterVersion") ?? text2;
					text3 = Str(rootElement, "sdkVersion") ?? text3;
					text4 = Str(rootElement, "requiredSystemSoftwareVersion") ?? text4;
					text5 = Str(rootElement, "applicationDrmType") ?? text5;
					if (rootElement.TryGetProperty("localizedParameters", out value) && value.ValueKind == JsonValueKind.Object)
					{
						string propertyName = Str(value, "defaultLanguage") ?? "en-US";
						if (!value.TryGetProperty(propertyName, out var value2) || value2.ValueKind != JsonValueKind.Object)
						{
							goto IL_0126;
						}
						string text6 = Str(value2, "titleName");
						if (text6 == null || text6.Length <= 0)
						{
							goto IL_0126;
						}
						titleName = text6;
					}
				}
				goto end_IL_0044;
				IL_0126:
				foreach (JsonProperty item in value.EnumerateObject())
				{
					if (item.Value.ValueKind == JsonValueKind.Object)
					{
						string text7 = Str(item.Value, "titleName");
						if (text7 != null && text7.Length > 0)
						{
							titleName = text7;
							break;
						}
					}
				}
				end_IL_0044:;
			}
		}
		catch (Exception ex) when ((ex is JsonException || ex is IOException || ex is ArgumentException) ? true : false)
		{
		}
		return new ParamJsonInfo(text, text2, text3, text4, text5, titleName);
		static string? Str(JsonElement o, string name)
		{
			if (!o.TryGetProperty(name, out var value3) || value3.ValueKind != JsonValueKind.String)
			{
				return null;
			}
			return value3.GetString();
		}
	}

	private static Dictionary<GeneralDigest, byte[]> ComputeGeneralDigests(Pkg pkg)
	{
		byte[] pfs_image_digest = pkg.Header.pfs_image_digest;
		bool flag = pkg.Header.content_type != 34;
		Dictionary<GeneralDigest, byte[]> dictionary = new Dictionary<GeneralDigest, byte[]>
		{
			{
				GeneralDigest.HeaderDigest,
				ComputeHeaderDigest(pkg)
			},
			{
				GeneralDigest.ContentDigest,
				ComputeContentDigest(pkg, pfs_image_digest, flag)
			}
		};
		if (flag && !(SourceHooks.StrictOfficial && pkg.Header.content_type == 32))
		{
			dictionary[GeneralDigest.GameDigest] = pfs_image_digest;
			dictionary[GeneralDigest.TargetDigest] = pfs_image_digest;
		}
		byte[] array = ComputeConcatOverEntries(pkg, SystemMediaIds);
		if (array != null)
		{
			dictionary[GeneralDigest.SystemDigest] = array;
		}
		byte[] array2 = ComputeConcatOverEntries(pkg, PlaygoIds);
		if (array2 != null)
		{
			dictionary[GeneralDigest.PlaygoDigest] = array2;
		}
		if (pkg.Entries.FirstOrDefault((Entry e) => e.Id == EntryId.PARAM_JSON) is GenericEntry { FileData: { } fileData })
		{
			dictionary[GeneralDigest.ParamDigest] = ProsperoImageDigests.ComputeEntryDigest(fileData);
		}
		return dictionary;
	}

	private static byte[]? ComputeConcatOverEntries(Pkg pkg, uint[] ids)
	{
		HashSet<uint> set = new HashSet<uint>(ids);
		List<byte[]> list = (from e in pkg.Entries
			where set.Contains((uint)e.Id) && e is GenericEntry genericEntry && genericEntry.FileData != null
			orderby (uint)e.Id
			select ProsperoImageDigests.ComputeEntryDigest(((GenericEntry)e).FileData)).ToList();
		if (list.Count != 0)
		{
			return ProsperoImageDigests.ComputeConcatDigest(list);
		}
		return null;
	}

	private static byte[] ComputeHeaderDigest(Pkg pkg)
	{
		using MemoryStream memoryStream = new MemoryStream();
		new PkgWriter(memoryStream).WriteHeader(in pkg.Header);
		byte[] array = new byte[64];
		memoryStream.Position = 0L;
		memoryStream.ReadExactly(array);
		byte[] array2 = new byte[128];
		memoryStream.Position = 1024L;
		memoryStream.ReadExactly(array2);
		return ProsperoImageDigests.ComputeHeaderDigest(array, ProsperoImageDigests.ForceFihRelativeImageOffset(array2));
	}

	private static byte[] ComputeContentDigest(Pkg pkg, byte[] game, bool includeGame)
	{
		byte[] array = new byte[56];
		byte[] bytes = Encoding.ASCII.GetBytes(pkg.Header.content_id);
		Array.Copy(bytes, 0, array, 0, Math.Min(bytes.Length, 36));
		BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(48, 4), pkg.Header.drm_type);
		BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(52, 4), pkg.Header.content_type);
		return ProsperoImageDigests.ComputeContentDigest(array, includeGame ? game : null, new byte[32], includeGame);
	}

	private static void CalcBodyDigests(Pkg pkg, Stream s)
	{
		GenericEntry digests = pkg.Digests;
		uint dataOffset = pkg.Metas.Metas.First((MetaEntry m) => m.id == EntryId.DIGESTS).DataOffset;
		for (int num = 1; num < pkg.Metas.Metas.Count; num++)
		{
			MetaEntry metaEntry = pkg.Metas.Metas[num];
			long length = (metaEntry.Encrypted ? ((uint)((int)checked(metaEntry.DataSize + 15) & -16)) : metaEntry.DataSize);
			byte[] array = Crypto.Sha3_256(s, metaEntry.DataOffset, length);
			Buffer.BlockCopy(array, 0, digests.FileData, 32 * num, 32);
			s.Position = dataOffset + 32 * num;
			s.Write(array, 0, 32);
		}
		pkg.Header.body_digest = Crypto.Sha3_256(s, (long)pkg.Header.body_offset, (long)pkg.Header.body_size);
		pkg.Header.digest_table_hash = Crypto.Sha3_256(pkg.Digests.FileData);
		using MemoryStream memoryStream = new MemoryStream();
		List<Entry> list = new List<Entry> { pkg.EntryKeys };
		if (pkg.ImageKey != null)
		{
			list.Add(pkg.ImageKey);
		}
		list.Add(pkg.GeneralDigests);
		list.Add(pkg.Metas);
		list.Add(pkg.Digests);
		foreach (Entry item in list)
		{
			new SubStream(s, item.meta.DataOffset, item.meta.DataSize).CopyTo(memoryStream);
		}
		pkg.Header.sc_entries1_hash = Crypto.Sha3_256(memoryStream);
		memoryStream.SetLength(0L);
		foreach (Entry item2 in list.Take(list.Count - 1))
		{
			long length2 = ((item2.Id == EntryId.METAS) ? ((long)(pkg.Header.sc_entry_count * 32)) : ((long)item2.meta.DataSize));
			new SubStream(s, item2.meta.DataOffset, length2).CopyTo(memoryStream);
		}
		pkg.Header.sc_entries2_hash = Crypto.Sha3_256(memoryStream);
	}

	private static byte[] ReadParamJson(string sourceFolder, ProsperoSourceMode sourceMode = ProsperoSourceMode.Automatic, string? projectFilePath = null)
	{
		return File.ReadAllBytes(ResolveSourceFile(sourceFolder, "sce_sys/param.json", sourceMode, projectFilePath) ?? throw new FileNotFoundException("sce_sys/param.json is required to build a PS5 package (either as a loose file or a GP5 mapping)."));
	}

	private static string ResolveTemporaryDirectory(string? requestedDirectory)
	{
		string text = Path.TrimEndingDirectorySeparator(Path.GetFullPath(string.IsNullOrWhiteSpace(requestedDirectory) ? Path.GetTempPath() : requestedDirectory.Trim()));
		BuildFileIO.CreateDirectory(text);
		return text;
	}

	internal static byte[] BuildPublisherParamJson(string sourceFolder, ProsperoPkgBuildProperties props)
	{
		byte[] array = ReadParamJson(sourceFolder, props.SourceMode, props.ProjectFilePath);
		JsonNode jsonNode;
		try
		{
			jsonNode = JsonNode.Parse(array);
		}
		catch (JsonException innerException)
		{
			throw new InvalidDataException("sce_sys/param.json is not valid JSON.", innerException);
		}
		if (!(jsonNode is JsonObject jsonObject))
		{
			throw new InvalidDataException("sce_sys/param.json must contain a JSON object.");
		}
		if (props.VolumeType != ProsperoVolumeType.AdditionalContentNoData)
		{
			string text = jsonObject["versionFileUri"]?.GetValue<string>() ?? string.Empty;
			if (text.Length > 255)
			{
				throw new InvalidDataException($"param.json versionFileUri is {text.Length} characters; the publisher field is limited to 255.");
			}
			jsonObject["versionFileUri"] = text.PadRight(255, ' ');
		}
		DateTime dateTime2 = props.CreationTime ?? props.TimeStamp;
		DateTime dateTime = dateTime2.Kind switch
		{
			DateTimeKind.Utc => dateTime2, 
			DateTimeKind.Local => dateTime2.ToUniversalTime(), 
			_ => DateTime.SpecifyKind(dateTime2, DateTimeKind.Utc), 
		};
		JsonNode jsonNode2 = (jsonObject["pubtools"] as JsonObject)?["loudnessSnd0"]?.DeepClone();
		JsonObject jsonObject2 = new JsonObject
		{
			["creationDate"] = dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
			["toolVersion"] = "2.79"
		};
		if (jsonNode2 != null)
		{
			jsonObject2["loudnessSnd0"] = jsonNode2;
		}
		jsonObject["pubtools"] = jsonObject2;
		if (props.VolumeType != ProsperoVolumeType.Application)
		{
			jsonObject.Remove("applicationCategoryType");
			jsonObject.Remove("applicationDrmType");
		}
		if (props.VolumeType == ProsperoVolumeType.AdditionalContentNoData)
		{
			jsonObject.Remove("applicationCategoryType");
			jsonObject.Remove("contentVersion");
			jsonObject.Remove("versionFileUri");
			JsonObject jsonObject3 = jsonObject;
			if (jsonObject3["conceptId"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["conceptId"] = "10000000");
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["requiredSystemSoftwareVersion"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["requiredSystemSoftwareVersion"] = "0x0500000000000000");
			}
			((JsonObject)jsonObject["pubtools"])["submission"] = true;
		}
		else if (props.VolumeType == ProsperoVolumeType.Application)
		{
			ulong? sdkVersionOverride = props.SdkVersionOverride;
			ulong value;
			JsonObject jsonObject3;
			if (sdkVersionOverride.HasValue)
			{
				ulong valueOrDefault = sdkVersionOverride.GetValueOrDefault();
				value = ProsperoSdkVersions.ToPackageVersion(valueOrDefault);
				jsonObject["requiredSystemSoftwareVersion"] = VersionText(value);
			}
			else
			{
				value = HexVersion(jsonObject["sdkVersion"]);
				jsonObject3 = jsonObject;
				if (jsonObject3["requiredSystemSoftwareVersion"] == null)
				{
					JsonNode jsonNode3 = (jsonObject3["requiredSystemSoftwareVersion"] = "0x0000000000000000");
				}
			}
			jsonObject["sdkVersion"] = VersionText(value);
			ProsperoApplicationDrmType? applicationDrmTypeOverride = props.ApplicationDrmTypeOverride;
			if (applicationDrmTypeOverride.HasValue)
			{
				ProsperoApplicationDrmType valueOrDefault2 = applicationDrmTypeOverride.GetValueOrDefault();
				jsonObject3 = jsonObject;
				jsonObject3["applicationDrmType"] = valueOrDefault2 switch
				{
					ProsperoApplicationDrmType.Free => "free", 
					ProsperoApplicationDrmType.Standard => "standard", 
					_ => throw new ArgumentOutOfRangeException("ApplicationDrmTypeOverride"), 
				};
			}
			else if (props.ForceStandardApplicationDrm)
			{
				jsonObject["applicationDrmType"] = "standard";
			}
			else
			{
				jsonObject3 = jsonObject;
				if (jsonObject3["applicationDrmType"] == null)
				{
					JsonNode jsonNode3 = (jsonObject3["applicationDrmType"] = "standard");
				}
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["attribute"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["attribute"] = 0);
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["attribute2"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["attribute2"] = 0);
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["attribute3"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["attribute3"] = 0);
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["conceptId"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["conceptId"] = "10000000");
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["masterVersion"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["masterVersion"] = "01.00");
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["contentVersion"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["contentVersion"] = "01.000.000");
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["ageLevel"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["ageLevel"] = new JsonObject
				{
					["JP"] = 0,
					["US"] = 0,
					["default"] = 0
				});
			}
			jsonObject3 = jsonObject;
			if (jsonObject3["contentBadgeType"] == null)
			{
				JsonNode jsonNode3 = (jsonObject3["contentBadgeType"] = 1);
			}
			jsonObject.Remove("originContentVersion");
			jsonObject.Remove("targetContentVersion");
			jsonObject["addcont"] = new JsonObject { ["serviceIdForSharing"] = new JsonArray(Enumerable.Range(0, 7).Select((Func<int, JsonNode>)((int _) => JsonValue.Create(new string(' ', 19)))).ToArray()) };
		}
		string text2 = SortJsonNode(jsonObject).ToJsonString(new JsonSerializerOptions
		{
			WriteIndented = true,
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
		});
		text2 = text2.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n";
		return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text2);
		static ulong HexVersion(JsonNode? jsonNode16)
		{
			string text3 = jsonNode16?.GetValue<string>();
			if (text3 == null || !text3.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || !ulong.TryParse(text3.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var result))
			{
				return 0uL;
			}
			return result;
		}
		static string VersionText(ulong value2)
		{
			return $"0x{value2:X16}".ToLowerInvariant();
		}
	}

	private static JsonNode? SortJsonNode(JsonNode? node)
	{
		if (node is JsonObject source)
		{
			JsonObject jsonObject = new JsonObject();
			{
				foreach (KeyValuePair<string, JsonNode> item in source.OrderBy((KeyValuePair<string, JsonNode> p) => p.Key, StringComparer.Ordinal))
				{
					jsonObject[item.Key] = SortJsonNode(item.Value);
				}
				return jsonObject;
			}
		}
		if (node is JsonArray jsonArray)
		{
			JsonArray jsonArray2 = new JsonArray();
			{
				foreach (JsonNode item2 in jsonArray)
				{
					jsonArray2.Add(SortJsonNode(item2));
				}
				return jsonArray2;
			}
		}
		return node?.DeepClone();
	}

	internal static string? ResolveSourceFile(string sourceFolder, string packagePath, ProsperoSourceMode sourceMode = ProsperoSourceMode.Automatic, string? projectFilePath = null)
	{
		string text = ResolveGp5Project(sourceFolder, sourceMode, projectFilePath);
		return ResolveSourceFileFromManifest(sourceFolder, packagePath, text, (text == null) ? null : Gp5Project.ReadFrom(text));
	}

	private static string? ResolveSourceFileFromManifest(string sourceFolder, string packagePath, string? project, Gp5Project? manifest)
	{
		string normalized = ProsperoPlayGo.NormalizeSourceDestination("", packagePath);
		if (project == null)
		{
			string path = Path.Combine(sourceFolder, normalized.Replace('/', Path.DirectorySeparatorChar));
			if (!File.Exists(path))
			{
				return null;
			}
			return Path.GetFullPath(path);
		}
		string projectDirectory = Path.GetDirectoryName(project);
		string resolved = null;
		if (manifest.Layout == Gp5Layout.Normal)
		{
			string path2 = Path.Combine(ResolveGp5SourcePath(projectDirectory, manifest.RootDir.SourcePath, projectDirectory), normalized.Replace('/', Path.DirectorySeparatorChar));
			resolved = (File.Exists(path2) ? Path.GetFullPath(path2) : null);
			foreach (Gp5Dir directory in manifest.RootDir.Directories)
			{
				ApplyDirectory(directory, "");
			}
			ApplyFiles(manifest.RootDir.Files, "", replace: true);
		}
		else
		{
			ApplyFiles(manifest.Files, "", replace: false);
			foreach (Gp5Dir folder in manifest.Folders)
			{
				ApplyDirectory(folder, "");
			}
		}
		return resolved;
		void ApplyDirectory(Gp5Dir directory, string prefix)
		{
			string text = ProsperoPlayGo.NormalizeSourceDestination(prefix, directory.DestinationPath);
			string text2 = ((text.Length == 0) ? "" : (text + "/"));
			if (normalized.StartsWith(text2, StringComparison.OrdinalIgnoreCase))
			{
				if (!directory.Virtual && text.Length != 0)
				{
					resolved = null;
				}
				if (!string.IsNullOrWhiteSpace(directory.SourcePath))
				{
					string path3 = ResolveGp5SourcePath(projectDirectory, directory.SourcePath, projectDirectory);
					string text3 = normalized;
					int length = text2.Length;
					string text4 = text3.Substring(length, text3.Length - length);
					string path4 = Path.Combine(path3, text4.Replace('/', Path.DirectorySeparatorChar));
					if (File.Exists(path4))
					{
						resolved = Path.GetFullPath(path4);
					}
				}
				foreach (Gp5Dir directory2 in directory.Directories)
				{
					ApplyDirectory(directory2, text);
				}
				ApplyFiles(directory.Files, text, replace: true);
			}
		}
		void ApplyFiles(IEnumerable<Gp5File> files, string prefix, bool replace)
		{
			foreach (Gp5File file in files)
			{
				string text = ProsperoPlayGo.NormalizeSourceDestination(prefix, file.DestinationPath);
				if (string.Equals(text, normalized, StringComparison.OrdinalIgnoreCase))
				{
					string text2 = ResolveGp5SourcePath(projectDirectory, file.SourcePath, Path.Combine(projectDirectory, text.Replace('/', Path.DirectorySeparatorChar)));
					if (!File.Exists(text2))
					{
						throw new FileNotFoundException("GP5 source file was not found for '" + text + "'.", text2);
					}
					if (resolved != null && !replace)
					{
						throw new InvalidDataException("GP5 contains duplicate destination '" + normalized + "'.");
					}
					resolved = text2;
				}
			}
		}
	}

	public static PlayGoSourceConfiguration ResolvePlayGoConfiguration(string sourceFolder, int fallbackChunkCount = 100, ProsperoSourceMode sourceMode = ProsperoSourceMode.Automatic, string? projectFilePath = null, bool preserveSourceLayout = true, ulong? languageMaskOverride = null)
	{
		string project = ResolveGp5Project(sourceFolder, sourceMode, projectFilePath);
		Gp5Project manifest = ((project == null) ? null : Gp5Project.ReadFrom(project));
		string text = ResolvePlayGoFile("sce_sys/playgo-chunk.dat");
		string text2 = ResolvePlayGoFile("sce_sys/playgo-scenario.json");
		ProsperoPlayGo.Counts? counts = ((text == null) ? ((ProsperoPlayGo.Counts?)null) : new ProsperoPlayGo.Counts?(ProsperoPlayGo.ReadSourceCounts(text, null, fallbackChunkCount)));
		byte[] array = ((text2 == null) ? null : File.ReadAllBytes(text2));
		ProsperoPlayGo.ScenarioMetadata scenarioMetadata = ((array == null) ? null : ProsperoPlayGo.ReadScenarioMetadata(array));
		Gp5ChunkInfo gp5ChunkInfo = null;
		if (manifest != null)
		{
			gp5ChunkInfo = manifest.Volume.ChunkInfo;
			bool flag = gp5ChunkInfo != null;
			if (flag)
			{
				int chunkCount = gp5ChunkInfo.ChunkCount;
				bool flag2 = ((chunkCount < 1 || chunkCount > 255) ? true : false);
				bool flag3 = flag2;
				if (!flag3)
				{
					int scenarioCount = gp5ChunkInfo.ScenarioCount;
					bool flag4 = ((scenarioCount < 1 || scenarioCount > 5) ? true : false);
					flag3 = flag4;
				}
				flag = flag3;
			}
			if (flag)
			{
				throw new InvalidDataException($"Unsupported GP5 PlayGo counts: {gp5ChunkInfo.ChunkCount} chunks, {gp5ChunkInfo.ScenarioCount} scenarios.");
			}
		}
		ProsperoPlayGo.Counts counts2 = counts ?? ((gp5ChunkInfo != null) ? new ProsperoPlayGo.Counts(gp5ChunkInfo.ChunkCount, gp5ChunkInfo.ScenarioCount) : new ProsperoPlayGo.Counts(fallbackChunkCount, scenarioMetadata?.ScenarioCount ?? 1));
		if ((object)scenarioMetadata != null)
		{
			ProsperoPlayGo.ScenarioMetadata scenarioMetadata2 = scenarioMetadata;
			if (scenarioMetadata2.ScenarioCount != counts2.ScenarioCount)
			{
				throw new InvalidDataException($"PlayGo scenario count differs between the source layout ({counts2.ScenarioCount}) and playgo-scenario.json ({scenarioMetadata2.ScenarioCount}).");
			}
		}
		int num = scenarioMetadata?.DefaultScenarioId ?? (gp5ChunkInfo?.Scenarios?.DefaultId).GetValueOrDefault();
		if (num < 0 || num >= counts2.ScenarioCount)
		{
			throw new InvalidDataException($"Invalid PlayGo default scenario id {num}.");
		}
		ProsperoPlayGo.SourceLayout sourceLayout = null;
		if (preserveSourceLayout && !languageMaskOverride.HasValue)
		{
			bool hasExplicitAssignments = false;
			sourceLayout = ((manifest == null) ? null : ProsperoPlayGo.ReadSourceLayout(manifest, out hasExplicitAssignments));
			if (sourceLayout == null && !hasExplicitAssignments)
			{
				sourceLayout = ProsperoPlayGo.ReadSourceLayout(text, ResolvePlayGoFile("sce_sys/playgo-hash-table.dat"), ResolvePlayGoFile("sce_sys/playgo-ficm.dat"));
			}
			if (sourceLayout != null && sourceLayout.Labels.Count != counts2.ChunkCount)
			{
				throw new InvalidDataException("Source PlayGo layout differs from the resolved chunk count.");
			}
		}
		ulong? num2 = languageMaskOverride ?? ((sourceLayout != null) ? new ulong?(sourceLayout.LanguageMask) : scenarioMetadata?.ChunkLanguageMask);
		string chunkDefault = scenarioMetadata?.ChunkDefaultLanguage ?? gp5ChunkInfo?.ChunkSet.DefaultLanguage;
		if (num2.HasValue)
		{
			ulong languages = num2.GetValueOrDefault();
			ProsperoPlayGoLanguages.Validate(languages);
			chunkDefault = ProsperoPlayGoLanguages.Supported.FirstOrDefault((ProsperoPlayGoLanguages.Language language) => (language.Mask & languages) != 0L && string.Equals(language.Code, chunkDefault, StringComparison.OrdinalIgnoreCase))?.Code ?? ProsperoPlayGoLanguages.DefaultLanguage(languages).Code;
			if (array != null && ((((object)scenarioMetadata != null) ? (scenarioMetadata.ChunkLanguageMask != num2) : num2.HasValue) || scenarioMetadata?.ChunkDefaultLanguage != chunkDefault))
			{
				array = ProsperoPlayGo.UpdateScenarioChunkLanguages(array, languages, chunkDefault);
			}
		}
		return new PlayGoSourceConfiguration(counts2, num, array, scenarioMetadata?.Labels, num2, chunkDefault)
		{
			SourceLayout = sourceLayout,
			HasSourceChunkCount = (counts.HasValue || gp5ChunkInfo != null)
		};
		string? ResolvePlayGoFile(string path)
		{
			return ResolveSourceFileFromManifest(sourceFolder, path, project, manifest);
		}
	}

	public static ProsperoPlayGo.Counts ResolvePlayGoCounts(string sourceFolder, int fallbackChunkCount = 100, ProsperoSourceMode sourceMode = ProsperoSourceMode.Automatic, string? projectFilePath = null)
	{
		return ResolvePlayGoConfiguration(sourceFolder, fallbackChunkCount, sourceMode, projectFilePath, preserveSourceLayout: false).Counts;
	}

	private static IReadOnlyDictionary<string, string> ResolveSceSysFiles(string sourceFolder, ProsperoSourceMode sourceMode, string? projectFilePath)
	{
		SortedDictionary<string, string> sortedDictionary = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		string text = ResolveGp5Project(sourceFolder, sourceMode, projectFilePath);
		if (text == null)
		{
			string text2 = Path.Combine(sourceFolder, "sce_sys");
			if (!Directory.Exists(text2))
			{
				return sortedDictionary;
			}
			{
				foreach (string item in Directory.EnumerateFiles(text2, "*", SearchOption.AllDirectories))
				{
					string key = Path.GetRelativePath(text2, item).Replace('\\', '/');
					sortedDictionary.Add(key, Path.GetFullPath(item));
				}
				return sortedDictionary;
			}
		}
		Gp5Project gp5Project = Gp5Project.ReadFrom(text);
		string directoryName = Path.GetDirectoryName(text);
		if (gp5Project.Layout == Gp5Layout.Normal)
		{
			string text3 = ResolveGp5SourcePath(directoryName, gp5Project.RootDir.SourcePath, directoryName);
			string text4 = Path.Combine(text3, "sce_sys");
			string[] dirMasks = ParseGp5ExcludeMasks(gp5Project.RootDir.DirExclude);
			string[] masks = ParseGp5ExcludeMasks(gp5Project.RootDir.FileExclude);
			string[] array = ParseGp5ExcludeMasks(gp5Project.GlobalExclude);
			if (Directory.Exists(text4))
			{
				foreach (string item2 in Directory.EnumerateFiles(text4, "*", SearchOption.AllDirectories))
				{
					string text5 = Path.GetRelativePath(text3, item2).Replace('\\', '/');
					string fileName = Path.GetFileName(item2);
					if (!MatchesGp5Exclude(fileName, text5, masks) && !MatchesGp5Exclude(fileName, text5, array) && !IsInGp5ExcludedDirectory(text5, dirMasks, array))
					{
						string key2 = Path.GetRelativePath(text4, item2).Replace('\\', '/');
						sortedDictionary[key2] = Path.GetFullPath(item2);
					}
				}
			}
		}
		else
		{
			foreach (Gp5File file in gp5Project.Files)
			{
				string destinationPath = file.DestinationPath;
				if (string.IsNullOrWhiteSpace(destinationPath))
				{
					continue;
				}
				string text6 = destinationPath.Replace('\\', '/').Trim('/');
				if (text6.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase))
				{
					string text7 = text6;
					int length = "sce_sys/".Length;
					string key3 = text7.Substring(length, text7.Length - length);
					string text8 = ResolveGp5SourcePath(directoryName, file.SourcePath, Path.Combine(directoryName, text6.Replace('/', Path.DirectorySeparatorChar)));
					if (!File.Exists(text8))
					{
						throw new FileNotFoundException("GP5 source file was not found for '" + destinationPath + "'.", text8);
					}
					if (!sortedDictionary.TryAdd(key3, text8))
					{
						throw new InvalidDataException("GP5 contains duplicate destination '" + text6 + "'.");
					}
				}
			}
		}
		string path = Path.Combine(sourceFolder, "sce_sys");
		string[] array2 = new string[2] { "license.dat", "license.info" };
		foreach (string text9 in array2)
		{
			string path2 = Path.Combine(path, text9);
			if (!sortedDictionary.ContainsKey(text9) && File.Exists(path2))
			{
				sortedDictionary.Add(text9, Path.GetFullPath(path2));
			}
		}
		return sortedDictionary;
	}

	private static string[] ParseGp5ExcludeMasks(string? value)
	{
		if (!string.IsNullOrWhiteSpace(value))
		{
			return value.Split(new char[2] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		}
		return Array.Empty<string>();
	}

	private static bool MatchesGp5Exclude(string name, string relativePath, IReadOnlyList<string> masks)
	{
		string normalized = relativePath.Replace('\\', '/');
		return masks.Any((string mask) => FileSystemName.MatchesSimpleExpression(mask, name) || FileSystemName.MatchesSimpleExpression(mask.Replace('\\', '/'), normalized));
	}

	private static bool IsInGp5ExcludedDirectory(string fileRelativePath, IReadOnlyList<string> dirMasks, IReadOnlyList<string> globalMasks)
	{
		string[] array = fileRelativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
		string text = "";
		for (int i = 0; i < array.Length - 1; i++)
		{
			text = ((text.Length == 0) ? array[i] : (text + "/" + array[i]));
			if (MatchesGp5Exclude(array[i], text, dirMasks) || MatchesGp5Exclude(array[i], text, globalMasks))
			{
				return true;
			}
		}
		return false;
	}

	private static byte[]? ResolveGp5EntitlementKey(string sourceFolder, ProsperoSourceMode sourceMode, string? projectFilePath)
	{
		string text = ResolveGp5Project(sourceFolder, sourceMode, projectFilePath);
		if (text == null)
		{
			return null;
		}
		string entitlementKey = Gp5Project.ReadFrom(text).Volume.Package.EntitlementKey;
		if (string.IsNullOrWhiteSpace(entitlementKey))
		{
			return null;
		}
		byte[] array;
		try
		{
			array = Convert.FromHexString(entitlementKey);
		}
		catch (FormatException innerException)
		{
			throw new InvalidDataException("GP5 package entitlement_key must contain hexadecimal bytes.", innerException);
		}
		if (array.Length != 16)
		{
			throw new InvalidDataException($"GP5 package entitlement_key must be 16 bytes (got {array.Length}).");
		}
		return array;
	}

	private static string? ResolveGp5Project(string sourceFolder, ProsperoSourceMode sourceMode, string? projectFilePath)
	{
		switch (sourceMode)
		{
		case ProsperoSourceMode.Folder:
			return null;
		case ProsperoSourceMode.Gp5Project:
		{
			if (string.IsNullOrWhiteSpace(projectFilePath))
			{
				throw new InvalidDataException("GP5 source mode requires a project file path.");
			}
			string fullPath = Path.GetFullPath(projectFilePath);
			if (!File.Exists(fullPath))
			{
				throw new FileNotFoundException("The selected GP5 project was not found.", fullPath);
			}
			if (!Path.GetExtension(fullPath).Equals(".gp5", StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidDataException("The selected project must have the .gp5 extension.");
			}
			return fullPath;
		}
		default:
			return Directory.EnumerateFiles(sourceFolder, "*.gp5", SearchOption.TopDirectoryOnly).OrderBy((string path) => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase).FirstOrDefault();
		}
	}

	private static string ResolveGp5SourcePath(string projectDirectory, string? source, string fallback)
	{
		string name = (string.IsNullOrWhiteSpace(source) ? fallback : source);
		name = Environment.ExpandEnvironmentVariables(name);
		if (OperatingSystem.IsWindows() && name.StartsWith('\\') && !name.StartsWith("\\\\", StringComparison.Ordinal))
		{
			string text = name;
			name = text.Substring(1, text.Length - 1);
		}
		name = name.Replace('\\', Path.DirectorySeparatorChar);
		return Path.GetFullPath(Path.IsPathRooted(name) ? name : Path.Combine(projectDirectory, name));
	}

	private static byte[] DeriveDeterministicOuterSeed(string contentId, string passcode)
	{
		return ProsperoImageDigests.Sha3_256(Encoding.ASCII.GetBytes("LibProsperoPkg deterministic outer seed\0" + contentId + "\0" + passcode)).AsSpan(0, 16).ToArray();
	}

	private static IEnumerable<Entry> CollectMediaEntries(string sourceFolder, ProsperoVolumeType volumeType, string contentId, byte[]? suppliedEntitlementKey, IProsperoLicenseProvider? licenseProvider, string? applicationDrmType = null, bool omitLicense = false, bool generateDds = true, string? temporaryDirectory = null, Action<string>? warningLogger = null, ProsperoSourceMode sourceMode = ProsperoSourceMode.Automatic, string? projectFilePath = null)
	{
		IReadOnlyDictionary<string, string> sceSysFiles = ResolveSceSysFiles(sourceFolder, sourceMode, projectFilePath);
		object obj;
		if (!IsAdditionalContent(volumeType))
		{
			obj = null;
		}
		else
		{
			obj = ((suppliedEntitlementKey != null) ? suppliedEntitlementKey.AsSpan().ToArray() : null) ?? ResolveGp5EntitlementKey(sourceFolder, sourceMode, projectFilePath);
		}
		byte[] entitlementKey = (byte[])obj;
		ProsperoLicenseArtifacts providedLicense = null;
		if (licenseProvider != null && !omitLicense)
		{
			try
			{
				ProsperoLicenseRequest request = new ProsperoLicenseRequest
				{
					VolumeType = volumeType,
					ContentId = contentId,
					EntitlementKey = entitlementKey,
					ApplicationDrmType = applicationDrmType
				};
				providedLicense = licenseProvider.GetLicense(request);
				if (providedLicense == null)
				{
					Warn("The license provider returned no artifacts; continuing without provider-issued license entries.");
				}
				else
				{
					providedLicense.Validate(request);
				}
			}
			catch (Exception ex) when (IsSkippableLicenseException(ex))
			{
				Warn("License-provider artifacts were skipped: " + ex.Message);
				providedLicense = null;
			}
		}
		HashSet<uint> emitted = new HashSet<uint>();
		if (providedLicense != null)
		{
			emitted.Add(1024u);
			yield return new GenericEntry(EntryId.LICENSE_DAT)
			{
				FileData = providedLicense.LicenseDat.ToArray()
			};
			emitted.Add(1025u);
			yield return new GenericEntry(EntryId.LICENSE_INFO)
			{
				FileData = providedLicense.LicenseInfo.ToArray()
			};
		}
		else if (!omitLicense && (IsAdditionalContent(volumeType) || (volumeType == ProsperoVolumeType.Application && (applicationDrmType?.Equals("standard", StringComparison.OrdinalIgnoreCase) ?? false))) && !sceSysFiles.ContainsKey("license.dat") && !sceSysFiles.ContainsKey("license.info"))
		{
			ProsperoLicenseArtifacts generatedLicense = ProsperoSystemFiles.BuildDebugLicense(volumeType, contentId, entitlementKey ?? Array.Empty<byte>());
			emitted.Add(1024u);
			yield return new GenericEntry(EntryId.LICENSE_DAT)
			{
				FileData = generatedLicense.LicenseDat
			};
			emitted.Add(1025u);
			yield return new GenericEntry(EntryId.LICENSE_INFO)
			{
				FileData = generatedLicense.LicenseInfo
			};
		}
		(string Name, uint Id)[] mediaFiles = MediaFiles;
		for (int i = 0; i < mediaFiles.Length; i++)
		{
			var (text, num) = mediaFiles[i];
			byte[] fileData;
			if (sceSysFiles.TryGetValue(text, out string value))
			{
				fileData = File.ReadAllBytes(value);
			}
			else
			{
				bool flag = ((text == "pic1.png" || text == "pic2.png") ? true : false);
				if (!flag || !sceSysFiles.TryGetValue(Path.ChangeExtension(text, ".dds"), out string value2))
				{
					continue;
				}
				try
				{
					fileData = ProsperoDdsEncoder.DecodeDdsToPng(File.ReadAllBytes(value2), text == "pic2.png");
				}
				catch (Exception ex2) when (!(ex2 is OutOfMemoryException) && !(ex2 is OperationCanceledException))
				{
					throw new InvalidDataException("Cannot generate sce_sys/" + text + " from its DDS: " + ex2.Message, ex2);
				}
				warningLogger?.Invoke($"Generated sce_sys/{text} from {Path.GetFileName(value2)}; source files unchanged.");
			}
			emitted.Add(num);
			yield return new GenericEntry((EntryId)num, text)
			{
				FileData = fileData
			};
		}
		(string Png, string Dds, uint Id)[] array = (generateDds ? DdsMedia : Array.Empty<(string, string, uint)>());
		for (int i = 0; i < array.Length; i++)
		{
			var (key, text2, num2) = array[i];
			byte[] fileData2;
			if (sceSysFiles.TryGetValue(text2, out string value3))
			{
				fileData2 = File.ReadAllBytes(value3);
			}
			else
			{
				if (!sceSysFiles.TryGetValue(key, out string value4))
				{
					continue;
				}
				try
				{
					fileData2 = ProsperoDdsEncoder.EncodePngToDds(File.ReadAllBytes(value4), temporaryDirectory);
				}
				catch
				{
					continue;
				}
			}
			emitted.Add(num2);
			yield return new GenericEntry((EntryId)num2, text2)
			{
				FileData = fileData2
			};
		}
		foreach (var (text5, path) in sceSysFiles)
		{
			if ((Path.GetFileName(text5).StartsWith("playgo-", StringComparison.OrdinalIgnoreCase) && !IsScenarioImage(text5)) || !EntryNames.NameToId.TryGetValue(text5, out var value5))
			{
				continue;
			}
			uint num3 = (uint)value5;
			bool flag = omitLicense;
			if (flag)
			{
				bool flag2 = num3 - 1024 <= 1;
				flag = flag2;
			}
			if (flag || GeneratedEntryIds.Contains(num3) || !emitted.Add(num3))
			{
				continue;
			}
			flag = ((text5 == "license.dat" || text5 == "license.info") ? true : false);
			bool flag3 = flag;
			byte[] array2;
			if (flag3)
			{
				try
				{
					array2 = File.ReadAllBytes(path);
				}
				catch (Exception ex3) when (IsSkippableLicenseException(ex3))
				{
					Warn($"Skipping sce_sys/{text5}: cannot read the file ({ex3.Message}).");
					continue;
				}
			}
			else
			{
				array2 = File.ReadAllBytes(path);
			}
			if (!((text5 == "license.dat") ? ProsperoSystemFiles.ValidateLicenseDat(array2, contentId, out string error) : ((!(text5 == "license.info")) ? ProsperoSystemFiles.Validate(text5, array2, out error) : ProsperoSystemFiles.ValidateLicenseInfo(array2, contentId, entitlementKey, out error))))
			{
				if (!flag3)
				{
					throw new InvalidDataException("sce_sys/" + text5 + ": " + error);
				}
				Warn("Skipping sce_sys/" + text5 + ": " + error);
			}
			else
			{
				string name = (ProsperoCntEntryPolicy.Resolve(num3, volumeType, text5).IncludeName ? text5 : null);
				yield return new GenericEntry(value5, name)
				{
					FileData = array2
				};
			}
		}
		void Warn(string message)
		{
			warningLogger?.Invoke("WARNING: " + message);
		}
	}

	private static bool IsSkippableLicenseException(Exception exception)
	{
		if (exception is InvalidDataException || exception is IOException || exception is UnauthorizedAccessException || exception is SecurityException)
		{
			return true;
		}
		return false;
	}

	private static ulong Align(ulong value, ulong align)
	{
		ulong num = value % align;
		if (num != 0L)
		{
			return value + (align - num);
		}
		return value;
	}

	private static long ToUnixSeconds(DateTime time)
	{
		return (long)time.ToUniversalTime().Subtract(DateTime.UnixEpoch).TotalSeconds;
	}
}
