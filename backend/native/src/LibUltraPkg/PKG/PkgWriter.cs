// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
// Parts derive from LibOrbisPkg by maxton, https://github.com/maxton/LibOrbisPkg.
#nullable disable
using System.IO;
using System.Text;

namespace LibUltraPkg.PKG;

public class PkgWriter : Util.WriterBase
{
    public PkgWriter(Stream s) : base(true, s) { }

    public void WriteBody(Pkg pkg, string contentId, string passcode)
    {
        bool publisherProfile = pkg.EntryKeys.Keys.Length != 0 && pkg.EntryKeys.Keys[0].key.Length == 384;
        foreach (var entry in pkg.Entries)
        {
            s.Position = entry.meta.DataOffset;
            if (entry.meta.Encrypted)
            {
                entry.WriteEncrypted(s, contentId, passcode, publisherProfile);
            }
            else
            {
                entry.Write(s);
            }
        }
    }

    public void WriteHeader(in Header hdr)
    {
        s.Position = 0x00;
        Write(Encoding.ASCII.GetBytes(hdr.CNTMagic));
        s.Position = 0x04;
        Write((uint)hdr.flags);
        s.Position = 0x08;
        Write(hdr.ps5_profile_marker);
        s.Position = 0x0C;
        Write(hdr.header_profile_code);
        s.Position = 0x10;
        Write(hdr.entry_count);
        s.Position = 0x14;
        Write(hdr.sc_entry_count);
        s.Position = 0x16;
        Write(hdr.entry_count_2);
        s.Position = 0x18;
        Write(hdr.entry_table_offset);
        s.Position = 0x1C;
        Write(hdr.main_ent_data_size);
        s.Position = 0x20;
        Write(hdr.body_offset);
        s.Position = 0x28;
        Write(hdr.body_size);
        s.Position = 0x30;
        Write(hdr.mandatory_size);
        s.Position = 0x40;
        Write(Encoding.ASCII.GetBytes(hdr.content_id));
        s.Position = 0x70;
        Write((uint)hdr.drm_type);
        s.Position = 0x74;
        Write((uint)hdr.content_type);
        s.Position = 0x78;
        Write((uint)hdr.content_flags);
        s.Position = 0x7C;
        Write(hdr.promote_size);
        s.Position = 0x80;
        Write(hdr.version_date);
        s.Position = 0x84;
        Write(hdr.version_hash);
        s.Position = 0x88;
        Write(hdr.delta_patch_metadata_0);
        s.Position = 0x8C;
        Write(hdr.delta_patch_metadata_1);
        s.Position = 0x90;
        Write(hdr.delta_patch_metadata_2);
        s.Position = 0x94;
        Write(hdr.delta_patch_metadata_3);
        s.Position = 0x98;
        Write((uint)hdr.iro_tag);
        s.Position = 0x9C;
        Write(hdr.ekc_version);
        s.Position = 0x100;
        Write(hdr.sc_entries1_hash);
        s.Position = 0x120;
        Write(hdr.sc_entries2_hash);
        s.Position = 0x140;
        Write(hdr.digest_table_hash);
        s.Position = 0x160;
        Write(hdr.body_digest);
        s.Position = 0x200;
        Write(Encoding.ASCII.GetBytes(hdr.content_id));

        s.Position = 0x400;
        Write(hdr.pfs_descriptor_presence);
        s.Position = 0x404;
        Write(hdr.pfs_image_count);
        s.Position = 0x408;
        Write(hdr.pfs_flags);
        s.Position = 0x410;
        Write(hdr.pfs_image_offset);
        s.Position = 0x418;
        Write(hdr.pfs_image_size);
        s.Position = 0x420;
        Write(hdr.mount_image_offset);
        s.Position = 0x428;
        Write(hdr.mount_image_size);
        s.Position = 0x430;
        Write(hdr.package_size);
        s.Position = 0x438;
        Write(hdr.pfs_signed_size);
        s.Position = 0x43C;
        Write(hdr.pfs_cache_size);
        s.Position = 0x440;
        Write(hdr.pfs_image_digest);
        s.Position = 0x460;
        Write(hdr.pfs_signed_digest);
        s.Position = 0x480;
        Write(hdr.pfs_split_size_nth_0);
        s.Position = 0x488;
        Write(hdr.pfs_split_size_nth_1);
        s.Position = 0x4A0;
        Write(hdr.image_seed);
        s.Position = 0x4B0;
        Write(hdr.cnt_region_offset);
        s.Position = 0x4B8;
        Write(hdr.cnt_region_size);
        s.Position = 0x510;
        Write(hdr.desc_image_key_offset);
        Write(hdr.desc_image_key_size);
        Write(hdr.desc_mandatory_offset);
        Write(hdr.desc_mandatory_size);
        s.Position = 0x520;
        Write(hdr.desc_digest);
    }
}
