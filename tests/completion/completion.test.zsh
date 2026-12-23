#!/usr/bin/env zsh
emulate -L zsh
setopt err_exit no_unset pipe_fail

zmodload zsh/zpty

root=${0:A:h:h:h}
work=$(mktemp -d)
trap 'zpty -d completion 2>/dev/null; rm -rf -- $work' EXIT

repository=$work/repository
completions=$work/functions
mkdir -p $repository $completions
cp $root/src/Burl.Host/Cli/Completion/burl.zsh $completions/_burl

export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
export GIT_AUTHOR_NAME='Alice Example' GIT_AUTHOR_EMAIL='alice@example.com'
export GIT_COMMITTER_NAME='Alice Example' GIT_COMMITTER_EMAIL='alice@example.com'
git -C $repository init --quiet --initial-branch=main
print 'hello' > $repository/README.md
mkdir $repository/src
print 'app' > $repository/src/app.txt
git -C $repository add .
git -C $repository commit --quiet -m 'Initial commit'
git -C $repository branch feature/login
git -C $repository tag v1.0.0
git -C $repository update-ref refs/remotes/origin/main HEAD

cat > $work/harness.zsh <<HARNESS
fpath=($completions \$fpath)
autoload -Uz compinit
compinit -u -D
compadd() {
  local -a hits
  builtin compadd -O hits "\$@"
  (( \${#hits} )) && print -rl -- "<hit>"\${^hits}
  builtin compadd "\$@"
}
_test_complete_done() {
  print -r -- '<end>'
  compstate[list]=''
  compstate[insert]=''
}
_test_complete() {
  comppostfuncs=(_test_complete_done)
  _main_complete
}
zle -C test-complete complete-word _test_complete
bindkey '^I' test-complete
cd $repository
print -r -- '<ready>'
HARNESS

zpty -b completion zsh -f -i
zpty -w completion "PS1='' PROMPT2=''; source $work/harness.zsh"
zpty -r -m completion output '*<ready>*'

failures=0

candidates() {
  local output
  zpty -w -n completion "$1"$'\t'
  zpty -r -m completion output '*<end>*'
  zpty -w -n completion $'\C-u'
  print -r -- ${output//$'\r'/} | sed -n 's/^.*<hit>//p' | sort -u
}

expect() {
  local line=$1 kind=$2
  shift 2
  local actual
  actual=$(candidates $line)
  local candidate
  for candidate in $@; do
    if [[ $kind == contains ]] && ! print -r -- $actual | grep -qxF -- $candidate; then
      print -r -- "FAIL: '$line' does not offer '$candidate'. Offered: ${(f)actual}"
      (( failures++ )) || true
    elif [[ $kind == excludes ]] && print -r -- $actual | grep -qxF -- $candidate; then
      print -r -- "FAIL: '$line' offers '$candidate'."
      (( failures++ )) || true
    fi
  done
}

expect 'burl ' contains diff log show blame difftool completion README.md src
expect 'burl -' contains --browser --port --version --help
expect 'burl diff ' contains HEAD main feature/login v1.0.0 origin/main README.md
expect 'burl diff -' contains --staged --cached --browser --port
expect 'burl diff -' excludes --version
expect 'burl diff main ' contains README.md
expect 'burl diff main ' excludes feature/login
expect 'burl diff main -- ' contains README.md src
expect 'burl diff main -- ' excludes feature/login --staged
expect 'burl diff --staged -- s' contains src
expect 'burl diff main..f' contains feature/login
expect 'burl diff main...v' contains v1.0.0
expect 'burl diff ^f' excludes feature/login
expect 'burl log ' contains HEAD main feature/login v1.0.0 origin/main README.md src
expect 'burl log -' contains --browser --port
expect 'burl log -' excludes --staged --version
expect 'burl log main ' contains feature/login README.md
expect 'burl log main..f' contains feature/login
expect 'burl log main...v' contains v1.0.0
expect 'burl log ^f' contains feature/login
expect 'burl log main -- ' contains README.md src
expect 'burl log main -- ' excludes feature/login
expect 'burl log -' contains -L
expect 'burl log -L ' excludes README.md main
expect 'burl log -L 3,5:' contains README.md src
expect 'burl log -L3,+2:s' contains src
expect 'burl log -L 3,5:README.md ' contains main README.md
expect 'burl blame ' contains README.md src
expect 'burl blame ' excludes main
expect 'burl blame README.md ' excludes README.md src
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
expect 'burl --port 5180 ' contains diff README.md

if (( failures )); then
  print -r -- "$failures zsh completion check(s) failed."
  exit 1
fi
print -r -- 'zsh completion: all checks passed.'
