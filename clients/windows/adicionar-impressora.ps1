# Adiciona o RemotePrint Server como impressora deste Windows (driver IPP da propria Microsoft).
# Copie o endereco no painel, em "Imprimir sem abrir esta pagina".
param(
    [Parameter(Mandatory = $true, HelpMessage = 'Cole o endereco mostrado no painel')][string]$Endereco,
    [string]$Nome = 'RemotePrint'
)
$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Abra o PowerShell como Administrador e execute o script novamente.'
}
if ($Endereco -notmatch '^https?://[^/]+/ipp/') { throw 'Endereco invalido. Copie o endereco completo do painel.' }
if (Get-Printer -Name $Nome -ErrorAction SilentlyContinue) { throw "Ja existe uma impressora chamada $Nome. Remova-a ou use -Nome." }
Add-Printer -Name $Nome -IppURL $Endereco
Write-Host "Impressora '$Nome' adicionada. Para remover: Remove-Printer -Name '$Nome'"
