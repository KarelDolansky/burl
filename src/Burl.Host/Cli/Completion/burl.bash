# bash completion for burl

_burl_revisions() {
  printf '%s\n' HEAD
  git --no-optional-locks for-each-ref --format='%(refname:short)' refs/heads refs/tags refs/remotes 2>/dev/null
}

_burl_add_words() {
  local word
  while IFS= read -r word; do
    COMPREPLY+=("$word")
  done < <(compgen -W "$1" -- "$2")
}

_burl_add_revisions() {
  local revision
  while IFS= read -r revision; do
    [[ $revision == "$1"* ]] && COMPREPLY+=("$revision")
  done < <(_burl_revisions)
}

_burl_add_revision_expressions() {
  local prefix='' revision
  case $1 in
    ^*) [[ -n ${2-} ]] && prefix='^' ;;
    *..*) prefix=${1%..*}.. ;;
  esac
  while IFS= read -r revision; do
    [[ $prefix$revision == "$1"* ]] && COMPREPLY+=("$prefix$revision")
  done < <(_burl_revisions)
}

_burl_add_files() {
  local file
  compopt -o filenames
  while IFS= read -r file; do
    COMPREPLY+=("$file")
  done < <(compgen -f -- "$1")
}

# The value of -L as typed up to the cursor; bash splits it at ':' (COMP_WORDBREAKS), so it is read from the line.
_burl_add_line_range() {
  local typed=$1 range file
  [[ $typed == *:* ]] || return
  range=${typed%%:*}
  [[ $range =~ ^[0-9,+-]*$ ]] || return
  while IFS= read -r file; do
    [[ -d $file ]] && file+=/
    COMPREPLY+=("$range:$file")
  done < <(compgen -f -- "${typed#*:}")
  if [[ $COMP_WORDBREAKS == *:* ]]; then
    local broken=${typed%"${typed##*:}"} i
    for i in "${!COMPREPLY[@]}"; do
      COMPREPLY[i]=${COMPREPLY[i]#"$broken"}
    done
  fi
  compopt -o nospace
}

_burl() {
  local cur=${COMP_WORDS[COMP_CWORD]}
  local prev=${COMP_WORDS[COMP_CWORD-1]}
  local common_options='--browser --port --help -h'
  local command='' word i positional=0 separator=0

  COMPREPLY=()

  if [[ $prev == --port || ( $prev == = && ${COMP_WORDS[COMP_CWORD-2]} == --port ) ]]; then
    return
  fi
  if [[ $cur == = && $prev == --port ]]; then
    return
  fi

  local typed=${COMP_LINE:0:COMP_POINT}
  local before=${typed% *}
  typed=${typed##* }
  before=${before##* }
  if [[ $before == -L ]]; then
    _burl_add_line_range "$typed"
    return
  fi
  if [[ $typed == -L* && $typed == *:* ]]; then
    _burl_add_line_range "${typed#-L}"
    return
  fi

  for (( i = 1; i < COMP_CWORD; i++ )); do
    word=${COMP_WORDS[i]}
    if (( separator )); then
      (( positional++ ))
      continue
    fi
    case $word in
      --port)
        (( i++ ))
        [[ ${COMP_WORDS[i]} == = ]] && (( i++ ))
        ;;
      -L)
        (( i++ ))
        ;;
      --)
        separator=1
        ;;
      -*)
        ;;
      *)
        if [[ -z $command ]]; then
          command=$word
        else
          (( positional++ ))
        fi
        ;;
    esac
  done

  case $command in
    '')
      if [[ $cur == -* ]]; then
        _burl_add_words "$common_options --version" "$cur"
      else
        _burl_add_words 'diff log show blame difftool completion' "$cur"
        _burl_add_files "$cur"
      fi
      ;;
    diff)
      if (( separator )); then
        _burl_add_files "$cur"
      elif [[ $cur == -* ]]; then
        _burl_add_words "--staged --cached $common_options" "$cur"
      elif (( positional == 0 )); then
        _burl_add_revision_expressions "$cur"
        _burl_add_files "$cur"
      else
        _burl_add_files "$cur"
      fi
      ;;
    log)
      if (( separator )); then
        _burl_add_files "$cur"
      elif [[ $cur == -* ]]; then
        _burl_add_words "-L $common_options" "$cur"
      else
        _burl_add_revision_expressions "$cur" exclusions
        _burl_add_files "$cur"
      fi
      ;;
    blame)
      if (( ! separator )) && [[ $cur == -* ]]; then
        _burl_add_words "$common_options" "$cur"
      elif (( positional == 0 )); then
        _burl_add_files "$cur"
      fi
      ;;
    difftool)
      if (( ! separator )) && [[ $cur == -* ]]; then
        _burl_add_words "$common_options" "$cur"
      elif (( positional < 2 )); then
        _burl_add_files "$cur"
      fi
      ;;
    show)
      if [[ $cur == -* ]]; then
        _burl_add_words "$common_options" "$cur"
      elif (( positional == 0 && ! separator )); then
        _burl_add_revisions "$cur"
      fi
      ;;
    completion)
      if [[ $cur == -* ]]; then
        _burl_add_words "$common_options" "$cur"
      elif (( positional == 0 )); then
        _burl_add_words 'zsh bash powershell' "$cur"
      fi
      ;;
  esac
}

complete -F _burl burl
