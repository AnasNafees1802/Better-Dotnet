# PowerShell wrapper: full audit of a .NET repo (static scan + build + tests + package health).
# Usage: ./audit.ps1 -Repo <path> [-OutDir <dir>] [-SkipTests] [-FailOn critical|high|medium|none]
# Exit code: non-zero if the build or tests fail, vulnerable packages exist, or the scan has findings at/above -FailOn.
param([Parameter(Mandatory)][string]$Repo, [string]$OutDir = (Join-Path $Repo "audit-out"), [switch]$SkipTests, [string]$FailOn = "high")
$ErrorActionPreference = 'Stop'
$failures = @()
New-Item -ItemType Directory -Force $OutDir | Out-Null
$scan = Join-Path $PSScriptRoot 'dotnet-audit.cs'
function Invoke-Step([string]$Name, [string]$OutFile, [scriptblock]$Cmd) {
  Write-Host "== $Name"
  $out = & $Cmd 2>&1 | ForEach-Object { "$_" }
  $code = $LASTEXITCODE
  $out | Set-Content -Encoding utf8 (Join-Path $OutDir $OutFile)
  $out | Select-Object -Last 6 | ForEach-Object { Write-Host "   $_" }
  if ($code -ne 0) { $script:failures += "$Name (exit $code)" }
  return $out
}
Invoke-Step "Static scan" "static.txt" { dotnet run $scan -- $Repo --md (Join-Path $OutDir 'static.md') --json (Join-Path $OutDir 'static.json') --fail-on $FailOn } | Out-Null
Push-Location $Repo
try {
  Invoke-Step "Build (Release)" "build.txt" { dotnet build -c Release } | Out-Null
  if (-not $SkipTests) { Invoke-Step "Tests" "test.txt" { dotnet test } | Out-Null }
  $vuln = Invoke-Step "Vulnerable packages" "vulnerable.json" { dotnet list package --vulnerable --include-transitive --format json }
  try { $v = ($vuln -join "`n") | ConvertFrom-Json; $hits = @($v.projects.frameworks.topLevelPackages + $v.projects.frameworks.transitivePackages | Where-Object { $_.vulnerabilities }); if ($hits.Count -gt 0) { $failures += "Vulnerable packages: $($hits.Count)" } } catch { $failures += "Vulnerable package check unreadable" }
  Invoke-Step "Deprecated packages" "deprecated.txt" { dotnet list package --deprecated } | Out-Null
  Invoke-Step "Outdated packages" "outdated.txt" { dotnet list package --outdated } | Out-Null
} finally { Pop-Location }
Write-Host "Reports in $OutDir"
if ($failures.Count -gt 0) { Write-Host "FAILED: $($failures -join '; ')" -ForegroundColor Red; exit 1 }
Write-Host "All audit gates passed." -ForegroundColor Green
