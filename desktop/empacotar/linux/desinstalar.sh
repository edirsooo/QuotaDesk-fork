#!/bin/sh
# QuotaDesk para Linux: tira o que o instalar.sh pôs (app, atalho, ícone, comando) e o início automático que o app gravou.
# Só sai o que é comprovadamente do QuotaDesk; arquivo seu, arquivo alterado e atalho para outro lugar ficam, e o script
# avisa. Os dados (~/.local/share/AIUsageMonitor) e os ajustes do Claude Code não são tocados.
# Uso: sh desinstalar.sh   (na pasta do pacote, com os outros arquivos ao lado)
set -eu

aqui=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [ ! -f "$aqui/comum.sh" ] || [ ! -f "$aqui/quotadesk.desktop" ]; then
  echo "Faltam arquivos ao lado deste script. Extraia o pacote inteiro e rode de novo." >&2
  exit 1
fi
. "$aqui/comum.sh"
if ! command -v sha256sum >/dev/null 2>&1; then
  echo "Falta o comando sha256sum (pacote coreutils). Nada foi mexido." >&2
  exit 1
fi
if app_aberto; then
  echo "O QuotaDesk está aberto. Saia dele (menu > Sair) e rode de novo." >&2
  exit 1
fi
if [ ! -d "$dados" ]; then echo "Não há QuotaDesk instalado em $dados."; exit 0; fi
travar
rascunho=
trap 'if [ -n "$rascunho" ]; then fechar_rascunho; fi' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP
abrir_rascunho
recuperar

# O registro do que é nosso mora na pasta do app: primeiro o que está fora dela.
ficou() { echo "$1 foi alterado ou não é deste app: não foi tocado."; }
if comando_nosso so-este; then rm -f -- "$comando" 9>&-; elif existe "$comando"; then echo "$comando aponta para outro lugar e não foi tocado."; fi
if atalho_nosso; then rm -f -- "$atalho" 9>&-; elif existe "$atalho"; then ficou "$atalho"; fi
if icone_nosso; then rm -f -- "$icone" 9>&-; elif existe "$icone"; then ficou "$icone"; fi
if partida_nossa; then rm -f -- "$partida" 9>&-; elif existe "$partida"; then ficou "$partida"; fi

if [ -L "$destino" ]; then
  echo "$destino é um atalho para outra pasta: não foi tocado, nem o que há nela."
elif [ -d "$destino" ]; then
  tirar_nossos "$destino"
  if ! rmdir -- "$destino" 2>/dev/null 9>&-; then
    echo "Em $destino ficaram coisas que não são do pacote, ou que foram alteradas. Isso NÃO foi apagado:"
    mostrar_resto "$destino"
    echo "Pegue o que for seu e apague essa pasta quando quiser."
  fi
elif existe "$destino"; then
  ficou "$destino"
fi
echo "QuotaDesk removido. Se o Claude Code estava conectado, a linha \"statusLine\" de ~/.claude/settings.json"
echo "ainda aponta para o script do QuotaDesk: apague essa entrada ou restaure a cópia settings.json.quotadesk-*."
# Pastas de versões anteriores que o instalar.sh guardou (tinham arquivos que não eram do pacote): ficam para você.
for pasta in "$destino".anterior-* "$destino".novo; do
  if existe "$pasta"; then echo "Ficou guardada, para você conferir e apagar: $pasta"; fi
done
