#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
# Additional terms under section 7 of the GPL apply, see the NOTICE file.
# fetch pinned, hash-checked 7zz (mac arm64 or x86_64) and 7za.exe (win x64) into backend/native
set -euo pipefail
cd "$(dirname "$0")"
# Git Bash on Windows has sha256sum, not shasum
sha256() { if command -v shasum >/dev/null; then shasum -a 256 "$@"; else sha256sum "$@"; fi; }

VER=2606
MAC_SHA=b6f17920b4240940461dac8ef4009891881ac44d2a5ead625ede2ec8472185dd
EXTRA_SHA=396c180f12d2247c24b0b1fcd482c6fc2a2700f61211ffede1061dd971f5e104
# 26.06 and later are on the project's GitHub releases, older builds on 7-zip.org
REL="https://github.com/ip7z/7zip/releases/download/${VER:0:2}.${VER:2}"
MAC_ARCH="${MACOS_ARCH:-arm64}"
# the x86_64 slice of 26.04 needs macOS 26, the one of 25.01 runs from macOS 12
if [[ "${MAC_ARCH}" == "x86_64" ]]; then
    MAC_VER=2501
    MAC_SHA=26aa75bc262bb10bf0805617b95569c3035c2c590a99f7db55c7e9607b2685e0
    MAC_URL="https://www.7-zip.org/a"
else
    MAC_VER="${VER}"
    MAC_URL="${REL}"
fi
DL="build/7zip-${VER}"
mkdir -p "${DL}"

fetch() {   # file sha256 base-url
    if [[ ! -f "${DL}/$1" ]] || ! echo "$2  ${DL}/$1" | sha256 -c --status; then
        curl -fsSL --retry 5 --retry-all-errors -o "${DL}/$1" "$3/$1"
    fi
    echo "$2  ${DL}/$1" | sha256 -c --quiet
}
fetch "7z${MAC_VER}-mac.tar.xz" "${MAC_SHA}" "${MAC_URL}"
fetch "7z${VER}-extra.7z" "${EXTRA_SHA}" "${REL}"

rm -rf "${DL}/mac" "${DL}/extra"
mkdir -p "${DL}/mac" "${DL}/extra"
tar -xJf "${DL}/7z${MAC_VER}-mac.tar.xz" -C "${DL}/mac" 7zz License.txt
# 7zz is Mac only, elsewhere an installed 7z unpacks the Windows tool
if [[ "$(uname)" == "Darwin" ]]; then
    "${DL}/mac/7zz" x -y -bso0 -bsp0 "-o${DL}/extra" "${DL}/7z${VER}-extra.7z" x64/7za.exe License.txt
else
    7z x -y -bso0 -bsp0 "-o${DL}/extra" "${DL}/7z${VER}-extra.7z" x64/7za.exe License.txt
fi

# one slice, the app's architecture
if command -v lipo >/dev/null && [[ "$(lipo -archs "${DL}/mac/7zz")" == *" "* ]]; then
    lipo "${DL}/mac/7zz" -thin "${MAC_ARCH}" -output "${DL}/mac/7zz-${MAC_ARCH}"
    install -m 755 "${DL}/mac/7zz-${MAC_ARCH}" backend/native/7zz
else
    install -m 755 "${DL}/mac/7zz" backend/native/7zz
fi
install -m 644 "${DL}/mac/License.txt" backend/native/LICENSE.7-Zip.macos
install -m 755 "${DL}/extra/x64/7za.exe" backend/native/7za.exe
install -m 644 "${DL}/extra/License.txt" backend/native/LICENSE.7-Zip.windows
ls -l backend/native/7zz backend/native/7za.exe
