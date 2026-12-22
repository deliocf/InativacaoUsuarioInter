# Operação — Serviço de Inativação de Usuários WAccess

Guia para instalar, configurar e acompanhar o serviço nas duas instalações: **Inter** e **Condomínio Aureliano Chaves**. A especificação completa está em [specs/001-inativacao-usuarios-waccess](../specs/001-inativacao-usuarios-waccess/).

## 1. O que o serviço faz

A cada ciclo, o serviço:

1. Cria, se faltarem, as pastas da própria raiz: `Input`, `Processed`, `Logs` e `Fail` (no Inter, também `Output`).
2. Migra para os nomes novos o conteúdo de pastas com nomes antigos, se existirem (seção 11).
3. Lê os arquivos `.json`/`.txt` estáveis em `<raiz>/Input`.
4. Inativa cada CPF no WAccess da própria instalação (`CHMain.CHState = 1` e `CHDownloadRequired = 1`, para que o WAccess envie a alteração aos equipamentos).
5. Grava uma linha por CPF em `Logs/log_inativacao.log` (auditoria) e em `Fail/log_inativacao.log` (falhas).
6. Guarda o arquivo concluído em `Processed`; os registros com falha definitiva vão para `Fail/<nome do original>`; pendências ficam na entrada.

Na instalação Inter, cada arquivo concluído também entra na fila `<FolderPathInter>/Output` e é entregue à **APICondominio** **no mesmo ciclo**, por HTTPS (`POST <APICondominio:BaseUrl>/api/arquivos`, com token). A APICondominio, instalada no servidor do Condomínio, grava o arquivo em `<FolderPathCondominio>/Input`. O Inter **não grava mais nada** nessa pasta. Com a entrega confirmada (resposta 201 ou 200), o arquivo sai de `Output`. Se a API estiver indisponível ou recusar o envio, o arquivo espera em `Output` e a entrega é tentada de novo conforme a seção 12, sem bloquear a entrada do Inter. Instalação e operação da API: [docs/apicondominio/](apicondominio/).

O primeiro ciclo roda na partida. Cada ciclo seguinte começa `Settings:IntervalSeconds` segundos (de 10 a 21600) **depois do fim** do anterior.

## 2. Instalação como serviço Windows

Em cada servidor, com o .NET 10 Runtime instalado:

```powershell
dotnet publish src/InativacaoUsuarioInter.Service -c Release -o C:\Servicos\InativacaoUsuarioInter
# Criar C:\Servicos\InativacaoUsuarioInter\appsettings.json a partir de appsettings.example.json (seção 3).
sc.exe create InativacaoUsuarioInter binPath= "C:\Servicos\InativacaoUsuarioInter\InativacaoUsuarioInter.Service.exe" start= delayed-auto obj= "DOMINIO\svc-inativacao" password= "<senha-da-conta>"
sc.exe failure InativacaoUsuarioInter reset= 86400 actions= restart/60000/restart/60000/restart/60000
sc.exe start InativacaoUsuarioInter
```

- Com configuração inválida, o processo **encerra na partida com código 1** e registra no log (Event Log ou console) uma mensagem que cita a chave e a regra violada. A mensagem nunca mostra a string de conexão.
- Para parar: `sc.exe stop InativacaoUsuarioInter`. O desligamento gracioso respeita `HostOptions:ShutdownTimeout` (padrão 30 s). Um registro interrompido fica pendente e é retomado sem duplicação.

Alternativa ao `sc.exe`: o próprio executável registra ou remove o serviço (como administrador), com início automático atrasado e reinício em falha:

```powershell
C:\Servicos\InativacaoUsuarioInter\InativacaoUsuarioInter.Service.exe --instalar
C:\Servicos\InativacaoUsuarioInter\InativacaoUsuarioInter.Service.exe --desinstalar
```

