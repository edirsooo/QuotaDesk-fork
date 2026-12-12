# QuotaDesk para Linux: o que o instalar.sh e o desinstalar.sh têm em comum. Não é para rodar sozinho.
#
# Regra única: só sai do disco o que é comprovadamente do pacote, pelo caminho, pelo tipo (arquivo comum ou atalho
# simbólico) e pelo conteúdo (SHA-256 ou alvo do atalho). O resto fica, e o script diz onde. Nada é apagado em bloco.
#   <app>/.quotadesk-manifesto   os arquivos desta versão (veio no pacote): "f <sha256> <caminho>" e "fim <sha256>"
#   <app>/.quotadesk-atalhos     o que foi posto fora da pasta do app: atalho do menu, ícone e comando
#   conhecidos-*.txt             os arquivos das versões que não gravavam manifesto (só no pacote)
#   .quotadesk-novo.XXXXXX       versão nova em preparo    .quotadesk-saindo.XXXXXX  versão antiga em troca

MANIFESTO=.quotadesk-manifesto
REGISTRO=.quotadesk-atalhos

normalizar_caminho() { (printf '%s\n' "$1" | sed -e 's|//*|/|g' -e 's|/$||' -e 's|^$|/|') 9>&-; }
validar_dir_base() {   # $1 nome da variável, $2 valor
  case "$2" in *'
'*) echo "$1 tem uma quebra de linha: este script não trabalha com ela. Nada foi mexido." >&2; exit 1 ;; esac
  case "$2" in /*) ;; *) echo "$1 precisa ser um caminho absoluto (valor atual: '$2'). Nada foi mexido." >&2; exit 1 ;; esac
  norm=$(normalizar_caminho "$2")
  if [ "$norm" = / ]; then
    echo "$1 não pode ser '/'. Nada foi mexido." >&2
    exit 1
  fi
  printf '%s\n' "$norm"
}
if [ -z "${HOME:-}" ]; then
  echo "A variável HOME está vazia ou não foi definida. Nada foi mexido." >&2
  exit 1
fi
HOME=$(validar_dir_base HOME "$HOME") || exit 1
if [ -n "${XDG_DATA_HOME:-}" ]; then
  dados=$(validar_dir_base XDG_DATA_HOME "$XDG_DATA_HOME") || exit 1
else
  dados="$HOME/.local/share"
fi
if [ -n "${XDG_CONFIG_HOME:-}" ]; then
  config=$(validar_dir_base XDG_CONFIG_HOME "$XDG_CONFIG_HOME") || exit 1
else
  config="$HOME/.config"
fi
destino="$dados/quotadesk"
programa="$destino/QuotaDesk"
comando="$HOME/.local/bin/quotadesk"
atalho="$dados/applications/quotadesk.desktop"
icone="$dados/icons/hicolor/256x256/apps/quotadesk.png"
partida="$config/autostart/quotadesk.desktop"

existe() { [ -e "$1" ] || [ -L "$1" ]; }
comum() { [ -f "$1" ] && [ ! -L "$1" ]; }
soma() { (sha256sum < "$1" 2>/dev/null | cut -c1-64) 9>&-; }
# Muda de nome sem nunca pôr "dentro" de uma pasta que já exista com o nome novo.
mover() { if existe "$2"; then return 1; fi; mv -- "$1" "$2" 9>&-; }

app_aberto() { command -v pgrep >/dev/null 2>&1 && pgrep -u "$(id -u 9>&-)" -x QuotaDesk >/dev/null 2>&1 9>&-; }

# Um instalador ou desinstalador por vez. A trava é da própria pasta de dados e some com o processo.
travar() {
  exec 9< "$dados"
  if command -v flock >/dev/null 2>&1 && ! flock -n 9; then
    echo "Outro instalador do QuotaDesk está rodando. Espere ele terminar e rode de novo." >&2
    exit 1
  fi
}
grep() { command grep "$@" 9>&-; }

# Um manifesto ou registro só vale inteiro: a última linha é a soma das anteriores (cópia pela metade ou mexida não vale).
fechar_lista() { soma_lista=$(soma "$1"); printf 'fim %s\n' "$soma_lista" >> "$1"; }
lista_integra() {
  comum "$1" || return 1
  [ "$(sed -n '$s/^fim //p' "$1" 9>&-)" = "$( (sed '$d' "$1" | sha256sum | cut -c1-64) 9>&-)" ]
}

# Pasta temporária desta execução (as listas reunidas).
abrir_rascunho() {
  rascunho=$(mktemp -d "${TMPDIR:-/tmp}/quotadesk.XXXXXX" 9>&-)
  lista="$rascunho/lista"
  (cat "$aqui/$MANIFESTO" "$aqui"/conhecidos-*.txt 2>/dev/null | grep '^f ' > "$lista") 9>&- || true
}
fechar_rascunho() {
  rm -f -- "$rascunho/lista" "$rascunho/junta" "$rascunho/itens" "$rascunho/pastas" 9>&-
  rmdir -- "$rascunho" 2>/dev/null 9>&- || true
}

# O caminho fica dentro da pasta, e nenhuma parte dele é um atalho simbólico que leve para fora?
dentro() {
  case "/$2/" in *//* | */../* | */./*) return 1 ;; esac
  parte=$1
  resto=$2
  while :; do
    case "$resto" in */*) parte="$parte/${resto%%/*}"; resto=${resto#*/} ;; *) return 0 ;; esac
    if [ -L "$parte" ] || [ ! -d "$parte" ]; then return 1; fi
  done
}

