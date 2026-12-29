# VrcStreamServer.exe をビルドする（MediaMTX を同梱した 1 ファイルの exe を dist\ に出す）
# 必要なもの：.NET SDK（6 以降）。出来上がる exe は .NET Framework 4.8（Windows 10/11 に標準）で動く
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$root    = $PSScriptRoot
$version = 'v1.23.0'
$zipName = "mediamtx_${version}_windows_amd64.zip"
$zipSha  = '4bd2a2d5347c9644faa1479aacfb6bd7d376870f4b27a60de829ac8d3c5a1534'
$vendor  = Join-Path $root 'vendor'
$zip     = Join-Path $vendor $zipName

New-Item -ItemType Directory -Force -Path $vendor | Out-Null
if (-not (Test-Path $zip)) {
    Write-Host "Downloading MediaMTX $version ..."
    Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/bluenviron/mediamtx/releases/download/$version/$zipName" -OutFile $zip
}
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLower()
if ($hash -ne $zipSha) { Remove-Item $zip; throw "SHA256 mismatch: $hash" }

dotnet build (Join-Path $root 'src') -c Release -nologo
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item (Join-Path $root 'src\bin\Release\net48\VrcStreamServer.exe') $dist -Force
Write-Host "OK: $dist\VrcStreamServer.exe"