> **Credenciais fora do pacote:** o `appsettings.json` local (com a senha de testes) **não é publicado** nem empacotado no MSI (`CopyToPublishDirectory=Never`). A publicação leva `appsettings.example.json`; crie o `appsettings.json` da instalação a partir dele.

### Instalador MSI (`InativacaoUsuarioInter.Setup.vdproj`) — pendente (T092)

O ajuste do projeto de setup exige o Visual Studio com a extensão *Microsoft Visual Studio Installer Projects*. As ações customizadas devem executar o aplicativo, não a DLL do serviço: uma ação DLL sem ponto de entrada produz erro ao compilar. No designer do projeto de setup:

1. **File System → Application Folder**: manter os arquivos publicados do `InativacaoUsuarioInter.Service` (configuração *Release*); remover *Primary output* (`Built`), o *PublishItemsOutputGroup* duplicado e **Content Files** (este último empacotaria o `appsettings.json` local).
2. **Custom Actions → Install**: selecionar `InativacaoUsuarioInter.Service.exe`, configurar tipo de ação como executável e `Arguments = --instalar` (não configurar `CustomActionData`).
3. **Custom Actions → Uninstall**: selecionar `InativacaoUsuarioInter.Service.exe`, configurar tipo de ação como executável e `Arguments = --desinstalar` (não configurar `CustomActionData`).
4. Ajustar *Manufacturer* e *ProductName* (hoje `Default Company Name` e `InativacaoUsuarioInter.Setup`) e compilar em *Release*.

## 3. Configuração (`appsettings.json`)

O contrato completo está em [contracts/configuracao.md](../specs/001-inativacao-usuarios-waccess/contracts/configuracao.md). As chaves da entrega pela APICondominio estão em [003 contracts/configuracao.md](../specs/003-api-condominio/contracts/configuracao.md), seção 2.

| Chave | Inter | Condomínio |
| --- | --- | --- |
| `Settings:Instancia` | `Inter` | `Condominio` |
| `Settings:IntervalSeconds` | 10–21600 | 10–21600 |
| `SharePointFolder:FolderPathInter` | obrigatória | — |
| `SharePointFolder:FolderPathCondominio` | não usada (se existir, é ignorada) | obrigatória (raiz própria) |
| `APICondominio:BaseUrl` | obrigatória; URL absoluta `https` da APICondominio, sem credenciais, consulta ou fragmento. Endereço: só a base (ex.: `https://host` ou `https://host/APICondominio`) → o Inter acrescenta `/api/arquivos` uma única vez; endereço completo terminado em `/api/arquivos` → usado como está. A sonda de saúde usa o mesmo prefixo + `/saude` (ex.: `https://host/APICondominio/api/arquivos` → `https://host/APICondominio/saude`) | ignorada |
| `APICondominio:Token` | obrigatória; mesmo valor de `Autenticacao:TokenAcesso` da APICondominio | ignorada |
| `APICondominio:IntervaloReenvioDefinitivoMinutos` | opcional, padrão `60` (5–1440) | ignorada |
| `APICondominio:EsperaPadrao429Minutos` | opcional, padrão `15` (1–1440); usada quando o 429 vem sem `Retry-After` | ignorada |
| `ConnectionString:WAccess` | WAccess do Inter | WAccess do Condomínio |
| `Processamento:DiretorioEstado` | padrão `%ProgramData%\InativacaoUsuarioInter\Inter` | padrão `%ProgramData%\InativacaoUsuarioInter\Condominio` |

