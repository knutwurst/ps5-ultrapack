// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.Threading;
using LibUltraPkg.PFS;
using LibUltraPkg.PFS.Compression;

namespace LibUltraPkg.PKG;

public sealed class ProsperoPkgBuildProperties
{
	public CancellationToken CancellationToken { get; init; }

	public required string SourceFolder { get; init; }

	public ProsperoSourceMode SourceMode { get; init; }

	public string? ProjectFilePath { get; init; }

	public string? TemporaryDirectory { get; init; }

	public bool DeferPublisherPfsEmbedding { get; init; }

	public string? PrepositionedFihOutputPath { get; init; }

	public required string ContentId { get; init; }

	public string? PrimaryId { get; init; }

	public string Passcode { get; init; } = new string('0', 32);

	public byte[]? EntitlementKey { get; init; }

	public ProsperoVolumeType VolumeType { get; init; }

	public DateTime TimeStamp { get; init; } = DateTime.UnixEpoch;

	public DateTime? CreationTime { get; init; }

	public bool CompressInnerImage { get; init; }

	public ProsperoInnerCompression InnerCompression { get; init; }

	public int KrakenCompressionLevel { get; init; } = 7;

	public int KrakenMaxDegreeOfParallelism { get; init; }

	public int KrakenCompressionBlockSize { get; init; } = 262144;

	public ProsperoPfsCompressionFormat PfsCompressionFormat { get; init; } = ProsperoPfsCompressionFormat.Version2;

	public ProsperoPfsShufflePattern PreCompressionShufflePattern { get; init; }

	public IReadOnlyList<ProsperoPfsRegionHint>? CompressionRegionHints { get; init; }

	public bool EnableShufflePatternAnalysis { get; init; }

	public int? ShufflePredictionCompressionLevel { get; init; }

	public bool SkipPfsInputDataAllowedCheck { get; init; }

	public bool EnableOuterBlockCoalescing { get; init; } = true;

	public bool EnableRelocationAlignmentAdjustment { get; init; } = true;

	public long MinimumLayoutSavingsBytes { get; init; } = 1048576L;

	public double MinimumLayoutSavingsPercent { get; init; } = 0.1;

	public ProsperoKrakenBackend KrakenBackend { get; init; }

	public string? PublishingToolsLibraryPath { get; init; }

	public int LegacyZlibCompressionLevel { get; init; } = 9;

	public int LegacyZlibMaxDegreeOfParallelism { get; init; }

	public bool UsePublisherPprNaps { get; init; } = true;

	public int PlayGoChunkCount { get; init; } = 100;

	public ulong PlayGoLanguageMask { get; init; } = ulong.MaxValue;

	public bool OverrideSourcePlayGoLanguages { get; init; }

	public bool PreserveSourcePlayGoLayout { get; init; } = true;

	public ulong? SdkVersionOverride { get; init; }

	public bool ForceStandardApplicationDrm { get; init; }

	public ProsperoApplicationDrmType? ApplicationDrmTypeOverride { get; init; }

	public ProsperoAdditionalContentDrmType? AdditionalContentDrmTypeOverride { get; init; }

	public ProsperoPublisherImageMode PublisherImageMode { get; init; }

	public byte[]? NapsOuterBlockCmacKey { get; init; }

	public byte[]? NapsMeta18 { get; init; }

	public IProsperoNapsIntegrityProvider? NapsIntegrityProvider { get; init; }

	public IReadOnlyDictionary<string, uint>? PublisherAfidAssignments { get; init; }

	public byte[]? NapsPfsImageKey { get; init; }

	public byte[]? NapsPfsImageSeed { get; init; }

	public byte[]? PublisherImageKey { get; init; }

	public byte[]? PublisherEntryKeys { get; init; }

	public byte[]? OuterPfsSeed { get; init; }

	public bool DeterministicBuild { get; init; }

	public IProsperoMetadataSigner? MetadataSigner { get; init; }

	public IProsperoLicenseProvider? LicenseProvider { get; init; }
}
