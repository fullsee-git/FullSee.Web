# FullSee 의 공통 라이브러리(Abstractions, Controls)를 패키지로 만들어 packages 폴더에 넣는다.
# FullSee 폴더는 읽기만 한다. 정한 커밋의 소스를 임시 폴더에 풀어 거기서 빌드한다.
# 사용: powershell -ExecutionPolicy Bypass -File tools\Update-FullSee.ps1 [-FullSee C:\Project\FullSee] [-Commit HEAD]
# git 이 PATH 에 없으면 -Git 으로 git.exe 의 위치를 준다.
param([string]$FullSee, [string]$Commit = 'HEAD', [string]$Git = 'git')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $FullSee) { $FullSee = Join-Path (Split-Path $root -Parent) 'FullSee' }
$packages = Join-Path $root 'packages'
$work = Join-Path ([IO.Path]::GetTempPath()) "fullsee-pack-$PID"

try {
    New-Item -ItemType Directory (Join-Path $work 'source') | Out-Null
    $id = & $Git -C $FullSee rev-parse --short=7 "$Commit^{commit}"
    if ($LASTEXITCODE -ne 0) { throw "커밋을 찾지 못했습니다: $Commit" }
    & $Git -C $FullSee archive -o (Join-Path $work 'source.zip') $id Directory.Build.props Directory.Packages.props global.json src/FullSee.Abstractions src/FullSee.Controls src/FullSee.App/FullSee.App.csproj languages
    if ($LASTEXITCODE -ne 0) { throw 'FullSee 소스를 꺼내지 못했습니다' }
    Expand-Archive (Join-Path $work 'source.zip') (Join-Path $work 'source')

    [xml]$app = Get-Content (Join-Path $work 'source/src/FullSee.App/FullSee.App.csproj') -Raw -Encoding UTF8
    $version = "$($app.Project.PropertyGroup.Version | Where-Object { $_ })-g$id"
    foreach ($name in 'FullSee.Abstractions', 'FullSee.Controls') {
        dotnet pack (Join-Path $work "source/src/$name/$name.csproj") -c Release -p:Platform=x64 "-p:Version=$version" -o (Join-Path $work 'out')
        if ($LASTEXITCODE -ne 0) { throw "패키지 만들기 실패: $name" }
    }

    # 모두 만든 뒤에만 기존 파일을 바꾼다.
    Get-ChildItem $packages -Filter 'FullSee.*.nupkg' | Remove-Item
    Copy-Item (Join-Path $work 'out/*.nupkg') $packages
    $props = Join-Path $root 'Directory.Packages.props'
    $text = [IO.File]::ReadAllText($props) -replace '<FullSeeVersion>.*?</FullSeeVersion>', "<FullSeeVersion>$version</FullSeeVersion>"
    [IO.File]::WriteAllText($props, $text)
    Write-Host "FullSee 공통 라이브러리 $version 을 packages 폴더에 넣었습니다."
}
finally {
    if (Test-Path $work) { Remove-Item $work -Recurse -Force }
}
