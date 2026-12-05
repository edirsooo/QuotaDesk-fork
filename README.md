# QuotaDesk

Painel para Windows que reúne cotas de IA, Central (T3 Code e sites), Arsenal, navegador controlado pela IA e monitor do PC.

## Instalar ou atualizar
1. Em **Releases**, baixe o `.zip` marcado como **Latest** e extraia tudo.
2. Rode **INSTALAR.bat** (sem administrador) e escolha: **completo** (QuotaDesk + T3 Code + Habblaud) ou só o QuotaDesk. Sem os dois, ficam o painel de cotas e a Central com os sites; dá para adicionar depois com o **EXTRAS.bat**. Ele cria os atalhos, liga o início com o Windows e guarda a versão anterior.
3. Entre com as suas contas dentro do app. Se já existir uma instalação, as preferências do perfil do Windows são mantidas.

Na pasta extraída do ZIP do Release, confira o pacote sem instalar: `powershell -NoProfile -ExecutionPolicy Bypass -File INSTALAR.ps1 -VerifyOnly`

## Atualizar
Rode o **ATUALIZAR.bat** (vem no pacote; também está em `instalador`, para quem usa `git pull`). Ele baixa o último Release, confere a soma SHA-256 e instala por cima, mantendo as preferências.

## Atualizações do T3 Code e do Habblaud
- **T3 Code:** atualize pelo próprio T3. O visual da barra lateral na Central (emojis e bolinha) é do QuotaDesk e continua; os arquivos do T3 não são alterados.
- **Habblaud:** o ATUALIZAR.bat reconhece o que este pacote instalou, monta a versão nova com a antiga no ar, troca e volta sozinho se ela não responder.
- O passo a passo, a volta e o que não é garantido estão em [ATUALIZACOES.md](ATUALIZACOES.md).

## Problemas comuns
- **A música não sai, mas o Habblaud sim:** o QuotaDesk pode estar em zero no mixer de volume do Windows. No alto-falante, clique em **Sem som no Windows** para devolver.
- **A Central diz que o T3 está aberto para a rede:** no T3, em Settings → Sharing & access, desligue **Network access**. Para usar no celular junto, ligue ali o **T3 Connect** ou o **Tailscale HTTPS**: com eles o T3 continua atendendo só este PC.
- **"A execução de scripts foi desabilitada" ao entrar no Claude:** use `claude.cmd auth login`. Não precisa mudar a política do Windows.

## Compilar
1. Windows 10/11 64 bits e [.NET SDK 10](https://dotnet.microsoft.com/download).
2. Na pasta do projeto: `dotnet publish src/QuotaDesk/AIUsageMonitor.csproj -c Release -r win-x64 --self-contained -o publicado`
3. Abra `publicado/QuotaDesk.exe`.

Cada pessoa entra com as próprias contas. Nenhuma chave, conta ou configuração vem no repositório.

## Navegador e IA
- O controle do navegador pela IA vem **ligado em todos os sites** e age só quando você pede algo no chat. Quando o app identifica o botão ou o campo, publicar, apagar e dar acesso perguntam antes, e pagamento e senha ficam com a pessoa. Essas travas dependem do que o app consegue ler na página (o texto do botão e o aviso em volta) e podem falhar, inclusive em janelas comuns ou em componentes fechados do site: acompanhe ações importantes. Para desligar, use o botão **IA ligada** na barra do navegador. Ao atualizar de uma versão antiga, ele é ligado uma vez; se você desligar, fica desligado.
- API (opcional): a chave é digitada no próprio app e protegida pelo Windows.

## Créditos
O QuotaDesk reúne na mesma janela dois projetos independentes, que são instalados à parte:
- **[T3 Code](https://github.com/pingdotgg/t3code)**, da T3 Tools Inc. (MIT).
- **[Habblaud](https://github.com/marmottajr/habblaud)**, de Márcio Junior (MIT).

O Habblaud é baixado do autor e recebe o nosso `habblaud-quotadesk.patch` (câmera automática, textos maiores, logos, barra simples e aviso de espera do T3), sob a mesma licença MIT. O código do T3 Code não é alterado. O QuotaDesk é um projeto independente, sem vínculo com esses autores nem com as marcas citadas. Veja [TERCEIROS.md](TERCEIROS.md).

## Mac remoto opcional
Crie uma entrada `Host mac` em `~/.ssh/config`, com HostName e User do seu Mac e autenticação por chave. Teste com `ssh mac`. Para abrir arquivos compartilhados, defina QUOTADESK_MAC_EXCHANGE com o caminho local da pasta. A busca de temporários de projetos no Mac usa ~/Projects.

## Configuração local
Para mostrar o botão Link, defina QUOTADESK_LINK_URL com uma URL HTTP ou HTTPS e reinicie o aplicativo.

## Sons
Os sons e as músicas não vêm no pacote. Para usar os seus, compile com arquivos `.mp3` em `src/QuotaDesk/assets/sounds` (nomes em `PanelSound.cs`).

## Licença
[MIT](LICENSE.md). Copyright (c) 2026 Prestes Design e srbunnie.

Projetos, marcas, logos e fontes de terceiros seguem as licenças e os direitos dos seus donos: veja [TERCEIROS.md](TERCEIROS.md).
