# QuotaDesk para macOS e Linux

A edição beta 0.12.0 leva o **painel Moderno** à barra de menus do Mac e à bandeja do Linux. Acompanhe as cotas do Codex, Claude Code e Antigravity, veja o tempo até a renovação e consulte o histórico. O cartão Computador mostra CPU, memória e disco. No Linux, a leitura de GPU e temperatura depende dos sensores disponíveis.

A [edição para Windows](../README.md) também inclui o Escritório com personagens, os cartões Criativos e Rotina e as ferramentas de limpeza. Esses recursos ficam fora desta beta.

## Central

Escolha **Abrir Central** no menu da bandeja ou do painel. A Central inclui o navegador Electron, atalhos por grupo, abas reordenáveis, biblioteca de links e cartões de consumo. O perfil do navegador é local e independente dos outros navegadores. Entre nas contas neste computador. Atalhos ficam no perfil do usuário, por isso salve apenas endereços sem credenciais.

O T3 Code e o Habblaud são serviços independentes. Configure o T3 no endereço local ou HTTPS da sua instalação. Ao criar outro atalho do T3, marque a opção de ambiente T3. Faça o pareamento diretamente na página. Para acompanhar uma tarefa, abra a prévia no T3 e escolha **Live View**. Cada ponteiro usa a posição informada pela prévia e tem identificação por sessão quando o provedor não expõe o agente. O botão de organização permite posicionar a prévia sobre o chat.

Consulte a [integração do OpenBot](../src/QuotaDesk/integrations/OpenBot.md) e o [Habblaud avulso](../src/QuotaDesk/integrations/avulso/README.md). A coleta é opcional e precisa ser configurada na sua máquina.

No Linux, a Central exige também as bibliotecas gráficas do Chromium e suporte ao sandbox por namespaces de usuário. Se o sistema restringir esse recurso, o painel continua disponível. Mantenha o sandbox habilitado.

## Escolha o pacote

Baixe o arquivo e a soma correspondente em [Releases](https://github.com/edirsooo/QuotaDesk-fork/releases/tag/v20261216-1315). Os pacotes já incluem o .NET.

| Sistema | Arquivo |
| --- | --- |
| macOS 14 ou posterior, chip Apple | `QuotaDesk-0.12.0-macos-arm64.tar.gz` |
| macOS 14 ou posterior, Intel | `QuotaDesk-0.12.0-macos-x64.tar.gz` |
| Linux x86_64 | `quotadesk-0.12.0-linux-x64.tar.gz` |
| Linux aarch64 | `quotadesk-0.12.0-linux-arm64.tar.gz` |

Confira a arquitetura com `uname -m` e a integridade com `shasum -a 256 nome-do-arquivo` no Mac ou `sha256sum nome-do-arquivo` no Linux. Compare o resultado com [SHA256SUMS](SHA256SUMS) antes de extrair.

### Mac

Extraia o arquivo, arraste **QuotaDesk.app** para Aplicativos e abra o app. Clique no ícone da barra de menus para abrir o painel. O QuotaDesk roda sem ícone no Dock.

A assinatura é local, *ad hoc*. A beta não tem certificado Developer ID nem notarização da Apple. O macOS pode bloquear a primeira abertura. Mantenha as proteções ativas e consulte as [orientações da Apple](https://support.apple.com/pt-br/102445).

### Linux

O app usa glibc, ICU, Fontconfig, libX11, libICE e libSM. Em uma sessão Wayland, precisa do XWayland. O exemplo abaixo é para x86_64. Em aarch64, troque `x64` por `arm64`.

```sh
tar -xzf quotadesk-0.12.0-linux-x64.tar.gz
cd quotadesk-0.12.0-linux-x64
sh instalar.sh
```

Abra o QuotaDesk pelo menu de aplicativos. A instalação vale para seu usuário e dispensa sudo. Para experimentar antes de instalar, execute `./app/QuotaDesk --janela` na pasta extraída. O app usa uma janela comum quando o ambiente não oferece bandeja.

## Primeiras leituras

1. Use suas ferramentas com suas próprias contas. O Codex lê as sessões locais e pode consultar o Codex CLI. O Claude usa, entre outras fontes, a leitura da assinatura que o T3 Code mantém em cache. Abra o Antigravity para atualizar a leitura dele.
2. Se houver dois períodos de uso, clique no cartão para alternar entre a janela de cinco horas e a semana. Passe o mouse sobre o cartão para ver os detalhes.
3. No menu, abra **Configurações** para organizar os cartões e os avisos. Em **Histórico**, consulte as leituras salvas. **Diagnóstico** gera um relatório local. Revise o texto antes de compartilhá-lo.

### Conexão opcional com o Claude Code

Em **Conectar o Claude Code**, escolha **Conectar limites** para configurar a linha de status. O app faz uma cópia do arquivo de configurações antes de alterá-lo. Se você já usa outra linha de status, guarde a configuração anterior para restaurá-la quando quiser.

**Instalar hooks** habilita os estados de atividade. Esses eventos podem conter o texto dos pedidos e são enviados pelo Claude Code à porta local 32871. Outro programa que ocupe essa porta enquanto o QuotaDesk estiver fechado poderá recebê-los. Se quiser apenas as cotas, use só **Conectar limites**.

As cópias de `settings.json` e os arquivos de autenticação locais podem conter dados sigilosos. Mantenha-os fora de relatórios públicos.

## Atualizar ou remover

Feche pelo menu **Sair**. No Mac, substitua o aplicativo em Aplicativos. No Linux, rode `sh instalar.sh` na pasta do pacote novo. O instalador verifica a cópia antes de trocar a versão ativa.

Para remover, primeiro desmarque **Iniciar com o sistema**, desfaça as integrações ativadas em **Conectar o Claude Code** e use **Sair**. No Mac, mova o app para a Lixeira. No Linux, rode `sh desinstalar.sh` na pasta do pacote extraído.

O histórico e as preferências permanecem em `~/Library/Application Support/AIUsageMonitor` no Mac ou `~/.local/share/AIUsageMonitor` no Linux, respeitando `XDG_DATA_HOME`.

## Compilar e testar

O projeto usa Avalonia 12.2.1 e o SDK .NET 10. O núcleo reaproveita as fontes de cota em [src/QuotaDesk](../src/QuotaDesk). Execute os comandos a seguir a partir desta pasta.

```sh
dotnet build QuotaDesk.Desktop -c Release
python3 testar.py
```

O teste usa Python 3.9 ou posterior, sem dependências adicionais. Cria dados fictícios, compara as leituras, executa os autotestes e desenha o painel em memória. O relatório e a imagem ficam na pasta exibida pelo comando. Use `python3 testar.py --app /caminho/para/QuotaDesk` para testar um executável já extraído na plataforma correspondente.

Para criar pacotes, escolha uma pasta de saída nova. Os pacotes do Mac exigem um Mac com `codesign`. Para compilar apenas para Linux, omita os dois argumentos iniciados por `osx-`.

```sh
python3 empacotar/pacotes.py artefatos/pacotes linux-x64 linux-arm64 osx-arm64 osx-x64
```

## Créditos

[Licença do projeto](../LICENSE.md) e [marcas e integrações](../TERCEIROS.md). Os pacotes incluem as licenças de .NET, Avalonia, Inter, MicroCom, Tmds.DBus.Protocol, HarfBuzzSharp e SkiaSharp. Os textos vêm das [licenças locais](licencas) e dos pacotes NuGet usados na compilação.
