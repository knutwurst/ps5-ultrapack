// LibProsperoPkg - A library for building and inspecting PS5 packages.
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-3.0-or-later
// Recovered from the LibProsperoPkg 1.2.0 (a3ee4c1a) assembly, see README.md.
// Changed for PS5 UltraPack by Knutwurst (2026): the "ultrapack:" comments, see CHANGES.md.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LibProsperoPkg.GP5;
using LibProsperoPkg.Keys;
using LibProsperoPkg.PFS;
using LibProsperoPkg.PFS.Compression;
using LibProsperoPkg.PFS.Compression.Oodle;
using LibProsperoPkg.PKG;
using LibProsperoPkg.PlayGo;
using LibProsperoPkg.Util;

namespace LibProsperoPkg;

public static class ProsperoPackageBuilder
{
	private static readonly object PublicationLock = new object();

	private static readonly Regex ContentIdRegex = new Regex("^[A-Z]{2}[0-9]{4}-[A-Z]{4}[0-9]{5}_00-[A-Z0-9]{16}$", RegexOptions.Compiled);

	private static readonly Regex TitleIdRegex = new Regex("^[A-Z]{4}[0-9]{5}$", RegexOptions.Compiled);

	public static bool KeysAvailable => ProsperoKeys.IsPublisherRsaProfileAvailable;

	public static ProsperoPfsImageResult EncryptPfsImage(string pfsImagePath, string contentId, string passcode, byte[]? seed = null, Action<string>? logger = null)
	{
		byte[] ekpfs = ProsperoPkgSigner.ComputeEkpfs(contentId, passcode);
		ProsperoPfsImageOptions options = new ProsperoPfsImageOptions
		{
			Ekpfs = ekpfs,
			Seed = seed
		};
		return ProsperoPfsImage.EncryptInPlace(pfsImagePath, options, logger);
	}

	public static ProsperoPfsLayoutResult BuildInnerPfsLayout(string sourceFolder, string outputPath, Action<string>? logger = null)
	{
		ProsperoPfsLayoutOptions options = new ProsperoPfsLayoutOptions();
		return ProsperoPfsLayout.BuildFromFolder(sourceFolder, outputPath, options, logger);
	}

