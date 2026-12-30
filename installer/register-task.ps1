# Usado pelo instalador (como administrador): inicia o RemotePrint Server na sessao do usuario, ao fazer logon.
param([Parameter(Mandatory = $true)][string]$AppDir)
$ErrorActionPreference = 'Stop'
$name = 'RemotePrintServer'

# O usuario que esta na tela, mesmo que a elevacao tenha usado outra conta.
$user = (Get-CimInstance Win32_ComputerSystem).UserName
if (-not $user) { $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name }

# O processo roda sem privilegios de administrador e precisa gravar em App_Data.
& icacls.exe (Join-Path $AppDir 'App_Data') /grant:r "${user}:(OI)(CI)M" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falha ao ajustar o acesso a App_Data.' }

$action = New-ScheduledTaskAction -Execute (Join-Path $AppDir 'RemotePrintServer.exe') -WorkingDirectory $AppDir
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) `
    -MultipleInstances IgnoreNew

Register-ScheduledTask -TaskName $name -Action $action -Trigger $trigger -Principal $principal `
    -Settings $settings -Description 'Impressao pela rede local' -Force | Out-Null
Start-ScheduledTask -TaskName $name
