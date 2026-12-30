; Instalador do RemotePrint Server. Compile com scripts\build-installer.ps1.
#define AppName "RemotePrint Server"
#define ServiceName "RemotePrintServer"
#define AppVersion "1.5.2"

[Setup]
AppId={{8F3B2C1E-6A7D-4E55-9B1C-2D9E7A41C6B3}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Leonardo Biasoli
AppCopyright=Copyright (c) 2026 Leonardo Biasoli
LicenseFile=..\LICENSE
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=RemotePrintSetup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#ServiceName}.exe

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: publicnet; Description: "Liberar o firewall também em redes marcadas como Públicas (só a sub-rede local)"; Flags: unchecked
Name: modologon; Description: "Iniciar quando eu entrar no Windows (recomendado)"; GroupDescription: "Início automático:"; Flags: exclusive
Name: modoservico; Description: "Serviço do Windows: inicia sem login, mas várias impressoras recusam imprimir assim"; GroupDescription: "Início automático:"; Flags: exclusive unchecked
Name: openipp; Description: "Permitir imprimir sem senha como impressora de rede (IPP/AirPrint): qualquer aparelho da rede local poderá imprimir"
Name: desktopicon; Description: "Criar atalho na área de trabalho"

[Files]
Source: "register-task.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\app\*"; DestDir: "{app}"; Excludes: "App_Data\*"; Flags: ignoreversion recursesubdirs createallsubdirs

[INI]
Filename: "{app}\{#AppName}.url"; Section: "InternetShortcut"; Key: "URL"; String: "http://localhost:{code:GetPort}"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppName}.url"; IconFilename: "{app}\{#ServiceName}.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppName}.url"; IconFilename: "{app}\{#ServiceName}.exe"; Tasks: desktopicon

[UninstallDelete]
Type: files; Name: "{app}\{#AppName}.url"
Type: filesandordirs; Name: "{app}\App_Data"

[Code]
var
  ConfigPage: TInputQueryWizardPage;
  KeepAccess: Boolean;

function HasLibreOffice: Boolean;
begin
  Result := FileExists(ExpandConstant('{commonpf}\LibreOffice\program\soffice.com')) or
    FileExists(ExpandConstant('{commonpf32}\LibreOffice\program\soffice.com'));
end;

procedure InitializeWizard;
var
  Status: String;
begin
  if HasLibreOffice then
    Status := 'O LibreOffice foi encontrado neste computador.'
  else
    Status := 'O LibreOffice NÃO foi encontrado neste computador. PDF e imagens funcionam normalmente; ' +
      'para Word, instale-o depois em https://pt-br.libreoffice.org/baixe-ja/ (não é preciso reinstalar este programa).';
  CreateOutputMsgPage(wpLicense, 'Aviso sobre arquivos do Word', 'Arquivos .doc e .docx exigem o LibreOffice',
    'Para imprimir documentos do Word, este computador precisa ter o LibreOffice (gratuito) instalado. ' +
    'A formatação pode ficar um pouco diferente do Microsoft Word.' + #13#10#13#10 + Status);
  ConfigPage := CreateInputQueryPage(wpSelectDir, 'Acesso pela rede', 'Porta e senha',
    'A porta será liberada no Firewall do Windows. A senha é pedida uma vez em cada aparelho. ' +
    'Ao atualizar, deixe a senha em branco para manter a atual.');
  ConfigPage.Add('Porta:', False);
  ConfigPage.Add('Senha de acesso (mínimo 8 caracteres):', True);
  ConfigPage.Add('Repita a senha:', True);
  ConfigPage.Values[0] := GetPreviousData('Port', ExpandConstant('{param:PORT|5000}'));

  { Em uma atualização, porta e senha são mantidas sem precisar digitar nada. }
  KeepAccess := (GetPreviousData('Port', '') <> '') and
    (SuppressibleMsgBox('O RemotePrint Server já está instalado.' + #13#10#13#10 +
      'Manter a porta e a senha atuais?' + #13#10 + '(Escolha "Não" apenas se quiser alterá-las.)',
      mbConfirmation, MB_YESNO, IDYES) = IDYES);
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'Port', Trim(ConfigPage.Values[0]));
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = ConfigPage.ID) and KeepAccess;
end;

function GetPort(Param: String): String;
begin
  Result := Trim(ConfigPage.Values[0]);
end;

function IsPlainAscii(const S: String): Boolean;
var
  I: Integer;
begin
  Result := True;
  for I := 1 to Length(S) do
    if (Ord(S[I]) < 33) or (Ord(S[I]) > 126) then Result := False;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Port: Integer;
  Password, Error: String;
