#!/usr/bin/env bash
# Runs one part of the test classes of a project built in Release, so that several runners can share them.
# Every class is in exactly one part.
# Usage: scripts/test-part.sh tests/Burl.Core.Tests 1/4
set -euo pipefail

project="$1"
part="${2%/*}"
parts="${2#*/}"
name="$(basename "$project")"

listed="$("$project/bin/Release/net10.0/$name" -noColor -list classes | tr -d '\r')"
mapfile -t classes < <(grep "^$name\." <<<"$listed" | LC_ALL=C sort | awk -v part="$part" -v parts="$parts" 'NR % parts == part % parts')
if [ ${#classes[@]} -eq 0 ]; then
  echo "error: no test classes in part $2 of $name" >&2
  exit 1
fi

dotnet test --project "$project" --no-build -c Release --filter-class "${classes[@]}"
