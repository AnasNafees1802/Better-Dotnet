# Better-Dotnet installer (Windows PowerShell 5.1+ and PowerShell 7 on any OS).
#   irm https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.ps1 | iex
# With options:
#   & ([scriptblock]::Create((irm https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.ps1))) -Agents claude,codex
#   -Agents <ids>  only these agents   -All  every known agent   -Uninstall   -DryRun
# Env (works with plain `| iex`): BETTER_DOTNET_AGENTS, BETTER_DOTNET_UNINSTALL=1, BETTER_DOTNET_REF, BETTER_DOTNET_HOME
param(
  [string[]]$Agents = @(),
  [switch]$All,
  [switch]$Uninstall,
  [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$Repo = 'AnasNafees1802/Better-Dotnet'
$Ref = if ($env:BETTER_DOTNET_REF) { $env:BETTER_DOTNET_REF } else { 'main' }
$Skill = 'dotnet-production'
$Marker = '.better-dotnet'
if (-not $Agents -and $env:BETTER_DOTNET_AGENTS) { $Agents = $env:BETTER_DOTNET_AGENTS -split '[,; ]+' | Where-Object { $_ } }
if ($Agents.Count -eq 1 -and $Agents[0] -match ',') { $Agents = $Agents[0] -split ',' }
if ($env:BETTER_DOTNET_UNINSTALL -eq '1') { $Uninstall = $true }
$TestHome = $env:BETTER_DOTNET_HOME
$H = if ($TestHome) { $TestHome } elseif ($env:USERPROFILE) { $env:USERPROFILE } else { $HOME }
$Cfg = if ($env:XDG_CONFIG_HOME) { $env:XDG_CONFIG_HOME } else { Join-Path $H '.config' }

function J([string[]]$parts) { $p = $parts[0]; foreach ($x in $parts[1..($parts.Count - 1)]) { $p = Join-Path $p $x }; $p }
$claudeDir = if ($env:CLAUDE_CONFIG_DIR -and -not $TestHome) { $env:CLAUDE_CONFIG_DIR } else { J $H, '.claude' }
$codexDir = if ($env:CODEX_HOME -and -not $TestHome) { $env:CODEX_HOME } else { J $H, '.codex' }

$Targets = @(
  @{ Id = 'claude';      Label = 'Claude Code';         Dirs = @($claudeDir);                  Cmds = @('claude');                Skills = J $claudeDir, 'skills' }
  @{ Id = 'codex';       Label = 'OpenAI Codex';        Dirs = @($codexDir);                   Cmds = @('codex');                 Skills = J $codexDir, 'skills' }
  @{ Id = 'gemini';      Label = 'Gemini CLI';          Dirs = @((J $H, '.gemini'));           Cmds = @('gemini');                Skills = J $H, '.gemini', 'skills' }
  @{ Id = 'antigravity'; Label = 'Google Antigravity';  Dirs = @((J $H, '.gemini', 'antigravity')); Cmds = @('antigravity');      Skills = J $H, '.gemini', 'antigravity', 'skills' }
  @{ Id = 'cursor';      Label = 'Cursor';              Dirs = @((J $H, '.cursor'));           Cmds = @('cursor', 'cursor-agent'); Skills = J $H, '.cursor', 'skills' }
  @{ Id = 'copilot';     Label = 'GitHub Copilot CLI';  Dirs = @((J $H, '.copilot'));          Cmds = @('copilot');               Skills = J $H, '.copilot', 'skills' }
  @{ Id = 'opencode';    Label = 'OpenCode';            Dirs = @((J $Cfg, 'opencode'));        Cmds = @('opencode');              Skills = J $Cfg, 'opencode', 'skills' }
  @{ Id = 'windsurf';    Label = 'Windsurf';            Dirs = @((J $H, '.codeium', 'windsurf')); Cmds = @('windsurf');         Skills = J $H, '.codeium', 'windsurf', 'skills' }
  @{ Id = 'agents';      Label = 'Shared ~/.agents (open Agent Skills path)'; Dirs = @(); Cmds = @();             Skills = J $H, '.agents', 'skills' }
)

function Test-Detected($t) {
  if ($t.Id -eq 'agents') { return $true }
  foreach ($d in $t.Dirs) { if ($d -and (Test-Path -LiteralPath $d -PathType Container)) { return $true } }
  if ($TestHome) { return $false }
  foreach ($c in $t.Cmds) { if (Get-Command $c -ErrorAction SilentlyContinue) { return $true } }
  return $false
}
function Invoke-Step([string]$what, [scriptblock]$action) { if ($DryRun) { Write-Host "  would: $what" -ForegroundColor DarkGray } else { & $action } }

$Src = $null; $Tmp = $null
function Get-Source {
  $self = $PSCommandPath
  if ($self -and (Test-Path -LiteralPath $self)) {
    $local = J (Split-Path -Parent $self), 'skills', $Skill
    if (Test-Path -LiteralPath (Join-Path $local 'SKILL.md')) { return $local }
  }
  $script:Tmp = Join-Path ([IO.Path]::GetTempPath()) ("better-dotnet-" + [guid]::NewGuid().ToString('N'))
  New-Item -ItemType Directory -Path $script:Tmp | Out-Null
  $zip = Join-Path $script:Tmp 'src.zip'
  $url = "https://codeload.github.com/$Repo/zip/$Ref"
  Write-Host "Downloading $Repo@$Ref" -ForegroundColor DarkGray
  $tries = 0
  while ($true) {
    try { Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing; break }
    catch { $tries++; if ($tries -ge 3) { throw "Download failed: $($_.Exception.Message)" }; Start-Sleep -Seconds 2 }
  }
  Expand-Archive -LiteralPath $zip -DestinationPath $script:Tmp -Force
  $found = Get-ChildItem -LiteralPath $script:Tmp -Directory | ForEach-Object { J $_.FullName, 'skills', $Skill } | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'SKILL.md') } | Select-Object -First 1
  if (-not $found) { throw "Download did not contain skills/$Skill/SKILL.md" }
  return $found
}