# Tira da pasta $1 só o que está numa lista, com o mesmo tipo e o mesmo conteúdo. Pasta só sai se ficou vazia.
tirar_nossos() {
  if [ -L "$1" ] || [ ! -d "$1" ]; then return 0; fi
  cat "$lista" > "$rascunho/junta" 9>&- || return 0
  if lista_integra "$1/$MANIFESTO"; then grep '^f ' "$1/$MANIFESTO" >> "$rascunho/junta" || true; fi
  (cut -d' ' -f3- "$rascunho/junta" | LC_ALL=C sort -u > "$rascunho/itens") 9>&-
  while IFS= read -r item; do
    dentro "$1" "$item" || continue
    comum "$1/$item" || continue
    if grep -Fxq -e "f $(soma "$1/$item") $item" "$rascunho/junta"; then rm -f -- "$1/$item" 9>&-; fi
  done < "$rascunho/itens"
  # Todas as pastas de cada caminho, da mais funda para a mais rasa.
  (awk '{ while (sub(/\/[^\/]*$/, "")) print }' "$rascunho/itens" | LC_ALL=C sort -ru > "$rascunho/pastas") 9>&-
  while IFS= read -r item; do
    if dentro "$1" "$item" && [ ! -L "$1/$item" ]; then rmdir -- "$1/$item" 2>/dev/null 9>&- || true; fi
  done < "$rascunho/pastas"
  # O manifesto e o registro saem por último: interrompido antes, a próxima execução continua de onde parou.
  if lista_integra "$1/$REGISTRO"; then rm -f -- "$1/$REGISTRO" 9>&-; fi
  if lista_integra "$1/$MANIFESTO"; then rm -f -- "$1/$MANIFESTO" 9>&-; fi
}

# O que ficou numa pasta (arquivos, atalhos e pastas vazias), até 15 linhas.
mostrar_resto() {
  restou=$( (cd "$1" && find . ! -name . \( ! -type d -o -empty \) 2>/dev/null | sed 's|^\./||') 9>&-) || restou=
  (printf '%s\n' "$restou" | sed -n '1,15s/^/  /p') 9>&-
  total=$( (printf '%s\n' "$restou" | wc -l) 9>&-)
  if [ "$total" -gt 15 ]; then echo "  ... e mais $((total - 15))"; fi
}

nome_livre() {   # um quotadesk.anterior-AAAAMMDD-HHMMSS que ainda não exista
  carimbo=$(date +%Y%m%d-%H%M%S 9>&-)
  livre="$destino.anterior-$carimbo"
  n=1
  while existe "$livre"; do n=$((n + 1)); livre="$destino.anterior-$carimbo-$n"; done
  printf '%s\n' "$livre"
}

