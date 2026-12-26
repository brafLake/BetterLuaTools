#!/usr/bin/env bash
# BetterLuaTools - runs on any always-on Linux server, because GitHub's own schedule is not reliable.
# Once an hour it looks whether LuaTools or BetterSteamTools released a version that ours does not have yet, and
# only then starts the "Upstream bot" workflow, which adapts, tests and publishes the update on GitHub's machines.
#
#   watch-upstream.sh install   sign in to GitHub with a code in the browser and check every hour
#   watch-upstream.sh check     look now (what cron runs)
#   watch-upstream.sh rehearse  pretend a new version came out: the whole work is done and tested, nothing is published
#   watch-upstream.sh test      start the bot even with nothing new; it then ends by itself, publishing nothing
#
# The login is kept apart from any other on the server, in ~/.betterluatools-watch, readable by this user only.
set -uo pipefail
repo=brafLake/BetterLuaTools
branch=betterluatools
api=${BTL_API:-https://api.github.com}
dir=${BTL_DIR:-$HOME/.betterluatools-watch}
gh=${BTL_GH:-$dir/gh}
export GH_CONFIG_DIR=$dir/login

say() { echo "$(date -u +%FT%TZ) $*"; }

# get PATH: the answer goes to $body and the HTTP status to $code. Public data, so the login is not sent.
get() {
  local out
  out=$(curl -sS -m 30 -H 'Accept: application/vnd.github+json' -w '\n%{http_code}' "$api/repos/$1") || { code=000; body=; return; }
  code=${out##*$'\n'}; body=${out%$'\n'*}
}
field() { sed -n "s/.*\"$1\": *\"\([^\"]*\)\".*/\1/p" <<<"$body" | head -n1; }
need() { [ "$code" = 200 ] || { say "GitHub answered $code for $1; trying again in an hour"; exit 1; }; }

# release REPO: its latest version in $tag and that version's commit in $sha.
release() {
  get "$1/releases/latest"; need "$1"; tag=$(field tag_name)
  [[ $tag =~ ^v?[0-9]+(\.[0-9]+)+$ ]] || { say "unexpected version in $1"; exit 1; }
  get "$1/commits/$tag"; need "$1 $tag"; sha=$(field sha)
  [[ $sha =~ ^[0-9a-f]{40}$ ]] || { say "unexpected commit in $1"; exit 1; }
}

# GitHub drops a login nobody uses for a year, and a new version may take months: use it at every look, which also
# tells in the log when it stopped working instead of only on the day it is needed.
keep_login() {
  local token status
  token=$("$gh" auth token 2>/dev/null) || { say "not signed in: run '$0 install'"; return; }
  status=$(printf 'Authorization: Bearer %s' "$token" | curl -sS -m 30 -o /dev/null -w '%{http_code}' -H @- "$api/user") || return
  [ "$status" != 401 ] || say "the GitHub login is no longer valid: run '$0 install'"
}

# start_bot WHY [INPUTS]
start_bot() {
  local token status body="{\"ref\":\"$branch\"}"
  [ -z "${2:-}" ] || body="{\"ref\":\"$branch\",\"inputs\":{$2}}"
  token=$("$gh" auth token 2>/dev/null) || { say "not signed in: run '$0 install'"; exit 1; }
  # Through a pipe, so the login never shows in the process list.
  status=$(printf 'Authorization: Bearer %s' "$token" | curl -sS -m 30 -o /dev/null -w '%{http_code}' -X POST -H @- -H 'Accept: application/vnd.github+json' \
    "$api/repos/$repo/actions/workflows/upstream-bot.yml/dispatches" -d "$body") || status=000
  case $status in
    20?) say "bot started: $1" ;;
    401|403|404) say "GitHub refused the login ($status): run '$0 install' again"; exit 1 ;;
    *) say "the bot did not start ($status); trying again in an hour"; exit 1 ;;
  esac
}

