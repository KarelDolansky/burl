#!/usr/bin/env bash
# Builds a small repository that covers what the UI must show: branches, a merge, a rename, tags, binary and image
# files, non-ASCII and spaced names, CRLF, Windows-1250, UTF-16, a symlink, an executable file, and staged, unstaged
# and untracked changes. Identities and dates are fixed, so the commit ids are the same on every run.
#
# Usage: scripts/make-fixture-repo.sh <directory> [--conflict]
#   --conflict  leave a merge with a conflict in progress instead of staged and unstaged changes
set -euo pipefail

usage() {
  echo "Usage: $0 <directory> [--conflict]" >&2
  exit 2
}

[ $# -ge 1 ] || usage
target="$1"
conflict=false
if [ $# -ge 2 ]; then
  [ "$2" = "--conflict" ] || usage
  conflict=true
fi

if [ -e "$target" ] && [ -n "$(ls -A "$target")" ]; then
  echo "$target exists and is not empty." >&2
  exit 1
fi

# The machine's config (signing, autocrlf, hooks, default branch) must not change the result.
export GIT_CONFIG_GLOBAL=/dev/null
export GIT_CONFIG_NOSYSTEM=1
export LC_ALL=C

alice() {
  export GIT_AUTHOR_NAME="Alice Example" GIT_AUTHOR_EMAIL="alice@example.com"
  export GIT_COMMITTER_NAME="Alice Example" GIT_COMMITTER_EMAIL="alice@example.com"
}

bob() {
  export GIT_AUTHOR_NAME="Bob Example" GIT_AUTHOR_EMAIL="bob@example.com"
  export GIT_COMMITTER_NAME="Bob Example" GIT_COMMITTER_EMAIL="bob@example.com"
}

# One hour per commit from 2026-01-05 09:00 +01:00.
tick=0
next_date() {
  tick=$((tick + 1))
  export GIT_AUTHOR_DATE="@$((1767600000 + tick * 3600)) +0100"
  export GIT_COMMITTER_DATE="$GIT_AUTHOR_DATE"
}

commit() {
  next_date
  git add -A
  git commit --quiet --no-verify -m "$1"
}

write() {
  mkdir -p "$(dirname "$1")"
  printf '%s' "$2" >"$1"
}

mkdir -p "$target"
cd "$target"
git init --quiet --initial-branch=main
git config core.autocrlf false
alice

write README.md $'# Retry queue\n\nA small library that retries failed jobs.\n\n## Usage\n\nCall `enqueue` with a job.\n'
write .gitignore $'*.log\n'
write src/app.ts $'import { delay } from \'./util\';\n\nexport async function run(job: () => Promise<void>) {\n  for (let attempt = 1; attempt <= 3; attempt++) {\n    try {\n      return await job();\n    } catch {\n      await delay(attempt * 100);\n    }\n  }\n}\n'
write src/util.ts $'export function delay(ms: number) {\n  return new Promise((resolve) => setTimeout(resolve, ms));\n}\n\nexport function clamp(value: number, min: number, max: number) {\n  return Math.min(Math.max(value, min), max);\n}\n'
write docs/guide.md $'# Guide\n\nStart with `run`.\n'
write docs/obsolete.md $'This page is replaced by the guide.\n'
commit "Add retry queue"

bob
write "docs/příliš žluťoučký kůň.md" $'Non-ASCII file name.\n'
write "src/日本語.txt" $'Japanese file name.\n'
write "notes/with space's.txt" $'A name with a space and an apostrophe.\n'
commit "Add files with non-ASCII and spaced names"

alice
mkdir -p encodings images bin
printf 'Line one\r\nLine two\r\n' >encodings/crlf.txt
printf '\x50\xf8\xed\x6c\x69\x9a\x20\x9e\x6c\x75\x9d\x6f\x75\xe8\x6b\xfd\x20\x6b\xf9\xf2\x20\xfa\x70\xec\x6c\x20\xef\xe1\x62\x65\x6c\x73\x6b\xe9\x20\xf3\x64\x79\x2e\x0d\x0a' >encodings/windows-1250.txt
printf '\xff\xfe\x48\x00\x65\x00\x6c\x00\x6c\x00\x6f\x00\x20\x00\x66\x00\x72\x00\x6f\x00\x6d\x00\x20\x00\x55\x00\x54\x00\x46\x00\x2d\x00\x31\x00\x36\x00\x2e\x00\x0d\x00\x0a\x00\x0c\x01\x65\x00\x61\x01\x74\x00\x69\x00\x6e\x00\x61\x00\x2e\x00\x0d\x00\x0a\x00' >encodings/utf-16.txt
printf 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==' | base64 -d >images/pixel.png
printf '\x00\x01\x02\x03binary\x00\xff\xfe' >bin/data.bin
commit "Add encoding samples, an image and a binary file"
git tag v0.1.0

git switch --quiet -c feature/retry-backoff
write src/app.ts $'import { delay } from \'./helpers\';\n\nexport async function run(job: () => Promise<void>, attempts = 3) {\n  for (let attempt = 1; attempt <= attempts; attempt++) {\n    try {\n      return await job();\n    } catch {\n      await delay(2 ** attempt * 100);\n    }\n  }\n}\n'
commit "Back off exponentially"
git mv src/util.ts src/helpers.ts
write src/helpers.ts $'export function delay(ms: number) {\n  return new Promise((resolve) => setTimeout(resolve, ms));\n}\n\nexport function clamp(value: number, min: number, max: number) {\n  return Math.min(Math.max(value, min), max);\n}\n\nexport const maxDelay = 10_000;\n'
commit "Rename util to helpers"

git switch --quiet main
bob
write README.md $'# Retry queue\n\nA small library that retries failed jobs with back-off.\n\n## Usage\n\nCall `enqueue` with a job.\n'
commit "Describe back-off in the readme"
git rm --quiet docs/obsolete.md
commit "Remove the obsolete page"

alice
next_date
git merge --quiet --no-ff --no-verify -m "Merge branch 'feature/retry-backoff'" feature/retry-backoff
next_date
git tag -a v1.0.0 -m "Release 1.0.0"

write scripts/check.sh $'#!/bin/sh\necho ok\n'
chmod +x scripts/check.sh
git add scripts/check.sh
git update-index --chmod=+x scripts/check.sh
link=$(printf 'docs/guide.md' | git hash-object -w --stdin)
git update-index --add --cacheinfo "120000,$link,guide-link"
next_date
git commit --quiet --no-verify -m "Add a check script and a link to the guide"
git checkout --quiet -- guide-link

git switch --quiet -c topic/unmerged HEAD~1
bob
write docs/guide.md $'# Guide\n\nStart with `run`. Pass `attempts` to change the number of tries.\n'
commit "Document attempts"
git switch --quiet main

if [ "$conflict" = true ]; then
  git switch --quiet -c conflict/readme v0.1.0
  write README.md $'# Retry queue\n\nA library for retrying jobs.\n\n## Usage\n\nCall `enqueue` with a job.\n'
  commit "Reword the readme"
  git switch --quiet main
  next_date
  if git merge --quiet --no-verify conflict/readme >/dev/null 2>&1; then
    echo "Expected a merge conflict." >&2
    exit 1
  fi
else
  write src/app.ts "$(cat src/app.ts)"$'\n\nexport const version = 1;\n'
  write src/new.ts $'export const created = true;\n'
  git add src/app.ts src/new.ts
  write src/app.ts "$(cat src/app.ts)"$'\nexport const draft = true;\n'
  write README.md "$(cat README.md)"$'\nWork in progress.\n'
fi

write scratch/todo.txt $'Untracked note.\n'
write scratch/more/idea.txt $'Another untracked note.\n'
write debug.log $'Ignored.\n'

echo "Fixture repository created in $(pwd)"
