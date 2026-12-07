# Regression tests for dotnet-audit.cs. Usage: ./selftest.ps1   (exit 0 = all expectations met)
$ErrorActionPreference = 'Stop'
$fixture = Join-Path $PSScriptRoot 'selftest/fixture'
$json = Join-Path ([IO.Path]::GetTempPath()) "dotnet-audit-selftest-$PID.json"
dotnet run (Join-Path $PSScriptRoot 'dotnet-audit.cs') -- $fixture --json $json --fail-on none | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host "scanner exited $LASTEXITCODE"; exit 1 }
$raw = Get-Content $json -Raw; $report = $raw | ConvertFrom-Json; Remove-Item $json
$fail = 0
foreach ($line in Get-Content (Join-Path $fixture 'expected.txt')) {
  if ($line -match '^\s*(#|$)') { continue }
  $op, $rule, $target = ($line -split '\s+', 3)
  switch ($op) {
    '!' { $ok = -not $raw.Contains($rule + $(if ($target) { " $target" } else { "" })) }
    '=' { $n = @($report.findings | Where-Object Rule -eq $rule).Count; $ok = $n -eq [int]$target; if (-not $ok) { $line += "  (got $n)" } }
    default {
      $file, $snip = $target -split '\|', 2
      $hits = @($report.findings | Where-Object { $_.Rule -eq $rule -and $_.File -eq $file -and (-not $snip -or $_.Snippet -like "*$snip*") })
      $ok = if ($op -eq '+') { $hits.Count -gt 0 } else { $hits.Count -eq 0 }
    }
  }
  if ($ok) { Write-Host "ok    $line" } else { Write-Host "FAIL  $line" -ForegroundColor Red; $fail++ }
}
if ($fail) { Write-Host "$fail expectation(s) failed"; exit 1 } else { Write-Host "All scanner expectations met." }