- A chave antiga `ConnectionString:WAccessInter` **não é mais lida**. Se ela estiver presente sem `WAccess`, a partida falha pedindo a renomeação.
- `appsettings.json` **não é versionado** (`.gitignore`). O repositório só contém `appsettings.example.json`, com placeholders.
- No ambiente local de testes, a senha fica explícita no `appsettings.json` local (documento-base §4.1). **Ela já esteve no histórico do git**, então troque a senha do usuário `waccess` de testes.
- Para exportar telemetria, defina `Telemetria:OtlpEndpoint` (ex.: `http://coletor:4317`). Sem o endpoint, a instrumentação continua ativa e nada é enviado.
- O envio à APICondominio reaproveita `Resiliencia:Replicacao:*` (tentativas, intervalos, circuito). `Resiliencia:Replicacao:TimeoutConexaoSegundos` (padrão 15) é o timeout de conexão e `Resiliencia:Replicacao:TimeoutOperacaoSegundos` (padrão 30), o de cada envio.
- `APICondominio:Token` nunca aparece em logs nem em mensagens de validação. Não use em produção o token do ambiente de desenvolvimento.

## 4. Contas e permissões (dados pessoais, LGPD — FR-038)

| Caminho | Conta do serviço | Demais usuários |
| --- | --- | --- |
| `<raiz>/Input` | leitura, escrita, exclusão | escrita para quem envia os arquivos |
| `<raiz>/Processed` (e `<raiz>/Output` no Inter) | leitura e escrita | somente leitura para a operação |
| `<raiz>/Logs`, `<raiz>/Fail` | leitura e escrita | **somente operação autorizada**: contêm CPF e nome |
| `Processamento:DiretorioEstado` (disco **local**) | controle total | **nenhum**: `estado.db` guarda linhas com CPF e nome |

O diário `estado.db` (SQLite) não pode ficar em compartilhamento de rede.

A conta do serviço do Inter **não precisa mais de acesso** à pasta `<FolderPathCondominio>/Input`. Ela só precisa de saída HTTPS para `APICondominio:BaseUrl`. Depois de confirmar as entregas pela API (seção 12), remova as permissões que o Inter tinha nessa pasta. No servidor do Condomínio, quem grava em `Input` é a identidade do pool da APICondominio ([instalacao.md](apicondominio/instalacao.md), seção 5).

## 5. Arquivos de entrada

O contrato está em [contracts/arquivos-entrada.md](../specs/001-inativacao-usuarios-waccess/contracts/arquivos-entrada.md).

- JSON: array de `{ "cpf", "id_responsavel", "nome_responsavel" }`, todos como texto. TXT: `cpf,id_responsavel,nome_responsavel` por linha, sem cabeçalho. Codificação UTF-8.
- O CPF pode vir com `.`, `-` ou espaços, que são removidos. Precisa ter 11 dígitos.
- Limite por arquivo: 1.000 registros e 1 MB. Acima disso, o arquivo inteiro é rejeitado (`ARQUIVO_EXCEDE_LIMITE`).
- O arquivo só é lido quando está **estável**: sem escrita há `Processamento:EstabilizacaoSegundos` (padrão 5 s) e sem outro processo com ele aberto.

## 6. Resultados e onde ficam

| Situação | Banco | Log | Arquivo |
| --- | --- | --- | --- |
| CPF ativo | `CHState = 1` e `CHDownloadRequired = 1` | Logs `status=INATIVADO` | — |
| CPF já inativo | só `CHDownloadRequired = 1`, se a marca faltar | Logs `status=JA_INATIVO` | — |
| CPF inexistente | — | Fail `causa=CPF_NAO_ENCONTRADO` | registro em `Fail/<nome do original>` |
| Registro inválido | — | Fail `causa=DADO_INVALIDO` | idem |
| Arquivo inválido ou acima do limite | — | Fail `ARQUIVO_INVALIDO` / `ARQUIVO_EXCEDE_LIMITE` | arquivo inteiro movido para `Fail/` |
| Banco ou pasta indisponível | — | nenhuma linha (só log técnico) | pendentes ficam em `Input/<base>__pendente-<h8>.<ext>`, ou o arquivo fica intacto se nada foi concluído |
| Todos com sucesso | — | — | arquivo original movido para `Processed`; no Inter, também entregue ao Condomínio pela APICondominio |
| Sucesso parcial | — | — | `<base>__sucesso-<h8>.<ext>` em `Processed` (no Inter, também entregue ao Condomínio pela APICondominio) |

