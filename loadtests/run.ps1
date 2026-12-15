<#
.SYNOPSIS
  k6 load test: the same Web API on Mehedi.Mediator and on MediatR, then a side-by-side comparison.

.EXAMPLE
  ./loadtests/run.ps1                                   # throughput profile, 64 VUs, 30 s, 2 rounds
  ./loadtests/run.ps1 -Profile steady -Rate 3000        # equal load, compare latency
  ./loadtests/run.ps1 -Profile smoke -Rounds 1          # quick check that everything works

.NOTES
  Needs the .NET 10 SDK and k6 (https://grafana.com/docs/k6/latest/set-up/install-k6/). Works with Windows PowerShell 5.1
  and PowerShell 7 on Windows, Linux and macOS. k6 and the API share the machine, so absolute numbers are lower than on
  separate hosts; the comparison is fair because both libraries run under the same conditions, in alternating order.
#>
param(
    [ValidateSet('throughput', 'steady', 'smoke')] [string] $Profile = 'throughput',
    [int] $Vus = 64,
    [string] $Duration = '30s',
    [int] $Rate = 5000,
    [int] $Rounds = 2,
    [int] $Port = 5080,
    [string[]] $Libraries = @('mediatr', 'ours')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'loadtests/Mehedi.Mediator.LoadTestApi/Mehedi.Mediator.LoadTestApi.csproj'
$script = Join-Path $root 'loadtests/k6/orders.js'
$results = Join-Path $root 'loadtests/results'
$baseUrl = "http://127.0.0.1:$Port"

if (-not (Get-Command k6 -ErrorAction SilentlyContinue)) { throw 'k6 is not installed: https://grafana.com/docs/k6/latest/set-up/install-k6/' }

Write-Host "Building the load test API (Release)..."
& dotnet build $project -c Release -nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$dll = Join-Path $root 'loadtests/Mehedi.Mediator.LoadTestApi/bin/Release/net10.0/Mehedi.Mediator.LoadTestApi.dll'

New-Item -ItemType Directory -Force $results | Out-Null

function Start-Api([string] $library) {
    $log = Join-Path $results "api-$library.log"
    $proc = Start-Process -FilePath 'dotnet' -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err" `
        -ArgumentList @("`"$dll`"", '--library', $library, '--urls', $baseUrl, '--environment', 'Production')
    $deadline = (Get-Date).AddSeconds(60)   # the first start after a build can be slow (JIT, antivirus)
    while ((Get-Date) -lt $deadline) {
        try {
            $health = Invoke-RestMethod "$baseUrl/health" -TimeoutSec 2
            if ($health.library -eq $library) { return $proc }
        } catch { Start-Sleep -Milliseconds 250 }
    }
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    throw "The API did not start for '$library'. See $log."
}

function Invoke-K6([string] $library, [string] $profile, [string] $duration, [string] $outDir) {
    New-Item -ItemType Directory -Force $outDir | Out-Null
    $env:BASE_URL = $baseUrl; $env:LIBRARY = $library; $env:PROFILE = $profile
    $env:VUS = "$Vus"; $env:DURATION = $duration; $env:RATE = "$Rate"; $env:OUT_DIR = $outDir
    # Port 0: k6's REST API picks a free port, so a busy 6565 does not matter. Out-Host keeps k6 output out of the return value.
    & k6 run --quiet --address 127.0.0.1:0 $script | Out-Host
    return $LASTEXITCODE
}

$exitCodes = @{}
for ($round = 1; $round -le $Rounds; $round++) {
    # Alternate the order each round, so neither library always runs first on a cold or warm machine.
    $order = if ($round % 2 -eq 1) { $Libraries } else { $Libraries[($Libraries.Count - 1)..0] }
    foreach ($library in $order) {
        Write-Host "`n=== Round $round : $library ($Profile) ==="
        $api = Start-Api $library
        try {
            if ($Profile -ne 'smoke') {
                Write-Host 'Warming up (10 s)...'
                Invoke-K6 $library 'throughput' '10s' (Join-Path $results 'warmup') | Out-Null
            }

            $code = Invoke-K6 $library $Profile $Duration (Join-Path $results "round$round")
            $exitCodes["$library/$round"] = $code
        } finally {
            Stop-Process -Id $api.Id -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
        }
    }
}

# ---- Comparison -------------------------------------------------------------------------------------------------------
function Get-Runs([string] $library) {
    1..$Rounds | ForEach-Object { Join-Path $results "round$_/$library-$Profile.json" } |
        Where-Object { Test-Path $_ } | ForEach-Object { Get-Content $_ -Raw | ConvertFrom-Json }
}
# Median, not mean: one round disturbed by another process on a shared machine should not decide the comparison.
function Avg($items, [scriptblock] $f) {
    $values = @($items | ForEach-Object $f | Sort-Object)
    if ($values.Count -eq 0) { return $null }
    $mid = [math]::Floor($values.Count / 2)
    if ($values.Count % 2) { $values[$mid] } else { ($values[$mid - 1] + $values[$mid]) / 2 }
}

$rows = foreach ($library in $Libraries) {
    $runs = @(Get-Runs $library)
    if ($runs.Count -eq 0) { continue }
    [pscustomobject]@{
        Library   = if ($library -eq 'ours') { 'Mehedi.Mediator' } else { 'MediatR 15.0.0' }
        Key       = $library
        Rps       = Avg $runs { $_.rps }
        P50       = Avg $runs { $_.latency.med }
        P95       = Avg $runs { $_.latency.'p(95)' }
        P99       = Avg $runs { $_.latency.'p(99)' }
        GetP95    = Avg $runs { $_.get.'p(95)' }
        PlaceP95  = Avg $runs { $_.place.'p(95)' }
        ListP95   = Avg $runs { $_.list.'p(95)' }
        Failed    = Avg $runs { $_.failedRate }
        Requests  = ($runs | Measure-Object -Property requests -Sum).Sum
        Passed    = -not ($runs | Where-Object { -not $_.thresholdsPassed })
        Rounds    = ($runs | ForEach-Object { [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:N0}', $_.rps) }) -join ' / '
    }
}

$inv = [System.Globalization.CultureInfo]::InvariantCulture
$lines = @(
    "## k6 load test: $Profile, $Vus VUs, $Duration x $Rounds round(s), median of rounds",
    '',
    "Mix: 60% GET /orders/{id}, 25% POST /orders (+2 notification handlers), 15% GET /orders?take=20 (stream); 2 behaviors per request.",
    "Machine: $([Environment]::ProcessorCount) logical CPUs, $([System.Runtime.InteropServices.RuntimeInformation]::OSDescription). k6 and the API on the same host.",
    '',
    '| Library | Req/s | p50 | p95 | p99 | GET p95 | POST p95 | Stream p95 | Failed | Requests | Thresholds |',
    '|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|'
)
foreach ($r in $rows) {
    $lines += [string]::Format($inv, '| {0} | {1:N0} | {2:0.00} ms | {3:0.00} ms | {4:0.00} ms | {5:0.00} ms | {6:0.00} ms | {7:0.00} ms | {8:0.000%} | {9:N0} | {10} |',
        $r.Library, $r.Rps, $r.P50, $r.P95, $r.P99, $r.GetP95, $r.PlaceP95, $r.ListP95, $r.Failed, $r.Requests, $(if ($r.Passed) { 'passed' } else { 'FAILED' }))
}
$ours = $rows | Where-Object Key -eq 'ours'
$theirs = $rows | Where-Object Key -eq 'mediatr'
if ($ours -and $theirs) {
    $lines += ''
    $lines += [string]::Format($inv, 'Mehedi.Mediator vs MediatR: throughput x{0:0.00}, p50 x{1:0.00}, p99 x{2:0.00} (lower latency ratio is better).',
        $ours.Rps / $theirs.Rps, $ours.P50 / $theirs.P50, $ours.P99 / $theirs.P99)
}
$lines += ''
$lines += 'Req/s per round, in run order:'
$lines += ''
foreach ($r in $rows) { $lines += "- $($r.Library): $($r.Rounds)" }

$report = $lines -join [Environment]::NewLine
$reportPath = Join-Path $results "comparison-$Profile.md"
Set-Content -Path $reportPath -Value $report -Encoding utf8
Write-Host "`n$report`n`nWritten to $reportPath"

if ($exitCodes.Values | Where-Object { $_ -ne 0 }) { Write-Warning "k6 reported failed thresholds: $(($exitCodes.GetEnumerator() | Where-Object Value -ne 0 | ForEach-Object Key) -join ', ')"; exit 1 }
