// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.Threading;
using LibUltraPkg.PFS;
using LibUltraPkg.PFS.Compression;
using LibUltraPkg.PKG;

namespace LibUltraPkg;

public sealed class ProsperoBuildOptions
{
	public CancellationToken CancellationToken { get; set; }

	public ProsperoPackageMode Mode { get; set; }

	public ProsperoOutputFormat OutputFormat { get; set; } = ProsperoOutputFormat.DebugImage;

	public IProsperoRetailFinalizationProvider? RetailFinalizationProvider { get; set; }

	public string SourceFolder { get; set; } = "";

	public ProsperoSourceMode SourceMode { get; set; }

	public string? ProjectFilePath { get; set; }

	public string OutputFolder { get; set; } = "";

	public string? TemporaryDirectory { get; set; }

	public string ContentId { get; set; } = "";

	public string? PrimaryId { get; set; }

	public string Passcode { get; set; } = new string('0', 32);

	public byte[]? EntitlementKey { get; set; }

	public string Title { get; set; } = "";

	public string TitleId { get; set; } = "";

	public string Version { get; set; } = "01.000.000";

	public DateTime TimeStamp { get; set; } = DateTime.UnixEpoch;

	public DateTime? CreationTime { get; set; }

	public bool GenerateParamJsonIfMissing { get; set; } = true;

	public bool CompressInnerImage { get; set; }

	public ProsperoInnerCompression InnerCompression { get; set; }

	public int KrakenCompressionLevel { get; set; } = 7;

	public int KrakenMaxDegreeOfParallelism { get; set; }

	public int KrakenCompressionBlockSize { get; set; } = 262144;

	public ProsperoPfsCompressionFormat PfsCompressionFormat { get; set; } = ProsperoPfsCompressionFormat.Version2;

	public ProsperoPfsShufflePattern PreCompressionShufflePattern { get; set; }

	public IReadOnlyList<ProsperoPfsRegionHint>? CompressionRegionHints { get; set; }

	public bool EnableShufflePatternAnalysis { get; set; }

	public int? ShufflePredictionCompressionLevel { get; set; }

	public bool SkipPfsInputDataAllowedCheck { get; set; }

	public bool EnableOuterBlockCoalescing { get; set; } = true;

	public bool EnableRelocationAlignmentAdjustment { get; set; } = true;

	public long MinimumLayoutSavingsBytes { get; set; } = 1048576L;

	public double MinimumLayoutSavingsPercent { get; set; } = 0.1;

	public ProsperoKrakenBackend KrakenBackend { get; set; }

	public string? PublishingToolsLibraryPath { get; set; }

	public int LegacyZlibCompressionLevel { get; set; } = 9;

	public int LegacyZlibMaxDegreeOfParallelism { get; set; }

	public bool UsePublisherPprNaps { get; set; } = true;

	public int PlayGoChunkCount { get; set; } = 100;

	public ulong PlayGoLanguageMask { get; set; } = ulong.MaxValue;

	public bool OverrideSourcePlayGoLanguages { get; set; }

	public bool PreserveSourcePlayGoLayout { get; set; } = true;

	public ulong? SdkVersionOverride { get; set; }

	public bool ForceStandardApplicationDrm { get; set; }

	public ProsperoApplicationDrmType? ApplicationDrmTypeOverride { get; set; }

	public ProsperoAdditionalContentDrmType? AdditionalContentDrmTypeOverride { get; set; }

	public ProsperoPublisherImageMode PublisherImageMode { get; set; }

	public byte[]? NapsOuterBlockCmacKey { get; set; }

	public byte[]? NapsMeta18 { get; set; }

	public IProsperoNapsIntegrityProvider? NapsIntegrityProvider { get; set; }

	public IReadOnlyDictionary<string, uint>? PublisherAfidAssignments { get; set; }

	public byte[]? NapsPfsImageKey { get; set; }

	public byte[]? NapsPfsImageSeed { get; set; }

	public byte[]? PublisherImageKey { get; set; }

	public byte[]? PublisherEntryKeys { get; set; }

	public byte[]? OuterPfsSeed { get; set; }

	public bool DeterministicBuild { get; set; }

	public IProsperoMetadataSigner? MetadataSigner { get; set; }

	public IProsperoLicenseProvider? LicenseProvider { get; set; }

	public bool RequirePublisherCompatibility { get; set; }

	internal bool DisableDirectFihOuterWriteForTesting { get; set; }
}