Os arquivos de `Fail/` têm o mesmo nome e formato do original e servem para correção e reenvio manual. Se já existir em `Fail/` um arquivo com o mesmo nome e outro conteúdo (o mesmo nome reenviado dias depois), o novo recebe o nome `<base>__<h8>.<ext>`; nada é sobrescrito.

## 7. Saúde (`saude.json`)

O arquivo `<DiretorioEstado>/saude.json` é regravado na partida e no início e fim de cada ciclo. O contrato está em [contracts/saude.md](../specs/001-inativacao-usuarios-waccess/contracts/saude.md).

- **Readiness**: a cada ciclo o serviço testa o WAccess (`SELECT 1`) e, no Inter, a APICondominio (`GET <prefixo>/saude`, com o prefixo da regra de `APICondominio:BaseUrl` da seção 3; 200 = disponível), mesmo sem arquivos a processar.
- **Nome da dependência de entrega**: no `saude.json` a chave continua `dependencias.replicacao` (contrato v1 inalterado; `NaoAplicavel` no Condomínio). No circuit breaker, nas métricas (rótulo `dependencia`) e nos logs, o identificador é `api-condominio` (antes `pasta-replicacao`).
- **`backlog.arquivoEntradaMaisAntigoDesde`** e a métrica `idade_arquivo_entrada_mais_antigo_s` mostram há quanto tempo o arquivo mais antigo está parado em `Input`, inclusive os travados por outro processo.
- **Liveness**: considere o serviço parado se `agora > proximoCicloPrevisto + 2 × intervaloSegundos + 300 s`.
- **`status`**:
  - `Saudavel`: tudo em ordem.
  - `Degradado`: alguma dependência ficou indisponível no ciclo; o trabalho fica pendente e é retentado automaticamente.
  - `Alerta`: há itens em `alertas[]` que precisam de ação.
- **Alertas**:

| Código | Significado | Ação |
| --- | --- | --- |
| `PENDENCIA_ACIMA_LIMITE` | Registro pendente há mais de `AlertaPendenciaHoras` (24 h) | Verificar a conectividade com o WAccess e as permissões; o acesso ainda não foi revogado |
| `PERMISSAO_NEGADA` | Falha de permissão em pasta | Corrigir as ACLs (seção 4) |
| `CONFIGURACAO_WACCESS` | Login, objeto ou permissão no banco | Verificar `ConnectionString:WAccess` e o usuário do banco |
| `ARQUIVO_OUTPUT_DESCONHECIDO` | Há na fila `Output` um arquivo que o serviço não gerou | Ele **não será entregue** ao Condomínio; remova-o ou reenvie pela entrada |
| `ENTREGA_PENDENTE_ACIMA_LIMITE` | Arquivo na fila `Output` do Inter há mais de `AlertaPendenciaHoras` (24 h) sem conseguir ser entregue ao Condomínio | Verificar a APICondominio (endereço, token, certificado) e a auditoria `log_recebimento.log`; ver `entrega.ultima_falha` (seção 12). O Condomínio ainda não recebeu essas inativações |
| `PERMISSAO_ABERTA_DADOS_PESSOAIS` | `Logs`, `Fail` ou o diretório de estado concede leitura a Everyone, Users ou Authenticated Users (Unix: "outros") | Restringir as ACLs (seção 4). Atenção: `%ProgramData%` concede leitura a Users por padrão |

## 8. Pontos de atenção conhecidos

- **CPF com mais de um cadastro no WAccess** (research R-02): todos os cadastros daquele CPF são inativados, e o log técnico registra o aviso `CpfComMultiplosCadastros`. **Regra confirmada pelo negócio em 2026-11-11.**
- **`IdNumber` gravado com pontuação no WAccess**: a busca usa os 11 dígitos, então esse cadastro resulta em `CPF_NAO_ENCONTRADO`.
- **Arquivos TXT em ANSI/Windows-1252** (acentos): o arquivo é rejeitado como `ARQUIVO_INVALIDO`. O sistema que gera os arquivos precisa gravar em UTF-8.
- **Proteção de branch no GitHub**: para o CI (`.github/workflows/ci.yml`) bloquear o merge, configure em *Settings → Branches* que `main` exige o check `ci / build-test`.

