#!/usr/bin/env bash
# Builds the frontend and publishes self-contained executables for linux-x64 and win-x64 into artifacts/publish/.
# Usage: scripts/build.sh [rid...]   (default: linux-x64 win-x64)
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

rids=("$@")
if [ ${#rids[@]} -eq 0 ]; then
  rids=(linux-x64 win-x64)
fi

pnpm install --frozen-lockfile
pnpm build

for rid in "${rids[@]}"; do
  echo "==> Publishing $rid"
  dotnet publish src/Burl.Host/Burl.Host.csproj -c Release -r "$rid" --self-contained \
    -o "artifacts/publish/$rid"
done
