#!/bin/sh
# QuotaDesk para Linux: instala para o usuário atual, sem sudo.
#   app      -> ~/.local/share/quotadesk
#   atalho   -> ~/.local/share/applications/quotadesk.desktop  (aparece no menu de aplicativos)
#   ícone    -> ~/.local/share/icons/hicolor/256x256/apps/quotadesk.png
#   comando  -> ~/.local/bin/quotadesk
# Atualizar é rodar de novo. A versão nova é preparada inteira numa pasta só desta execução e conferida (SHA-256) antes
# de trocar de lugar com a instalada. Da antiga sai só o que é comprovadamente do pacote; arquivo seu, arquivo que você
# alterou e atalho simbólico ficam guardados ao lado, e o script avisa. As regras estão no comum.sh.
# Uso: sh instalar.sh
set -eu

aqui=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [ ! -f "$aqui/comum.sh" ] || [ ! -f "$aqui/app/QuotaDesk" ] || [ ! -f "$aqui/quotadesk.desktop" ]; then
  echo "Faltam arquivos ao lado deste script. Extraia o pacote inteiro e rode de novo." >&2
  exit 1
fi
. "$aqui/comum.sh"
# GIO checks the executable path before expanding %% in Exec.
case "$programa" in
  *%*) echo "O menu do Linux pode recusar atalhos quando o caminho do QuotaDesk contém %. Use uma pasta de dados sem % no caminho (XDG_DATA_HOME) e rode o instalador de novo." >&2
       exit 1 ;;
esac
if ! command -v sha256sum >/dev/null 2>&1; then
  echo "Falta o comando sha256sum (pacote coreutils). Nada foi mexido." >&2
  exit 1
fi
if ! lista_integra "$aqui/$MANIFESTO"; then
  echo "A lista de arquivos do pacote está faltando ou incompleta. Baixe e extraia o pacote de novo. Nada foi mexido." >&2
  exit 1
fi

# O app em uso não pode ser trocado por baixo: peça para sair antes.
while read -r tipo hash item; do
  case "$tipo" in
    f) if ! dentro "$aqui/app" "$item" || ! comum "$aqui/app/$item"; then
         echo "A lista aponta para um caminho inválido. Extraia o pacote de novo." >&2
         exit 1
       fi ;;
    fim) ;;
    *) echo "Lista de arquivos inválida." >&2; exit 1 ;;
  esac
done < "$aqui/$MANIFESTO"

if app_aberto; then
  echo "O QuotaDesk está aberto. Saia dele (menu > Sair) e rode este instalador de novo." >&2
  exit 1
fi

mkdir -p "$dados"
travar
novo= saindo= rascunho= trocado=nao
# Qualquer saída antes do fim (erro, Ctrl+C) desfaz a troca pela metade e tira só o que esta execução preparou.
ao_sair() {
  codigo=$?
  trap - EXIT
  trap '' INT TERM HUP
  set +e
  if [ -n "$saindo" ] && [ "$trocado" = nao ]; then
    if existe "$saindo/app"; then mover "$saindo/app" "$destino"; fi
    rmdir -- "$saindo" 2>/dev/null 9>&-
  fi
  if [ -n "$novo" ] && [ -d "$novo" ]; then
    # A pasta nasceu nesta execução (mktemp -d): o arquivo copiado pela metade, com nome do pacote, também é nosso.
    if [ -d "$novo/app" ]; then
      while read -r tipo certo item; do
        if [ "$tipo" = f ] && comum "$novo/app/$item"; then rm -f -- "$novo/app/$item" 9>&-; fi
      done < "$aqui/$MANIFESTO"
      rm -f -- "$novo/app/$MANIFESTO" "$novo/app/$REGISTRO" 9>&-
      tirar_nossos "$novo/app"
      rmdir -- "$novo/app" 2>/dev/null 9>&-
    fi
    rm -f -- "$novo/atalho" "$novo/icone" 9>&-
    rmdir -- "$novo" 2>/dev/null 9>&- || echo "Ficou para trás, para você conferir: $novo" >&2
  fi
  if [ -n "$rascunho" ]; then fechar_rascunho; fi
  exit "$codigo"
}
trap ao_sair EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP

abrir_rascunho
recuperar
mkdir -p "$dados/applications" "$dados/icons/hicolor/256x256/apps" "$HOME/.local/bin" 9>&-

falhou() {
  echo "$1" >&2
  echo "Nada foi trocado: se havia um QuotaDesk instalado, ele continua como estava." >&2
  exit 1
}
sem_copia="A cópia do app não terminou (disco cheio ou sem permissão em $dados?)."