	public static string BuildInnerImage(string sourceFolder, string outputPath, string contentId, string passcode, InnerImageForm form = InnerImageForm.Encrypted, Action<string>? logger = null)
	{
		if (!Enum.IsDefined(form))
		{
			throw new ArgumentOutOfRangeException("form", form, "Unknown inner-image form.");
		}
		ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder, "sourceFolder");
		ArgumentException.ThrowIfNullOrWhiteSpace(outputPath, "outputPath");
		if (!Directory.Exists(sourceFolder))
		{
			throw new DirectoryNotFoundException(sourceFolder);
		}
		if (form == InnerImageForm.Encrypted && (!IsValidContentId(contentId) || passcode == null || passcode.Length != 32))
		{
			throw new ArgumentException("Encryption requires a valid content ID and a 32-character passcode.");
		}
		string fullPath = Path.GetFullPath(outputPath);
		if (ProsperoPath.IsSameOrDescendant(fullPath, sourceFolder))
		{
			throw new ArgumentException("Inner image output cannot be inside the source folder.", "outputPath");
		}
		string? directoryName = Path.GetDirectoryName(fullPath);
		BuildFileIO.CreateDirectory(directoryName);
		string text = Path.Combine(directoryName, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".inner.tmp");
		string text2 = text + ".encoded";
		Action<string> action = logger ?? ((Action<string>)((string _) =>
		{
		}));
		try
		{
			BuildInnerPfsLayout(sourceFolder, text, action);
			string stagingPath = text;
			switch (form)
			{
			case InnerImageForm.Encrypted:
				action("AES-XTS-encrypting the laid-out inner PFS image...");
				EncryptPfsImage(text, contentId, passcode, null, action);
				break;
			case InnerImageForm.Compressed:
			{
				action("Compressing the inner PFS image (PFSC)...");
				ProsperoPfscOptions options = new ProsperoPfscOptions
				{
					BlockSize = 65536
				};
				ProsperoPfsc.PackFile(text, text2, options, action);
				stagingPath = text2;
				break;
			}
			case InnerImageForm.KrakenCompressed:
				action("Compressing the inner PFS image (PFSv3)...");
				ProsperoCompressedPfsImage.PackFile(text, text2, 7, 262144, action);
				stagingPath = text2;
				break;
			default:
				throw new ArgumentOutOfRangeException("form", form, "Unknown inner-image form.");
			case InnerImageForm.Plaintext:
				break;
			}
			PublishFile(stagingPath, fullPath);
			return outputPath;
		}
		finally
		{
			TryDelete(text);
			TryDelete(text2);
		}
	}

	public static bool IsValidContentId(string? contentId)
	{
		if (!string.IsNullOrEmpty(contentId))
		{
			return ContentIdRegex.IsMatch(contentId);
		}
		return false;
	}

	public static bool IsValidTitleId(string? titleId)
	{
		if (!string.IsNullOrEmpty(titleId))
		{
			return TitleIdRegex.IsMatch(titleId);
		}
		return false;
	}

	public static string ComposeContentId(string? publisher, string? titleId, string? label)
	{
		publisher = (publisher ?? "UP9000").ToUpperInvariant();
		if (publisher.Length < 6)
		{
			publisher = publisher.PadRight(6, '0');
		}
		publisher = publisher.Substring(0, 6);
		titleId = (titleId ?? "PPSA00000").ToUpperInvariant();
		if (titleId.Length < 9)
		{
			titleId = titleId.PadRight(9, '0');
		}
		titleId = titleId.Substring(0, 9);
		label = (label ?? "").ToUpperInvariant();
		label = new string(label.Where((char c) => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')).ToArray());
		if (label.Length < 16)
		{
			label = label.PadRight(16, '0');
		}
		label = label.Substring(0, 16);
		return $"{publisher}-{titleId}_00-{label}";
	}

	public static Gp5VolumeType VolumeTypeForMode(ProsperoPackageMode mode)
	{
		return mode switch
		{
			ProsperoPackageMode.AdditionalContentData => Gp5VolumeType.prospero_ac, 
			ProsperoPackageMode.AdditionalContentNoData => Gp5VolumeType.prospero_al, 
			_ => Gp5VolumeType.prospero_app, 
		};
	}

	public static ProsperoVolumeType ProsperoVolumeTypeForMode(ProsperoPackageMode mode)
	{
		return mode switch
		{
			ProsperoPackageMode.AdditionalContentData => ProsperoVolumeType.AdditionalContentData, 
			ProsperoPackageMode.AdditionalContentNoData => ProsperoVolumeType.AdditionalContentNoData, 
			_ => ProsperoVolumeType.Application, 
		};
	}

	public static bool IsDlcMode(ProsperoPackageMode mode)
	{
		if ((uint)(mode - 2) <= 1u)
		{
			return true;
		}
		return false;
	}

	private static int CategoryTypeForMode(ProsperoPackageMode mode)
	{
		return 0;
	}

	public static ProsperoBuildResult Build(ProsperoBuildOptions options, Action<string>? logger = null)
	{
		ArgumentNullException.ThrowIfNull(options, "options");
		Action<string> sink = logger ?? ((Action<string>)((string _) =>
		{
		}));
		Stopwatch buildTimer = Stopwatch.StartNew();
		Action<string> action = (string message) =>
		{
			sink($"[+{buildTimer.Elapsed:hh\\:mm\\:ss\\.fff}] {message}");
		};
		List<string> list = new List<string>();
		if (string.IsNullOrWhiteSpace(options.SourceFolder) || !Directory.Exists(options.SourceFolder))
		{
			throw new ArgumentException("Source folder does not exist.", "options");
		}
		if (!Enum.IsDefined(options.SourceMode))
		{
			throw new ArgumentOutOfRangeException("options", options.SourceMode, "Unknown source mode.");
		}
		if (options.SourceMode == ProsperoSourceMode.Gp5Project && (string.IsNullOrWhiteSpace(options.ProjectFilePath) || !File.Exists(options.ProjectFilePath)))
		{
			throw new ArgumentException("GP5 source mode requires an existing ProjectFilePath.", "options");
		}
		if (string.IsNullOrWhiteSpace(options.OutputFolder))
		{
			throw new ArgumentException("Output folder was not specified.", "options");
		}
		if (string.IsNullOrEmpty(options.Passcode) || options.Passcode.Length != 32)
		{
			throw new ArgumentException("Passcode must be exactly 32 characters.", "options");
		}
		byte[] entitlementKey = options.EntitlementKey;
		if (entitlementKey != null && entitlementKey.Length != 16)
		{
			throw new ArgumentException("Entitlement key must contain exactly 16 bytes.", "options");
		}
		ProsperoAdditionalContentDrmType? additionalContentDrmTypeOverride = options.AdditionalContentDrmTypeOverride;
		if (additionalContentDrmTypeOverride.HasValue)
		{
			ProsperoAdditionalContentDrmType valueOrDefault = additionalContentDrmTypeOverride.GetValueOrDefault();
			if (!Enum.IsDefined(valueOrDefault))
			{
				throw new ArgumentOutOfRangeException("options", valueOrDefault, "Unknown additional-content DRM type.");
			}
		}
		if (!IsValidContentId(options.ContentId))
		{
			throw new ArgumentException("Content ID is not in the format XXYYYY-XXXXYYYYY_00-ZZZZZZZZZZZZZZZZ.", "options");
		}
		if (options.PrimaryId != null && !IsValidContentId(options.PrimaryId))
		{
			throw new ArgumentException("Primary ID is not in the format XXYYYY-XXXXYYYYY_00-ZZZZZZZZZZZZZZZZ.", "options");
		}
		int legacyZlibCompressionLevel = options.LegacyZlibCompressionLevel;
		if ((legacyZlibCompressionLevel < 0 || legacyZlibCompressionLevel > 9) ? true : false)
		{
			throw new ArgumentOutOfRangeException("options", "Legacy zlib compression level must be in the range 0..9.");
		}
		legacyZlibCompressionLevel = options.KrakenCompressionLevel;
		if ((legacyZlibCompressionLevel < -4 || legacyZlibCompressionLevel > 9) ? true : false)
		{
			throw new ArgumentOutOfRangeException("options", "Kraken compression level must be in the range -4..9.");
		}
		if (options.KrakenMaxDegreeOfParallelism < 0)
		{
			throw new ArgumentOutOfRangeException("options", "Kraken parallelism must be zero (automatic) or positive.");
		}
		legacyZlibCompressionLevel = options.KrakenCompressionBlockSize;
		if ((legacyZlibCompressionLevel < 131072 || legacyZlibCompressionLevel > 262144) ? true : false)
		{
			throw new ArgumentOutOfRangeException("options", "Kraken block size must be from 128 through 256 KiB.");
		}
		ProsperoPfsCompressionFormat pfsCompressionFormat = options.PfsCompressionFormat;
		if (pfsCompressionFormat != ProsperoPfsCompressionFormat.Version2 && pfsCompressionFormat != ProsperoPfsCompressionFormat.Version3)
		{
			throw new ArgumentOutOfRangeException("options", options.PfsCompressionFormat, "PFS compression format must be Version2 or Version3.");
		}
		if (!Enum.IsDefined(options.PreCompressionShufflePattern) || options.PreCompressionShufflePattern == ProsperoPfsShufflePattern.Invalid)
		{
			throw new ArgumentOutOfRangeException("options", "Unknown pre-compression shuffle pattern.");
		}
		int? shufflePredictionCompressionLevel = options.ShufflePredictionCompressionLevel;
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
			throw new ArgumentOutOfRangeException("options", "Shuffle prediction level must be automatic or in the range -4..9.");
		}
		if (!Enum.IsDefined(options.KrakenBackend))
		{
			throw new ArgumentOutOfRangeException("options", options.KrakenBackend, "Unknown Kraken backend mode.");
		}
		flag = options.MinimumLayoutSavingsBytes < 0 || !double.IsFinite(options.MinimumLayoutSavingsPercent);
		if (!flag)
		{
			double minimumLayoutSavingsPercent = options.MinimumLayoutSavingsPercent;
			bool flag2 = ((minimumLayoutSavingsPercent < 0.0 || minimumLayoutSavingsPercent > 100.0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("options", "Invalid physical-layout savings threshold.");
		}
		if (options.EnableShufflePatternAnalysis && options.KrakenBackend == ProsperoKrakenBackend.Uncompressed)
		{
			throw new InvalidOperationException("Automatic shuffle analysis requires a Kraken compression backend.");
		}
		if (options.EnableShufflePatternAnalysis && (!options.UsePublisherPprNaps || options.Mode == ProsperoPackageMode.AdditionalContentNoData))
		{
			throw new InvalidOperationException("Automatic shuffle analysis requires a data-bearing publisher PPR/NAPS build.");
		}
		if (options.KrakenBackend == ProsperoKrakenBackend.PublishingToolsRequired && !string.IsNullOrWhiteSpace(options.PublishingToolsLibraryPath) && !File.Exists(options.PublishingToolsLibraryPath))
		{
			throw new ArgumentException("The selected libScePubTools.dll does not exist.", "options");
		}
		if (options.KrakenBackend == ProsperoKrakenBackend.PublishingToolsRequired && !ProsperoReducedKrakenEncoder.IsAvailableAt(options.PublishingToolsLibraryPath))
		{
			throw new InvalidOperationException("Original Publishing Tools Oodle Reduced compression was required, but " + ProsperoReducedKrakenEncoder.DescribeAvailability(options.PublishingToolsLibraryPath) + ".");
		}
		if (options.LegacyZlibMaxDegreeOfParallelism < 0)
		{
			throw new ArgumentOutOfRangeException("options", "Legacy zlib parallelism must be zero (automatic) or positive.");
		}
		ProsperoPlayGoLanguages.Validate(options.PlayGoLanguageMask);
		legacyZlibCompressionLevel = options.PlayGoChunkCount;
		// ultrapack: up to 1000 PlayGo chunks (was 255)
		if ((legacyZlibCompressionLevel < 1 || legacyZlibCompressionLevel > 1000) ? true : false)
		{
			throw new ArgumentOutOfRangeException("options", "PlayGo chunk count must be in the range 1..1000.");
		}
		ProsperoPublisherImageMode publisherImageMode = options.PublisherImageMode;
		if (publisherImageMode != ProsperoPublisherImageMode.Native && publisherImageMode != ProsperoPublisherImageMode.PlaintextNoAuth)
		{
			throw new ArgumentOutOfRangeException("options", options.PublisherImageMode, "Publisher image mode must be Native or PlaintextNoAuth.");
		}
		entitlementKey = options.OuterPfsSeed;
		if (entitlementKey != null && entitlementKey.Length != 16)
		{
			throw new ArgumentException("Outer PFS seed must contain exactly 16 bytes.", "options");
		}
		entitlementKey = options.NapsPfsImageKey;
		if (entitlementKey != null && entitlementKey.Length != 32)
		{
			throw new ArgumentException("NAPS pfs-image-key must contain exactly 32 bytes.", "options");
		}
		entitlementKey = options.NapsPfsImageSeed;
		if (entitlementKey != null && entitlementKey.Length != 16)
		{
			throw new ArgumentException("NAPS pfs-image-seed must contain exactly 16 bytes.", "options");
		}
		entitlementKey = options.PublisherImageKey;
		if (entitlementKey != null && entitlementKey.Length != 2048)
		{
			throw new ArgumentException("Publisher IMAGE_KEY must contain exactly 0x800 bytes.", "options");
		}
		entitlementKey = options.PublisherEntryKeys;
		if (entitlementKey != null && entitlementKey.Length != 2944)
		{
			throw new ArgumentException("Publisher ENTRY_KEYS must contain exactly 0xB80 bytes.", "options");
		}
		if (options.OuterPfsSeed != null && options.NapsPfsImageSeed != null && !options.OuterPfsSeed.AsSpan().SequenceEqual(options.NapsPfsImageSeed))
		{
			throw new ArgumentException("OuterPfsSeed and NapsPfsImageSeed identify the same publisher superblock seed and must match.", "options");
		}
		if (options.NapsPfsImageKey != null && options.NapsPfsImageSeed == null && options.OuterPfsSeed == null)
		{
			throw new ArgumentException("An expected NAPS pfs-image-key requires NapsPfsImageSeed or OuterPfsSeed.", "options");
		}
		if (options.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth && !options.UsePublisherPprNaps)
		{
			throw new ArgumentException("PLAINTEXT_NOAUTH requires the publisher PPR-PFS/NAPS image path.", "options");
		}
		if (options.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth && options.Mode == ProsperoPackageMode.AdditionalContentNoData)
		{
			throw new ArgumentException("PLAINTEXT_NOAUTH is not applicable to entitlement-only packages without PFS data.", "options");
		}
		if (options.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth && options.NapsOuterBlockCmacKey != null)
		{
			throw new ArgumentException("PLAINTEXT_NOAUTH cannot contain keyed NAPS outer-block authentication tags.", "options");
		}
		if (options.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth && options.OutputFormat == ProsperoOutputFormat.RetailImage)
		{
			throw new ArgumentException("PLAINTEXT_NOAUTH is a debug/research image mode and cannot be finalized as RetailImage.", "options");
		}
		if (options.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth && options.RequirePublisherCompatibility)
		{
			throw new ArgumentException("PLAINTEXT_NOAUTH is intentionally incompatible with strict publisher mode.", "options");
		}
		if (options.OutputFormat == ProsperoOutputFormat.RetailImage && options.RetailFinalizationProvider == null)
		{
			throw new ArgumentException("RetailImage requires a trusted RetailFinalizationProvider; a signed byte of 0x80 alone is not a finalized Retail package.", "options");
		}
		if (options.OutputFormat == ProsperoOutputFormat.RetailImage && options.Mode == ProsperoPackageMode.AdditionalContentNoData)
		{
			throw new ArgumentException("RetailImage is not available for the direct PSAL AdditionalContentNoData layout.", "options");
		}
		string fullPath = Path.GetFullPath(options.SourceFolder);
		if (ProsperoPath.IsSameOrDescendant(options.OutputFolder, fullPath))
		{
			throw new ArgumentException("Output folder cannot be the source folder or one of its subdirectories.", "options");
		}
		options.CancellationToken.ThrowIfCancellationRequested();
		string text = ((options.SourceMode == ProsperoSourceMode.Gp5Project) ? Path.GetFullPath(options.ProjectFilePath) : null);
		string text2 = ResolveTemporaryDirectory(options.TemporaryDirectory, fullPath);
		BuildFileIO.CreateDirectory(options.OutputFolder);
		options.CancellationToken.ThrowIfCancellationRequested();
		int value = ((options.KrakenMaxDegreeOfParallelism == 0) ? Math.Max(1, Environment.ProcessorCount) : options.KrakenMaxDegreeOfParallelism);
		action($"Build configuration: mode={options.Mode}, output={options.OutputFormat}, image={options.PublisherImageMode}, PlayGo chunks={options.PlayGoChunkCount}, Kraken level={options.KrakenCompressionLevel}, Kraken workers={value}, Kraken block={options.KrakenCompressionBlockSize / 1024} KiB, PFS compression={options.PfsCompressionFormat}, shuffle={options.PreCompressionShufflePattern}, input check={(options.SkipPfsInputDataAllowedCheck ? "skipped" : "enabled")}, deterministic={options.DeterministicBuild}.");
		action("SHA3-256 backend: " + ProsperoSha3.ImplementationName + ".");
		action($"Physical layout: coalescing={options.EnableOuterBlockCoalescing}, alignment={options.EnableRelocationAlignmentAdjustment}, minimum savings={options.MinimumLayoutSavingsBytes:N0} bytes and {options.MinimumLayoutSavingsPercent:F3}%.");
		action("Source: " + fullPath);
		Action<string> action2 = action;
		action2(options.SourceMode switch
		{
			ProsperoSourceMode.Gp5Project => "Source mode: GP5 (" + text + ").", 
			ProsperoSourceMode.Folder => "Source mode: loose folder (GP5 discovery disabled).", 
			_ => "Source mode: automatic GP5 discovery.", 
		});
		action("Output directory: " + Path.GetFullPath(options.OutputFolder));
		action("Temporary directory: " + text2);
		action($"Content ID: {options.ContentId}; title ID: {options.TitleId}; version: {options.Version}.");
		action(KeysAvailable ? "PS5 public RSA profile loaded (passcode[7] + mount-image + token)." : "Warning: the PS5 public RSA profile is unavailable; publisher wrapping is disabled.");
		if (!KeysAvailable)
		{
			list.Add("PS5 publishing keys are unavailable.");
		}
		EnsureParamJson(options, fullPath, action, list);
		options.CancellationToken.ThrowIfCancellationRequested();
		action("Source scan: deferred to inner-tree preparation (single-pass mode).");
		if (options.Mode == ProsperoPackageMode.Application)
		{
			ProsperoPkgBuilder.PlayGoSourceConfiguration playGoSourceConfiguration = ProsperoPkgBuilder.ResolvePlayGoConfiguration(fullPath, options.PlayGoChunkCount, options.SourceMode, text, options.PreserveSourcePlayGoLayout && options.UsePublisherPprNaps, (!options.OverrideSourcePlayGoLanguages && options.PlayGoLanguageMask == ulong.MaxValue) ? ((ulong?)null) : new ulong?(options.PlayGoLanguageMask));
			action($"PlayGo: {playGoSourceConfiguration.Counts.ChunkCount} chunks / {playGoSourceConfiguration.Counts.ScenarioCount} scenarios; " + "every scenario requires every chunk; " + (playGoSourceConfiguration.PreservesScenarioPresentation ? "source names and localizations are preserved." : "generic scenario presentation is generated."));
		}
		ProsperoBuildResult prosperoBuildResult = BuildCore(options, fullPath, text2, action, list);
		long value2 = (File.Exists(prosperoBuildResult.OutputPath) ? new FileInfo(prosperoBuildResult.OutputPath).Length : 0);
		action($"Build finished in {buildTimer.Elapsed:hh\\:mm\\:ss\\.fff}; output {value2:N0} bytes ({FormatByteSize(value2)}), warnings={list.Count}.");
		return prosperoBuildResult;
	}

	private static ProsperoBuildResult BuildCore(ProsperoBuildOptions options, string sourceFolder, string temporaryDirectory, Action<string> log, List<string> warnings)
	{
		string fullPath = Path.GetFullPath(Path.Combine(options.OutputFolder, ComposePkgFileName(options.ContentId, options.Version)));
		string text = Path.Combine(Path.GetDirectoryName(fullPath), "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".build.tmp");
		try
		{
			BuildCoreToPath(options, sourceFolder, temporaryDirectory, text, log, warnings);
			options.CancellationToken.ThrowIfCancellationRequested();
			PublishFile(text, fullPath);
			return new ProsperoBuildResult
			{
				OutputPath = fullPath,
				Warnings = warnings
			};
		}
		finally
		{
			TryDelete(text);
		}
	}

	private static ProsperoBuildResult BuildCoreToPath(ProsperoBuildOptions options, string sourceFolder, string temporaryDirectory, string finalPath, Action<string> log, List<string> warnings)
	{
		byte[] array = ((options.PublisherImageMode == ProsperoPublisherImageMode.Native) ? (options.NapsOuterBlockCmacKey ?? ProsperoPublishingSidecar.TryLoadNapsCmacKey()) : null);
		byte[] array2 = options.NapsPfsImageKey;
		byte[] array3 = options.NapsPfsImageSeed;
		byte[] array4 = options.PublisherImageKey ?? ProsperoPublishingSidecar.TryLoadPublisherImageKey();
		byte[] array5 = options.PublisherEntryKeys ?? ProsperoPublishingSidecar.TryLoadPublisherEntryKeys();
		byte[] array6 = options.NapsMeta18 ?? ProsperoPublishingSidecar.TryLoadNapsMeta18();
		if (array3 == null)
		{
			array3 = ProsperoPublishingSidecar.TryLoadNapsPfsImageSeed();
		}
		if (array2 == null && (array3 != null || options.OuterPfsSeed != null))
		{
			array2 = ProsperoPublishingSidecar.TryLoadNapsPfsImageKey();
		}
		if (options.OuterPfsSeed != null && array3 != null && !options.OuterPfsSeed.AsSpan().SequenceEqual(array3))
		{
			throw new InvalidDataException("pfs_image_seed.bin does not match OuterPfsSeed.");
		}
		if (options.NapsOuterBlockCmacKey == null && array != null)
		{
			log($"Loaded {"naps_cmac_key.bin"} from {ProsperoPublishingSidecar.DefaultDirectory}.");
		}
		if (options.NapsPfsImageSeed == null && array3 != null)
		{
			log($"Loaded {"pfs_image_seed.bin"} from {ProsperoPublishingSidecar.DefaultDirectory}.");
		}
		if (options.NapsPfsImageKey == null && array2 != null)
		{
			log($"Loaded expected {"pfs_image_key.bin"} from {ProsperoPublishingSidecar.DefaultDirectory}.");
		}
		if (options.PublisherImageKey == null && array4 != null)
		{
			log($"Loaded {"pkg_image_key.bin"} from {ProsperoPublishingSidecar.DefaultDirectory}.");
		}
		if (options.PublisherEntryKeys == null && array5 != null)
		{
			log($"Loaded {"pkg_entry_keys.bin"} from {ProsperoPublishingSidecar.DefaultDirectory}.");
		}
		if (options.NapsMeta18 == null && array6 != null)
		{
			log($"Loaded {"naps_meta_18.dat"} from {ProsperoPublishingSidecar.DefaultDirectory}.");
		}
		bool flag = options.OutputFormat != ProsperoOutputFormat.MetadataContainer && options.Mode != ProsperoPackageMode.AdditionalContentNoData;
		bool flag2 = options.OutputFormat == ProsperoOutputFormat.RetailImage;
		string text = (flag ? Path.Combine(temporaryDirectory, "." + Path.GetFileName(finalPath) + "." + Guid.NewGuid().ToString("N") + ".cnt.tmp") : finalPath);
		ProsperoPkgBuildProperties prosperoPkgBuildProperties = new ProsperoPkgBuildProperties
		{
			SourceFolder = sourceFolder,
			SourceMode = options.SourceMode,
			ProjectFilePath = ((options.SourceMode == ProsperoSourceMode.Gp5Project) ? Path.GetFullPath(options.ProjectFilePath) : null),
			TemporaryDirectory = temporaryDirectory,
			DeferPublisherPfsEmbedding = flag,
			PrepositionedFihOutputPath = ((flag && !options.DisableDirectFihOuterWriteForTesting) ? finalPath : null),
			ContentId = options.ContentId,
			PrimaryId = options.PrimaryId,
			Passcode = options.Passcode,
			EntitlementKey = options.EntitlementKey,
			VolumeType = ProsperoVolumeTypeForMode(options.Mode),
			TimeStamp = options.TimeStamp,
			CompressInnerImage = options.CompressInnerImage,
			InnerCompression = options.InnerCompression,
			KrakenCompressionLevel = options.KrakenCompressionLevel,
			KrakenMaxDegreeOfParallelism = options.KrakenMaxDegreeOfParallelism,
			KrakenCompressionBlockSize = options.KrakenCompressionBlockSize,
			PfsCompressionFormat = options.PfsCompressionFormat,
			PreCompressionShufflePattern = options.PreCompressionShufflePattern,
			CompressionRegionHints = options.CompressionRegionHints,
			EnableShufflePatternAnalysis = options.EnableShufflePatternAnalysis,
			ShufflePredictionCompressionLevel = options.ShufflePredictionCompressionLevel,
			SkipPfsInputDataAllowedCheck = options.SkipPfsInputDataAllowedCheck,
			EnableOuterBlockCoalescing = options.EnableOuterBlockCoalescing,
			MinimumLayoutSavingsBytes = options.MinimumLayoutSavingsBytes,
			MinimumLayoutSavingsPercent = options.MinimumLayoutSavingsPercent,
			EnableRelocationAlignmentAdjustment = options.EnableRelocationAlignmentAdjustment,
			KrakenBackend = options.KrakenBackend,
			PublishingToolsLibraryPath = options.PublishingToolsLibraryPath,
			LegacyZlibCompressionLevel = options.LegacyZlibCompressionLevel,
			LegacyZlibMaxDegreeOfParallelism = options.LegacyZlibMaxDegreeOfParallelism,
			UsePublisherPprNaps = options.UsePublisherPprNaps,
			PlayGoChunkCount = options.PlayGoChunkCount,
			PlayGoLanguageMask = options.PlayGoLanguageMask,
			OverrideSourcePlayGoLanguages = options.OverrideSourcePlayGoLanguages,
			PreserveSourcePlayGoLayout = options.PreserveSourcePlayGoLayout,
			SdkVersionOverride = options.SdkVersionOverride,
			ForceStandardApplicationDrm = options.ForceStandardApplicationDrm,
			ApplicationDrmTypeOverride = options.ApplicationDrmTypeOverride,
			AdditionalContentDrmTypeOverride = options.AdditionalContentDrmTypeOverride,
			PublisherImageMode = options.PublisherImageMode,
			NapsOuterBlockCmacKey = array,
			NapsMeta18 = array6,
			NapsIntegrityProvider = options.NapsIntegrityProvider,
			PublisherAfidAssignments = options.PublisherAfidAssignments,
			NapsPfsImageKey = array2,
			NapsPfsImageSeed = array3,
			PublisherImageKey = array4,
			PublisherEntryKeys = array5,
			OuterPfsSeed = options.OuterPfsSeed,
			DeterministicBuild = options.DeterministicBuild,
			MetadataSigner = options.MetadataSigner,
			LicenseProvider = options.LicenseProvider,
			CancellationToken = options.CancellationToken
		};
		bool num = options.UsePublisherPprNaps && options.Mode != ProsperoPackageMode.AdditionalContentNoData;
		if (options.RequirePublisherCompatibility && !ProsperoKeys.IsPublisherRsaProfileAvailable)
		{
			throw new InvalidOperationException("Strict publisher compatibility requires the complete sc2 public RSA profile.");
		}
		if (num && array == null)
		{
			log("NAPS outer-block CMAC is disabled: Publishing Tools 2.79 debug/AC leaves the eight-byte tags zero unless a keyed profile is explicitly selected.");
		}
		if (options.PublisherImageMode == ProsperoPublisherImageMode.PlaintextNoAuth)
		{
			log("PLAINTEXT_NOAUTH: outer PFS AES-XTS and keyed NAPS outer-block authentication are disabled; ordinary PFS SHA3 hashes remain enabled.");
		}
		log("Building the PS5 package...");
		options.CancellationToken.ThrowIfCancellationRequested();
		ProsperoSiBuildInputs siInputs = null;
		byte[] nestedImageDigest;
		try
		{
			ProsperoPkgBuilder.Build(prosperoPkgBuildProperties, text, out nestedImageDigest, out siInputs, log);
		}
		catch
		{
			TryDelete(text);
			if (prosperoPkgBuildProperties.PrepositionedFihOutputPath != null)
			{
				TryDelete(finalPath);
			}
			string text2 = siInputs?.TemporaryInnerImagePath;
			if (text2 != null)
			{
				TryDelete(text2);
			}
			string text3 = siInputs?.TemporaryOuterImagePath;
			if (text3 != null)
			{
				TryDelete(text3);
			}
			throw;
		}
		if (!File.Exists(text))
		{
			if (prosperoPkgBuildProperties.PrepositionedFihOutputPath != null)
			{
				TryDelete(finalPath);
			}
			throw new InvalidOperationException("The PS5 PKG builder did not produce an output package.");
		}
		try
		{
			options.CancellationToken.ThrowIfCancellationRequested();
			ProsperoPkgType? value = ProsperoPkgReader.DetectType(text);
			if (!value.HasValue)
			{
				warnings.Add("The produced package is not a recognisable PS5 PKG.");
			}
			else
			{
				log($"Validated intermediate container: {value} PS5 CNT (metadata only).");
			}
		}
		catch (OperationCanceledException)
		{
			TryDelete(text);
			string text4 = siInputs?.TemporaryInnerImagePath;
			if (text4 != null)
			{
				TryDelete(text4);
			}
			string text5 = siInputs?.TemporaryOuterImagePath;
			if (text5 != null)
			{
				TryDelete(text5);
			}
			throw;
		}
		catch (Exception ex2)
		{
			warnings.Add("Output container validation failed: " + ex2.Message);
		}
		if (!flag)
		{
			string text6 = siInputs?.TemporaryInnerImagePath;
			if (text6 != null)
			{
				TryDelete(text6);
			}
			string text7 = siInputs?.TemporaryOuterImagePath;
			if (text7 != null)
			{
				TryDelete(text7);
			}
			log((options.Mode == ProsperoPackageMode.AdditionalContentNoData) ? "Done (PSAL CNT+SI package; no PFS/FIH layer)." : "Done (CNT metadata container).");
			return new ProsperoBuildResult
			{
				OutputPath = text,
				Warnings = warnings
			};
		}
		try
		{
			log(flag2 ? "Finalizing the CNT into a Retail (FIH) image..." : "Finalizing the CNT into a debug (FIH) image...");
			Func<Stream, byte[], byte[]> func = ((flag2 || siInputs == null) ? null : ((Func<Stream, byte[], byte[]>)((Stream mountImage, byte[] playGoChunkCrc) => ProsperoSiArchive.BuildDebugSiSegment(siInputs.Xml, siInputs.PlayGoChunkDat, mountImage, siInputs.InnerImageSize, warnings, siInputs.NapsMeta18, siInputs.IncludePfsImageXml, siInputs.ContentFiles, siInputs.InnerImage, siInputs.NapsIntegrityProvider, siInputs.NapsPfsImageKey, siInputs.NapsPfsImageSeed, options.CancellationToken, (string message) =>
			{
				log("[finalize] " + message);
			}, playGoChunkCrc))));
			string text8 = siInputs?.PrepositionedOuterImagePath;
			IReadOnlyList<string> collection = checked(ProsperoFihBuilder.BuildFromCnt(text, finalPath, flag2 ? ProsperoFihVariant.Official : ProsperoFihVariant.Debug, log, null, null, null, siArchiveStreamWithChunkCrcFactory: func, nestedImageDigest: nestedImageDigest, nestedImageSize: (long)(siInputs?.NapsLayoutSize ?? 0), nestedMetaBaseBlocks: siInputs?.NestedMetaBaseBlocks ?? 0, nwonlyContentVersionHi: siInputs?.ContentVersionHigh ?? 0, nwonlyNapsFileCount: (int)(siInputs?.FihNapsFileCount ?? 0), nwonlyAppFileCount: siInputs?.AppFileCount ?? 0, nwonlySparseAfidCount: siInputs?.SparseAfidCount ?? 0, nwonlyEmptyFileCount: siInputs?.EmptyFileCount ?? 0, nwonlyNdblock: siInputs?.InnerNdblock ?? 0, outerSuperblockIndex: siInputs?.OuterSuperblockIndex ?? (-1), retailFinalizationProvider: options.RetailFinalizationProvider, cancellationToken: options.CancellationToken, externalPfsImagePath: text8 ?? siInputs?.TemporaryOuterImagePath, externalPfsImageOffset: (text8 != null) ? 65536 : 0, pfsImageAlreadyInOutput: text8 != null, precomputedPfsBlockCrc32C: siInputs?.PrecomputedOuterBlockCrc32C));
			warnings.AddRange(collection);
			ProsperoPkgType? prosperoPkgType = ProsperoPkgReader.DetectType(finalPath);
			ProsperoPkgType prosperoPkgType2 = (flag2 ? ProsperoPkgType.FullRetail : ProsperoPkgType.FullDebug);
			if (prosperoPkgType != prosperoPkgType2)
			{
				warnings.Add($"Produced FIH image was detected as {prosperoPkgType}, expected {prosperoPkgType2}.");
			}
			else
			{
				log($"Validated output container: {prosperoPkgType2} PS5 FIH image.");
			}
		}
		catch (OperationCanceledException)
		{
			TryDelete(finalPath);
			throw;
		}
		catch
		{
			TryDelete(finalPath);
			throw;
		}
		finally
		{
			TryDelete(text);
			string text9 = siInputs?.TemporaryInnerImagePath;
			if (text9 != null)
			{
				TryDelete(text9);
			}
			string text10 = siInputs?.TemporaryOuterImagePath;
			if (text10 != null)
			{
				TryDelete(text10);
			}
		}
		log(flag2 ? "Done (Retail FIH)." : "Done (debug FIH).");
		return new ProsperoBuildResult
		{
			OutputPath = finalPath,
			Warnings = warnings
		};
	}

	private static void PublishFile(string stagingPath, string finalPath)
	{
		lock (PublicationLock)
		{
			BuildFileIO.Move(stagingPath, finalPath, overwrite: true);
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

	private static string ResolveTemporaryDirectory(string? requestedDirectory, string sourceFolder)
	{
		string text = Path.TrimEndingDirectorySeparator(Path.GetFullPath(string.IsNullOrWhiteSpace(requestedDirectory) ? Path.GetTempPath() : requestedDirectory.Trim()));
		if (ProsperoPath.IsSameOrDescendant(text, sourceFolder))
		{
			throw new ArgumentException("Temporary directory cannot be the source folder or one of its subdirectories.", "requestedDirectory");
		}
		BuildFileIO.CreateDirectory(text);
		return text;
	}

	private static string FormatByteSize(long value)
	{
		string[] array = new string[5] { "B", "KiB", "MiB", "GiB", "TiB" };
		double num = Math.Max(0L, value);
		int num2 = 0;
		while (num >= 1024.0 && num2 < array.Length - 1)
		{
			num /= 1024.0;
			num2++;
		}
		if (num2 == 0)
		{
			return $"{num:F0} {array[num2]}";
		}
		return $"{num:F2} {array[num2]}";
	}

	public static IReadOnlyList<string> CompareContainers(string referencePkg, string candidatePkg)
	{
		List<string> list = new List<string>();
		ProsperoPkg prosperoPkg = ProsperoPkgReader.Read(referencePkg);
		ProsperoPkg prosperoPkg2 = ProsperoPkgReader.Read(candidatePkg);
		if (prosperoPkg.Type != prosperoPkg2.Type)
		{
			list.Add($"Type: {prosperoPkg.Type} != {prosperoPkg2.Type}");
		}
		ProsperoPkgHeader header = prosperoPkg.Header;
		if (header != null)
		{
			ProsperoPkgHeader header2 = prosperoPkg2.Header;
			if (header2 != null)
			{
				if (header.EntryCount != header2.EntryCount)
				{
					list.Add($"EntryCount: {header.EntryCount} != {header2.EntryCount}");
				}
				if (header.EntryTableOffset != header2.EntryTableOffset)
				{
					list.Add($"EntryTableOffset: {header.EntryTableOffset:X} != {header2.EntryTableOffset:X}");
				}
				if (header.ContentId != header2.ContentId)
				{
					list.Add("ContentId: " + header.ContentId + " != " + header2.ContentId);
				}
				if (header.ContentType != header2.ContentType)
				{
					list.Add($"ContentType: {header.ContentType} != {header2.ContentType}");
				}
			}
		}
		int num = Math.Min(prosperoPkg.Entries.Count, prosperoPkg2.Entries.Count);
		for (int i = 0; i < num; i++)
		{
			ProsperoPkgEntry prosperoPkgEntry = prosperoPkg.Entries[i];
			ProsperoPkgEntry prosperoPkgEntry2 = prosperoPkg2.Entries[i];
			if (prosperoPkgEntry.RawId != prosperoPkgEntry2.RawId || prosperoPkgEntry.DataSize != prosperoPkgEntry2.DataSize || prosperoPkgEntry.Flags1 != prosperoPkgEntry2.Flags1)
			{
				list.Add($"Entry[{i}] {prosperoPkgEntry.Id}/{prosperoPkgEntry2.Id}: id={prosperoPkgEntry.RawId:X}/{prosperoPkgEntry2.RawId:X} size={prosperoPkgEntry.DataSize}/{prosperoPkgEntry2.DataSize} flags={prosperoPkgEntry.Flags1:X}/{prosperoPkgEntry2.Flags1:X}");
			}
		}
		if (prosperoPkg.Entries.Count != prosperoPkg2.Entries.Count)
		{
			list.Add($"Entry count differs: {prosperoPkg.Entries.Count} vs {prosperoPkg2.Entries.Count}");
		}
		return list;
	}

	private static void EnsureParamJson(ProsperoBuildOptions options, string sourceFolder, Action<string> log, List<string> warnings)
	{
		string text = ProsperoPkgBuilder.ResolveSourceFile(sourceFolder, "sce_sys/param.json", options.SourceMode, options.ProjectFilePath);
		if (text != null)
		{
			string fullPath = Path.GetFullPath(Path.Combine(sourceFolder, "sce_sys", "param.json"));
			log(string.Equals(Path.GetFullPath(text), fullPath, StringComparison.OrdinalIgnoreCase) ? "Using existing sce_sys/param.json." : ("Using GP5-mapped sce_sys/param.json from " + text + "."));
			return;
		}
		if (options.SourceMode == ProsperoSourceMode.Gp5Project)
		{
			throw new InvalidOperationException("The selected GP5 project does not map sce_sys/param.json. Add it to the project before building.");
		}
		if (!options.GenerateParamJsonIfMissing)
		{
			throw new InvalidOperationException("sce_sys/param.json is missing and auto-generation is disabled.");
		}
		string text2 = Path.Combine(sourceFolder, "sce_sys");
		string path = Path.Combine(text2, "param.json");
		BuildFileIO.CreateDirectory(text2);
		log("sce_sys/param.json not found - generating a minimal one from the supplied metadata.");
		BuildFileIO.WriteAllText(path, BuildMinimalParamJson(options), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		warnings.Add("A minimal param.json was generated; review it for store-grade packages.");
	}

	private static string BuildMinimalParamJson(ProsperoBuildOptions options)
	{
		string text = (IsValidTitleId(options.TitleId) ? options.TitleId : options.ContentId.Substring(7, 9));
		string text2 = (string.IsNullOrWhiteSpace(options.Title) ? text : options.Title);
		ProsperoContentVersion prosperoContentVersion = ProsperoContentVersion.ParseOrDefault(options.Version);
		JsonObject jsonObject = new JsonObject
		{
			["conceptId"] = "10000000",
			["contentId"] = options.ContentId,
			["masterVersion"] = "01.00",
			["requiredSystemSoftwareVersion"] = "00.00.00.00",
			["titleId"] = text,
			["localizedParameters"] = new JsonObject
			{
				["defaultLanguage"] = "en-US",
				["en-US"] = new JsonObject { ["titleName"] = text2 }
			}
		};
		if (options.Mode != ProsperoPackageMode.AdditionalContentNoData)
		{
			jsonObject["contentVersion"] = prosperoContentVersion.Canonical;
		}
		if (!IsDlcMode(options.Mode))
		{
			jsonObject["applicationCategoryType"] = CategoryTypeForMode(options.Mode);
		}
		return jsonObject.ToJsonString(new JsonSerializerOptions
		{
			WriteIndented = true
		});
	}

	private static string ComposePkgFileName(string contentId, string version)
	{
		string packageNameComponent = ProsperoContentVersion.ParseOrDefault(version).PackageNameComponent;
		return $"{contentId}-A{packageNameComponent}-V{packageNameComponent}.pkg";
	}
}
