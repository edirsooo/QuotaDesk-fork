# Como as três ferramentas continuam funcionando juntas

| Ferramenta | Quem instala | Quem atualiza | Onde ficam as suas opções |
|---|---|---|---|
| QuotaDesk | INSTALAR.bat | Aviso do app ou ATUALIZAR.bat | `%LOCALAPPDATA%\AIUsageMonitor` |
| T3 Code | EXTRAS.bat (winget, do autor) | o próprio T3 ou a Central, com confirmação | `%USERPROFILE%\.t3` |
| Habblaud | EXTRAS.bat (código oficial + `habblaud-quotadesk.patch`) | ATUALIZAR.bat | `habblaud-docker\.env` e o volume `habblaud_habblaud-data` |

## Novas versões do Windows

A partir da R6, na instalação padrão, o QuotaDesk consulta a última versão estável do fork no GitHub cerca de 30 segundos após abrir e a cada 12 horas. A consulta é pública, sem login, cookies ou dados de uso. Como em qualquer acesso, o GitHub recebe o IP de origem. Desative **Avisar sobre novas versões** em **Configurações → Geral** se preferir verificar manualmente. A atualização pela rede local é independente.

Clique no aviso ou no menu do ícone do QuotaDesk ao lado do relógio. Salve os rascunhos antes de confirmar. O app valida a versão, o endereço e o SHA-256 informado pelo GitHub antes da instalação. O instalador verifica o manifesto, guarda a pasta anterior e reinicia o QuotaDesk. O botão do app não atualiza o Habblaud nem o T3. Para instalações antigas use **ATUALIZAR.bat**.

## Personalização no Windows

Quem atualiza mantém a fileira anterior, os cartões ocultos, a ordem escolhida e os discos configurados. Para experimentar a nova grade, em **Aparência → Cartões por linha** escolha **Automático**. Em **PC**, volte à detecção automática para acompanhar mudanças nos volumes. O destino anterior do RustDesk pode ser editado com **Ctrl + clique** em **Remoto**.

## Interface opcional do T3 Desktop no Windows

A Central já inclui os controles de divisão. Para usar o mesmo layout no aplicativo oficial compatível, clique com o botão direito no ícone do T3 e escolha **Preparar interface do T3 0.1.16**. O QuotaDesk verifica a cópia instalada do T3 para Windows x64 e cria uma pasta separada com a interface, ajustes de português e destaques de aprovação. Você continua responsável por aceitar ou recusar os pedidos.

No T3, escolha **Usar interface personalizada…** e selecione a pasta aberta. Para voltar ao padrão, escolha **Usar o frontend incluído**. Volte ao padrão antes de atualizar o T3. A cópia é específica para a versão verificada e não recebe atualizações automáticas. Se a versão for diferente, use a interface oficial incluída.

## Ligações
- **Central → T3:** a Central mostra a página do T3 aberto neste PC (127.0.0.1). As conversas são as mesmas nos dois. Cada pessoa pareia uma vez na aba T3 Code.
- **T3 → Habblaud:** o QuotaDesk lê, só leitura, quem espera aprovação no T3 e grava `~/.habblaud/usage/quotadesk/t3-waits.json` (ferramenta, identificador da conversa, tipo e horário; nunca o conteúdo). Aprovar continua no T3.
- **Contas e chaves:** cada pessoa entra com as próprias, dentro de cada programa. O pacote não traz nenhuma. A chave de API digitada no QuotaDesk é protegida pelo Windows.

## Escritório do Habblaud
A Central combina as sessões locais com os dados de atividade recebidos por SSH do Mac autorizado. O vínculo usa o provedor e o identificador nativo da sessão. A indicação de atividade perde a validade em até 30 segundos sem atualização. Uma identificação na tela não concede permissão para usar a sessão.

O patch de instalação inclui a correção de aparência dos personagens automáticos e a correção de calendário de um teste do Habblaud. A instalação reconhece a adaptação anterior pelos hashes. Mudanças locais desconhecidas são preservadas.

## T3 Code
- O botão **Atualizar T3** usa o instalador que o T3 já baixou no PC. O QuotaDesk compara a soma SHA-512 com os metadados locais. No Mac configurado, o comando oficial de atualização usa a conexão SSH e reinicia o serviço após a confirmação. Salve seu trabalho antes de atualizar.
- O visual da barra (emojis e bolinha) vem no QuotaDesk e vale na Central. Para mudar, crie `%USERPROFILE%\.t3\personalizacao\barra-lateral.css`: a Central aplica em poucos segundos, sem recarregar. Folha que tente carregar arquivo de fora é recusada, e vale a de fábrica.
- A personalização visual da Central usa uma folha de estilo e preserva os arquivos do T3. Se uma versão nova trocar os nomes internos que a folha usa, o enfeite some e o resto funciona; a correção é só nessa folha.
- O aviso de espera depende do formato interno do banco do T3. Se ele mudar, o aviso para; nada é gravado no T3.

## Habblaud
O ATUALIZAR.bat classifica o que está instalado:
1. **Adaptações mais novas:** nada a fazer.
2. **Oficial intacto ou adaptações de uma versão anterior, sem mudança sua:** monta a nova com a antiga no ar, troca, confere se respondeu e se a porta ficou só neste PC. Se falhar, volta a anterior e confere se ela respondeu.
3. **Com mudança sua, versão desconhecida ou aberto para outros aparelhos:** não mexe e diz por quê.

