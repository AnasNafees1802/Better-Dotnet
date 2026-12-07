# Runs the probe + load harness against both benchmark apps, one after the other.
# Requires: .NET 10 SDK, PostgreSQL on localhost:5432, psql on PATH.
# Usage: pwsh benchmark/run-pair.ps1 -Tag r1   (alternate tags r1..r5 and compare medians)
param([string]$Tag = "r", [string]$LogLevel = "", [string]$PgPassword = $(if ($env:PGPASSWORD) { $env:PGPASSWORD } else { 'postgres' }))
$ErrorActionPreference = 'Continue'
$here = $PSScriptRoot
$out = Join-Path $here 'results'
New-Item -ItemType Directory -Force $out | Out-Null
$apps = @(
  @{ Name = 'baseline'; Db = 'bench_baseline'; Proj = Join-Path $here 'apps/baseline/src/Orders.Api/Orders.Api.csproj'; Port = 5301 },
  @{ Name = 'withskill'; Db = 'bench_skill'; Proj = Join-Path $here 'apps/withskill/src/Store.Api/Store.Api.csproj'; Port = 5302 }
)
$env:PGPASSWORD = $PgPassword
$env:ConnectionStrings__Default = $null
foreach ($a in $apps) {
  & psql -h localhost -U postgres -q -c "DROP DATABASE IF EXISTS $($a.Db) WITH (FORCE);" 2>$null
  $env:ASPNETCORE_ENVIRONMENT = 'Development'
  $env:ConnectionStrings__Default = "Host=localhost;Port=5432;Username=postgres;Password=$PgPassword;Database=$($a.Db)"
  if ($LogLevel) { $env:Logging__LogLevel__Default = $LogLevel } else { Remove-Item Env:Logging__* -ErrorAction SilentlyContinue }
  $p = Start-Process dotnet -ArgumentList 'run','-c','Release','--project',$a.Proj,'--urls',"http://localhost:$($a.Port)" -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $out "$($a.Name)-$Tag.log") -RedirectStandardError (Join-Path $out "$($a.Name)-$Tag.err")
  for ($i = 0; $i -lt 120; $i++) { try { if ((Invoke-WebRequest "http://localhost:$($a.Port)/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { break } } catch {}; Start-Sleep 1 }
  Push-Location $here
  dotnet run bench.cs -- "http://localhost:$($a.Port)" (Join-Path $out "result-$($a.Name)-$Tag.json") "$($a.Name)-$Tag" 2>&1 | Where-Object { $_ -match 'LOAD|probes passed' }
  Pop-Location
  Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
  Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
  Start-Sleep 3
}