## 9. Validação manual (quickstart §4)

O roteiro está em [quickstart.md](../specs/001-inativacao-usuarios-waccess/quickstart.md). Os resultados da execução ficam registrados na seção 10.

## 10. Registro de validação

### 2026-11-11 — validação da implementação (ambiente local)

| Verificação | Resultado |
| --- | --- |
| Testes unitários (`Tests.Unit`) | 102/102 aprovados |
| Testes de contrato (`Tests.Contract`, SQL Server 2022 em container) | 50/50 aprovados |
| Testes de integração (`Tests.Integration`: fluxos, injeção de falhas, crash real com `FailFast`, replicação, Condomínio, ponta a ponta, telemetria, idempotência, carga) | 56/56 aprovados (+1 opt-in) |
| CA-20 opt-in contra o `W_ACCESS` local (`WACCESS_TESTE_LOCALDB=1`) | Aprovado: 2 cadastros inativados de verdade, senha ausente dos logs, `CHState` original restaurado |
| Carga, 1.000 registros (pool ligado) | p95 96,5 ms; 1.071 registros/min; 56 s — linha de base gravada em `Performance/linha-base.json` |
| Partida com `Settings:IntervalSeconds=9` e `Settings:Instancia=Matriz` | Encerra com código 1; mensagem cita as duas chaves; sem senha na saída |
| Partida real com o `appsettings.json` local (pastas `Files/`, entrada vazia) | 1º ciclo imediato; `saude.json` com `status=Saudavel` e as 3 dependências `Disponivel` |

### 2026-11-12 — feature 002: pastas novas, fila `Output`, `CHDownloadRequired` (ambiente local)

| Verificação | Resultado |
| --- | --- |
| Testes unitários (`Tests.Unit`) | 121/121 aprovados |
| Testes de contrato (`Tests.Contract`, inclui a varredura de nomes antigos de pasta) | 57/57 aprovados |
| Testes de integração (`Tests.Integration`: migração com crash e retomada, fila `Output`, destino indisponível, alerta de entrega, Condomínio sem `FolderPathInter`, carga) | 82/82 aprovados (+1 opt-in) |
| Carga, 1.000 registros | dentro do orçamento e sem regressão acima de 20% contra `Performance/linha-base.json` |
| CA-20 opt-in contra o `W_ACCESS` local | Aprovado: `CHState` e `CHDownloadRequired` gravados e depois restaurados |
| Cenário manual com `Files/Inter/Input/20261112111111.txt` (3 CPFs), diário novo | Inter: 3 `INATIVADO`, arquivo em `Processed`, entregue em `Condominio/Input` com `.traceparent`, `Output` vazio; banco: `CHState = 1` e `CHDownloadRequired = 1` nas 3 linhas. Condomínio (mesmo banco local): 3 `JA_INATIVO`, arquivo em `Processed` |
| Observação | Com o diário de `%ProgramData%`, o arquivo foi reconhecido como já processado pela versão anterior (mesmo conteúdo) e removido da entrada como duplicado, sem efeito no banco — comportamento de idempotência esperado. O alerta `PERMISSAO_ABERTA_DADOS_PESSOAIS` aparece na máquina de desenvolvimento por causa das ACLs herdadas |

## 11. Atualização para a versão com as pastas novas (feature 002)

A especificação está em [specs/002-ajustes-pastas-fluxo](../specs/002-ajustes-pastas-fluxo/).