begin
  Result := True;
  if CurPageID <> ConfigPage.ID then Exit;

  Port := StrToIntDef(Trim(ConfigPage.Values[0]), 0);
  Password := ConfigPage.Values[1];
  Error := '';
  if (Port < 1024) or (Port > 65535) then
    Error := 'Escolha uma porta entre 1024 e 65535.'
  else if Password <> ConfigPage.Values[2] then
    Error := 'As senhas não conferem.'
  else if (Password = '') and not FileExists(ExpandConstant('{app}\App_Data\secret-settings.json')) and not WizardSilent then
    Error := 'Defina uma senha de acesso.'
  else if (Password <> '') and ((Length(Password) < 8) or not IsPlainAscii(Password)) then
    Error := 'Use pelo menos 8 caracteres, sem espaços nem acentos.';

  if Error <> '' then
  begin
    SuppressibleMsgBox(Error, mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

function Run(const Program_, Params: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\') + Program_, Params, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
  Log(Program_ + ' terminou com ' + IntToStr(Result));
end;

function ServiceExists: Boolean;
begin
  Result := Run('sc.exe', 'query {#ServiceName}') = 0;
end;

{ Encerra a execução no logon (tarefa agendada). }
procedure StopUserInstance;
begin
  Run('schtasks.exe', '/end /tn {#ServiceName}');
  Run('taskkill.exe', '/f /im {#ServiceName}.exe');
end;

procedure DeleteUserTask;
begin
  Run('schtasks.exe', '/delete /f /tn {#ServiceName}');
end;

{ Para o serviço antes de trocar os arquivos e confirma que a porta está livre. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if ServiceExists then Run('net.exe', 'stop {#ServiceName}');
  StopUserInstance;
  if Run('WindowsPowerShell\v1.0\powershell.exe',
      '-NoProfile -Command "if (Get-NetTCPConnection -State Listen -LocalPort ' + GetPort('') +
      ' -ErrorAction SilentlyContinue) { exit 9 }"') = 9 then
    Result := 'A porta ' + GetPort('') + ' já está em uso. Feche o programa que a usa ' +
      '(por exemplo, um "dotnet run" deste projeto) ou volte e escolha outra porta.';
end;

procedure WriteSettings;
var
  Data, Password, Open: String;
  Lines: TArrayOfString;
begin
  Data := ExpandConstant('{app}\App_Data');
  ForceDirectories(Data);
  { Acesso restrito a SYSTEM, Administradores e à conta do serviço (SIDs não mudam com o idioma). }
  Run('icacls.exe', '"' + Data + '" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F *S-1-5-19:(OI)(CI)M');

  SetArrayLength(Lines, 1);
  Open := 'false';
  if WizardIsTaskSelected('openipp') then Open := 'true';
  Lines[0] := '{ "Server": { "Port": ' + GetPort('') + ' }, "Printing": { "OpenIpp": ' + Open + ' } }';
  SaveStringsToUTF8File(Data + '\local-settings.json', Lines, False);

  Password := ConfigPage.Values[1];
  if Password <> '' then
  begin
    StringChangeEx(Password, '\', '\\', True);
    StringChangeEx(Password, '"', '\"', True);
    Lines[0] := '{ "Security": { "AccessToken": "' + Password + '" } }';
    SaveStringsToUTF8File(Data + '\secret-settings.json', Lines, False);
  end;
end;

procedure ConfigureService;
var
  BinPath, Profiles, Exe: String;
begin
  Exe := ExpandConstant('{app}\{#ServiceName}.exe');
  if WizardIsTaskSelected('modoservico') then
  begin
    DeleteUserTask;
    BinPath := ' binPath= "\"' + Exe + '\"" start= auto depend= Spooler DisplayName= "{#AppName}"';
    if ServiceExists then
      Run('sc.exe', 'config {#ServiceName}' + BinPath)
    else
      Run('sc.exe', 'create {#ServiceName}' + BinPath);
    Run('sc.exe', 'config {#ServiceName} obj= "NT AUTHORITY\LocalService"');
    Run('sc.exe', 'description {#ServiceName} "Impressão pela rede local via navegador"');
    Run('sc.exe', 'failure {#ServiceName} reset= 86400 actions= restart/5000/restart/5000/restart/30000');
  end
  else if ServiceExists then
    Run('sc.exe', 'delete {#ServiceName}');

  Profiles := 'private,domain';
  if WizardIsTaskSelected('publicnet') then Profiles := 'any';
  Run('netsh.exe', 'advfirewall firewall delete rule name="{#AppName}"');
  if Run('netsh.exe', 'advfirewall firewall add rule name="{#AppName}" dir=in action=allow protocol=TCP localport=' +
      GetPort('') + ' program="' + Exe + '" remoteip=localsubnet profile=' + Profiles) <> 0 then
    SuppressibleMsgBox('Não foi possível criar a regra no firewall.', mbError, MB_OK, IDOK);

  if WizardIsTaskSelected('modoservico') then
  begin
    if Run('net.exe', 'start {#ServiceName}') <> 0 then
      SuppressibleMsgBox('O serviço não iniciou. Veja o Visualizador de Eventos > Logs do Windows > Aplicativo.',
        mbError, MB_OK, IDOK);
  end
  else if Run('WindowsPowerShell\v1.0\powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' +
      ExpandConstant('{app}\register-task.ps1') + '" -AppDir "' + ExpandConstant('{app}') + '"') <> 0 then
    SuppressibleMsgBox('Não foi possível configurar o início automático.', mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    WriteSettings;
    ConfigureService;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
    WizardForm.FinishedLabel.Caption := 'O RemotePrint Server está instalado e inicia automaticamente.' + #13#10#13#10 +
      'Neste PC: http://localhost:' + GetPort('') + #13#10 +
      'Em outros aparelhos: http://' + GetComputerNameString + '.local:' + GetPort('') +
      ' ou use o IP deste PC.';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    if ServiceExists then
    begin
      Run('net.exe', 'stop {#ServiceName}');
      Run('sc.exe', 'delete {#ServiceName}');
    end;
    StopUserInstance;
    DeleteUserTask;
    Run('netsh.exe', 'advfirewall firewall delete rule name="{#AppName}"');
  end;
end;
