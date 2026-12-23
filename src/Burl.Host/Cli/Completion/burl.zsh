#compdef burl

_burl_revisions() {
  local -a burl_heads burl_tags burl_remotes
  burl_heads=(${(f)"$(git --no-optional-locks for-each-ref --format='%(refname:short)' refs/heads 2>/dev/null)"})
  burl_tags=(${(f)"$(git --no-optional-locks for-each-ref --format='%(refname:short)' refs/tags 2>/dev/null)"})
  burl_remotes=(${(f)"$(git --no-optional-locks for-each-ref --format='%(refname:short)' refs/remotes 2>/dev/null)"})
  _alternative \
    'symbolic-refs:symbolic ref:(HEAD)' \
    'heads:branch:compadd -a burl_heads' \
    'tags:tag:compadd -a burl_tags' \
    'remote-branches:remote branch:compadd -a burl_remotes'
}

_burl_revision_expressions() {
  compset -P '\^' || compset -P '*..'
  _burl_revisions
}

_burl_revision_ranges() {
  compset -P '*..'
  _burl_revisions
}

_burl_commands() {
  local -a commands
  commands=(
    'diff:show the Changes view, or two revisions in the Compare view, of the repository in the current directory'
    'log:show the History view of the repository in the current directory'
    'show:show a commit in the History view of the repository in the current directory'
    'blame:show a file of the repository in the current directory with the commit of each line'
    'difftool:compare two files in a window of their own and wait until it is closed'
    'completion:print the shell completion script'
  )
  _describe -t commands 'burl command' commands
}

_burl_diff() {
  if (( ${words[(i)--]} < CURRENT )); then
    _files
    return
  fi

  _arguments -S \
    '(--staged --cached)'{--staged,--cached}'[focus on staged changes (index vs HEAD)]' \
    $burl_common_options \
    '1: :_burl_diff_first' \
    '*: :_files'
}

_burl_diff_first() {
  _alternative \
    'revisions:revision:_burl_revision_ranges' \
    'files:path:_files'
}

_burl_log() {
  if (( ${words[(i)--]} < CURRENT )); then
    _files
    return
  fi

  _arguments -S \
    '-L+[show the history of a range of lines of a file]:range of lines:_burl_line_range' \
    $burl_common_options \
    '*: :_burl_log_argument'
}

_burl_line_range() {
  if compset -P '[0-9,+-]#:'; then
    _files
  else
    _message -e ranges 'start,end:file'
  fi
}

_burl_blame() {
  if (( ${words[(i)--]} < CURRENT )); then
    (( ${words[(I)--]} == CURRENT - 1 )) && _files
    return
  fi

  _arguments -S \
    $burl_common_options \
    '1:file:_files'
}

_burl_difftool() {
  local separator=${words[(i)--]}
  if (( separator < CURRENT )); then
    (( CURRENT - separator <= 2 )) && _files
    return
  fi

  _arguments -S \
    $burl_common_options \
    '1:old file:_files' \
    '2:new file:_files' \
    '3:name: '
}

_burl_log_argument() {
  _alternative \
    'revisions:revision:_burl_revision_expressions' \
    'files:path:_files'
}

_burl() {
  local curcontext="$curcontext" state line ret=1
  local -a burl_common_options
  typeset -A opt_args

  burl_common_options=(
    '--browser[open in the default browser instead of a window]'
    '--port=[listen on a fixed port]:port number'
    '(- *)'{-h,--help}'[show help and usage information]'
  )

  _arguments -C -S \
    $burl_common_options \
    '(- *)--version[show version information]' \
    '1: :->first' \
    '*:: :->rest' && ret=0

  case $state in
    first)
      _alternative \
        'commands:command:_burl_commands' \
        'files:repository path:_files' && ret=0
      ;;
    rest)
      curcontext="${curcontext%:*:*}:burl-$words[1]:"
      case $words[1] in
        diff)
          _burl_diff && ret=0
          ;;
        log)
          _burl_log && ret=0
          ;;
        blame)
          _burl_blame && ret=0
          ;;
        difftool)
          _burl_difftool && ret=0
          ;;
        show)
          _arguments -S \
            $burl_common_options \
            '1: :_burl_revisions' && ret=0
          ;;
        completion)
          _arguments -S \
            $burl_common_options \
            '1:shell:(zsh bash powershell)' && ret=0
          ;;
      esac
      ;;
  esac

  return ret
}

if [[ $zsh_eval_context[-1] == loadautofunc ]]; then
  _burl "$@"
else
  compdef _burl burl
fi
