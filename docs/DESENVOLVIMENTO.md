# RemotePrint Server — guia de desenvolvimento

Guia de instalação e uso: [README](../README.md).

Servidor web de impressão para Windows 10/11. Mac, Linux e celulares abrem a página pelo navegador e enviam PDF, PNG ou JPEG para a impressora ligada ao PC. Não usa compartilhamento SMB.

## Arquitetura

```
Navegador ──HTTP──> Kestrel
  ErrorHandling → LocalNetwork (IP + Origin + cabeçalhos) → arquivos estáticos
  → limite por IP → token → endpoints
POST /api/print → valida → grava em App_Data/temp → fila (Channel, 1 consumidor)
                                                     ├─ PDF    → SumatraPDF  ─┐
                                                     └─ Imagem → PrintDocument ┴→ Spooler do Windows
```

| Endpoint | Token | Função |
|---|---|---|
| `GET /api/health` | não | Situação do servidor e limites |
| `GET /api/printers` | sim | Impressoras instaladas e padrão |
| `POST /api/print` | sim | `file`, `printerName`, `copies` |
| `POST /api/preview` | sim | PDF convertido de um `.doc`/`.docx` |
| `GET /api/queue?printer=` | sim | Trabalhos recentes e fila do Windows |
| `GET /api/jobs/{id}` | sim | `queued`, `processing`, `submitted`, `failed` |

O token vai no cabeçalho `X-Access-Token`. `submitted` quer dizer que o **spooler** aceitou o documento; não confirma que o papel saiu.

`POST /api/print` espera até 30 s pelo resultado (`200` ou `502`). Se demorar mais, responde `202` com o `jobId`.

## 1. Instalar o .NET 8 SDK

```powershell
winget install Microsoft.DotNet.SDK.8
```

Confira com `dotnet --list-runtimes`: precisa aparecer `Microsoft.AspNetCore.App 8.x`. Um SDK mais novo compila o projeto, mas **não** traz o runtime 8.

## 2. Instalar o driver da EPSON L3210

Baixe o driver em <https://epson.com.br/suporte> (busque "L3210"), instale, conecte por USB e imprima a página de teste do Windows. Confira o nome exato:

```powershell
Get-Printer | Select-Object Name
```

Se o nome for diferente de `EPSON L3210 Series`, ajuste `Printing:DefaultPrinter` no `appsettings.json`.

## 3. Instalar o SumatraPDF (necessário para PDF)

```powershell
winget install SumatraPDF.SumatraPDF
```

Ou baixe a versão portátil em <https://www.sumatrapdfreader.org> e salve como `C:\Tools\SumatraPDF.exe`. O servidor procura no caminho de `Printing:SumatraPdfPath`, depois em `%LOCALAPPDATA%\SumatraPDF` e `Arquivos de Programas\SumatraPDF`. No JSON, escreva as barras duplicadas (`C:\\Tools\\SumatraPDF.exe`).

## 4 a 6. Restaurar, compilar e executar

Na pasta do projeto:

```powershell
dotnet restore
```

```powershell
dotnet build
```

```powershell
dotnet run
```

O console mostra os endereços da rede. Abra <http://localhost:5000>.

**Token:** com `Security:AccessToken` vazio, um token aleatório é criado em `App_Data\access-token.txt` na primeira execução.

```powershell
Get-Content App_Data\access-token.txt
```

Para escolher o seu sem gravá-lo em arquivo do projeto, defina a variável de ambiente antes de iniciar:

```powershell
$env:Security__AccessToken = 'troque-por-uma-senha-longa'
```

## 7. Descobrir o IP do Windows

```powershell
Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' } | Select-Object InterfaceAlias, IPAddress
```

Vale a pena reservar esse IP no roteador para ele não mudar.

## 8. Liberar a porta 5000 no Firewall

PowerShell **como administrador**. A regra vale só para redes marcadas como Privadas e só para a sub-rede local:

```powershell
New-NetFirewallRule -DisplayName "RemotePrint Server" -Direction Inbound -Action Allow -Protocol TCP -LocalPort 5000 -Profile Private -RemoteAddress LocalSubnet
```

## 9 e 10. Acessar pelo Mac e enviar um PDF de teste

1. Mac e PC na mesma rede (a rede de convidados costuma isolar os aparelhos).
2. No Safari, abra `http://IP-DO-WINDOWS:5000` e digite o token.
3. Arraste um PDF de uma página, escolha a EPSON, 1 cópia, **Imprimir Documento**.
4. Confira a folha. Depois repita com uma foto JPEG e com 2 cópias.

