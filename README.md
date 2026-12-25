# QuotaDesk

Acompanhe as cotas e a atividade das suas ferramentas de IA. A edição completa para Windows inclui a Central, o navegador e o monitor do PC. A [beta para macOS e Linux](desktop/README.md) traz a Central com abas e Live View, o painel Moderno, avisos e histórico.

[Windows](https://github.com/edirsooo/QuotaDesk-fork/releases/latest) · [macOS e Linux](https://github.com/edirsooo/QuotaDesk-fork/releases/tag/v20261216-1315)

[![Três personagens do QuotaDesk pulam e batem as mãos. Assista ao filme Um dia por aqui.](docs/assets/filme.jpg)](https://edirsooo.github.io/QuotaDesk-fork/?v=7#filme)

[**Assistir à apresentação de 4min3s com legendas e capítulos**](https://edirsooo.github.io/QuotaDesk-fork/?v=7#filme) · [MP4 horizontal](https://edirsooo.github.io/QuotaDesk-fork/assets/horizontal.mp4?v=7) · [MP4 vertical](https://edirsooo.github.io/QuotaDesk-fork/assets/vertical.mp4?v=7) · [Escolher o download](https://edirsooo.github.io/QuotaDesk-fork/?v=7#baixar)

A demonstração percorre a montagem do painel, a Rotina, a revisão de arquivos, os atalhos locais e remotos, os projetos do T3 e o OpenBot. A partir de **2min11s**, veja como acompanhar o agente com o chat aberto e duas prévias em mosaico.

## Por dentro do QuotaDesk

No Windows, escolha o visual que combina com o seu jeito de trabalhar. Clique em cada imagem para ampliar. As telas usam dados de demonstração.

| Escritório | Moderno |
|:---:|:---:|
| [![Salas das ferramentas e consumo por conta](docs/assets/escritorio.webp)](docs/assets/escritorio.webp) | [![Cartões de uso e renovação das cotas](docs/assets/moderno.webp)](docs/assets/moderno.webp) |
| **Central** | **Habblaud** |
| [![Guias de OpenBot e T3 Code na Central](docs/assets/central.webp)](docs/assets/central.webp) | [![Agentes trabalhando no escritório](docs/assets/habblaud.webp)](docs/assets/habblaud.webp) |

<details>
<summary>Ver o painel nativo para macOS e Linux em beta</summary>

[![Painel da versão beta capturado no macOS](docs/assets/desktop.webp)](docs/assets/desktop.webp)

Consulte [os recursos e os requisitos da beta](desktop/README.md). Use **Abrir Central** no menu do painel. A [sala OpenBot](src/QuotaDesk/integrations/OpenBot.md) é opcional e exige configuração local.

</details>

## Configure o painel para o seu computador

- **Usa só uma IA?** Nas boas-vindas, escolha Codex, Claude ou Antigravity junto de Rotina e PC. Em **Configurações → Aparência**, escolha os cartões, edite os nomes e mude a ordem. Também dá para arrastar no painel. Ocultar mantém os dados e as contas.
- **Cartões por linha** tem modo automático, uma, duas ou três colunas e a fileira anterior. O automático usa até três colunas e organiza quatro cartões em dois pares. Ao atualizar, a disposição anterior é mantida.
- **Configurações → PC** permite nomear a máquina, ordenar os volumes locais e escolher os atalhos. A detecção automática lista volumes fixos montados com letra no Windows. Duas partições do mesmo disco podem aparecer separadas. Um perfil que já escolheu letras conserva a lista.
- **Desktop** mostra ou restaura a área de trabalho. **Telas** abre as configurações de vídeo do Windows. **Limpar** abre a revisão de arquivos: só caches que os programas refazem podem ser enviados à Lixeira. Renders, quadros, proxies e cópias aparecem com o tamanho, sem caixa para marcar. Escolha antes de confirmar.
- **Central** permite incluir, editar, reordenar e remover sites, escolher quais guias abrem junto e acessar o OpenBot. Clique com o botão direito em uma ferramenta da barra para mudar sua posição ou ocultá-la.
- **Rotina** continua disponível com ou sem Mac. O cartão de Mac depende do perfil SSH opcional. Para acessar outras telas pelo RustDesk, configure os destinos em **Remoto**.

## Acompanhar o T3 na Central do Windows

Abra o painel direito do T3 com **Ctrl + Alt + D**. Escolha um arquivo, navegador, terminal ou outra aba. Em **Auto**, o painel fica acima do chat quando a janela é mais alta que larga. Escolha **Em cima**, **Embaixo** ou **Ao lado** para fixar a posição. Arraste a divisória horizontal para ajustar a altura. **Foco + chat** amplia a área de trabalho e **Esc** restaura o painel.

Clique com o botão direito na aba do T3 e escolha **Agent Live View**. A janela acompanha a prévia atual enquanto ela estiver disponível. Pressione **F11** ou dê dois cliques na imagem para alternar a tela cheia. Com uma janela local e outra do Mac, use **Mosaico**. O seletor de agente é manual. A imagem inclui o conteúdo visível do site. Feche a janela antes de abrir dados sensíveis.

O título da aba indica o ambiente da conversa quando o T3 fornece essa informação. **Abrir T3 Desktop** abre o cliente oficial com as preferências dele. Confira o ambiente selecionado antes de iniciar uma tarefa.

## Instalar ou atualizar no Windows
1. Em **Releases**, baixe o `.zip` marcado como **Latest** e extraia tudo.
2. Rode **INSTALAR.bat** (sem administrador) e escolha: **completo** (QuotaDesk + T3 Code + Habblaud) ou só o QuotaDesk. Sem os dois, ficam o painel de cotas e a Central com os sites; dá para adicionar depois com o **EXTRAS.bat**. Ele cria os atalhos, liga o início com o Windows e guarda a versão anterior.
3. Entre com as suas contas dentro do app. Se já existir uma instalação, as preferências do perfil do Windows são mantidas.

Na pasta extraída do ZIP do Release, confira o pacote sem instalar: `powershell -NoProfile -ExecutionPolicy Bypass -File INSTALAR.ps1 -VerifyOnly`

## Atualizar
No Windows instalado pelo pacote oficial deste fork, a partir da R6, clique no aviso de nova versão ou use **Configurações → Geral → Atualizar QuotaDesk → Verificar**. Salve os rascunhos antes de confirmar o download e o reinício. Você pode desligar os avisos nessa mesma seção.

**Se você ainda usa a R5 ou anterior**, rode o **ATUALIZAR.bat** (vem no pacote; também está em `instalador`, para quem usa `git pull`). Ele baixa o último Release, confere a soma SHA-256 e instala por cima, mantendo as preferências.

## Atualizações do T3 Code e do Habblaud
- O T3 Code baixa as atualizações. Quando houver uma pronta, **Atualizar T3** na Central pede confirmação antes de conferir a soma SHA-512, fechar o T3 do PC, instalar e reabrir. Salve o trabalho antes. Com o Mac configurado, clique com o botão direito para escolher o computador.
- **Habblaud:** o ATUALIZAR.bat reconhece o que este pacote instalou, monta a versão nova com a antiga no ar, troca e volta sozinho se ela não responder.
- O passo a passo, a volta e o que não é garantido estão em [ATUALIZACOES.md](ATUALIZACOES.md).

## Problemas comuns
- **A música não sai, mas o Habblaud sim:** o QuotaDesk pode estar em zero no mixer de volume do Windows. No alto-falante, clique em **Sem som no Windows** para devolver.
- **A Central diz que o T3 está aberto para a rede:** no T3, em Settings → Sharing & access, desligue **Network access**. Para usar no celular junto, ligue ali o **T3 Connect** ou o **Tailscale HTTPS**: com eles o T3 continua atendendo só este PC.
- **"A execução de scripts foi desabilitada" ao entrar no Claude:** use `claude.cmd auth login`. Não precisa mudar a política do Windows.

## Compilar no Windows
1. Windows 10/11 64 bits e [.NET SDK 10](https://dotnet.microsoft.com/download).
2. Na pasta do projeto: `dotnet publish src/QuotaDesk/AIUsageMonitor.csproj -c Release -r win-x64 --self-contained -o publicado`
3. Abra `publicado/QuotaDesk.exe`.

Cada pessoa entra com as próprias contas. Nenhuma chave, conta ou configuração vem no repositório.

## Aparência e cartões
Em **Configurações → Aparência → Modelo de painel**, escolha **Escritório** para ver salas e personagens ou **Moderno** para usar cartões e menus com a mesma paleta. No Moderno, escolha Grafite, Meia-noite, Floresta, Ameixa ou Café. Também dá para personalizar o fundo e o destaque. As opções do Escritório ficam guardadas.

Na mesma aba, ajuste a posição, a ordem e a visibilidade dos cartões da Central. Use **Ctrl+Shift+P** para alternar os cartões no Moderno ou os personagens no Escritório.

## Navegador e IA
- Abra a engrenagem da Central com **Ctrl+vírgula** e entre em **Assistente**. O chat fica disponível por padrão. Para usá-lo, configure um provedor.
- Em **Robô no canto**, escolha **Sempre visível**, **Só quando a IA pedir atenção** ou **Oculto**. Arraste o robô para mudar de lugar. Mesmo oculto, o chat abre em **Assistente → Abrir chat** com um site ativo.
- Para autorizar o controle da página aberta, marque **A IA pode controlar este site**. A permissão vale para a origem atual, incluindo protocolo e porta. Volte ao menu para revogá-la. A permissão global começa desligada em perfis novos. Ocultar o robô preserva as permissões.
- Acompanhe as ações importantes. O aplicativo tenta reservar a confirmação de ações finais para você, mas depende do conteúdo que consegue ler. Cuide pessoalmente de publicações, exclusões, pagamentos e senhas.
- Se usar uma chave de API, digite-a no próprio app. O Windows protege a chave.

## Créditos

*Um dia por aqui* é uma produção da Prestes Design com trilha *Game Loop* (MyLoot). A licença MIT do código não se estende ao filme, à voz ou à música. A página usa as fontes [Bricolage Grotesque](docs/assets/bricolage-grotesque-LICENSE.txt) e [Manrope](docs/assets/manrope-LICENSE.txt) sob a SIL Open Font License.

O QuotaDesk reúne na mesma janela dois projetos independentes, que são instalados à parte:
- **[T3 Code](https://github.com/pingdotgg/t3code)**, da T3 Tools Inc. (MIT).
- **[Habblaud](https://github.com/marmottajr/habblaud)**, de Márcio Junior (MIT).

O Habblaud é baixado do autor e recebe o nosso `habblaud-quotadesk.patch` (câmera automática, textos maiores, logos, barra simples e aviso de espera do T3), sob a mesma licença MIT. O código do T3 Code não é alterado. O QuotaDesk é um projeto independente, sem vínculo com esses autores nem com as marcas citadas. Veja [TERCEIROS.md](TERCEIROS.md).

## R13.5 no Windows

Abrir o aplicativo manualmente traz a janela para a frente. O início automático mantém a bandeja.

## R14 no Windows

A Biblioteca e o botão Link saíram da Central, e QUOTADESK_LINK_URL deixou de ter efeito. Os arquivos antigos da Biblioteca ficam onde estavam e podem ser apagados à mão. A aba do T3 do Mac passou a exigir um endereço `https://<nome>.ts.net[:porta]`. Veja [ATUALIZACOES.md](ATUALIZACOES.md).

## R15 no Windows

**Limpar** ficou mais restrito: só saem caches que os programas refazem. O resto aparece com o tamanho, para você decidir por fora. Cada janela da cota mostra o dia e a hora da renovação, e o número de resets do Claude se acerta sem abrir a aba. Veja [ATUALIZACOES.md](ATUALIZACOES.md).

## Mac remoto opcional
Crie uma entrada `Host mac` em `~/.ssh/config`, com HostName e User do seu Mac e autenticação por chave. Teste com `ssh mac`. Para abrir arquivos compartilhados, defina QUOTADESK_MAC_EXCHANGE com o caminho local da pasta. A busca de temporários de projetos no Mac usa ~/Projects.

A aba do T3 do Mac na Central abre só um nome do Tailscale com HTTPS: `https://<nome>.ts.net`, com `:porta` se o T3 daquela conta usar outra porta. Vazio, o endereço é achado pelo Tailscale. Com outro endereço, a aba explica o motivo e o T3 deste PC continua como padrão. Corrija em **Configurações → PC → Endereço do T3 do Mac** e reabra a Central.

O cartão exibe a média dos sensores válidos de temperatura da GPU no Apple M4 Pro quando o macOS permite a leitura. Em outras máquinas ou sem leitura aparece `--`. Uso alto da GPU por si só não identifica um render.

### Fila de renderização opcional

Para acompanhar um motor compatível, na conta de acesso do Mac crie o arquivo `~/.config/quotadesk/render-queue.json` com um caminho absoluto, por exemplo `{"directory":"/Volumes/Equipe/Fila"}`. Limite o acesso aos participantes. O QuotaDesk consulta a fila em modo de leitura e não controla a execução dos trabalhos.

- Na raiz, `dono.json` descreve o processo com a vez. Os arquivos `fila/*.json` seguem em ordem de nome. Cada registro contém `pid`, `criado` (início do processo) e `desde` (entrada na fila ou início da atividade), em segundos Unix para os dois horários. O estado `state` pode ser `running` ou `waiting`. Um dono aguardando fica na fila.
- O proprietário vem do processo ativo no macOS. O arquivo precisa pertencer ao mesmo usuário. O painel descarta registros encerrados e incompatíveis com a hora de criação do processo.
- O arquivo opcional `render-status/portao-<pid>.json` contém `state` igual a `running`, `startedAt` e `updatedAt` em ISO 8601 com fuso, `progress` de 0 a 1 e, se houver, `etaSeconds`. Leituras com mais de três minutos não mostram porcentagem. A detecção normal de processos continua disponível sem essa integração.

## Habblaud e T3 Code
Na Central, os filtros diferenciam os provedores e as máquinas. A etiqueta ao lado do personagem indica a origem. As escolhas do editor de personagens têm prioridade sobre os visuais automáticos.

Com o Mac e o T3 remoto configurados, o cartão do Codex considera o trabalho em andamento nas duas máquinas. A cota continua a da conta consultada. As sessões do T3 ainda sem arquivo ficam temporariamente em uma sala do Mac, sem texto de conversa. Quando a sessão espelhada chega, o Habblaud mostra os dados dela uma vez. Conversas principais e subagentes são contados separadamente.

A conexão SSH do Mac também pode manter **cópias locais de trechos das conversas** nas pastas de perfil do Windows `.claude-mac` e `.codex-mac`. Proteja essas pastas como protegeria as conversas originais. O QuotaDesk usa o Habblaud local e mantém o histórico de sessões fora do pacote.

## PC remoto opcional
Com o RustDesk instalado, o cartão do PC mostra **Remoto**. Use **Ctrl + clique** para adicionar, renomear, ordenar ou remover computadores. Com um destino, o clique abre direto. Com vários, você escolhe na lista. A autenticação fica no RustDesk. O ID da configuração anterior é preservado.

## Sons
Os sons e as músicas não vêm no pacote. Para usar os seus, compile com arquivos `.mp3` em `src/QuotaDesk/assets/sounds` (nomes em `PanelSound.cs`).

## Licença
[MIT](LICENSE.md). Copyright (c) 2026 Prestes Design e srbunnie.

Projetos, marcas, logos e fontes de terceiros seguem as licenças e os direitos dos seus donos: veja [TERCEIROS.md](TERCEIROS.md).
