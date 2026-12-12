param(
  [string]$Plan,
  [switch]$Elevated,
  [switch]$Trace,
  [switch]$CaptureOnly,
  [string]$EnvB64 = ''
)

$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$buildDir = Join-Path $repo 'build'
$envFile = Join-Path $buildDir 'aga-env.txt'
$exe = Join-Path $env:LOCALAPPDATA 'AGA\bin\aga-runner.exe'
$outFile = Join-Path $buildDir 'aga-elevated-out.txt'
$errFile = Join-Path $buildDir 'aga-elevated-err.txt'
$rcFile = Join-Path $buildDir 'aga-elevated-rc.txt'

if (-not $Elevated) {
  Remove-Item -LiteralPath $outFile, $errFile, $rcFile -ErrorAction SilentlyContinue
  $envText = if (Test-Path -LiteralPath $envFile) { Get-Content -LiteralPath $envFile -Raw -Encoding UTF8 } else { '' }
  $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($envText))
  $argList = @(
    '-NoProfile',
    '-ExecutionPolicy', 'Bypass',
    '-File', ('"{0}"' -f $PSCommandPath),
    '-Plan', ('"{0}"' -f $Plan),
    '-Elevated',
    '-EnvB64', $encoded
  )
  if ($Trace) { $argList += '-Trace' }
  if ($CaptureOnly) { $argList += '-CaptureOnly' }
  if ($Trace) { $env:AGA_TURN_TRACE = '1' }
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

# 提权进程不继承调用者环境变量,动态配置由调用方编码传入后在此还原
$envText = if ($EnvB64) { [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($EnvB64)) } elseif (Test-Path -LiteralPath $envFile) { Get-Content -LiteralPath $envFile -Raw -Encoding UTF8 } else { '' }
foreach ($line in ($envText -split '\r?\n')) {
  $line = $line.Trim()
  if (-not $line -or $line.StartsWith('#') -or -not $line.Contains('=')) { continue }
  $eq = $line.IndexOf('=')
  Set-Item -Path ("Env:" + $line.Substring(0, $eq).Trim()) -Value $line.Substring($eq + 1).Trim()
}

if ($Trace) { $env:AGA_TURN_TRACE = '1' }
$sw = [Diagnostics.Stopwatch]::StartNew()
Push-Location $repo
try {
  if ($CaptureOnly) {
    $snap = Join-Path $buildDir 'elev-capture.bmp'
    # PS 5.1 读无 BOM 脚本会按 GBK 解码中文,用码点构造标题避免匹配失败
    $gameTitle = ([char]0x5F02).ToString() + ([char]0x73AF).ToString() + '  '
    $lines = & $exe --list-windows 2>&1 | ForEach-Object { $_.ToString() }
    $lines += '--- window titles above ---'
    $lines += & $exe --read "$gameTitle" --snapshot "$snap" 2>&1 | ForEach-Object { $_.ToString() }
    $code = $LASTEXITCODE
  } else {
    $lines = & $exe run-plan $Plan 2>&1 | ForEach-Object { $_.ToString() }
    $code = $LASTEXITCODE
  }
} finally {
  Pop-Location
}

$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText($outFile, ($lines -join "`n"), $utf8)
[IO.File]::WriteAllText($errFile, '', $utf8)
[IO.File]::WriteAllText($rcFile, ('RC={0} ELAPSED={1:N1}' -f $code, $sw.Elapsed.TotalSeconds), $utf8)