# 1. A versão nova, arquivo por arquivo do manifesto, numa pasta que só esta execução conhece, e conferida.
novo=$(mktemp -d "$dados/.quotadesk-novo.XXXXXX" 9>&-) || falhou "$sem_copia"
mkdir "$novo/app" 9>&- || falhou "$sem_copia"
cp "$aqui/$MANIFESTO" "$novo/app/$MANIFESTO" 9>&- || falhou "$sem_copia"
while read -r tipo certo item; do
  [ "$tipo" = f ] || continue
  case "$item" in */*) mkdir -p "$novo/app/${item%/*}" 9>&- || falhou "$sem_copia" ;; esac
  cp "$aqui/app/$item" "$novo/app/$item" 9>&- || falhou "$sem_copia"
  if [ "$(soma "$novo/app/$item")" != "$certo" ]; then
    falhou "O arquivo app/$item não é o que saiu do pacote (download ou cópia com defeito, ou arquivo alterado)."
  fi
done < "$aqui/$MANIFESTO"
chmod 755 "$novo/app/QuotaDesk" 9>&- || falhou "$sem_copia"
gerar_atalho "$(exec_citado "$programa")" "$(valor_texto "$icone")" > "$novo/atalho" || falhou "$sem_copia"
cp "$novo/app/quotadesk.png" "$novo/icone" 9>&- || falhou "$sem_copia"

# De quem são o atalho, o ícone e o comando que já existem? (olhado antes da troca, com o registro da versão antiga)
por_atalho=nao; por_icone=nao; por_comando=nao
if ! existe "$atalho" || atalho_nosso; then por_atalho=sim; fi
if ! existe "$icone" || icone_nosso; then por_icone=sim; fi
if ! existe "$comando" || comando_nosso; then por_comando=sim; fi

# O registro já entra junto com o app (só com o que este instalador realmente põe), para uma parada no meio não perder a posse.
(
  {
    if lista_integra "$destino/$REGISTRO"; then
      sed '$d' "$destino/$REGISTRO" | while IFS= read -r linha_reg; do
        case "$linha_reg" in
          'atalho '*) if [ "$por_atalho" = sim ]; then printf '%s\n' "$linha_reg"; fi ;;
          'icone '*) if [ "$por_icone" = sim ]; then printf '%s\n' "$linha_reg"; fi ;;
          'comando '*) if [ "$por_comando" = sim ]; then printf '%s\n' "$linha_reg"; fi ;;
          *) printf '%s\n' "$linha_reg" ;;
        esac
      done
    fi
    if [ "$por_atalho" = sim ]; then printf 'atalho %s\n' "$(soma "$novo/atalho")"; fi
    if [ "$por_icone" = sim ]; then printf 'icone %s\n' "$(soma "$novo/icone")"; fi
    if [ "$por_comando" = sim ]; then printf 'comando %s\n' "$programa"; fi
  } | LC_ALL=C sort -u > "$novo/app/$REGISTRO"
) 9>&- || falhou "$sem_copia"
fechar_lista "$novo/app/$REGISTRO" || falhou "$sem_copia"
sync 9>&- || true

# 2. A troca. A versão instalada sai do caminho e só então a nova entra; se a nova não entrar, a antiga volta (ao_sair).
if existe "$destino"; then
  saindo=$(mktemp -d "$dados/.quotadesk-saindo.XXXXXX" 9>&-) || falhou "$sem_copia"
  mover "$destino" "$saindo/app" || falhou "Não consegui tirar a versão antiga do lugar."
fi
mover "$novo/app" "$destino" || falhou "Não consegui pôr a versão nova no lugar."
trocado=sim

# 3. Atalho do menu, ícone e comando: só onde não há nada ou o que há é nosso.
if [ "$por_atalho" = sim ]; then chmod 644 "$novo/atalho" 9>&-; mv -f -- "$novo/atalho" "$atalho" 9>&-; fi
if [ "$por_icone" = sim ]; then chmod 644 "$novo/icone" 9>&-; mv -f -- "$novo/icone" "$icone" 9>&-; fi
if [ "$por_comando" = sim ]; then ln -sfn "$programa" "$comando" 9>&-; fi
if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database "$dados/applications" >/dev/null 2>&1 9>&- || true; fi

echo "QuotaDesk instalado em $destino"
echo "Abra pelo menu de aplicativos (QuotaDesk) ou rode: $programa"

# 4. A versão antiga: sai o que é do pacote; o resto fica guardado.
if [ -n "$saindo" ]; then encerrar_saida "$saindo"; fi

if [ "$por_atalho" = nao ]; then
  echo
  echo "O atalho $atalho foi alterado ou não é deste app: não mexi nele. Confira se ele abre $programa"
fi
if [ "$por_icone" = nao ]; then
  echo
  echo "O ícone $icone foi alterado ou não é deste app: não mexi nele."
fi
if [ "$por_comando" = nao ]; then
  echo
  echo "Já existe um $comando que não é deste app: não mexi nele."
  echo "Por isso o comando 'quotadesk' no terminal não foi criado; use o menu ou o caminho acima."
fi
# O instalador antigo usava uma pasta de nome fixo; não dá para saber quem pôs o que há nela.
if existe "$destino.novo"; then
  echo
  echo "Existe uma $destino.novo (pode ser resto de um instalador antigo): não mexi nela. Confira e apague se não for sua."
fi

# O .NET precisa da biblioteca ICU do sistema (datas e textos em português).
if command -v ldconfig >/dev/null 2>&1 && ! (ldconfig -p 2>/dev/null | grep -q 'libicuuc') 9>&-; then
  echo
  echo "ATENÇÃO: a biblioteca ICU não foi encontrada; sem ela o app não abre. Instale:"
  echo "  Debian/Ubuntu/Mint:  sudo apt install libicu-dev   (ou o pacote libicuNN da sua versão)"
  echo "  Fedora:              sudo dnf install libicu"
  echo "  Arch:                sudo pacman -S icu"
fi
if [ "$por_comando" = sim ]; then
  case ":$PATH:" in *":$HOME/.local/bin:"*) ;; *) echo "(Para usar o comando 'quotadesk' no terminal, ponha ~/.local/bin no PATH.)" ;; esac
fi