Pelo Terminal do Mac:

```bash
curl -H "X-Access-Token: SEU_TOKEN" -F "file=@teste.pdf" -F "printerName=EPSON L3210 Series" -F "copies=1" http://IP-DO-WINDOWS:5000/api/print
```

## 11. Problemas comuns

| Sintoma | O que verificar |
|---|---|
| Não abre em outro aparelho | Regra de firewall; rede como Privada (`Get-NetConnectionProfile`); IP correto; PC sem suspensão |
| "Acesso permitido apenas pela rede local" | VPN no cliente. Inclua a faixa em `Security:AllowedNetworks` |
| "SumatraPDF não encontrado" | Passo 3 e o caminho no `appsettings.json` |
| "Enviado", mas nada imprime | Fila do Windows, cabo USB, papel, tinta, impressora pausada |
| Tempo limite | Impressoras como "Microsoft Print to PDF", OneNote e Fax abrem uma janela **no servidor**; não use para impressão remota |
| Impressora não aparece | O servidor vê as impressoras do usuário que o executa. `Get-Service Spooler` |
| "Muitas requisições" | Aguarde 1 minuto ou ajuste `RateLimit` |
| Porta em uso | Mude `Server:Port` e a regra de firewall |
| `You must install or update .NET` | Falta o runtime ASP.NET Core 8 (passo 1) ou use a versão publicada |

## Publicar para outro computador

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -o publish
```

Copie a pasta `publish` inteira para o outro PC (não precisa instalar .NET), instale o driver e o SumatraPDF e execute `RemotePrintServer.exe`. Libere a porta no firewall. Não copie a sua pasta `App_Data`: cada servidor cria o próprio token.

## Instalador (serviço do Windows)

Gerar o instalador, na máquina de desenvolvimento (precisa do SDK, do SumatraPDF e do Inno Setup: `winget install JRSoftware.InnoSetup`):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1
```

O resultado é `dist\RemotePrintSetup-<versão>.exe`, que já leva o .NET e o SumatraPDF (GPLv3, <https://www.sumatrapdfreader.org>). No PC de destino, instale o driver da impressora e execute o instalador como administrador. Ele:

- pede a **porta** e a **senha de acesso** (é ela que a tela pede; o arquivo `access-token.txt` só vale para quem roda com `dotnet run` sem senha configurada);
- cria o serviço `RemotePrintServer`, com início automático;
- libera no firewall só essa porta, só para este aplicativo e só para a sub-rede local;
- cria atalhos que abrem a tela no navegador.

Se o Wi-Fi estiver marcado como **Público** (`Get-NetConnectionProfile`), mude-o para Privado nas Configurações ou marque a opção de redes públicas no instalador.

O serviço roda como `LocalService`, que não vê impressoras adicionadas só ao seu usuário. Se a impressora não aparecer, reinstale marcando a opção LocalSystem (mais privilégios, menos seguro).

Para trocar a porta ou a senha, execute o instalador de novo. Para remover, use "Aplicativos instalados" do Windows. Avisos e erros ficam no Visualizador de Eventos (Logs do Windows > Aplicativo).

## Tela

Aceita vários arquivos de uma vez ou acrescentados durante o envio, mostra a pré-visualização (em celulares, o PDF abre por um link) e a fila: os trabalhos deste servidor e a fila do Windows da impressora selecionada (`GET /api/queue?printer=`). Quem tem a senha vê os nomes dos documentos na fila.

## Testes

```powershell
dotnet test tests/RemotePrintServer.Tests
```

Os testes usam impressora simulada. Eles **não** comprovam a impressão física: faça o teste do passo 10.

## Segurança

- HTTP **sem TLS**: token e documentos trafegam sem criptografia. Use somente em rede local confiável e nunca redirecione a porta no roteador.
- Aceita apenas IPs privados, exige token, limita requisições e tamanho, confere a assinatura do arquivo e não habilita CORS.
- O PDF é processado pelo SumatraPDF no seu usuário: mantenha-o atualizado e compartilhe o token apenas com quem confia.
- Os logs não registram nome nem conteúdo dos documentos, nem o token.

Se o PC tiver apenas um SDK mais novo (sem o runtime ASP.NET Core 8), rode os testes com o runtime embutido:

```powershell
dotnet test tests/RemotePrintServer.Tests -r win-x64 -p:SelfContained=true
```
