#!/usr/bin/env bash
# BetterLuaTools - runs on any always-on Linux server, because GitHub's own schedule is not reliable.
# Once an hour it looks whether LuaTools or BetterSteamTools released a version that ours does not have yet, and
# only then starts the "Upstream bot" workflow, which adapts, tests and publishes the update on GitHub's machines.
#
#   watch-upstream.sh install   ask for the GitHub key, save it for this user only and check every hour
#   watch-upstream.sh check     look now (what cron runs)
#   watch-upstream.sh test      start the bot even with nothing new; it then ends by itself, publishing nothing
#
# The key: a fine-grained token for brafLake/BetterLuaTools alone, with "Actions: Read and write" and nothing else.
set -uo pipefail
repo=brafLake/BetterLuaTools
branch=betterluatools
api=${BTL_API:-https://api.github.com}
dir=${BTL_DIR:-$HOME/.betterluatools-watch}
key=$dir/key

say() { echo "$(date -u +%FT%TZ) $*"; }

# get PATH: the answer goes to $body and the HTTP status to $code. Public data, so the key is not sent.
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

start_bot() {
  local status
  [ -s "$key" ] || { say "no key yet: run '$0 install'"; exit 1; }
  # The key is read from the file, so it never shows in the process list.
  status=$(curl -sS -m 30 -o /dev/null -w '%{http_code}' -X POST -H @"$key" -H 'Accept: application/vnd.github+json' \
    "$api/repos/$repo/actions/workflows/upstream-bot.yml/dispatches" -d "{\"ref\":\"$branch\"}") || status=000
  case $status in
    20?) say "bot started: $1" ;;
    401|403|404) say "GitHub refused the key ($status): it expired or lacks 'Actions: Read and write' on $repo"; exit 1 ;;
    *) say "the bot did not start ($status); trying again in an hour"; exit 1 ;;
  esac
}

check() {
  local new= app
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

install() {
  local token self
  read -rsp 'Cole a chave do GitHub (ela nao aparece na tela) e aperte Enter: ' token; echo
  [[ $token =~ ^github_pat_[A-Za-z0-9_]+$ ]] || { echo 'Isso nao parece uma chave "fine-grained" do GitHub (comeca com github_pat_).'; exit 1; }
  umask 077
  printf 'Authorization: Bearer %s' "$token" > "$key"
  self=$dir/watch-upstream.sh
  [ "$(readlink -f "$0")" = "$(readlink -f "$self")" ] || cp "$0" "$self"
  { crontab -l 2>/dev/null | grep -v watch-upstream.sh; echo "23 * * * * bash $self check >> $dir/log 2>&1"; } | crontab - ||
    { echo 'O cron nao esta instalado neste servidor.'; exit 1; }
  echo 'Pronto: olha de hora em hora. Olhando agora:'
  check
}

mkdir -p "$dir" && chmod 700 "$dir"
case ${1:-check} in
  install) install ;;
  check) check ;;
  test) start_bot test ;;
  *) echo "usage: $0 install | check | test"; exit 2 ;;
esac
