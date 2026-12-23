#!/usr/bin/env bash
set -euo pipefail

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT

repository=$work/repository
mkdir -p "$repository"

export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
export GIT_AUTHOR_NAME='Alice Example' GIT_AUTHOR_EMAIL='alice@example.com'
export GIT_COMMITTER_NAME='Alice Example' GIT_COMMITTER_EMAIL='alice@example.com'
git -C "$repository" init --quiet --initial-branch=main
echo 'hello' > "$repository/README.md"
mkdir "$repository/src"
echo 'app' > "$repository/src/app.txt"
git -C "$repository" add .
git -C "$repository" commit --quiet -m 'Initial commit'
git -C "$repository" branch feature/login
git -C "$repository" tag v1.0.0
git -C "$repository" update-ref refs/remotes/origin/main HEAD

# shellcheck source=../../src/Burl.Host/Cli/Completion/burl.bash
source "$root/src/Burl.Host/Cli/Completion/burl.bash"

compopt() { :; }

cd "$repository"
failures=0

candidates() {
  local line=$1
  COMP_LINE=$line
  COMP_POINT=${#line}
  local split=${line//=/ = }
  read -r -a COMP_WORDS <<< "${split//:/ : }"
  [[ $line == *' ' ]] && COMP_WORDS+=('')
  COMP_CWORD=$(( ${#COMP_WORDS[@]} - 1 ))
  _burl burl "${COMP_WORDS[COMP_CWORD]}" "${COMP_WORDS[COMP_CWORD-1]}"
  printf '%s\n' "${COMPREPLY[@]}" | sort -u
}

expect() {
  local line=$1 kind=$2 actual candidate
  shift 2
  actual=$(candidates "$line")
  for candidate in "$@"; do
    if [[ $kind == contains ]] && ! grep -qxF -- "$candidate" <<< "$actual"; then
      echo "FAIL: '$line' does not offer '$candidate'. Offered: $(tr '\n' ' ' <<< "$actual")"
      failures=$(( failures + 1 ))
    elif [[ $kind == excludes ]] && grep -qxF -- "$candidate" <<< "$actual"; then
      echo "FAIL: '$line' offers '$candidate'."
      failures=$(( failures + 1 ))
    fi
  done
}

expect 'burl ' contains diff log show blame difftool completion README.md src
expect 'burl -' contains --browser --port --version --help
expect 'burl diff ' contains HEAD main feature/login v1.0.0 origin/main README.md
expect 'burl diff f' contains feature/login
expect 'burl diff f' excludes main
expect 'burl diff -' contains --staged --cached --browser --port
expect 'burl diff -' excludes --version
expect 'burl diff main ' contains README.md
expect 'burl diff main ' excludes feature/login
expect 'burl diff main -- ' contains README.md src
expect 'burl diff main -- ' excludes feature/login --staged
expect 'burl diff --staged -- s' contains src
expect 'burl diff main..f' contains main..feature/login
expect 'burl diff main...v' contains main...v1.0.0
expect 'burl diff ^f' excludes ^feature/login
expect 'burl log ' contains HEAD main feature/login v1.0.0 origin/main README.md src
expect 'burl log -' contains --browser --port
expect 'burl log -' excludes --staged --version
expect 'burl log main ' contains feature/login README.md
expect 'burl log main..f' contains main..feature/login
expect 'burl log main..f' excludes feature/login
expect 'burl log main...v' contains main...v1.0.0
expect 'burl log ^f' contains ^feature/login
expect 'burl log main -- ' contains README.md src
expect 'burl log main -- ' excludes feature/login
expect 'burl log -' contains -L
expect 'burl log -L ' excludes README.md main
expect 'burl log -L 3,5:' contains README.md src/
expect 'burl log -L 3,5:s' contains src/
expect 'burl log -L 3,5:src/' contains src/app.txt
expect 'burl log -L3,+2:s' contains src/
expect 'burl log -L 3,5:README.md ' contains main README.md
expect 'burl blame ' contains README.md src
expect 'burl blame ' excludes main
expect 'burl blame README.md ' excludes README.md src
expect 'burl blame -' contains --browser
expect 'burl blame -- ' contains README.md src
expect 'burl blame -- README.md ' excludes README.md src
expect 'burl difftool ' contains README.md src
expect 'burl difftool ' excludes main
expect 'burl difftool README.md ' contains README.md src
expect 'burl difftool README.md README.md ' excludes README.md src
expect 'burl show ' contains HEAD main feature/login v1.0.0 origin/main
expect 'burl show ' excludes README.md
expect 'burl show main ' excludes feature/login
expect 'burl completion ' contains zsh bash powershell
expect 'burl --port ' excludes diff README.md
expect 'burl --port=' excludes diff README.md
expect 'burl --port=5180 ' contains diff README.md
expect 'burl --port 5180 diff ' contains main

if (( failures )); then
  echo "$failures bash completion check(s) failed."
  exit 1
fi
echo 'bash completion: all checks passed.'
