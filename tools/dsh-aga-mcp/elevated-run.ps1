param(
  [Parameter(Mandatory = $true)][string]$Plan,
  [switch]$Elevated
)

$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$buildDir = Join-Path $repo 'build'
$exe = Join-Path $env:LOCALAPPDATA 'AGA\bin\aga-runner.exe'
$outFile = Join-Path $buildDir 'aga-elevated-out.txt'
$errFile = Join-Path $buildDir 'aga-elevated-err.txt'
$rcFile = Join-Path $buildDir 'aga-elevated-rc.txt'

if (-not $Elevated) {
  Remove-Item -LiteralPath $outFile, $errFile, $rcFile -ErrorAction SilentlyContinue
  $argList = @(
    '-NoProfile',
    '-ExecutionPolicy', 'Bypass',
    '-File', ('"{0}"' -f $PSCommandPath),
    '-Plan', ('"{0}"' -f $Plan),
    '-Elevated'
  )
  Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -Verb RunAs -Wait | Out-Null
  if (-not (Test-Path -LiteralPath $rcFile)) {
    Write-Output 'ELEVATION_FAILED'
    exit 1
  }
  Write-Output '---OUT---'
  Get-Content -LiteralPath $outFile -Raw -Encoding UTF8
  Write-Output '---RC---'
  Get-Content -LiteralPath $rcFile -Raw -Encoding UTF8
  exit 0
}

if (-not (Test-Path -LiteralPath $exe)) {
  Write-Error "aga.exe not found: $exe"
  exit 2
}

$sw = [Diagnostics.Stopwatch]::StartNew()
Push-Location $repo
try {
  $lines = & $exe run-plan $Plan 2>&1 | ForEach-Object { $_.ToString() }
  $code = $LASTEXITCODE
} finally {
  Pop-Location
}

$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText($outFile, ($lines -join "`n"), $utf8)
[IO.File]::WriteAllText($errFile, '', $utf8)
[IO.File]::WriteAllText($rcFile, ('RC={0} ELAPSED={1:N1}' -f $code, $sw.Elapsed.TotalSeconds), $utf8)
