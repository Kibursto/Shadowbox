#!/usr/bin/env bash
# Puts the player-facing documents next to an exported Windows build, and optionally zips it.
#
#   godot --headless --path viewer --export-release "Windows Desktop"     # writes dist/Shadowbox-Windows-x64/
#   tools/package-windows.sh dist/Shadowbox-Windows-x64 [dist/Shadowbox-Windows-x64-<version>.zip]
#
# The program's tooltips point to 「說明文件/…」 in the program folder, so every document named there must be copied;
# all of docs/*.md go along (text only, about 200 KB) so that README's links keep working in the shipped 使用說明.md,
# where every "docs/" is rewritten to "說明文件/".
# Recordings, the observer mod and other extras are still added by hand (see docs/desktop-test.md).
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
out="${1:?usage: package-windows.sh <export folder> [zip]}"
[ -d "$out" ] || { echo "no such folder: $out" >&2; exit 1; }
# Named by the program's tooltips: must exist.
needed=(recorded-only.md lighting.md weather-and-machine-switch.md bot-recorder.md world-observation.md area-selection.md)
for doc in "${needed[@]}"; do
  [ -f "$repo/docs/$doc" ] || { echo "missing docs/$doc" >&2; exit 1; }
done
mkdir -p "$out/說明文件"
cp "$repo"/docs/*.md "$out/說明文件/"
[ -d "$repo/docs/images" ] && cp -r "$repo/docs/images" "$out/說明文件/"
sed 's#docs/#說明文件/#g' "$repo/README.md" > "$out/使用說明.md"
echo "copied 使用說明.md and $(ls "$out/說明文件" | wc -l) documents into $out"
if [ $# -ge 2 ]; then
  zip_path="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"
  (cd "$(dirname "$out")" && python3 -c 'import shutil,sys; shutil.make_archive(sys.argv[1][:-4], "zip", ".", sys.argv[2])' "$zip_path" "$(basename "$out")")
  echo "zipped $zip_path"
fi
