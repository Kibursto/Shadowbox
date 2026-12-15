#!/usr/bin/env bash
# Puts the player-facing documents next to an exported Windows build, and optionally zips it.
#
#   godot --headless --path viewer --export-release "Windows Desktop"     # writes dist/Shadowbox-Windows-x64/
#   tools/package-windows.sh dist/Shadowbox-Windows-x64 [dist/Shadowbox-Windows-x64-<version>.zip]
#
# The program's tooltips point to 「說明文件/…」 in the program folder, so every document named there must be copied.
# Recordings, the observer mod and other extras are still added by hand (see docs/desktop-test.md).
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
out="${1:?usage: package-windows.sh <export folder> [zip]}"
[ -d "$out" ] || { echo "no such folder: $out" >&2; exit 1; }
docs=(recorded-only.md lighting.md weather-and-machine-switch.md bot-recorder.md world-observation.md area-selection.md)
mkdir -p "$out/說明文件"
cp "$repo/README.md" "$out/使用說明.md"
for doc in "${docs[@]}"; do
  [ -f "$repo/docs/$doc" ] || { echo "missing docs/$doc" >&2; exit 1; }
  cp "$repo/docs/$doc" "$out/說明文件/$doc"
done
echo "copied 使用說明.md and ${#docs[@]} documents into $out"
if [ $# -ge 2 ]; then
  zip_path="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"
  (cd "$(dirname "$out")" && python3 -c 'import shutil,sys; shutil.make_archive(sys.argv[1][:-4], "zip", ".", sys.argv[2])' "$zip_path" "$(basename "$out")")
  echo "zipped $zip_path"
fi
