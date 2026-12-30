#!/bin/sh
# Adiciona o RemotePrint Server como impressora do macOS (driverless/IPP Everywhere).
# Uso: sh adicionar-impressora.sh "ENDERECO_DO_PAINEL" [Nome]
set -eu
[ $# -ge 1 ] || { echo "Uso: sh $0 \"ENDERECO_DO_PAINEL\" [Nome]"; exit 1; }
URI=$(printf '%s' "$1" | sed 's|^http://|ipp://|')
NOME=${2:-RemotePrint}
case "$URI" in ipp://*/ipp/*) ;; *) echo "Endereco invalido. Copie o endereco completo do painel."; exit 1 ;; esac
lpadmin -p "$NOME" -E -v "$URI" -m everywhere
echo "Impressora '$NOME' adicionada. Para remover: lpadmin -x $NOME"