- **Ordem obrigatória: atualize o Condomínio primeiro (ou na mesma janela) e depois o Inter.** Com o Condomínio novo e o Inter antigo, as entregas que o Inter antigo ainda fizer na pasta antiga são migradas pelo Condomínio a cada ciclo. Com o Inter novo e o Condomínio antigo, as entregas ficam paradas em `<FolderPathCondominio>/Input` até o Condomínio ser atualizado.
- Pastas antigas e novas: `Imput` → `Input`, `Auditoria` → `Logs`, `Processados` → `Processed`, `Falhas` → `Fail`. A migração é automática, a cada ciclo, enquanto existir alguma pasta antiga: os arquivos são movidos (com o `.traceparent`), os logs antigos são mesclados aos novos (linhas antigas antes das novas) e cada pasta antiga é removida quando fica vazia. Arquivos `.tmp` na pasta antiga não são tocados.
- No Inter, os arquivos que a versão antiga deixou em `Output` e que já foram entregues vão para `Processed` sem nova entrega; os ainda não entregues são entregues e depois vão para `Processed`.
- Nenhuma chave de configuração muda. O diário `estado.db` é atualizado sozinho na partida.
- Cadastros inativados pela versão antiga não recebem `CHDownloadRequired = 1` retroativamente; reenviar o CPF num arquivo grava a marca (status `JA_INATIVO`).

## 12. Entrega pela APICondominio (feature 003)

A especificação está em [specs/003-api-condominio](../specs/003-api-condominio/) e a decisão em [ADR 0002](adr/0002-apicondominio-processo-separado.md). Documentação da API:

- [docs/apicondominio/instalacao.md](apicondominio/instalacao.md): instalação no IIS, configuração, permissões e verificação;
- [docs/apicondominio/recuperacao.md](apicondominio/recuperacao.md): recuperação de acesso à interface web.

### Ordem de implantação

- **Ordem obrigatória: APICondominio primeiro, Inter depois** (research R-17).
  1. Instalar e configurar a APICondominio no servidor do Condomínio, com `InputFolder:Path` = `<FolderPathCondominio>/Input`.
  2. Validar com `GET /saude`, um envio por `curl` e o primeiro login ([instalacao.md](apicondominio/instalacao.md), seção 7).
  3. Atualizar o Inter, preencher `APICondominio:BaseUrl` e `APICondominio:Token` (seção 3) e reiniciar o serviço. Conferir no `saude.json` do Inter `dependencias.replicacao.status = Disponivel`.
- O serviço do Condomínio não muda.
- Se o Inter for atualizado antes de a API estar no ar, as entregas esperam em `Output` como falha transitória, sem perda. Depois de 24 h, aparece o alerta `ENTREGA_PENDENTE_ACIMA_LIMITE`.
- Os arquivos que já estavam em `Output` e ainda não tinham sido entregues seguem pela API.

### Como o Inter trata as respostas da API

| Resposta | O que o Inter faz | `entrega.ultima_falha` |
| --- | --- | --- |
| 201 ou 200 | Entrega confirmada; o arquivo sai de `Output` | — |
| 409 (já existe no Condomínio um arquivo de mesmo nome com outro conteúdo, ainda não consumido) | Tenta de novo no próximo ciclo (no máximo 1 vez por ciclo) | `DestinoOcupado` |
| 429 | Espera o tempo do `Retry-After`; sem o cabeçalho, `APICondominio:EsperaPadrao429Minutos` (15 min) | `Adiada429` |
| 400 ou 413 | Esse arquivo só é tentado de novo depois de `APICondominio:IntervaloReenvioDefinitivoMinutos` (60 min); os demais seguem | `Recusada400` / `Recusada413` |
| Conteúdo do arquivo não é UTF-8 válido (detectado no Inter, sem envio) | Mesmo intervalo de 60 min para esse arquivo | `ConteudoInvalido` |
| 401 | Suspende a fila **inteira** por `IntervaloReenvioDefinitivoMinutos`; depois tenta 1 entrega como sonda. Se a resposta provar que o token foi aceito (201/200, 409, ou 400/413 de validação do arquivo), as demais seguem no mesmo ciclo. Respostas que não provam o token mantêm a fila suspensa, sem outra sonda no ciclo: 429 (até o `Retry-After`), 400 `FORMULARIO_INVALIDO`/`HTTPS_OBRIGATORIO` ou sem código, 3xx/403/404/405 e falhas transitórias (mais 60 min). Conteúdo inválido não chega a testar o token: a próxima entrega assume como sonda | `Recusada401` |
| 5xx (inclusive 503), 408, timeout, conexão recusada ou cortada, erro de certificado | Falha transitória: novas tentativas com jitter no ciclo (pipeline `api-condominio`, `Resiliencia:Replicacao`); o circuit breaker pode abrir; nova tentativa no próximo ciclo | `Http<código>` (ex.: `Http503`), `Timeout` (inclusive 408), `Conexao` |
| Outro código não previsto (3xx, 403, 404, 405...) | Tratado como recusa definitiva desse arquivo: nova tentativa depois de `APICondominio:IntervaloReenvioDefinitivoMinutos`; os demais seguem | `Recusada<código>` (ex.: `Recusada404`) |