check() {
  local new= app
  keep_login
  release madoiscool/LuaTools; app="LuaTools $tag"
  # Ours has it when that commit is part of our branch. GitHub answers 404 for a commit we never had.
  get "$repo/compare/$sha...$branch"
  case $code in
    200) case $(field status) in ahead|identical) ;; *) new=$app ;; esac ;;
    404) new=$app ;;
    *) need compare ;;
  esac
  release madoiscool/BetterSteamTools
  get "$repo/contents/bst/build-bst-release.ps1?ref=$branch"; need build-bst-release.ps1
  sed -n 's/.*"content": *"\([^"]*\)".*/\1/p' <<<"$body" | sed 's/\\n//g' | base64 -d 2>/dev/null | grep -q "Commit = '$sha'" ||
    new="${new:+$new + }BetterSteamTools $tag"
  [ -n "$new" ] || { say "nothing new"; return; }

  # The bot needs about an hour, and a version it could not finish must not spend AI credit all day long.
  local today="$new $(date -u +%F)"
  [ "$(cat "$dir/last" 2>/dev/null)" != "$today" ] || { say "already started today: $new"; return; }
  start_bot "$new"
  echo "$today" > "$dir/last"
}

# GitHub's own program, from its release page, for this user only: no root needed.
get_gh() {
  local cpu version name tmp
  case $(uname -m) in x86_64|amd64) cpu=amd64 ;; aarch64|arm64) cpu=arm64 ;; *) echo "Processador sem suporte: $(uname -m)"; exit 1 ;; esac
  get cli/cli/releases/latest; need cli/cli; version=$(field tag_name); version=${version#v}
  name=gh_${version}_linux_$cpu
  tmp=$(mktemp -d)
  for file in "$name.tar.gz" "gh_${version}_checksums.txt"; do
    curl -fsSL -m 300 -o "$tmp/$file" "https://github.com/cli/cli/releases/download/v$version/$file" || { echo 'Nao consegui baixar o programa do GitHub.'; exit 1; }
  done
  (cd "$tmp" && grep " $name.tar.gz\$" "gh_${version}_checksums.txt" | sha256sum -c --quiet -) || { echo 'O programa do GitHub veio diferente do original.'; exit 1; }
  tar -xzf "$tmp/$name.tar.gz" -C "$tmp" && mv "$tmp/$name/bin/gh" "$gh"
  rm -rf "$tmp"
}

# The commit before the current BetterSteamTools release stands in for the new version.
rehearse() {
  local parent
  release madoiscool/BetterSteamTools
  parent=$(sed -n '/"parents"/,$p' <<<"$body" | sed -n 's/.*"sha": *"\([0-9a-f]\{40\}\)".*/\1/p' | head -n1)
  [ -n "$parent" ] || { say 'no earlier commit to rehearse with'; exit 1; }
  start_bot "rehearsal with BetterSteamTools ${parent:0:7}, nothing will be published" "\"publish\":\"false\",\"dll_commit\":\"$parent\""
}

install() {
  local self=$dir/watch-upstream.sh
  umask 077
  command -v crontab >/dev/null || { echo 'O cron nao esta instalado neste servidor.'; exit 1; }
  [ -x "$gh" ] || get_gh
  if ! "$gh" auth status --hostname github.com >/dev/null 2>&1; then
    echo 'Abra o endereco abaixo em qualquer navegador, digite o codigo e autorize:'
    # Kept in a file only this user can read: cron cannot open a desktop keyring.
    "$gh" auth login --hostname github.com --git-protocol https --web --insecure-storage </dev/null || { echo 'O login nao terminou. Rode de novo.'; exit 1; }
  fi
  [ "$(readlink -f "$0")" = "$(readlink -f "$self")" ] || cp "$0" "$self"
  { crontab -l 2>/dev/null | grep -v watch-upstream.sh; echo "23 * * * * bash $self check >> $dir/log 2>&1"; } | crontab - || exit 1
  start_bot 'test, it ends by itself when there is nothing new'
  check
  echo 'PRONTO: este servidor olha de hora em hora.'
}

mkdir -p "$dir" && chmod 700 "$dir"
case ${1:-check} in
  install) install ;;
  check) check ;;
  rehearse) rehearse ;;
  test) start_bot test ;;
  *) echo "usage: $0 install | check | rehearse | test"; exit 2 ;;
esac
