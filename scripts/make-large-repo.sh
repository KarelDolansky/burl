#!/usr/bin/env bash
# Builds the synthetic large repository for benchmarks (plan 4.10): by default 100k files in 10k directories and
# 300k commits with merges, 200 branches, tags, a commit-graph and a checked-out working tree.
# Usage: scripts/make-large-repo.sh <directory> [--files N] [--directories N] [--commits N] [--branches N]
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
exec dotnet run -c Release --project "$root/tests/Burl.Benchmarks" -- make-large-repo "$@"
