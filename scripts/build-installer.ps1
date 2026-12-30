# Publica o aplicativo, inclui o SumatraPDF e gera dist\RemotePrintSetup-<versao>.exe.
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
# O executavel intermediario fica em cache; sem apagar, a troca para "sem janela" e ignorada.
$apphost = Join-Path $root 'obj\Release\net8.0-windows\win-x64\apphost.exe'
if (Test-Path $apphost) { Remove-Item $apphost -Force }
& dotnet publish (Join-Path $root 'RemotePrintServer.csproj') -c Release -r win-x64 --self-contained true -p:OutputType=WinExe -o $app
if ($LASTEXITCODE -ne 0) { throw 'Falha no dotnet publish.' }

# Confere o cabecalho do .exe: 2 = sem janela, 3 = console.
$bytes = [IO.File]::ReadAllBytes((Join-Path $app 'RemotePrintServer.exe'))
if ([BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 0x3C) + 0x5C) -ne 2) {
    throw 'O executavel saiu como programa de console.'
}

$target = New-Item -ItemType Directory -Force (Join-Path $app 'SumatraPDF')
Copy-Item $sumatra $target
$mupdf = Join-Path (Split-Path $sumatra) 'libmupdf.dll'
if (Test-Path $mupdf) { Copy-Item $mupdf $target }

& $iscc (Join-Path $root 'installer\RemotePrint.iss')
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o instalador.' }
$version = [regex]::Match((Get-Content (Join-Path $root 'installer\RemotePrint.iss') -Raw), '#define AppVersion "([^"]+)"').Groups[1].Value
Get-Item (Join-Path $root "dist\RemotePrintSetup-$version.exe") | Select-Object FullName, Length
