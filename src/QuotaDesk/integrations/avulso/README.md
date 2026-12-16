# Habblaud avulso com a sala OpenBot

Opção para quem deseja acompanhar os agentes pelo navegador local. A Central injeta sua própria integração. A janela avulsa usa o mesmo arquivo de atividade e não depende da Central aberta.

## Preparação

1. Configure o [coletor opcional do OpenBot](../OpenBot.md). Ele precisa rodar com o mesmo usuário local do Habblaud. Se ele parar, a sala desaparece em até 45 segundos.
2. Use **uma cópia separada** do código do [Habblaud 1.0.3](https://github.com/marmottajr/habblaud/tree/faa1a012b5fbf632c66dc6801c5383e53a542406). Preserve sua instalação original. O adaptador altera duas fontes da cópia e acrescenta dois arquivos. Confira que a porta 4747 está livre.
3. Use Python 3 e Node.js compatível com o projeto (22.12 ou posterior). Na raiz do código-fonte público do QuotaDesk, rode os comandos abaixo em um terminal POSIX. Substitua o diretório de exemplo pela pasta da sua cópia do Habblaud.

```sh
ADAPTADOR="$PWD/src/QuotaDesk/integrations/avulso"
cd "$HOME/habblaud-local"
python3 "$ADAPTADOR/adaptar.py" .
npm ci
npm run typecheck
npm run build
node "$ADAPTADOR/iniciar.mjs"
```

Para abrir de novo basta o último comando na pasta da cópia, com a variável `ADAPTADOR` definida. Em uma distribuição com a pasta `integrations` na raiz do projeto, ajuste o caminho do adaptador para `$PWD/integrations/avulso`.

## Verificação e reversão

Abra [o escritório local](http://127.0.0.1:4747/). O Habblaud mantém a leitura local das fontes de atividade do computador. Dê alguns segundos para o carregamento da sala OpenBot. A integração só acrescenta agentes à visualização no navegador. O servidor filtra os campos e não acrescenta o feed ao histórico ou ao fluxo normal de snapshots.

Esta cópia é dedicada à leitura. Ela exige a interface de rede local em modo de produção, sem servidor remoto, World, terminal, envio de mensagens, novas sessões, linha do tempo ou consulta de atualizações. Requisições de escrita são recusadas. Não exponha a porta por proxy ou túnel. Qualquer pessoa que tenha acesso ao navegador do computador poderá ver a atividade local.

Para voltar à instalação original, encerre o processo com Ctrl+C e use a cópia anterior. Se desejar, pare também a tarefa do coletor.