# Termina a saída da versão antiga: o que é do pacote é tirado; se sobrar algo, a sobra fica guardada e é mostrada.
encerrar_saida() {   # $1 = a pasta .quotadesk-saindo.XXXXXX
  if existe "$1/app"; then
    tirar_nossos "$1/app"
    if [ -L "$1/app" ] || ! rmdir -- "$1/app" 2>/dev/null 9>&-; then
      guardada=$(nome_livre)
      if ! mover "$1/app" "$guardada"; then guardada="$1/app"; fi
      echo
      echo "Na pasta da versão anterior havia coisas que não são do pacote, ou que foram alteradas. Isso NÃO foi apagado."
      echo "Está em: $guardada"
      if [ ! -L "$guardada" ] && [ -d "$guardada" ]; then mostrar_resto "$guardada"; fi
      echo "Pegue o que for seu e apague essa pasta quando quiser."
    fi
  fi
  rmdir -- "$1" 2>/dev/null 9>&- || true
}

tirar_se() {   # $1 arquivo, $2 tipo no registro, $3 registro
  if comum "$1" && lista_integra "$3" && grep -Fxq -e "$2 $(soma "$1")" "$3"; then rm -f -- "$1" 9>&-; fi
}
# Uma versão em preparo que não chegou a entrar (.quotadesk-novo.XXXXXX).
encerrar_novo() {
  for registro_lido in "$1/app/$REGISTRO" "$destino/$REGISTRO"; do
    tirar_se "$1/atalho" atalho "$registro_lido"
    tirar_se "$1/icone" icone "$registro_lido"
  done
  # Cortada antes de o registro existir: o atalho e o ícone preparados são iguais aos que este pacote prepara.
  if comum "$1/atalho" && [ "$(soma "$1/atalho")" = "$( (gerar_atalho "$(exec_citado "$programa")" "$(valor_texto "$icone")" | sha256sum | cut -c1-64) 9>&-)" ]; then rm -f -- "$1/atalho" 9>&-; fi
  if comum "$1/icone" && grep -Fxq -e "f $(soma "$1/icone") quotadesk.png" "$lista"; then rm -f -- "$1/icone" 9>&-; fi
  tirar_nossos "$1/app"
  if [ -d "$1/app" ] && [ ! -L "$1/app" ]; then rmdir -- "$1/app" 2>/dev/null 9>&- || true; fi
  if ! rmdir -- "$1" 2>/dev/null 9>&- && existe "$1"; then
    echo "Ficou um resto de instalação interrompida, com arquivos pela metade ou que não são do pacote: $1"
  fi
}

# Uma execução anterior foi cortada (queda de luz, kill -9)? Primeiro volta a versão que estava saindo, se a nova não
# chegou a entrar; depois arruma o que ficou.
recuperar() {
  for pasta in "$dados"/.quotadesk-saindo.*; do
    if [ -L "$pasta" ] || [ ! -d "$pasta" ]; then continue; fi
    if ! existe "$destino" && existe "$pasta/app"; then
      mover "$pasta/app" "$destino"
      echo "Uma troca de versão tinha sido interrompida: a versão anterior voltou para o lugar."
    fi
    encerrar_saida "$pasta"
  done
  for pasta in "$dados"/.quotadesk-novo.*; do
    if [ -L "$pasta" ] || [ ! -d "$pasta" ]; then continue; fi
    encerrar_novo "$pasta"
  done
}

# Um valor de arquivo .desktop tem duas camadas (especificação Desktop Entry): a regra de aspas do Exec (\ antes de
# \ " ` $) e, por cima dela, a regra geral de texto, em que toda barra invertida é dobrada. O % é dobrado no Exec.
exec_citado() { (printf '%s' "$1" | sed -e 's/[\\"`$]/\\&/g' -e 's/\\/\\\\/g' -e 's/%/%%/g') 9>&-; }
exec_antigo() { (printf '%s' "$1" | sed -e 's/[\\"`$]/\\&/g' -e 's/%/%%/g') 9>&-; }   # até 01/12/2026: só a primeira camada
valor_texto() { (printf '%s' "$1" | sed -e 's/\\/\\\\/g') 9>&-; }
gerar_atalho() {   # $1 valor do Exec entre as aspas, $2 valor do Icon
  while IFS= read -r linha || [ -n "$linha" ]; do
    case "$linha" in
      Exec=*) printf 'Exec="%s"\n' "$1" ;;
      Icon=*) printf 'Icon=%s\n' "$2" ;;
      *) printf '%s\n' "$linha" ;;
    esac
  done < "$aqui/quotadesk.desktop"
}