- Reiniciar o serviço do Inter zera essa agenda: toda pendência é tentada no primeiro ciclo. Depois de corrigir o token na API não é necessário (a sonda seguinte libera a fila), mas antecipa a entrega; depois de corrigir o token no próprio Inter, o reinício é obrigatório para ler a configuração.
- Nenhuma resposta tira o arquivo de `Output` sem entrega confirmada, e nenhuma refaz a inativação ou a auditoria.
- `ultima_falha` fica no diário (`estado.db`, tabela `entrega`), junto com o número de tentativas. O log técnico de cada tentativa traz o nome do arquivo, a situação, a tentativa, o código HTTP e a `correlacao` devolvida pela API, nunca o token ou o conteúdo.

### Diagnóstico por `ultima_falha`

| Valor | Onde olhar |
| --- | --- |
| `Recusada401` | `APICondominio:Token` (Inter) diferente de `Autenticacao:TokenAcesso` (API). Se o valor errado é o da API, corrija-o lá: a fila é entregue na sonda seguinte, sem reiniciar o Inter. Se é o do Inter, corrija `APICondominio:Token` e reinicie o serviço (a configuração é lida na partida); o reinício também zera a agenda e antecipa a entrega |
| `Adiada429` | A origem do Inter foi bloqueada na API por tokens errados (5 em 15 min). Confira o token e, se houver proxy à frente do IIS, `Rede:ProxiesConfiaveis` da API |
| `Recusada400` / `Recusada413` | A API recusou o nome ou o tamanho. Procure o arquivo em `log_recebimento.log` (`resultado=INVALIDO` ou `GRANDE_DEMAIS`) |
| `Recusada404`, `Recusada403`, `Recusada3xx` etc. | A requisição não chegou ao recebimento da API: em geral `APICondominio:BaseUrl` errado (caminho, site ou proxy). Confira o endereço e a regra da seção 3 |
| `ConteudoInvalido` | O arquivo em `Output` não está em UTF-8 válido. É raro, porque a entrada do Inter já exige UTF-8: confira se o arquivo foi alterado em `Output` |
| `DestinoOcupado` | O Condomínio ainda não consumiu o arquivo anterior de mesmo nome. Confira se o serviço do Condomínio está rodando |
| `Http503` | A API não consegue gravar em `InputFolder:Path` ou está sobrecarregada. Veja **Estado do serviço** (`/saude/detalhe`) na interface web |
| `Timeout` / `Conexao` | Rede, DNS, firewall de saída do Inter ou certificado do site (nome, validade, cadeia) |

A auditoria da API fica em `<Armazenamento:DiretorioDados>\Logs\log_recebimento.log` no servidor do Condomínio (padrão `%ProgramData%\APICondominio\Logs\log_recebimento.log`): uma linha por tentativa, com data, canal, origem, arquivo, SHA-256 e resultado.
