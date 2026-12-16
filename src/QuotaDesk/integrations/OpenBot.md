# Sala OpenBot no Habblaud

A sala aparece no Habblaud local dentro do QuotaDesk quando existe uma leitura recente do coletor. O atalho web do OpenBot serve para abrir o aplicativo. A coleta é opcional e independente desse login.

Cada personagem representa um agente configurado. O rótulo usa o provedor e um apelido estável derivado do identificador do agente. A leitura distingue trabalho em andamento, espera e ociosidade. Se várias tarefas estiverem abertas, o trabalho em andamento tem prioridade. A sala comporta até 64 agentes. Pedidos e aprovações permanecem no OpenBot.

## Como ativar

Use a cópia de `integrations/openbot.py` que acompanha o código-fonte e Python 3.9 ou superior. No repositório público, o arquivo está em `src/QuotaDesk/integrations`. Entre na pasta do script. Escolha uma das opções.

* Se o OpenBot está no mesmo computador, informe o arquivo SQLite que pertence ao seu usuário.

  ```sh
  python3 openbot.py --database "$HOME/.config/OpenBot/openbot.db"
  ```

* Se o servidor Linux fica em outra máquina, configure primeiro o acesso SSH de sua confiança com a chave do servidor já verificada. Troque `meu-servidor` pelo apelido já configurado. A leitura usa o arquivo padrão na pasta pessoal do usuário remoto.

  ```sh
  python3 openbot.py --ssh meu-servidor
  ```

  Adicione `--as-openbot` somente se a instalação hospedada já permitir a execução de Python como o usuário de serviço `openbot` via `sudo -n`. Não amplie permissões para habilitar essa opção.

O comando faz uma leitura por vez e grava `~/.quotadesk/openbot.json`. No Windows use `py -3` se necessário e a pasta `%USERPROFILE%\.quotadesk`. Programe a execução no mesmo usuário do QuotaDesk a cada 15 segundos com o agendador do sistema. Para desativar, interrompa a tarefa. Os agentes desaparecem em até 45 segundos após a última leitura válida.

## Limites e privacidade

A consulta somente leitura depende do esquema local do OpenBot, incluindo as projeções de agentes, conversas, turnos e rotinas e a tabela de esperas. Mudanças de versão podem interromper a coleta. A indisponibilidade do coletor não impede o acesso pelo atalho. Se a sala sumir, confira o horário dos computadores, o acesso e a existência de uma leitura recente. Nenhum serviço de rede adicional é aberto.

O arquivo contém horário, estado, provedor e identificador abreviado por hash. Não inclui nome, instruções, mensagens, caminhos de projetos, credenciais ou dados de conta. Mantenha a pasta privada. A opção avançada `--mirror` grava uma segunda cópia somente na pasta de confiança indicada. A integração altera apenas a apresentação local do Habblaud. Não publica a sala no World.
