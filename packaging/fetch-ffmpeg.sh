#!/bin/bash
# Downloads the FFmpeg that ships inside Showflow. Usage: fetch-ffmpeg.sh linux|windows FOLDER
# These month-end builds are kept by their publisher for two years; the checksum pins the exact file.
set -euo pipefail
tag=autobuild-2026-11-30-12-45
version=n8.1.3-1018-g945159fc5b
case "$1" in
  linux) file=ffmpeg-$version-linux64-gpl-8.1.tar.xz; sum=3bd3f0fbc19de29dc1ab395ca8539cd4f202d6a95be6a7ff7a8e2ddb966f92da; exe=ffmpeg ;;
  windows) file=ffmpeg-$version-win64-gpl-8.1.zip; sum=69f58130894c67902d03a475cc3faec8ed621118f803b32a954d430035762264; exe=ffmpeg.exe ;;
  *) echo "linux or windows?" >&2; exit 64 ;;
esac
out="$2"; mkdir -p "$out"; tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
curl --fail --location --silent --show-error --retry 4 -o "$tmp/$file" "https://github.com/BtbN/FFmpeg-Builds/releases/download/$tag/$file"
echo "$sum  $tmp/$file" | sha256sum --check --quiet
case "$file" in *.zip) # Git for Windows has no unzip, but Windows itself has a tar that reads zip files
    if command -v unzip > /dev/null; then unzip -q "$tmp/$file" -d "$tmp"; else (cd "$tmp" && "$SYSTEMROOT/System32/tar.exe" -xf "$file"); fi ;; *) tar -xf "$tmp/$file" -C "$tmp" ;; esac
cp "$tmp"/ffmpeg-*/bin/$exe "$out/"
cp "$tmp"/ffmpeg-*/LICENSE.txt "$out/FFMPEG-LICENSE.txt"
