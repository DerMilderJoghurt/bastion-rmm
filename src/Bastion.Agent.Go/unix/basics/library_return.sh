__bastion_mark=$BASTION_MARK; __bastion_names=" $BASTION_NAMES "; __bastion_all=$BASTION_ALL; unset BASTION_MARK BASTION_NAMES BASTION_ALL
__bastion_code() { printf %s "$1" | head -c "$__bastion_most" | base64 | tr -d '\n'; }
__bastion_return() {
  [ -n "$__bastion_mark" ] || return 0
  set +eux
  local IFS=$' \t\n' __bastion_n __bastion_d __bastion_e __bastion_c=0 __bastion_m=$__bastion_mark __bastion_most
  local -a __bastion_v
  __bastion_mark=
  printf '\n%s\n' "$__bastion_m"
  for __bastion_n in $(compgen -v); do
    __bastion_most=64000
    case "$__bastion_names" in *" $__bastion_n "*) ;; *)
      __bastion_most=4000
      [ "$__bastion_all" = 1 ] || continue
      case "$__bastion_old" in *" $__bastion_n "*) continue ;; esac
      case "$__bastion_n" in __bastion*|BASH*|COPROC|DIRSTACK|FUNCNAME|IFS|LINENO|MAPFILE|OLDPWD|OPTARG|OPTIND|PIPESTATUS|PWD|RANDOM|REPLY|SECONDS|_) continue ;; esac ;;
    esac
    [ "$((__bastion_c+=1))" -le 300 ] || break
    __bastion_d=$(declare -p "$__bastion_n" 2>/dev/null)
    __bastion_d=${__bastion_d#declare }
    case "${__bastion_d%% *}" in *[aA]*)
      eval "__bastion_v=(\"\${$__bastion_n[@]}\")"
      printf 'list %s' "$(__bastion_code "$__bastion_n")"
      for __bastion_e in "${__bastion_v[@]:0:200}"; do printf ' %s' "$(__bastion_code "$__bastion_e")"; done
      printf '\n'; continue ;;
    esac
    printf 'text %s %s\n' "$(__bastion_code "$__bastion_n")" "$(__bastion_code "${!__bastion_n}")"
  done
  printf '%s\n' "$__bastion_m"
}
__bastion_old=" $(compgen -v | tr '\n' ' ') "
trap __bastion_return EXIT
