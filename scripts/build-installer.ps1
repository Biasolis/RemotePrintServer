# Publica o aplicativo, inclui o SumatraPDF e gera dist\RemotePrintSetup.exe.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root 'dist\app'

function Find-First([string[]]$Paths) { $Paths | Where-Object { Test-Path $_ } | Select-Object -First 1 }

$iscc = Find-First @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
if (-not $iscc) { throw 'Inno Setup 6 nao encontrado. Instale: winget install JRSoftware.InnoSetup' }

$sumatra = Find-First @(
    "$env:LOCALAPPDATA\SumatraPDF\SumatraPDF.exe",
    "$env:ProgramFiles\SumatraPDF\SumatraPDF.exe",
    'C:\Tools\SumatraPDF.exe')
if (-not $sumatra) { throw 'SumatraPDF nao encontrado. Instale: winget install SumatraPDF.SumatraPDF' }

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
& dotnet publish (Join-Path $root 'RemotePrintServer.csproj') -c Release -r win-x64 --self-contained true -o $app
if ($LASTEXITCODE -ne 0) { throw 'Falha no dotnet publish.' }

$target = New-Item -ItemType Directory -Force (Join-Path $app 'SumatraPDF')
Copy-Item $sumatra $target
$mupdf = Join-Path (Split-Path $sumatra) 'libmupdf.dll'
if (Test-Path $mupdf) { Copy-Item $mupdf $target }

& $iscc (Join-Path $root 'installer\RemotePrint.iss')
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o instalador.' }
Get-Item (Join-Path $root 'dist\RemotePrintSetup.exe') | Select-Object FullName, Length
