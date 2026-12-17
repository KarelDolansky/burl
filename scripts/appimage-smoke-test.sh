#!/usr/bin/env bash
# Runs the AppImage's window smoke test on a clean Debian 13 with only the documented runtime dependencies.
# Usage: scripts/appimage-smoke-test.sh <path/to/Burl.AppImage>
set -euo pipefail

if [ $# -ne 1 ] || [ ! -f "$1" ]; then
  echo "Usage: $0 <path/to/Burl.AppImage>" >&2
  exit 2
fi

appimage="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"

docker run --rm \
  -v "$appimage:/opt/burl/Burl.AppImage:ro,z" \
  debian:13 \
  bash -euo pipefail -c '
    apt-get update -qq
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends \
      git libwebkit2gtk-4.1-0 libnotify4 xvfb xauth ca-certificates >/dev/null
    cd /tmp
    xvfb-run -a /opt/burl/Burl.AppImage --appimage-extract-and-run --smoke-test
  '
