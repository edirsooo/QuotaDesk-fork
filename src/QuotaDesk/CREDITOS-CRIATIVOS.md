# Créditos criativos no QuotaDesk 0.4

O personagem Criativos reúne Magnific e Higgsfield. A roda do mouse troca o serviço; um clique nas metades do cartão também alterna quando há uma barra disponível. O botão direito abre conexão e configuração. Sem dados, o clique abre a mesma janela. O menu da bandeja oferece **Créditos criativos · conectar e configurar**.

## Conectar

Selecione o serviço e clique em **Conectar conta**. Entre na conta pelo navegador e autorize o QuotaDesk. Cada conta precisa de uma autorização própria; a conexão do Codex ou do Claude não é copiada. O aplicativo consulta apenas a ferramenta de saldo, sem gerar conteúdo. As credenciais ficam protegidas por DPAPI para o usuário atual do Windows. Desconectar remove a autorização local; para revogar o acesso no serviço, use as configurações da própria conta.

O saldo consultado corresponde à conta/workspace selecionado pelo serviço. A versão inicial não oferece um seletor de workspaces. Higgsfield API é uma carteira separada da assinatura; esta integração usa MCP para consultar os créditos da conta do site.

## Uso e folga

O saldo é atualizado a cada cinco minutos. F5 ou **Consultar saldo** força uma tentativa. O aplicativo preserva a última leitura quando falha e marca dados antigos, sem converter erro em zero. Depois de 12 minutos, uma leitura sem atualização fica desatualizada e não apresenta uma folga atual.

Quando fornecidos, a cota e o consumo vêm do Magnific. Quando faltarem dados, configure os créditos por ciclo e as datas reais de início e próxima renovação. Higgsfield informa saldo, mas pode não fornecer a cota e as datas da assinatura pela ferramenta de saldo.

Para calcular consumo subtraindo saldo da cota, marque **O saldo contém somente créditos deste ciclo** apenas se isso for verdadeiro. Sem essa confirmação, créditos extras ou acumulados impedem a inferência. Um saldo disponível continua aparecendo mesmo sem percentual calculável. Se houver extras declarados pelo fornecedor, o app não os subtrai da cota para inferir consumo.

O marcador na barra indica o percentual que já poderia ter sido gasto em um ritmo uniforme. Exemplo: na metade do ciclo, usar 30% deixa 20 pontos de folga; usar 80% fica 30 pontos acima do ritmo. A dica do cartão mostra a projeção aproximada de esgotamento ou sobra, baseada nesse ritmo. Trata-se de projeção linear, sem garantia de consumo futuro.

**Repetir mensalmente** usa o calendário configurado. Meses de 28, 29, 30 e 31 dias mantêm suas durações reais, e a data é calculada a partir da referência original. O calendário não comprova uma cobrança ou renovação. O percentual só muda após uma leitura de saldo; uma leitura anterior ao novo ciclo fica antiga até chegar outra. Para ciclos anuais ou outro período, deixe a repetição mensal desligada e informe o intervalo real. Após o fim de um ciclo sem repetição, confirme as novas datas.

O monitor registra somente saldo normalizado, créditos do plano, consumo informado e horários. Não monitora atividade de geração, não calcula custos financeiros e não identifica consumo por projeto/modelo nesta versão. Não lê cookies do navegador.

## Fontes técnicas

- [Magnific API e MCP](https://www.freepik.com/api)
- [Higgsfield MCP](https://higgsfield.ai/creator-hub/help-center/integrations/what-is-higgsfield-mcp)
- [Higgsfield API e assinatura separadas](https://higgsfield.ai/creator-hub/help-center/integrations/what-is-the-higgsfield-api)

## Verificação

Os comandos `--selftest-credits`, `--selftest-credits-ui` e `--selftest-mcp` recebem o caminho de um relatório. O teste MCP usa HTTP simulado e credenciais fictícias isoladas, sem login e sem acesso a contas. `--preview-credits <pasta>` produz quatro imagens identificadas como dados simulados. A autenticação e o saldo de cada conta real precisam ser validados após o usuário autorizar a conexão.

## Mais serviços (21/11/2026)

O cartão Criativos agora reúne também ElevenLabs, HeyGen, Suno e Adobe Firefly (ligados por padrão) e Kling, Runway e Leonardo (desligados; ligue em **Mostrar no cartão Criativos** na janela de créditos). A roda do mouse passa só pelos serviços ligados.

- **ElevenLabs:** cole uma chave da API com permissão *User → Read* (link **Criar chave**). O app consulta só `GET /v1/user/subscription`: créditos usados, limite do ciclo e próxima renovação. A chave fica protegida por DPAPI. Sem chave, vale a leitura da página.
- **HeyGen, Suno, Firefly, Kling, Runway, Leonardo:** não há conexão oficial de saldo para a assinatura do site. O número é lido da página aberta na Central, já logada (como o Flow): só as linhas que falam de créditos ou renovação saem da página; nenhum cookie é lido. Linhas de preço, plano ou compra são ignoradas. O Suno também é lido da resposta da própria página de cobrança (`billing/info`).
- A leitura de página vale 36 h e só atualiza com a aba do serviço aberta e visível. Quando a página não mostra franquia ou renovação, informe na janela de créditos.
- Os padrões de leitura foram escritos a partir do jeito usual das páginas, **sem conta real logada**: confira o número na primeira vez.
