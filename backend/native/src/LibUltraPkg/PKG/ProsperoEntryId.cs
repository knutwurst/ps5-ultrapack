// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
#nullable disable
namespace LibUltraPkg.PKG;

public enum ProsperoEntryId : uint
{
	Unknown = 0u,
	Digests = 1u,
	EntryKeys = 16u,
	ImageKey = 32u,
	GeneralDigests = 128u,
	Metas = 256u,
	EntryNames = 512u,
	LicenseDat = 1024u,
	LicenseInfo = 1025u,
	NptitleDat = 1026u,
	ImagedigsDat = 1034u,
	ParamSfo = 4096u,
	PlaygoChunkDat = 4097u,
	PlaygoChunkSha = 4098u,
	PlaygoManifestXml = 4099u,
	Pic1Png = 4102u,
	SaveDataPng = 4109u,
	Icon0Png = 4608u,
	Pic0Png = 4640u,
	Snd0At9 = 4672u,
	Icon0Dds = 4736u,
	Pic0Dds = 4768u,
	Pic1Dds = 4800u,
	Trophy00Ucp = 5248u,
	Uds00Ucp = 5280u,
	ParamJson = 8192u,
	PlaygoHashTableDat = 8208u,
	PlaygoFicmDat = 8209u,
	UdsNpbindDat = 8224u,
	Trophy2NpbindDat = 8225u,
	Pic2Png = 8256u,
	Pic2Dds = 8288u,
	PlaygoScenarioJson = 12288u
}
