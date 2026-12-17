#!/usr/bin/env bash
# Packs a published build (scripts/build.sh) with Velopack into artifacts/releases/<channel>/:
# the Windows installer Burl-win-Setup.exe or the Linux Burl.AppImage, plus the update packages.
# Usage: scripts/pack.sh <win-x64|linux-x64> <version> [release-notes.md]
set -euo pipefail

if [ $# -lt 2 ] || [ $# -gt 3 ]; then
  echo "Usage: $0 <win-x64|linux-x64> <version> [release-notes.md]" >&2
  exit 2
fi

rid="$1"
version="$2"
args=(--packId Burl --packVersion "$version" --packTitle Burl --packAuthors "Burl contributors"
  --packDir "artifacts/publish/$rid" --runtime "$rid")
if [ $# -eq 3 ]; then
  args+=(--releaseNotes "$(cd "$(dirname "$3")" && pwd)/$(basename "$3")")
fi

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

case "$rid" in
  win-x64)
    channel=win
    pack=("[win]" pack --mainExe burlw.exe --icon src/Burl.Host/Assets/burl.ico --shortcuts StartMenuRoot --noPortable)
    ;;
  linux-x64)
    channel=linux
    pack=(pack --mainExe burl --icon src/Burl.Host/Assets/burl-256.png --categories Development)
    ;;
  *)
    echo "Unsupported runtime: $rid" >&2
    exit 2
    ;;
esac

dotnet tool restore
dotnet vpk "${pack[@]}" "${args[@]}" --channel "$channel" --outputDir "artifacts/releases/$channel"