A pasta de antes fica em `habblaud-docker.anterior-<data>` e a imagem em `habblaud:anterior-<data>`. As opções do `.env` são mantidas; a porta fica em 127.0.0.1 e o World vem desligado quando não há escolha sua. O volume de dados não é trocado nem copiado: a volta automática cobre programa e configuração, não uma conversão de dados feita por uma versão oficial futura.

### Habblaud com mudanças suas
1. Guarde as suas mudanças: `git -C habblaud-docker diff > minhas.patch` (arquivos novos seus: copie à parte).
2. Renomeie a pasta para `habblaud-docker.minha`. Os dados ficam no volume do Docker.
3. Feche o container antigo no Docker Desktop, renomeie-o ou remova-o, e rode o EXTRAS.bat.
4. Copie o seu `.env` de volta e aplique com `git -C habblaud-docker apply --3way minhas.patch`. Havendo conflito, resolva os arquivos indicados e rode `npm run docker:up`.

## Para quem mantém as adaptações
1. Traga a versão oficial para a cópia personalizada e junte as mudanças (o conflito é resolvido à mão); rode os testes do Habblaud.
2. Gere o patch de novo. O anterior entra em `habblaud-anteriores.json`, e assim quem o tem instalado é reconhecido.
3. Prove a instalação limpa, a atualização da versão anterior e a volta antes de publicar.

## O que não é garantido
Compatibilidade com versões futuras do T3 Code e do Habblaud: cada uma precisa ser conferida. Por isso o pacote fixa a versão do Habblaud que foi testada.

## R13.5 · Correções de bugs, monitoramento e estabilidade

- No Windows, abrir o aplicativo pelo ícone exibe a janela. A inicialização automática permanece na bandeja.
- O botão de link opcional da Central permite voltar à aba anterior com um segundo clique.
- O cartão de Mac remoto mostra a temperatura da GPU em equipamentos compatíveis e diferencia uso alto da GPU de uma renderização detectada.
- A integração opcional de fila exibe o responsável e a ordem de espera. Só aparece porcentagem quando o motor informa um progresso recente.

## R14 · Central sem Biblioteca e T3 do Mac por conta

- A Biblioteca e o botão Link saíram da Central. A variável QUOTADESK_LINK_URL deixou de ter efeito. Os itens próprios da Biblioteca em `%LOCALAPPDATA%\AIUsageMonitor` e a pasta `QuotaDesk-previas` de instalações anteriores continuam no disco. Nada é apagado: quem não precisa mais deles pode apagá-los à mão.
- A aba do T3 do Mac só abre endereços `https://<nome>.ts.net`, com `:porta` quando o T3 daquela conta usa outra porta. Um nome digitado sem `https://` é completado. Com outro endereço (rede local, outro túnel), a aba mostra o motivo em vez da página e o T3 deste PC continua como padrão. Corrija em **Configurações → PC → Endereço do T3 do Mac** e reabra a Central.
- No cartão estreito do Mac, o rodapé de um render fora da fila usa uma forma curta ("Fora · Fila: <nome>") e mantém o nome de quem espera.
- Na beta para macOS e Linux, a lista de links da Central passou a se chamar **Links salvos**, para não ser confundida com a Biblioteca removida.
- A imagem da Central na página e no README passou a mostrar a aba do T3. A apresentação em vídeo foi reeditada: a cena “Tudo na Central” mostra a aba do T3 e o trecho que mostrava a Biblioteca saiu. O filme agora tem 4min3s, e as legendas e os capítulos acompanham os novos tempos.

## R15 · Limpar mais restrito, hora da renovação e resets do Claude

- **Limpar** e **Otimizar** só enviam caches que os programas refazem: Premiere, After Effects, DaVinci e temporários de projetos web no Windows, e caches no Mac remoto. Renders, sequências de quadros, proxies, prévias e cópias automáticas aparecem com o tamanho, sem caixa para marcar. Quem usava o Limpar para esses arquivos agora os apaga por fora.
- Cada janela da cota mostra quanto falta, o dia, a data e a hora local da renovação. Horário estimado leva "~" e leitura antiga aparece como "última previsão". A ficha abre pelo "?", pela caixa RENOVA e pelo teclado.
- O número de resets do Claude usa a contagem mais nova entre a página do Claude na Central e o T3 Code. Sem leitura nova, um reset usado é percebido pela semana que zera e o cartão diz ESTIMADO. Reset vencido não conta.
- Um arquivo de ajustes, da Rotina, de favoritos ou de histórico que não puder ser lido ganha uma cópia ao lado antes de qualquer gravação, e o app avisa quando os ajustes voltaram de outro jeito.
- Um instalador ou outro programa que peça para fechar o QuotaDesk espera a Rotina ser gravada.
- Com o Tab, o leitor de tela ouve o nome de cada cartão e a ficha da cota abre sem perder o foco.
- Em **Créditos**, os botões abrem no lugar certo já na primeira vez. A bolinha do T3 pisca gastando menos processamento.
