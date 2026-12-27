# 한 PC 에서 Master 와 설정된 Inspector 를 모두 켠다. 먼저 빌드해야 한다.
# 사용: powershell -ExecutionPolicy Bypass -File tools\Start-Demo.ps1 [-Configuration Debug]
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = "bin\x64\$Configuration\net11.0-windows"
$master = Join-Path $root "src\FullSee.Master\$output\FullSee.Master.exe"
$inspector = Join-Path $root "src\FullSee.Inspector\$output\FullSee.Inspector.exe"
foreach ($file in $master, $inspector) { if (-not (Test-Path $file)) { throw "$file 이 없습니다. $Configuration 로 먼저 빌드하세요." } }

# 실행 폴더의 설정에 적힌 Inspector 를 모두 켠다. Windows PowerShell 은 JSON 의 주석을 읽지 못하므로 뺀다.
$config = Get-Content (Join-Path (Split-Path $inspector) 'config\inspectors.json') -Encoding UTF8 | Where-Object { $_ -notmatch '^\s*//' }
$ids = ($config -join "`n" | ConvertFrom-Json).inspectors.id
Start-Process $master
foreach ($id in $ids) { Start-Process $inspector -ArgumentList '--id', $id }
Write-Host "Master 와 Inspector $(@($ids).Count)대를 켰습니다. Master 에서 시작(F5)을 누르세요."
