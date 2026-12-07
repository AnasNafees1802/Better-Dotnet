#!/usr/bin/env bash
# Better-Dotnet installer (macOS, Linux, WSL, Git Bash).
#   curl -fsSL https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.sh | bash
# Options (after `bash -s --` when piped):
#   --agents claude,codex   only these agents      --all        every known agent, detected or not
#   --uninstall             remove from every agent --dry-run    show what would happen
# Env: BETTER_DOTNET_REF (branch/tag, default main), BETTER_DOTNET_HOME (override $HOME, for testing)
set -euo pipefail

REPO="AnasNafees1802/Better-Dotnet"
REF="${BETTER_DOTNET_REF:-main}"
SKILL="dotnet-production"
MARKER=".better-dotnet"
H="${BETTER_DOTNET_HOME:-$HOME}"
CFG="${XDG_CONFIG_HOME:-$H/.config}"

ONLY=""; ALL=0; UNINSTALL=0; DRY=0
while [ $# -gt 0 ]; do
  case "$1" in
    --agents) ONLY="${2:-}"; shift ;;
    --agents=*) ONLY="${1#*=}" ;;
    --all) ALL=1 ;;
    --uninstall) UNINSTALL=1 ;;
    --dry-run) DRY=1 ;;
    -h|--help) sed -n '2,8p' "$0" 2>/dev/null || true; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done

if [ -t 1 ]; then B=$'\033[1m'; G=$'\033[32m'; Y=$'\033[33m'; D=$'\033[2m'; N=$'\033[0m'; else B=; G=; Y=; D=; N=; fi
say() { printf '%s\n' "$*"; }

# id | label | detect dirs (;) | detect commands (;) | skills dir
# When BETTER_DOTNET_HOME is set (tests), only directories count, so the real machine's PATH is ignored.
AGENTS="
claude|Claude Code|${CLAUDE_CONFIG_DIR:-$H/.claude}|claude|${CLAUDE_CONFIG_DIR:-$H/.claude}/skills
codex|OpenAI Codex|${CODEX_HOME:-$H/.codex}|codex|${CODEX_HOME:-$H/.codex}/skills
gemini|Gemini CLI|$H/.gemini|gemini|$H/.gemini/skills
antigravity|Google Antigravity|$H/.gemini/antigravity|antigravity|$H/.gemini/antigravity/skills
cursor|Cursor|$H/.cursor|cursor;cursor-agent|$H/.cursor/skills
copilot|GitHub Copilot CLI|$H/.copilot|copilot|$H/.copilot/skills
opencode|OpenCode|$CFG/opencode|opencode|$CFG/opencode/skills
windsurf|Windsurf|$H/.codeium/windsurf|windsurf|$H/.codeium/windsurf/skills
agents|Shared ~/.agents (open Agent Skills path)|||$H/.agents/skills
"

detected() { # $1 dirs, $2 cmds, $3 id
  [ "$3" = agents ] && return 0
  local IFS=';' x
  for x in $1; do [ -n "$x" ] && [ -d "$x" ] && return 0; done
  [ -n "${BETTER_DOTNET_HOME:-}" ] && return 1
  for x in $2; do [ -n "$x" ] && command -v "$x" >/dev/null 2>&1 && return 0; done
  return 1
}
wanted() { # $1 id
  [ -z "$ONLY" ] && return 0
  case ",$ONLY," in *",$1,"*) return 0 ;; esac
  return 1
}
run() { if [ "$DRY" = 1 ]; then say "  ${D}would run: $*${N}"; else "$@"; fi; }

SRC=""; TMP=""
cleanup() { [ -n "$TMP" ] && rm -rf "$TMP"; }
trap cleanup EXIT

