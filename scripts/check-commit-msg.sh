#!/usr/bin/env sh
# Conventional commit check of the first line (app stack standard); merge/revert/fixup commits from git are allowed.
first=$(head -n1 "$1")
case "$first" in Merge\ *|Revert\ *|fixup!\ *|squash!\ *) exit 0 ;; esac
if ! printf '%s' "$first" | grep -Eq '^(feat|fix|refactor|perf|test|docs|build|ci|chore|revert)(\([a-z0-9._/-]+\))?!?: [^A-Z].+'; then
  echo "Commit message must be a conventional commit, e.g. 'fix(import): keep the period of duplicate rows'" >&2
  echo "Got: $first" >&2
  exit 1
fi