function Install-Into([string]$skillsDir) {
  $dest = Join-Path $skillsDir $Skill
  if ((Test-Path -LiteralPath $dest) -and -not (Test-Path -LiteralPath (Join-Path $dest $Marker))) {
    $bak = "$dest.backup-$(Get-Date -Format yyyyMMddHHmmss)"
    Write-Host "  existing $dest was not installed by Better-Dotnet; moving it to $bak" -ForegroundColor Yellow
    Invoke-Step "move $dest -> $bak" { Move-Item -LiteralPath $dest -Destination $bak }
  }
  $stage = Join-Path $skillsDir (".$Skill.tmp." + $PID)
  Invoke-Step "copy skill -> $dest" {
    New-Item -ItemType Directory -Force -Path $skillsDir | Out-Null
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    Copy-Item -LiteralPath $Src -Destination $stage -Recurse -Force
    Set-Content -LiteralPath (Join-Path $stage $Marker) -Value $Version -Encoding ASCII
    if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
    Move-Item -LiteralPath $stage -Destination $dest
  }
}

try {
  Write-Host "Better-Dotnet: production .NET skill for AI coding agents" -ForegroundColor White
  if (-not $Uninstall) {
    $Src = Get-Source
    $verFile = J (Split-Path -Parent (Split-Path -Parent $Src)), 'VERSION'
    $Version = if (Test-Path -LiteralPath $verFile) { (Get-Content -LiteralPath $verFile -Raw).Trim() } else { $Ref }
    Write-Host "Version: $Version"
  }

  $count = 0
  foreach ($t in $Targets) {
    if ($Agents.Count -gt 0 -and ($Agents -notcontains $t.Id)) { continue }
    $dest = Join-Path $t.Skills $Skill
    if ($Uninstall) {
      if (Test-Path -LiteralPath (Join-Path $dest $Marker)) {
        Invoke-Step "remove $dest" { Remove-Item -LiteralPath $dest -Recurse -Force }
        Write-Host "  removed    $($t.Label)  $dest" -ForegroundColor Green; $count++
      }
      continue
    }
    if ($All -or $Agents.Count -gt 0 -or (Test-Detected $t)) {
      Install-Into $t.Skills
      Write-Host "  installed  $($t.Label)  $dest" -ForegroundColor Green; $count++
    } else {
      Write-Host "  skipped    $($t.Label) (not found)" -ForegroundColor DarkGray
    }
  }

  if ($Uninstall) { Write-Host "Removed from $count location(s)."; return }
  Write-Host ""
  Write-Host "Done: $count location(s). Restart your agent, then ask it e.g."
  Write-Host '  "audit this repo with the dotnet-production skill"' -ForegroundColor White
  Write-Host '  "start a new .NET 10 API with EF Core and PostgreSQL"' -ForegroundColor White

  $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
  if ($dotnet) {
    $majors = & dotnet --list-sdks 2>$null | ForEach-Object { if ($_ -match '^(\d+)\.') { [int]$Matches[1] } }
    $max = ($majors | Measure-Object -Maximum).Maximum
    if (-not $max -or $max -lt 10) { Write-Host "Note: the scanner (scripts/dotnet-audit.cs) needs the .NET 10 SDK or newer: https://dot.net" -ForegroundColor Yellow }
  } else {
    Write-Host "Note: dotnet not found. The skill works without it; the scanner needs the .NET 10 SDK: https://dot.net" -ForegroundColor Yellow
  }
}
finally {
  if ($Tmp -and (Test-Path -LiteralPath $Tmp)) { Remove-Item -LiteralPath $Tmp -Recurse -Force -ErrorAction SilentlyContinue }
}