fetch_source() {
  local self="${BASH_SOURCE[0]:-}" here=""
  # Run from a clone: use its files. Piped from curl: BASH_SOURCE is empty, so download.
  if [ -n "$self" ] && [ -f "$self" ]; then here="$(cd "$(dirname "$self")" && pwd)"; fi
  if [ -n "$here" ] && [ -f "$here/skills/$SKILL/SKILL.md" ]; then SRC="$here/skills/$SKILL"; return; fi
  command -v tar >/dev/null 2>&1 || { echo "tar is required" >&2; exit 1; }
  TMP="$(mktemp -d 2>/dev/null || mktemp -d -t betterdotnet)"
  local url="https://codeload.github.com/$REPO/tar.gz/$REF"
  say "${D}Downloading $REPO@$REF${N}"
  if command -v curl >/dev/null 2>&1; then curl -fsSL --retry 3 "$url" -o "$TMP/src.tgz"
  elif command -v wget >/dev/null 2>&1; then wget -q "$url" -O "$TMP/src.tgz"
  else echo "curl or wget is required" >&2; exit 1; fi
  tar -xzf "$TMP/src.tgz" -C "$TMP"
  SRC="$(find "$TMP" -mindepth 3 -maxdepth 3 -type d -path "*/skills/$SKILL" | head -n 1)"
  [ -n "$SRC" ] && [ -f "$SRC/SKILL.md" ] || { echo "Download did not contain skills/$SKILL/SKILL.md" >&2; exit 1; }
}

install_into() { # $1 skills dir
  local dest="$1/$SKILL"
  if [ -e "$dest" ] && [ ! -f "$dest/$MARKER" ]; then
    local bak="$dest.backup-$(date +%Y%m%d%H%M%S)"
    say "  ${Y}existing $dest was not installed by Better-Dotnet; moving it to $bak${N}"
    run mv "$dest" "$bak"
  fi
  run mkdir -p "$1"
  local stage="$1/.$SKILL.tmp.$$"
  run rm -rf "$stage"
  run cp -R "$SRC" "$stage"
  if [ "$DRY" = 0 ]; then printf '%s\n' "$VERSION" > "$stage/$MARKER"; fi
  run rm -rf "$dest"
  run mv "$stage" "$dest"
}

uninstall_from() { # $1 skills dir
  local dest="$1/$SKILL"
  if [ -f "$dest/$MARKER" ]; then run rm -rf "$dest"; return 0; fi
  return 1
}

say "${B}Better-Dotnet${N}: production .NET skill for AI coding agents"
if [ "$UNINSTALL" = 0 ]; then
  fetch_source
  VERSION="$(cat "$SRC/../../VERSION" 2>/dev/null || echo "$REF")"
  say "Version: $VERSION"
fi

count=0
while IFS='|' read -r id label dirs cmds target; do
  [ -z "$id" ] && continue
  wanted "$id" || continue
  if [ "$UNINSTALL" = 1 ]; then
    if uninstall_from "$target"; then say "  ${G}removed${N}  $label  ${D}$target/$SKILL${N}"; count=$((count+1)); fi
    continue
  fi
  if [ "$ALL" = 1 ] || [ -n "$ONLY" ] || detected "$dirs" "$cmds" "$id"; then
    install_into "$target"
    say "  ${G}installed${N}  $label  ${D}$target/$SKILL${N}"
    count=$((count+1))
  else
    say "  ${D}skipped    $label (not found)${N}"
  fi
done <<EOF
$AGENTS
EOF

if [ "$UNINSTALL" = 1 ]; then say "Removed from $count location(s)."; exit 0; fi

say ""
say "Done: $count location(s). Restart your agent, then ask it e.g."
say "  ${B}\"audit this repo with the dotnet-production skill\"${N}"
say "  ${B}\"start a new .NET 10 API with EF Core and PostgreSQL\"${N}"

if command -v dotnet >/dev/null 2>&1; then
  major="$(dotnet --list-sdks 2>/dev/null | sed -n 's/^\([0-9][0-9]*\)\..*/\1/p' | sort -n | tail -n 1)"
  if [ -z "$major" ] || [ "$major" -lt 10 ]; then
    say "${Y}Note: the scanner (scripts/dotnet-audit.cs) needs the .NET 10 SDK or newer: https://dot.net${N}"
  fi
else
  say "${Y}Note: dotnet not found. The skill works without it; the scanner needs the .NET 10 SDK: https://dot.net${N}"
fi
