// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System.Collections.Generic;

namespace LibUltraPkg.PKG;

public static class EntryNames
{
	public static Dictionary<string, EntryId> NameToId;

	public static Dictionary<EntryId, string> IdToName;

	static EntryNames()
	{
		NameToId = new Dictionary<string, EntryId>();
		IdToName = new Dictionary<EntryId, string>
		{
			{
				EntryId.DIGESTS,
				".digests"
			},
			{
				EntryId.ENTRY_KEYS,
				".entry_keys"
			},
			{
				EntryId.IMAGE_KEY,
				".image_key"
			},
			{
				EntryId.GENERAL_DIGESTS,
				".general_digests"
			},
			{
				EntryId.METAS,
				".metas"
			},
			{
				EntryId.ENTRY_NAMES,
				".entry_names"
			},
			{
				EntryId.LICENSE_DAT,
				"license.dat"
			},
			{
				EntryId.LICENSE_INFO,
				"license.info"
			},
			{
				EntryId.NPTITLE_DAT,
				"nptitle.dat"
			},
			{
				EntryId.NPBIND_DAT,
				"npbind.dat"
			},
			{
				EntryId.SELFINFO_DAT,
				"selfinfo.dat"
			},
			{
				EntryId.IMAGEINFO_DAT,
				"imageinfo.dat"
			},
			{
				EntryId.TARGET_DELTAINFO_DAT,
				"target-deltainfo.dat"
			},
			{
				EntryId.ORIGIN_DELTAINFO_DAT,
				"origin-deltainfo.dat"
			},
			{
				EntryId.PSRESERVED_DAT,
				"psreserved.dat"
			},
			{
				EntryId.PARAM_SFO,
				"param.sfo"
			},
			{
				EntryId.PLAYGO_CHUNK_DAT,
				"playgo-chunk.dat"
			},
			{
				EntryId.PLAYGO_CHUNK_SHA,
				"playgo-chunk.sha"
			},
			{
				EntryId.PLAYGO_MANIFEST_XML,
				"playgo-manifest.xml"
			},
			{
				EntryId.PRONUNCIATION_SIG,
				"pronunciation.sig"
			},
			{
				EntryId.PRONUNCIATION_XML,
				"pronunciation.xml"
			},
			{
				EntryId.PIC1_PNG,
				"pic1.png"
			},
			{
				EntryId.PUBTOOLINFO_DAT,
				"pubtoolinfo.dat"
			},
			{
				EntryId.APP__PLAYGO_CHUNK_DAT,
				"app/playgo-chunk.dat"
			},
			{
				EntryId.APP__PLAYGO_CHUNK_SHA,
				"app/playgo-chunk.sha"
			},
			{
				EntryId.APP__PLAYGO_MANIFEST_XML,
				"app/playgo-manifest.xml"
			},
			{
				EntryId.SHAREPARAM_JSON,
				"shareparam.json"
			},
			{
				EntryId.SHAREOVERLAYIMAGE_PNG,
				"shareoverlayimage.png"
			},
			{
				EntryId.SAVE_DATA_PNG,
				"save_data.png"
			},
			{
				EntryId.SHAREPRIVACYGUARDIMAGE_PNG,
				"shareprivacyguardimage.png"
			},
			{
				EntryId.ICON0_PNG,
				"icon0.png"
			},
			{
				EntryId.PIC0_PNG,
				"pic0.png"
			},
			{
				EntryId.SND0_AT9,
				"snd0.at9"
			},
			{
				EntryId.CHANGEINFO__CHANGEINFO_XML,
				"changeinfo/changeinfo.xml"
			},
			{
				EntryId.ICON0_DDS,
				"icon0.dds"
			},
			{
				EntryId.PIC0_DDS,
				"pic0.dds"
			},
			{
				EntryId.PIC1_DDS,
				"pic1.dds"
			},
			{
				EntryId.PIC2_PNG,
				"pic2.png"
			},
			{
				EntryId.PIC2_DDS,
				"pic2.dds"
			},
			{
				EntryId.PLAYGO_HASH_TABLE_DAT,
				"playgo-hash-table.dat"
			},
			{
				EntryId.PLAYGO_FICM_DAT,
				"playgo-ficm.dat"
			},
			{
				EntryId.PLAYGO_SCENARIO_JSON,
				"playgo-scenario.json"
			}
		};
		IdToName.Add(EntryId.TROPHY2__TROPHY00_UCP, "trophy2/trophy00.ucp");
		IdToName.Add(EntryId.UDS__UDS00_UCP, "uds/uds00.ucp");
		IdToName.Add(EntryId.UDS__NPBIND_DAT, "uds/npbind.dat");
		IdToName.Add(EntryId.TROPHY2__NPBIND_DAT, "trophy2/npbind.dat");
		for (int i = 0; i < 64; i++)
		{
			IdToName.Add((EntryId)(12304 + i), $"playgo-scenario{i:d2}.png");
			IdToName.Add((EntryId)(12368 + i), $"playgo-scenario{i:d2}.dds");
		}
		for (int j = 0; j < 31; j++)
		{
			IdToName.Add((EntryId)(4609 + j), $"icon0_{j:d2}.png");
			IdToName.Add((EntryId)(4737 + j), $"icon0_{j:d2}.dds");
			IdToName.Add((EntryId)(4673 + j), $"pic1_{j:d2}.png");
			IdToName.Add((EntryId)(4801 + j), $"pic1_{j:d2}.dds");
			IdToName.Add((EntryId)(4705 + j), $"changeinfo/changeinfo_{j:d2}.xml");
			if (j < 10)
			{
				IdToName.Add((EntryId)(5632 + j), $"keymap_rp/0{j + 1:d2}.png");
			}
			for (int k = 0; k < 10; k++)
			{
				IdToName.Add((EntryId)(5648 + 16 * j + k), $"keymap_rp/{j:d2}/0{k + 1:d2}.png");
			}
		}
		for (int l = 0; l < 100; l++)
		{
			IdToName.Add((EntryId)(5120 + l), $"trophy/trophy{l:d2}.trp");
		}
		foreach (KeyValuePair<EntryId, string> item in IdToName)
		{
			NameToId.Add(item.Value, item.Key);
		}
	}
}