# Quem pôs estes três foi o QuotaDesk? Pelo registro; sem ele (versões antigas), pelo conteúdo que elas gravavam.
no_registro() { lista_integra "$destino/$REGISTRO" && grep -Fxq -e "$1" "$destino/$REGISTRO"; }
atalho_nosso() {
  comum "$atalho" || return 1
  s=$(soma "$atalho")
  no_registro "atalho $s" && return 0
  [ "$s" = "$( (gerar_atalho "$(exec_citado "$programa")" "$(valor_texto "$icone")" | sha256sum | cut -c1-64) 9>&-)" ] && return 0
  [ "$s" = "$( (gerar_atalho "$(exec_antigo "$programa")" "$icone" | sha256sum | cut -c1-64) 9>&-)" ]
}
icone_nosso() {
  comum "$icone" || return 1
  s=$(soma "$icone")
  no_registro "icone $s" || grep -Fxq -e "f $s quotadesk.png" "$lista"
}
# Um atalho de comando só é nosso quando o instalador o registrou na pasta do app, ou (versão 0.11.0 sem registro nem
# manifesto) quando o alvo é um executável QuotaDesk conhecido. Só o nome do alvo não basta.
comando_nosso() {
  [ -L "$comando" ] || return 1
  alvo=$(readlink "$comando" 9>&-) || return 1
  case "$alvo" in /*) alvo_norm=$(normalizar_caminho "$alvo") ;; *) return 1 ;; esac
  if [ "${1:-}" = so-este ]; then
    [ "$alvo_norm" = "$programa" ] || return 1
  elif [ "$alvo_norm" != "$programa" ]; then
    case "$alvo_norm" in */quotadesk/QuotaDesk) ;; *) return 1 ;; esac
  fi
  pasta_alvo=${alvo_norm%/QuotaDesk}
  if [ -L "$pasta_alvo" ] || [ ! -d "$pasta_alvo" ]; then return 1; fi
  registro_lido="$pasta_alvo/$REGISTRO"
  manifesto_lido="$pasta_alvo/$MANIFESTO"
  if existe "$registro_lido" || existe "$manifesto_lido"; then
    lista_integra "$registro_lido" || return 1
    grep -Fxq -e "comando $alvo" "$registro_lido" || grep -Fxq -e "comando $alvo_norm" "$registro_lido"
    return
  fi
  comum "$alvo_norm" && grep -Fxq -e "f $(soma "$alvo_norm") QuotaDesk" "$lista"
}

# O arquivo de início automático é gravado pelo próprio app. Só é dele se cada linha é uma das que o app escreve.
partida_nossa() {
  comum "$partida" || return 1
  achou=nao
  partida_novo="Exec=\"$(exec_citado "$programa")\" --oculto"
  partida_velho="Exec=\"$(exec_antigo "$programa")\" --oculto"
  partida_icone="Icon=$(valor_texto "$destino/quotadesk.png")"
  while IFS= read -r linha || [ -n "$linha" ]; do
    case "$linha" in
      "$partida_novo" | "$partida_velho") achou=sim ;;
      '[Desktop Entry]' | Type=Application | Name=QuotaDesk | 'Comment=Monitor de cotas de IA') ;;
      Icon=quotadesk | "Icon=$destino/quotadesk.png" | "$partida_icone") ;;
      Terminal=false | 'Categories=Utility;' | X-GNOME-Autostart-enabled=true | '') ;;
      *) return 1 ;;
    esac
  done < "$partida"
  [ "$achou" = sim ]
}
