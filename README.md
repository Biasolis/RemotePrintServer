# RemotePrint Server

Imprima de qualquer aparelho da sua rede (Mac, celular, tablet, Linux ou Windows) na impressora ligada a um computador Windows. Basta o navegador: nada para instalar nos outros aparelhos e sem compartilhamento SMB.

## Download

**[Baixar o instalador (RemotePrintSetup-versão.exe)](https://git.ledcloud.com.br/leonardo.biasoli/RemotePrintServer/releases)** — na versão mais recente, clique no arquivo `RemotePrintSetup-x.y.z.exe`.

## Requisitos

> **Word (.doc e .docx) exige o [LibreOffice](https://pt-br.libreoffice.org/baixe-ja/) instalado no computador servidor.** Sem ele, PDF e imagens funcionam normalmente. A formatação pode ficar um pouco diferente do Microsoft Word: confira a pré-visualização.

- Windows 10 ou 11 (64 bits) no computador ligado à impressora.
- Driver da impressora instalado e a página de teste do Windows funcionando.
- Permissão de administrador para instalar.
- Computador ligado e sem suspensão na hora de imprimir.

O instalador já traz .NET e o leitor de PDF; o LibreOffice é instalado à parte.

## Instalação

1. Instale o driver da impressora (no site do fabricante) e imprima a página de teste.
2. Baixe e execute o `RemotePrintSetup-x.y.z.exe`. O instalador não é assinado digitalmente: se o Windows avisar que o editor é desconhecido, confira se o arquivo veio do link acima e clique em **Mais informações > Executar assim mesmo**.
3. Na tela **Porta e senha**, mantenha a porta `5000` (ou escolha outra) e crie uma **senha** de pelo menos 8 caracteres, sem espaços nem acentos.
4. Nas opções:
   - **Redes públicas:** marque só se a sua rede aparecer como Pública no Windows e você não quiser mudá-la para Privada.
   - **Início automático:** mantenha **Iniciar quando eu entrar no Windows**. O modo serviço inicia sem login, mas várias impressoras recusam imprimir assim.
5. Conclua. O programa já fica rodando, sem janela.

## Início automático

O RemotePrint Server inicia sozinho quando você entra no Windows, na sua conta, e usa as suas impressoras. O computador precisa estar com a sessão iniciada (pode estar bloqueado) e sem suspensão.

Para conferir ou reiniciar, no PowerShell:

```powershell
Get-ScheduledTask RemotePrintServer
```

```powershell
Start-ScheduledTask RemotePrintServer
```

## Como usar

1. **No próprio computador:** abra o atalho **RemotePrint Server**.
2. **Em outro aparelho na mesma rede:** abra `http://IP-DO-COMPUTADOR:5000` no navegador. Para descobrir o IP, no computador da impressora:

   ```powershell
   ipconfig
   ```

   Use o "Endereço IPv4" do adaptador em uso. Vale reservar esse IP no roteador para ele não mudar.
3. Digite a senha criada na instalação (cada aparelho pede uma vez).
4. Arraste ou selecione um ou vários arquivos **PDF, PNG, JPG, DOC ou DOCX** (até 25 MB cada). Toque em um arquivo para ver a pré-visualização.
5. Escolha a impressora e a quantidade de cópias (até 10) e clique em **Imprimir**. Os arquivos são enviados na ordem da lista, e você pode adicionar outros durante o envio.
6. Acompanhe em **Fila de impressão**.

"Enviado" significa que o Windows recebeu o documento, não que o papel já saiu.

## Imprimir sem abrir o painel

O computador com a impressora passa a aparecer como impressora de rede, usando o driver IPP do próprio sistema (nada para baixar).

No painel, em **Imprimir sem abrir esta página**, copie o endereço da impressora. Depois:

- **Windows** (PowerShell como administrador):

  ```powershell
  Add-Printer -Name "RemotePrint" -IppURL "ENDERECO_DO_PAINEL"
  ```

  Ou use o script [adicionar-impressora.ps1](clients/windows/adicionar-impressora.ps1).
- **Mac** (Terminal), trocando `http://` por `ipp://`:

  ```bash
  lpadmin -p RemotePrint -E -v "ipp://IP:5000/ipp/CHAVE/IMPRESSORA" -m everywhere
  ```

  Ou use o script [adicionar-impressora.sh](clients/mac/adicionar-impressora.sh).

### Mac e Linux: um comando (sem senha)

Com a opção **imprimir sem senha** marcada no instalador, cole no Terminal, trocando `IP-DO-COMPUTADOR`:

```bash
sudo lpadmin -p RemotePrint -E -v "ipp://IP-DO-COMPUTADOR:5000/ipp/print" -m everywhere
```

> **Observação:** o comando não pede usuário nem senha do RemotePrint (o `sudo` pede a do próprio computador) e não mostra nada quando dá certo. Confira com `lpstat -v RemotePrint` e remova com `sudo lpadmin -x RemotePrint`. No Linux é preciso ter o CUPS instalado e ativo; no Linux este comando ainda não foi testado.

### Mac pela tela "Adicionar impressora" (sem senha)

Se a opção **imprimir sem senha** foi marcada no instalador: Ajustes do Sistema > Impressoras e Scanners > Adicionar > aba **IP**:

| Campo | Valor |
|---|---|
| Endereço | `IP-DO-COMPUTADOR:5000` |
| Protocolo | Internet Printing Protocol - IPP |
| Fila | `ipp/print` |
| Usar | AirPrint |

Imprime na impressora padrão. Para outra, use na fila `ipp/print/NOME-DA-IMPRESSORA` (espaços como `%20`). Com essa opção, **qualquer aparelho da rede local imprime sem senha**; para desligar, execute o instalador de novo e desmarque.

O endereço contém uma chave derivada da senha: quem o tiver pode imprimir. Trocar a senha gera outro endereço, e as impressoras precisam ser adicionadas de novo. Use o IP fixo do computador servidor.

## Problemas comuns

| Sintoma | O que fazer |
|---|---|
| Outro aparelho não abre a página | Mesma rede (rede de convidados costuma isolar); rede do Windows marcada como Privada; IP correto; computador sem suspensão |
| Senha recusada | Execute o instalador de novo e defina outra senha |
| Impressora não aparece ou "o Windows recusou o trabalho" | Confirme o driver e use o modo **Iniciar quando eu entrar no Windows** |
| "Enviado", mas não imprime | Veja papel, tinta, cabo e a fila do Windows |
| Tempo limite | Não use "Microsoft Print to PDF", OneNote ou Fax: eles abrem janelas no computador |
| "Acesso permitido apenas pela rede local" | Desligue a VPN do aparelho |
| Instalador diz que a porta está em uso | Escolha outra porta |

Erros do serviço ficam no **Visualizador de Eventos > Logs do Windows > Aplicativo**.

## Atualizar e remover

- **Atualizar:** execute o instalador novo. Quando ele perguntar se deve manter a porta e a senha atuais, responda **Sim**.
- **Remover:** Configurações > Aplicativos > Aplicativos instalados > RemotePrint Server > Desinstalar.

## Segurança

A conexão é HTTP, **sem criptografia**. Use somente em rede local de confiança e nunca redirecione a porta no roteador para a internet. Quem tem a senha pode imprimir e ver os nomes dos documentos na fila.

## Licença

Copyright (c) 2026 Leonardo Biasoli. **Todos os direitos reservados.** É permitido instalar e usar o instalador oficial; copiar, modificar, redistribuir ou vender exige autorização por escrito. Veja [LICENSE](LICENSE).

## Desenvolvimento

Compilação, testes e geração do instalador: [docs/DESENVOLVIMENTO.md](docs/DESENVOLVIMENTO.md). Componentes de terceiros: [THIRD-PARTY.md](THIRD-PARTY.md).
