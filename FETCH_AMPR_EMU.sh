#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
# fetch quer3q's ampr-emu-ng (the runtime for LZ4 and zstd packs) into backend/native/ampr-ng
# GPL-3: the matching source archives in build/ ship next to each release
set -euo pipefail
cd "$(dirname "$0")"
# Git Bash on Windows has sha256sum, not shasum
sha256() { if command -v shasum >/dev/null; then shasum -a 256 "$@"; else sha256sum "$@"; fi; }

# the LZ4 packer (backend/ampr_pack, drakmor's ampr_emu tools) ships with the app, its licence beside it;
# the runtime for LZ4 packs is ampr-emu-ng below, which reads both pack kinds
mkdir -p backend/native/ampr
install -m 644 backend/ampr_pack/LICENSE backend/native/ampr/LICENSE.ampr_emu
rm -f backend/native/ampr/libSceAmpr.sprx

fetch() {   # file url sha256
    if [[ ! -f "${DL}/$1" ]] || ! echo "$3  ${DL}/$1" | sha256 -c --status; then
        curl -fsSL --retry 5 --retry-all-errors -o "${DL}/$1" "$2"
    fi
    echo "$3  ${DL}/$1" | sha256 -c --quiet
}

# ampr-emu-ng, GPL-3.0-or-later, the latest release that isn't a pre-release
NG_VER=0.5.2
NG_COMMIT=ae5e1d1ec6834a4bdc8daf8f9990292f093db0fb
NG_SPRX_SHA=149c46321d93d24cda4833c9892228bc1c3ae94cc623390a55360ce4d524d1d4
NG_SRC_SHA=3cf35fced1f46e2f68b0a35f2c4631489617b81fdd0e6d780a82f9aa7f23b2ea
DL="build/ampr-emu-ng-${NG_VER}"
mkdir -p "${DL}" backend/native/ampr-ng
fetch libSceAmpr.sprx "https://github.com/quer3q/ampr-emu-ng/releases/download/v${NG_VER}/libSceAmpr.sprx" "${NG_SPRX_SHA}"
fetch "ampr-emu-ng-${NG_VER}-source.tar.gz" "https://github.com/quer3q/ampr-emu-ng/archive/${NG_COMMIT}.tar.gz" "${NG_SRC_SHA}"
install -m 644 "${DL}/libSceAmpr.sprx" backend/native/ampr-ng/libSceAmpr.sprx
tar -xzOf "${DL}/ampr-emu-ng-${NG_VER}-source.tar.gz" "ampr-emu-ng-${NG_COMMIT}/LICENSE" > backend/native/ampr-ng/LICENSE.ampr-emu-ng
ls -l backend/native/ampr backend/native/ampr-ng
