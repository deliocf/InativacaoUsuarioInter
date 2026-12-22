---

description: "Lista de tarefas da feature 003 — APICondominio e entrega do modo Inter via HTTP"
---

# Tasks: APICondominio — Recebimento de Arquivos e Entrega do Modo Inter via HTTP

**Input**: documentos de design em `specs/003-api-condominio/`

**Prerequisites**: [plan.md](./plan.md), [spec.md](./spec.md), [research.md](./research.md), [data-model.md](./data-model.md), [contracts/](./contracts/), [quickstart.md](./quickstart.md)

**Tests**: **obrigatórios**. O SDD (seção 7) pede testes automatizados unitários e de integração, e a constituição (Princípio V) exige teste de contrato, injeção de falhas e o ciclo red → green. Em cada fase, as tarefas de teste vêm **antes** da implementação e precisam falhar antes dela.

**Organization**: tarefas agrupadas por história de usuário (US1 a US6 da spec), para implementação e teste independentes.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: pode rodar em paralelo (arquivos diferentes, sem dependência de tarefa incompleta)
- **[Story]**: história à qual a tarefa pertence (US1 a US6)
- Os caminhos são relativos à raiz do repositório

## Path Conventions

- API nova: `src/APICondominio/`; testes: `tests/APICondominio.Tests/{Unit,Contract,Integration,InjecaoFalhas,Comum}/`
- Serviço existente: `src/InativacaoUsuarioInter.Service/`; testes: `tests/InativacaoUsuarioInter.Tests.{Unit,Contract,Integration,Comum}/`
- **Nunca editar** `src/InativacaoUsuarioInter.Service/appsettings.json` (FR-028). Ele é ignorado pelo Git, e o SHA-256 registrado é `674a6bd2da78aff82fffccae9b2108c8c953d5f406a370926594ec5a71b60bc5`
- **Nunca editar** `src/InativacaoUsuarioInter.Setup/` (FR-030)

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: gate de governança, proteção do `appsettings.json` e criação dos projetos

- [X] T001 Obter a aprovação de um responsável técnico para o ADR e mudar o status de "Proposto" para "Aceito" (com data e nome de quem aprovou) em `docs/adr/0002-apicondominio-processo-separado.md`. **Bloqueia todas as tarefas de implementação** (constituição, Princípio I, gate 6)
- [X] T002 [P] Criar o teste de contrato CA-22 em `tests/InativacaoUsuarioInter.Tests.Contract/Configuracao/AppSettingsInalteradoTests.cs`. O teste localiza `src/InativacaoUsuarioInter.Service/appsettings.json` subindo a partir do diretório de saída até achar `global.json`, calcula o SHA-256 e compara com `674a6bd2da78aff82fffccae9b2108c8c953d5f406a370926594ec5a71b60bc5`. Se o arquivo não existir (CI), o teste é pulado com `Assert.Skip("appsettings.json local ausente (ignorado pelo Git)")`
- [X] T003 Criar `src/APICondominio/APICondominio.csproj`:
  - **SDK e opções de compilação**: `Microsoft.NET.Sdk.Web`, `net10.0`, `Nullable` e `ImplicitUsings` habilitados, `TreatWarningsAsErrors=true`, `EnableNETAnalyzers=true`, `AnalysisLevel=latest`, `RootNamespace=APICondominio`, `InternalsVisibleTo` para `APICondominio.Tests` e `InativacaoUsuarioInter.Tests.Comum`.
  - **Pacotes**: `Microsoft.AspNetCore.Identity.EntityFrameworkCore`, `Microsoft.EntityFrameworkCore.Sqlite`, `Microsoft.EntityFrameworkCore.Design` (`PrivateAssets=all`), `Polly.Core` 8.9.1, `OpenTelemetry.Extensions.Hosting` 1.21.0, `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.21.0 e `OpenTelemetry.Instrumentation.AspNetCore` estável.
  - **Versões de EF e Identity**: usar 11.0.x se suportarem `net10.0`; senão, 10.0.x, com um comentário no `.csproj` explicando a escolha.
  - **Publicação**: `appsettings.Development.json` com `CopyToPublishDirectory=Never`.
- [X] T004 Criar `tests/APICondominio.Tests/APICondominio.Tests.csproj` no mesmo molde de `tests/InativacaoUsuarioInter.Tests.Integration/InativacaoUsuarioInter.Tests.Integration.csproj`:
  - **Projeto**: `OutputType=Exe`, `TreatWarningsAsErrors`, `<Using Include="Xunit" />`, `xunit.runner.json`.
  - **Pacotes**: `xunit.v3` 4.0.3, `Microsoft.NET.Test.Sdk` 18.12.0, `xunit.runner.visualstudio` 4.0.1, `Microsoft.AspNetCore.Mvc.Testing` (linha compatível com `net10.0`), `Microsoft.Extensions.TimeProvider.Testing` 11.0.0, `OpenTelemetry.Exporter.InMemory` 1.21.0.
  - **Referência**: `ProjectReference` para `src/APICondominio/APICondominio.csproj`.
  - **Pastas**: `Unit/`, `Contract/`, `Integration/`, `InjecaoFalhas/`, `Comum/`.
- [X] T005 Incluir `src/APICondominio/APICondominio.csproj` na pasta `/src/` e `tests/APICondominio.Tests/APICondominio.Tests.csproj` na pasta `/tests/` de `src/InativacaoUsuarioInter.Service.slnx`. Conferir que `dotnet build src/InativacaoUsuarioInter.Service.slnx` passa
- [X] T006 [P] Adicionar `Microsoft.Extensions.Http` 11.0.0 a `src/InativacaoUsuarioInter.Service/InativacaoUsuarioInter.Service.csproj` (IHttpClientFactory, research R-10)

**Checkpoint**: ADR aprovado, solução compilando com os dois projetos novos e guarda do CA-22 ativa

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: núcleo da APICondominio compartilhado pela integração (US1) e pelo upload (US5): configuração, nomes, gravação atômica, auditoria, resiliência, telemetria, saúde e fixture de testes

**⚠️ CRITICAL**: nenhuma história começa antes desta fase

### Tests for Foundational ⚠️

- [X] T007 Criar a fixture de testes em `tests/APICondominio.Tests/Comum/FabricaApi.cs`:
  - `WebApplicationFactory<Program>` com `UseKestrel` em porta livre de loopback (HTTPS com certificado de desenvolvimento e HTTP opcional para o teste de `HTTPS_OBRIGATORIO`);
  - ambiente `Testing`, `InputFolder` e `DiretorioDados` temporários e únicos, token fixo de teste;
  - `FakeTimeProvider` opcional, exportadores em memória de traces, métricas e logs;
  - helpers `EnviarAsync(nome, dados, token, ipEncaminhado?)` (multipart) e `LerAuditoria()`.
- [X] T008 [P] Testes unitários em `tests/APICondominio.Tests/Unit/ValidadorNomeArquivoTests.cs` (research R-07), cobrindo cada regra literalmente.
  - **Recusas com `NOME_INVALIDO`**:
    - vazio ou só espaços;
    - mais de 200 caracteres;
    - `Path.GetFileName(nome) != nome` (`a/b.txt`, `a\b.txt`, `C:x.txt`, `..\x.txt`, `/abs.txt`);
    - caracteres de `Path.GetInvalidFileNameChars()` ou de controle;
    - termina em `.` ou espaço;
    - começa com `.`;
    - base reservada `CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9` com qualquer extensão;
    - extensão `.tmp`.
  - **Canal integração**: sem extensão → `.txt` (`movimento_002` → `movimento_002.txt`); `.txt`/`.json` em qualquer caixa mantidos (`ARQ.TXT` fica `ARQ.TXT`, nunca `.txt.txt`); outra extensão → `EXTENSAO_NAO_ACEITA` (inclui `movimento.2026`).
  - **Canal upload**: extensão obrigatória, só `.txt`/`.json`.
- [X] T009 [P] Testes do layout da auditoria ([contracts/auditoria-recebimento.md](./contracts/auditoria-recebimento.md)): unitários em `tests/APICondominio.Tests/Unit/EscritorAuditoriaTests.cs` e de contrato em `tests/APICondominio.Tests/Contract/AuditoriaContratoTests.cs`.
  - **Formato da linha**: `<ISO 8601 com fuso, segundos> | <integracao|upload> | <origem=IP|usuario=nome> | arquivo=<nome> | sha256=<64 hex minúsculos ou -> | resultado=<CRIADO|IDENTICO|CONFLITO|INVALIDO|NAO_AUTORIZADO|BLOQUEADO|GRANDE_DEMAIS|FALHA|INDISPONIVEL>`, UTF-8 sem BOM, terminada em CRLF.
  - **Sanitização**: controles, `|`, CR e LF viram `_`; máximo de 200 caracteres; `-` quando o nome está ausente.
  - **Escrita**: somente acréscimo (nunca trunca). 50 gravações concorrentes não misturam linhas.
  - **Leitura**: o arquivo pode ser aberto para leitura durante a escrita.
- [X] T010 [P] Testes de integração do gravador em `tests/APICondominio.Tests/Integration/GravadorDestinoTests.cs`, com pasta temporária real:
  - arquivo novo → `CRIADO`, com o conteúdo de texto gravado em UTF-8 **sem BOM**;
  - mesmo nome e mesmo conteúdo → `IDENTICO`, sem gravar;
  - mesmo nome e conteúdo diferente → `CONFLITO`, com o original intacto byte a byte;
  - bytes do upload preservados exatamente;
  - arquivo final que é link simbólico → `CONFLITO`, sem ler o alvo (pulado se o SO não permitir criar o link);
  - 20 gravações simultâneas com o mesmo nome → exatamente uma `CRIADO`, as demais `IDENTICO` (mesmo conteúdo) ou `CONFLITO` (conteúdo diferente) (CA-20);
  - nenhum `*.apicondominio.tmp` sobra ao final;
  - o caminho final sempre começa com a raiz mais o separador.
- [X] T011 [P] Testes de contrato da configuração em `tests/APICondominio.Tests/Contract/ConfiguracaoContratoTests.cs`, cobrindo cada linha de [contracts/configuracao.md §1](./contracts/configuracao.md):
  - **Obrigatórias**: `InputFolder:Path` absoluta e `Autenticacao:TokenAcesso` com 32 ou mais caracteres fora de `Development`/`Testing`.
  - **Faixas**:
    - `Recebimento:TamanhoMaximoBytes` 1 KiB a 16 MiB (padrão 1048576);
    - `Recebimento:MaxConcorrencia` 1–256 (16);
    - `Recebimento:FilaMaxima` 0–1024 (32);
    - `Protecao:TentativasTokenInvalido` 1–100 (5);
    - `Protecao:JanelaMinutos` e `Protecao:BloqueioMinutos` 1–1440 (15);
    - `Protecao:MaxOrigensMonitoradas` 100–1.000.000 (10000);
    - `Sessao:ExpiracaoMinutos` 5–480 (30);
    - `Senha:TamanhoMinimo` ≥ 8;
    - `Resiliencia:Destino:MaxTentativas` 0–10;
    - `Resiliencia:Destino:TimeoutOperacaoSegundos` 1–300;
    - `Recebimento:LimpezaIntervaloMinutos` e `Recebimento:IdadeMinimaTemporarioMinutos` 5–1440 (60);
    - `Recebimento:RetryAfterSobrecargaSegundos` 1–300 (5);
    - `Armazenamento:SqliteBusyTimeoutMs` 100–60000 (5000).
  - **Localização**: `Armazenamento:DiretorioDados` não pode ficar dentro de `InputFolder:Path`.
  - **`InputFolder:CriarSeAusente`**: com `false` (padrão) e pasta ausente, a partida falha; com `true`, a pasta é criada.
  - **Sigilo**: nenhuma mensagem de validação contém o valor do token.
  - **Ordem das fontes**: o arquivo apontado por `APICONDOMINIO_CONFIG` sobrepõe `appsettings.json`, e as variáveis `APICONDOMINIO_*` sobrepõem o arquivo.

### Implementation for Foundational

- [X] T012 [P] Criar `src/APICondominio/Configuracao/Opcoes.cs` com os padrões de [contracts/configuracao.md](./contracts/configuracao.md):
  - classes `InputFolderOptions` (`Path`, `CriarSeAusente`), `AutenticacaoOptions` (`TokenAcesso`, com `ToString()` que omite o token), `ArmazenamentoOptions` (`DiretorioDados`, padrão `%ProgramData%\APICondominio`), `RecebimentoOptions`, `ProtecaoOptions`, `RedeOptions` (`ProxiesConfiaveis`), `SessaoOptions`, `SenhaOptions` (`TamanhoMinimo`, `BloqueioTentativas`, `BloqueioMinutos`), `ResilienciaDestinoOptions` (+ `CircuitoOptions`: `TaxaFalha` 0.5, `JanelaSegundos` 30, `MinimoChamadas` 3, `PausaSegundos` 60) e `TelemetriaOptions`;
  - padrões de `ResilienciaDestinoOptions`: `MaxTentativas` 3, `AtrasoBaseMs` 200, `AtrasoMaximoMs` 2000, `TimeoutOperacaoSegundos` 30;
  - `RecebimentoOptions` inclui `LimpezaIntervaloMinutos` (60), `IdadeMinimaTemporarioMinutos` (60) e `RetryAfterSobrecargaSegundos` (5); `ArmazenamentoOptions` inclui `SqliteBusyTimeoutMs` (5000). Nenhum timeout ou intervalo fica fixo no código (constituição, Restrições Técnicas).
- [X] T013 Criar `src/APICondominio/Configuracao/Validadores.cs` e `src/APICondominio/Configuracao/FontesConfiguracao.cs`:
  - **Validadores**: um `IValidateOptions<T>` por seção, com as regras de T011, citando a chave e nunca o valor do token.
  - **Fontes, nesta ordem**: `appsettings.json`, `appsettings.{Ambiente}.json`, o arquivo externo opcional (`APICONDOMINIO_CONFIG` ou `%ProgramData%\APICondominio\appsettings.Local.json`) e as variáveis com prefixo `APICONDOMINIO_` (research R-02).
- [X] T014 [P] Criar `src/APICondominio/Telemetria/Instrumentacao.cs`:
  - `ActivitySource` e `Meter` com o nome `APICondominio`;
  - constantes de atributos: `canal`, `arquivo`, `resultado`, `idempotency_key`, `http.response.status_code`, `status_detalhado`;
  - métricas: contador `recebimentos` (tags `canal`, `resultado`), histograma `recebimento.duracao` (ms), gauge `origens_bloqueadas`, gauge `circuito_estado` (tag `dependencia`; 0 fechado, 1 aberto, 2 meio-aberto) e contador `retentativas` (tag `dependencia`);
  - método `IniciarRaiz(nome)`, que abre a Activity **sem pai remoto**: o `traceparent` recebido é ignorado (research R-12).
- [X] T015 [P] Criar `src/APICondominio/Recebimento/ResultadoRecebimento.cs`:
  - enum `ResultadoRecebimento` e códigos com o mapeamento HTTP de [data-model.md §2.2](./data-model.md): `CRIADO` 201; `IDENTICO` 200; `INVALIDO` 400 (`CAMPO_AUSENTE`, `DADOS_VAZIOS`, `NOME_INVALIDO`, `EXTENSAO_NAO_ACEITA`, `FORMULARIO_INVALIDO`, `HTTPS_OBRIGATORIO`); `NAO_AUTORIZADO` 401 (`TOKEN_INVALIDO`); `CONFLITO` 409; `GRANDE_DEMAIS` 413 (`LIMITE_EXCEDIDO`); `BLOQUEADO` 429 (`ORIGEM_BLOQUEADA`); `FALHA` 500 (`ERRO_INTERNO`, `AUDITORIA_INDISPONIVEL`); `INDISPONIVEL` 503 (`DESTINO_INDISPONIVEL`, `SOBRECARGA`);
  - record `RespostaRecebimento(resultado, codigo, arquivo, mensagem, correlacao)`, serializado em camelCase;
  - mensagens fixas em português por código.
- [X] T016 [P] Implementar `src/APICondominio/Recebimento/ValidadorNomeArquivo.cs` (research R-07), com `Validar(string? nome, CanalRecebimento canal)` → `(bool valido, string? nomeFinal, string? codigo)`. Fazer T008 passar.
- [X] T017 Implementar `src/APICondominio/Resiliencia/PipelineDestino.cs`. Pipeline Polly.Core chamado `destino`, com:
  - **Retry**: exponencial, com jitter, só para transitórios: `IOException` de compartilhamento ou bloqueio (HResult 32/33), erros de rede em caminho UNC e timeout.
  - **Circuit breaker**: conforme `Resiliencia:Destino:Circuito`.
  - **Timeout**: `TimeoutOperacaoSegundos` por tentativa.
  - **Classificação**: `UnauthorizedAccessException`, disco cheio (HResult 112/39), diretório inexistente e circuito aberto viram `INDISPONIVEL/DESTINO_INDISPONIVEL` (503); o restante vira `FALHA/ERRO_INTERNO` (500).
  - **Telemetria**: atualiza o gauge `circuito_estado` e incrementa `retentativas` a cada nova tentativa.
- [X] T018 Implementar `src/APICondominio/Recebimento/GravadorDestino.cs` (`IGravadorDestino`), seguindo research R-06, com dois métodos: `GravarTextoAsync(nomeFinal, string dados, ct)` (UTF-8 sem BOM) e `GravarBytesAsync(nomeFinal, Stream, long tamanho, ct)`. Os dois devolvem `ResultadoGravacao(resultado, nomeFinal, sha256)`.
  - **Passos**:
    1. Conferir o prefixo da raiz com `GetFullPath`.
    2. Se o arquivo final existir, comparar o hash. Um final com `LinkTarget != null` vira `CONFLITO`.
    3. Escrever em `<raiz>\<guid:N>.apicondominio.tmp` com `FileMode.CreateNew`, `FileOptions.WriteThrough | Asynchronous` e `Flush(true)`, calculando o hash durante a escrita.
    4. `File.Move(tmp, final, overwrite:false)`. Se ele falhar com `IOException` porque o arquivo já existe, voltar à comparação do passo 2.
    5. Apagar o temporário em `finally`.
  - **Resiliência**: tudo roda no `PipelineDestino`.
  - **Telemetria**: span `destino.gravar` com `idempotency_key`.
  - **Testes**: ponto de falha `IPontoFalhaApi.AposTemporario`, no-op fora do ambiente `Testing`.
  - Fazer T010 passar.
- [X] T019 [P] Implementar `src/APICondominio/Recebimento/LimpezaTemporarios.cs` (`BackgroundService`). Na partida e a cada `Recebimento:LimpezaIntervaloMinutos`, remove de `InputFolder:Path` os arquivos `*.apicondominio.tmp` mais velhos que `Recebimento:IdadeMinimaTemporarioMinutos`, e **nunca** outros `.tmp`. Cada execução abre o span raiz `manutencao.limpar_temporarios` (atributos `resultado` e `arquivos_removidos`) e registra em log quantos removeu
- [X] T020 Implementar `src/APICondominio/Auditoria/EscritorAuditoria.cs` (`IEscritorAuditoria.RegistrarAsync(LinhaAuditoria, ct)`), seguindo research R-09:
  - arquivo `<DiretorioDados>\Logs\log_recebimento.log`, com o diretório criado se ausente;
  - `SemaphoreSlim(1)`, `FileMode.Append`, `FileShare.Read`, um único `Write` por linha seguido de `Flush(true)`.
  - Fazer T009 passar.
- [X] T021 Compor a base em `src/APICondominio/Program.cs`:
  - **Configuração e partida**: fontes (T013), options com `ValidateOnStart`, criação de `DiretorioDados`, verificação ou criação de `InputFolder:Path`, `public partial class Program`.
  - **Limites de corpo (R-05)**: `IISServerOptions.MaxRequestBodySize`, `KestrelServerOptions.Limits.MaxRequestBodySize` e `FormOptions.MultipartBodyLengthLimit`/`ValueLengthLimit` iguais a `TamanhoMaximoBytes + 65536`.
  - **Concorrência (R-15)**: `AddRateLimiter` com a política `recebimento` (`ConcurrencyLimiter`, `PermitLimit=MaxConcorrencia`, `QueueLimit=FilaMaxima`). `OnRejected` responde 503 `SOBRECARGA` com `Retry-After` = `Recebimento:RetryAfterSobrecargaSegundos` e o corpo JSON do contrato.
  - **Rede e erros**: `UseForwardedHeaders` só quando `Rede:ProxiesConfiaveis` não estiver vazio (KnownProxies = lista; senão os cabeçalhos são ignorados). `UseHsts`. Tratador de exceção que responde o JSON `FALHA/ERRO_INTERNO` em `/api/*` e a página `/Erro` no resto, sem detalhes.
  - **Telemetria**: OpenTelemetry (fonte `APICondominio`, instrumentação ASP.NET Core, OTLP só com `Telemetria:OtlpEndpoint`), logs via OpenTelemetry.
  - **Serviços**: registro de T016 a T020.
- [X] T022 [P] Criar os arquivos de configuração e publicação:
  - `src/APICondominio/web.config`: `AspNetCoreModuleV2`, `hostingModel="inprocess"`, `requestFiltering/requestLimits@maxAllowedContentLength="4194304"` (R-05).
  - `src/APICondominio/appsettings.json`: só placeholders, `<CAMINHO_INPUT_CONDOMINIO>` e `<TOKEN_GERADO_32+_CARACTERES>`, mais os padrões.
  - `src/APICondominio/appsettings.Development.json`: token fictício com 32 ou mais caracteres e `InputFolder` em `%TEMP%`; não publicado.
  - `src/APICondominio/Properties/launchSettings.json`: perfil `https`.
- [X] T023 Implementar `src/APICondominio/Saude/EndpointSaude.cs`: `GET /saude` anônimo, que responde 200 `{"status":"ok"}` quando `InputFolder:Path` está acessível para escrita (cria e apaga um `<guid>.apicondominio.tmp`) e o diretório de logs existe; senão, 503 `{"status":"indisponivel"}`, sem outros detalhes. Contrato e teste em `tests/APICondominio.Tests/Contract/SaudeContratoTests.cs`

**Checkpoint**: gravador, validador, auditoria, configuração e saúde prontos e testados. As histórias podem começar

---

## Phase 3: User Story 1 - Receber arquivos de integração com segurança (Priority: P1) 🎯 MVP

**Goal**: `POST /api/arquivos` autenticado por token grava o arquivo, íntegro e atômico, em `InputFolder:Path`, com as respostas do contrato, o limite de tentativas por origem e a auditoria.

**Independent Test**: com a API apontando para uma pasta temporária, rodar os comandos `curl` da seção 4 de [quickstart.md](./quickstart.md) e conferir respostas, arquivos e `log_recebimento.log`.

### Tests for User Story 1 ⚠️

> Escrever primeiro e confirmar que falham.

- [X] T024 [P] [US1] Testes de contrato em `tests/APICondominio.Tests/Contract/ApiArquivosContratoTests.cs`, cobrindo cada linha das tabelas "Ordem de processamento" e "Respostas" de [contracts/api-arquivos.md](./contracts/api-arquivos.md):
  - **Corpo**: campos JSON `resultado`, `codigo`, `arquivo`, `mensagem`, `correlacao` e `Content-Type: application/json; charset=utf-8`.
  - **Códigos**: 413 `LIMITE_EXCEDIDO` com corpo JSON para `Dados` acima do limite (nunca 404.13); 400 `HTTPS_OBRIGATORIO` por HTTP simples; `application/x-www-form-urlencoded` aceito; outro `Content-Type` → 400 `FORMULARIO_INVALIDO`; `Retry-After` em 429 e em 503 `SOBRECARGA`.
  - **Ordem**: token inválido com nome inválido → 401, porque o token é conferido antes dos campos.
  - **Sigilo**: o corpo nunca contém caminho físico, token, conteúdo ou nome de exceção.
- [X] T025 [P] [US1] Testes de integração em `tests/APICondominio.Tests/Integration/RecebimentoIntegracaoTests.cs`, cobrindo os cenários 1 a 11 da US1 da spec:
  - CA-01 (201 e conteúdo exato);
  - CA-02 (sem extensão → `.txt` único);
  - cenário 3 (`movimento_003.json` mantido);
  - CA-03 (sem token ou token errado → 401 e nenhum arquivo, nem `.tmp`);
  - CA-04 (`..\fora.txt`, `a.exe` → 400 e nada fora nem dentro da pasta);
  - CA-05 (campo ausente → 400; acima do limite → 413);
  - CA-06 (acentos e várias linhas preservados em UTF-8 sem BOM);
  - CA-07 (repetição → 200, sem arquivo novo);
  - CA-08 (conteúdo diferente → 409, original intacto);
  - CA-20 (20 envios simultâneos);
  - uma linha de auditoria por tentativa, com o `resultado` correspondente.
- [X] T026 [P] [US1] Testes unitários do token e do limitador, com `FakeTimeProvider`:
  - `tests/APICondominio.Tests/Unit/VerificadorTokenTests.cs`: igual, diferente, vazio, nulo e tamanhos diferentes;
  - `tests/APICondominio.Tests/Unit/LimitadorTentativasTokenTests.cs`: 5 falhas em 15 min bloqueiam por 15 min; falhas fora da janela não somam; o bloqueio expira; outra origem não é afetada; com o teto de `MaxOrigensMonitoradas` atingido, as entradas mais antigas sem bloqueio ativo são descartadas; a limpeza remove expiradas.
- [X] T027 [P] [US1] Testes de integração da proteção em `tests/APICondominio.Tests/Integration/ProtecaoTokenTests.cs`:
  - com `Rede:ProxiesConfiaveis=["127.0.0.1"]` e `X-Forwarded-For` simulando origens: 5 tokens errados → 401; o 6º → 429 `ORIGEM_BLOQUEADA` com `Retry-After`, mesmo com token correto e sem ler o corpo; outra origem com token válido → 201 (SC-006a);
  - sem `ProxiesConfiaveis`, `X-Forwarded-For` é ignorado;
  - a auditoria registra `NAO_AUTORIZADO` e `BLOQUEADO` sem o token tentado.
- [X] T028 [P] [US1] Testes de injeção de falhas em `tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs`:
  - destino sem permissão de escrita (ACL de negação no Windows; pulado com motivo fora do Windows) → 503 `DESTINO_INDISPONIVEL`, sem nada parcial visível;
  - destino removido durante a execução → 503;
  - arquivo final bloqueado por outro processo (`FileShare.None`) → retry e depois 503;
  - queda entre o temporário e o `Move` (ponto `AposTemporario` lançando exceção) → nenhum arquivo final, e o temporário é removido pela `LimpezaTemporarios` (com `FakeTimeProvider` avançado 1 h);
  - circuito `destino` aberto → 503 imediato;
  - diretório `Logs` sem permissão → 500 `AUDITORIA_INDISPONIVEL`; depois de restaurar a permissão, o reenvio recebe 200 e a linha `IDENTICO` (FR-032).
- [X] T029 [P] [US1] Teste de telemetria em `tests/APICondominio.Tests/Integration/TelemetriaRecebimentoTests.cs`:
  - todo recebimento tem os spans `recebimento.integracao` e `destino.gravar`, com `canal`, `arquivo`, `resultado`, `idempotency_key` e `http.response.status_code`;
  - um `traceparent` enviado na requisição **não** vira pai do span;
  - as métricas `recebimentos` e `recebimento.duracao` são emitidas;
  - nenhum span, log ou métrica contém o token, o conteúdo de `Dados` ou o IP de origem (SC-007);
  - cobertura dos trabalhos fora de requisição: a limpeza de temporários abre `manutencao.limpar_temporarios`, o seed abre `identidade.seed` e o comando de recuperação abre `identidade.gerar_recuperacao`, cada um como span raiz com `resultado` (Princípio IV: nenhum trabalho sem span).

### Implementation for User Story 1

- [X] T030 [P] [US1] Implementar `src/APICondominio/Recebimento/VerificadorToken.cs`: `CryptographicOperations.FixedTimeEquals` sobre `SHA256.HashData(UTF8(recebido))` e `SHA256.HashData(UTF8(esperado))`. Token nulo ou vazio é sempre inválido
- [X] T031 [P] [US1] Implementar `src/APICondominio/Recebimento/LimitadorTentativasToken.cs` (singleton, `TimeProvider`, research R-08):
  - `EstaBloqueada(ip, out TimeSpan restante)` e `RegistrarFalha(ip)`;
  - janela, limite e duração vindos de `ProtecaoOptions`;
  - teto `MaxOrigensMonitoradas` e limpeza periódica;
  - atualiza o gauge `origens_bloqueadas` e registra em log o início e o fim de cada bloqueio com `origem_hash` (12 primeiros caracteres hexadecimais do SHA-256 do IP), **nunca** o IP em claro; o IP em claro fica só na auditoria (os logs técnicos são exportados, research R-08/R-12).
- [X] T032 [US1] Implementar `src/APICondominio/Recebimento/EndpointArquivos.cs`:
  - `MapPost("/api/arquivos")` com `.DisableAntiforgery()` e `.RequireRateLimiting("recebimento")`;
  - executa as etapas de 1 a 9 de [contracts/api-arquivos.md](./contracts/api-arquivos.md) na ordem exata: HTTPS → origem bloqueada (antes de ler o corpo) → leitura do formulário com limite (`BadHttpRequestException` 413 → `LIMITE_EXCEDIDO`; `Content-Type` inválido → `FORMULARIO_INVALIDO`) → token (`RegistrarFalha` em 401) → campos (`CAMPO_AUSENTE`, `DADOS_VAZIOS`, tamanho UTF-8 de `Dados` > limite → 413, `ValidadorNomeArquivo` com canal integração) → `GravadorDestino.GravarTextoAsync` → `EscritorAuditoria`;
  - auditoria **obrigatória** antes de responder `CRIADO`/`IDENTICO` (falha → 500 `AUDITORIA_INDISPONIVEL`) e de melhor esforço nas recusas;
  - span raiz `recebimento.integracao`, métricas e resposta `RespostaRecebimento` com `correlacao` igual ao TraceId.
  - Fazer T024 a T029 passarem.
- [X] T033 [US1] Registrar `VerificadorToken`, `LimitadorTentativasToken` e `EndpointArquivos` em `src/APICondominio/Program.cs` e rodar a seção 4 de [quickstart.md](./quickstart.md) manualmente

**Checkpoint**: US1 funcional e testada de forma isolada. Este é o MVP: a API já recebe arquivos por integração

---

## Phase 4: User Story 2 - Inter entrega o resultado à APICondominio (Priority: P1)

**Goal**: no modo Inter, o `ServicoReplicacao` troca a cópia para `{FolderPathCondominio}/Input` por um POST à APICondominio. A entrega só é concluída depois de 201 ou 200, e o restante do fluxo da spec 002 não muda.

**Independent Test**: com o serviço no modo Inter e uma APICondominio real em Kestrel, depositar um arquivo em `{FolderPathInter}/Input` e verificar, depois de 1 ciclo, o arquivo no `InputFolder` da API, a cópia em `Processed`, `Output` vazio e **nada** em `{FolderPathCondominio}/Input` (CA-16, CA-17).

### Tests for User Story 2 ⚠️

- [X] T034 [US2] Criar o injetor de respostas da API, só para testes, em `src/APICondominio/Testes/InjetorRespostasTeste.cs`, registrado em `src/APICondominio/Program.cs` **apenas** quando o ambiente for `Testing`, como o `PontoFalhaProcesso` do serviço:
  - middleware que força o status (401/409/413/429 com `Retry-After`/500/503) nas próximas N requisições a `/api/arquivos`;
  - atraso configurável **depois** da gravação, antes da resposta (para simular timeout depois de gravar);
  - captura dos cabeçalhos recebidos (usada por T037);
  - controle pela fixture via `IInjetorRespostasTeste`.
- [X] T035 [US2] Criar a fixture compartilhada `tests/InativacaoUsuarioInter.Tests.Comum/ApiCondominioFixture.cs` e adicionar ao `tests/InativacaoUsuarioInter.Tests.Comum/InativacaoUsuarioInter.Tests.Comum.csproj` uma `ProjectReference` para `src/APICondominio/APICondominio.csproj` e o pacote `Microsoft.AspNetCore.Mvc.Testing`.
  - **A fixture**: sobe a APICondominio real em Kestrel (ambiente `Testing`, porta livre, `http://localhost`, token de teste), com o `InputFolder` configurável (padrão: pasta temporária separada de `RaizCondominio`), e expõe `BaseUrl`, `Token`, `InputFolder`, `LerAuditoria()` e `Parar()`/`Iniciar()`.
  - **Em `tests/InativacaoUsuarioInter.Tests.Comum/AmbienteTeste.cs`**: adicionar `UsarApi(ApiCondominioFixture)`, que define `APICondominio:BaseUrl`, `APICondominio:Token` e os timeouts curtos de `Resiliencia:Replicacao` já usados.
- [X] T036 [P] [US2] Testes unitários em `tests/InativacaoUsuarioInter.Tests.Unit/Replicacao/EnderecoApiCondominioTests.cs`, cobrindo a tabela "Endereço" de [contracts/entrega-inter.md](./contracts/entrega-inter.md):
  - `https://api.condominio.com.br` → `…/api/arquivos`;
  - `https://host/APICondominio/` → `https://host/APICondominio/api/arquivos`;
  - `https://host/api/arquivos` → como está (sem diferenciar maiúsculas);
  - sonda = prefixo + `/saude`;
  - `http` aceito só para `localhost` nos ambientes `Development`/`Testing`.
- [X] T037 [P] [US2] Testes de contrato em `tests/InativacaoUsuarioInter.Tests.Contract/Replicacao/EnvioApiContratoTests.cs`, contra a API real via `ApiCondominioFixture`:
  - a requisição tem exatamente `NomeArquivo` (igual a `entrega.nome_destino`, com a extensão original `.txt` ou `.json`), `Dados` (bytes da fila decodificados em UTF-8, sem o BOM) e `TokenAcesso` (igual a `APICondominio:Token`);
  - nenhum cabeçalho `traceparent` (conferido pela captura de cabeçalhos do `InjetorRespostasTeste`, T034, ativo só no ambiente `Testing` da API).
  - Em `tests/InativacaoUsuarioInter.Tests.Contract/Replicacao/ReplicacaoContratoTests.cs`, remover as asserções da cópia por pasta (`.tmp` → rename em `{FolderPathCondominio}/Input`) e manter só as regras da v2 que continuam valendo: reconciliação, limpeza de `Output`, desconhecidos.
- [X] T038 [P] [US2] Testes de contrato da configuração do serviço em `tests/InativacaoUsuarioInter.Tests.Contract/Configuracao/ConfiguracaoContratoTests.cs`, cobrindo [contracts/configuracao.md §2](./contracts/configuracao.md):
  - **Inter**: exige `APICondominio:BaseUrl` (URL absoluta `https`; `http://localhost` só em `Development`/`Testing`) e `APICondominio:Token` não vazio; **não** exige `SharePointFolder:FolderPathCondominio`.
  - **Condomínio**: continua exigindo `FolderPathCondominio` e ignora `APICondominio:*`.
  - **Reenvio**: `APICondominio:IntervaloReenvioDefinitivoMinutos` 5–1440, padrão 60; `APICondominio:EsperaPadrao429Minutos` 1–1440, padrão 15.
  - **Sigilo**: as mensagens de validação nunca contêm o token.
- [X] T039 [US2] Reescrever `tests/InativacaoUsuarioInter.Tests.Integration/Replicacao/ReplicacaoTests.cs` para a entrega via API:
  - **Casos novos**:
    - arquivo íntegro → entregue no mesmo ciclo, cópia em `Processed`, `Output` vazio e `{RaizCondominio}/Input` inexistente (CA-16, CA-17, SC-001);
    - arquivo misto → só a parte de sucesso é enviada, com o nome do original, e a parte de falhas vai para `Fail`;
    - resposta 200 (arquivo já presente na API) é tratada como `Entregue`.
  - **Mantidos**: os casos de reconciliação ainda válidos.
  - **Remoção**: apagar `tests/InativacaoUsuarioInter.Tests.Integration/Replicacao/CopiaParcialTests.cs`. A atomicidade agora é da API e está coberta por T010 e T028. Registrar a remoção no commit.
- [X] T040 [US2] Adaptar à entrega via API (usando `ApiCondominioFixture` e trocando as asserções de `{RaizCondominio}/Input` pelo `InputFolder` da API) os testes abaixo:
  - **Ajustes de asserção**:
    - `tests/InativacaoUsuarioInter.Tests.Integration/FluxoInter/FluxoInterTests.cs`;
    - `tests/InativacaoUsuarioInter.Tests.Integration/Idempotencia/ExecucaoDuplaTests.cs`;
    - `tests/InativacaoUsuarioInter.Tests.Contract/EstruturaDiretorios/EstruturaTests.cs`: o Inter não cria `{FolderPathCondominio}/Input`;
    - `tests/InativacaoUsuarioInter.Tests.Contract/WAccess/InativacaoWAccessTests.cs`;
    - `tests/InativacaoUsuarioInter.Tests.Integration/FluxoCondominio/FluxoCondominioTests.cs`: comportamento inalterado (CA-21).
  - **`tests/InativacaoUsuarioInter.Tests.Integration/InjecaoFalhas/CrashRetomadaTests.cs`**: o caso do ponto `AposCopiaTemporaria` vira "queda depois do 201 e antes de `RegistrarEntregaAsync`" (novo ponto `PontoFalha.AposEnvioApi`). Na retomada, a API responde 200, a entrega fica `Entregue`, não há nova inativação e não há segundo arquivo.
  - **`tests/InativacaoUsuarioInter.Tests.Integration/PontaAPonta/InterCondominioTests.cs`**: o Inter envia à API real, cujo `InputFolder` = `{RaizCondominio}/Input`, e o Condomínio processa o arquivo.
- [X] T041 [P] [US2] Atualizar `tests/InativacaoUsuarioInter.Tests.Integration/Telemetria/CoberturaTelemetriaTests.cs`:
  - toda entrega abre o span `replicacao.enviar` (`ActivityKind.Client`) com `arquivo`, `idempotency_key`, `tentativa`, `resultado` e `http.response.status_code`;
  - o identificador da dependência é `api-condominio` nas métricas;
  - nenhum span ou log contém o token ou o conteúdo.

### Implementation for User Story 2

- [X] T042 [P] [US2] Adicionar `APICondominioOptions` em `src/InativacaoUsuarioInter.Service/Configuracao/Opcoes.cs`: seção `APICondominio`, com `BaseUrl`, `Token`, `IntervaloReenvioDefinitivoMinutos = 60` e `EsperaPadrao429Minutos = 15`. O `ToString()` omite o token
- [X] T043 [US2] Ajustar a configuração do serviço (research R-16):
  - **`src/InativacaoUsuarioInter.Service/Configuracao/ValidadoresConfiguracao.cs`**: criar `ValidadorApiCondominio` (regras de T038, aplicadas só ao Inter, usando `IHostEnvironment` para o `http://localhost`); `ValidadorPastas` passa a exigir `FolderPathCondominio` só para a instância Condomínio.
  - **`src/InativacaoUsuarioInter.Service/Configuracao/ConfiguracaoServico.cs`**: `RaizCondominio` vira `string?` e `Criar` não lança exceção no Inter.
  - **`src/InativacaoUsuarioInter.Service/Ciclo/PoliticasFluxo.cs`**: `PoliticaFluxoCondominio` lança exceção se `RaizCondominio` for nula.
  - **`src/InativacaoUsuarioInter.Service/ComposicaoServico.cs`**: registrar as options e o validador com `ValidateOnStart`.
  - Fazer T038 passar.
- [X] T044 [P] [US2] Implementar `src/InativacaoUsuarioInter.Service/Replicacao/EnderecoApiCondominio.cs` com `Envio` (Uri) e `Saude` (Uri) a partir de `BaseUrl`. Fazer T036 passar
- [X] T045 [US2] Implementar `src/InativacaoUsuarioInter.Service/Replicacao/ClienteApiCondominio.cs` (`IClienteApiCondominio`):
  - **Métodos**: `EnviarAsync(string nome, byte[] conteudo, CancellationToken)` → `ResultadoEnvio(Tipo, CodigoHttp, RetryAfter?, Correlacao?)`, com `Tipo` ∈ `Entregue`/`DestinoOcupado`/`Adiada`/`Recusada`/`ConteudoInvalido`; e `SondarAsync(CancellationToken)` → bool.
  - **Requisição**: decodificação com `new UTF8Encoding(false, throwOnInvalidBytes: true)` e BOM descartado; `MultipartFormDataContent` com três `StringContent` (`NomeArquivo`, `Dados`, `TokenAcesso`).
  - **Respostas**: 201/200 → `Entregue`; 409 → `DestinoOcupado`; 429 → `Adiada` com `RetryAfter` (segundos ou data); 400/401/413 → `Recusada`; 5xx → lança `ApiCondominioTransitoriaException(status)`. A `correlacao` é lida do JSON quando houver.
  - **Registro em `src/InativacaoUsuarioInter.Service/ComposicaoServico.cs`**: `AddHttpClient<IClienteApiCondominio, ClienteApiCondominio>` com `HttpClient.Timeout = Timeout.InfiniteTimeSpan` e `ConfigurePrimaryHttpMessageHandler(sp => new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(Resiliencia:Replicacao:TimeoutConexaoSegundos), ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator() })`. O timeout de conexão é declarado aqui, e o de operação no pipeline Polly (Princípio II: "connect e operação").
  - **429 sem `Retry-After`**: usar `APICondominio:EsperaPadrao429Minutos`.
- [X] T046 [US2] Ajustar `src/InativacaoUsuarioInter.Service/Resiliencia/RegistroPipelines.cs` e `src/InativacaoUsuarioInter.Service/Resiliencia/ClassificadorErros.cs`:
  - `Dependencias.Replicacao` passa a valer `"api-condominio"` e continua lendo `Resiliencia:Replicacao`;
  - `HttpRequestException` → Transitória/Conexao;
  - `ApiCondominioTransitoriaException` → Transitória/Desconhecida (503 → Conexao);
  - `TaskCanceledException`/`OperationCanceledException` sem cancelamento do host → Transitória/Timeout.
- [X] T047 [US2] Acrescentar `AposEnvioApi` ao enum em `src/InativacaoUsuarioInter.Service/Ciclo/IPontoFalha.cs`, mantendo `AposCopiaTemporaria` como valor obsoleto `[Obsolete]` só se algum teste ainda precisar dele; senão, removê-lo
- [X] T048 [US2] Alterar `src/InativacaoUsuarioInter.Service/Replicacao/ServicoReplicacao.cs`:
  - **Envio**: remover `CopiarAsync`, a criação de `{RaizCondominio}/Input` e o `ResultadoCopia`. Ler os bytes do arquivo da fila e chamar `IClienteApiCondominio.EnviarAsync(entrega.NomeDestino ?? entrega.NomeOutput, bytes)` dentro de `pipelines.ExecutarAsync(Dependencias.Replicacao, …)`.
  - **Respostas**: `Entregue` → `RegistrarEntregaAsync(hash, nomeOutput, nomeEnviado, traceparent do Activity.Current, agora)`, `pontoFalha.Atingido(PontoFalha.AposEnvioApi)` e limpeza de `Output` como hoje; `DestinoOcupado` → comportamento atual. Até a US3, `Recusada`/`Adiada`/`ConteudoInvalido` só fazem `RegistrarFalhaEntregaAsync` com o valor de `ultima_falha` correspondente e passam para a próxima entrega. Falha transitória por 5xx grava `ultima_falha = Http<código>` (ex.: `Http503`); timeout → `Timeout`; conexão → `Conexao`.
  - **Telemetria e logs**: o span `replicacao.copiar` vira `replicacao.enviar` (`ActivityKind.Client`) com `http.response.status_code`. Logs `LoggerMessage` por tentativa com arquivo, situação, tentativa, código HTTP e correlação.
  - **Documentação**: atualizar a XML doc para o contrato `specs/003-api-condominio/contracts/entrega-inter.md`.
  - Fazer T037 e T039 a T041 passarem.
- [X] T049 [US2] Alterar `src/InativacaoUsuarioInter.Service/Saude/SondaDependencias.cs`: no Inter, a sonda da dependência `Dependencias.Replicacao` chama `IClienteApiCondominio.SondarAsync` (`GET …/saude`, 200 = disponível) em vez de `Directory.CreateDirectory` na pasta remota. Remover a referência a `configuracao.RaizCondominio`
- [X] T050 [P] [US2] Revisar comentários e referências a `FolderPathCondominio` no modo Inter em `src/InativacaoUsuarioInter.Service/Arquivos/GerenciadorArquivos.cs` (linha do comentário "criada na entrega (FR-002a)") e em `src/InativacaoUsuarioInter.Service/Ciclo/PoliticasFluxo.cs` (XML doc da `PoliticaFluxoInter`). Nenhuma mudança de comportamento

**Checkpoint**: US1 e US2 funcionam. O Inter entrega pela API real, e a suíte da 001/002 (Condomínio incluído) continua verde

---

## Phase 5: User Story 3 - Falhas na entrega não perdem arquivos (Priority: P1)

**Goal**: classificar e agendar as falhas de envio sem perda (R-10):

- transitórias (timeout, conexão, 5xx): retry com jitter e circuito;
- 409: próximo ciclo;
- 429: depois do `Retry-After`;
- 400/413/conteúdo inválido: 60 min por arquivo;
- 401: fila suspensa 60 min, com uma sonda.

Reiniciar o serviço zera a agenda.

**Independent Test**: com o Inter apontando para a API real e para o `ProxyTcpFalhas`, injetar timeout, porta fechada, 503, 401, 409, 413 e 429. Nenhum arquivo some de `Output`, nenhum registro é inativado de novo e a entrega é concluída quando a API volta.

### Tests for User Story 3 ⚠️

- [X] T051 [P] [US3] Testes unitários com `FakeTimeProvider` em `tests/InativacaoUsuarioInter.Tests.Unit/Replicacao/AgendaReenvioTests.cs`:
  - 400/413/`ConteudoInvalido` → o arquivo só volta a ser elegível depois de `IntervaloReenvioDefinitivoMinutos` (60), e os outros arquivos não são afetados;
  - 401 → a fila inteira fica inelegível por 60 min; depois, só **uma** entrega (a primeira pendente) é elegível; quando ela tem sucesso, todas voltam a ser elegíveis no mesmo ciclo;
  - 429 → elegível depois do `Retry-After` (padrão 15 min se ausente);
  - uma instância nova (reinício) torna tudo elegível.
- [X] T052 [P] [US3] Testes unitários do mapeamento HTTP em `tests/InativacaoUsuarioInter.Tests.Unit/Replicacao/ClienteApiCondominioTests.cs`, com `HttpMessageHandler` de teste (unidade, sem persistência):
  - cada status da tabela "Tratamento das respostas" de [contracts/entrega-inter.md](./contracts/entrega-inter.md);
  - `Retry-After` em segundos e em data;
  - bytes inválidos em UTF-8 → `ConteudoInvalido` sem requisição;
  - BOM descartado;
  - nenhum `traceparent` no cabeçalho.
- [X] T053 [US3] Testes de integração e injeção de falhas em `tests/InativacaoUsuarioInter.Tests.Integration/InjecaoFalhas/FalhasApiCondominioTests.cs`, com a API real, o `ProxyTcpFalhas` e o `InjetorRespostasTeste`:
  - latência acima do timeout → transitória, retentativas com jitter, arquivo em `Output`;
  - porta fechada (API parada) → circuito `api-condominio` abre, pendência preservada e o restante do ciclo segue; ao subir a API, entrega em até 2 ciclos sem nova inativação (CA-18, SC-003);
  - corte da conexão no meio do envio → transitória;
  - endereço que não completa a conexão (o proxy aceita o TCP do lado do cliente mas não conecta ao destino) → falha em até `Resiliencia:Replicacao:TimeoutConexaoSegundos`, classificada como `Timeout` transitória;
  - 503 intermitente → transitória;
  - 401 (token errado no Inter) → no máximo 1 tentativa por hora (relógio de domínio simulado) e a API **nunca** responde 429 ao Inter; corrigido o token do lado da API, a entrega ocorre em até 1 h + 1 ciclo sem reiniciar o Inter (CA-19, SC-003a);
  - 413 (API com `Recebimento:TamanhoMaximoBytes` pequeno) → reagendado para 60 min;
  - 409 (arquivo de mesmo nome e conteúdo diferente no `InputFolder`) → espera e é entregue depois que o arquivo anterior é removido;
  - 429 → respeita o `Retry-After`;
  - timeout depois da gravação → o reenvio recebe 200 e fica `Entregue`, sem segundo arquivo;
  - reinício do serviço com entregas em espera de 401 ou 400 → tentativa no primeiro ciclo;
  - em todos os casos: nenhum arquivo sai de `Output` sem `Entregue`, e `entrega.ultima_falha` registra `Recusada400`, `Recusada401`, `Recusada413`, `Adiada429`, `ConteudoInvalido`, `DestinoOcupado`, `Timeout`, `Conexao` ou `Http<código>` (5xx, ex.: `Http503`), conforme o caso.
- [X] T054 [P] [US3] Atualizar `tests/InativacaoUsuarioInter.Tests.Integration/Saude/AlertaPendenciaTests.cs`: uma pendência com mais de `AlertaPendenciaHoras` por API recusando com 401 ou fora do ar gera `ENTREGA_PENDENTE_ACIMA_LIMITE`, e o `saude.json` usa o identificador de dependência `api-condominio` (FR-023, cenário 6 da US3)

### Implementation for User Story 3

- [X] T055 [US3] Implementar `src/InativacaoUsuarioInter.Service/Replicacao/AgendaReenvio.cs`, singleton com `TimeProvider` de domínio:
  - `Elegivel(hash, nomeOutput)`, `RegistrarRecusa(hash, nomeOutput, motivo)`, `RegistrarAdiamento(hash, nomeOutput, retryAfter)`, `SuspenderDependencia()`, `EhSonda(...)` e `LiberarDependencia()`;
  - intervalo vindo de `APICondominio:IntervaloReenvioDefinitivoMinutos`; espera padrão do 429 sem `Retry-After` vinda de `APICondominio:EsperaPadrao429Minutos`;
  - estado só em memória (research R-10).
  - Registrar em `src/InativacaoUsuarioInter.Service/ComposicaoServico.cs`. Fazer T051 passar.
- [X] T056 [US3] Integrar a agenda em `src/InativacaoUsuarioInter.Service/Replicacao/ServicoReplicacao.cs`:
  - **Seleção**: filtrar as entregas pendentes por `AgendaReenvio.Elegivel`.
  - **Recusas**: `Recusada` 400/413 → `RegistrarFalhaEntregaAsync(..., "Recusada400"|"Recusada413")` e `RegistrarRecusa`. `Recusada` 401 → `"Recusada401"` e `SuspenderDependencia` (a entrega seguinte só como sonda; sucesso da sonda → `LiberarDependencia` e o laço continua no mesmo ciclo).
  - **Adiamentos**: `Adiada` → `"Adiada429"` e `RegistrarAdiamento`. `ConteudoInvalido` → `"ConteudoInvalido"` e `RegistrarRecusa`.
  - **Disponibilidade**: nenhum desses casos chama `dependencias.MarcarIndisponivel` (só as transitórias marcam).
  - **Logs**: `Warning` com código HTTP e correlação.
  - Fazer T053 e T054 passarem.

**Checkpoint**: US1 a US3 completas. A entrega automática está pronta para produção

---

## Phase 6: User Story 4 - Acesso à interface web com troca obrigatória de senha (Priority: P2)

**Goal**: login, troca obrigatória no primeiro acesso, bloqueio por tentativas, sessão segura, saída e a orientação de recuperação com a Rocket-Tec, com Identity e SQLite em `database.db`.

**Independent Test**: com a base inexistente, iniciar a API, conferir o `Admin` criado, entrar com a senha inicial, ver o bloqueio na troca de senha, trocar a senha, reiniciar e entrar com a nova senha (seção 5 de [quickstart.md](./quickstart.md), itens 1, 2, 3 e 5).

### Tests for User Story 4 ⚠️

- [X] T057 [P] [US4] Testes de integração em `tests/APICondominio.Tests/Integration/IdentidadeTests.cs`, com SQLite real em arquivo temporário e cliente HTTP com cookies:
  - **Seed**:
    - CA-10: base nova → `Admin` criado, `PasswordHash` diferente da senha, `TrocaSenhaObrigatoria=1`;
    - duas partidas simultâneas não duplicam o usuário;
    - CA-12: depois da troca e de um reinício, o seed não redefine a senha.
  - **Login**:
    - CA-09: página protegida sem sessão → redirecionamento para `/Login`;
    - mensagem "Usuário ou senha inválidos." igual para usuário inexistente, senha errada e conta bloqueada;
    - 5 falhas → bloqueio de 15 min.
  - **Troca obrigatória**:
    - CA-11: toda página exceto `/TrocarSenha` e `/Sair` redireciona para `/TrocarSenha`;
    - política recusa senha curta ou sem classes de caractere, confirmação divergente e reuso da senha inicial;
    - depois da troca, uma segunda sessão aberta antes dela é rejeitada na requisição seguinte.
  - **Saída e proteções**:
    - **Sair** encerra a sessão;
    - POST sem antiforgery → 400 sem efeito;
    - texto "Esqueceu a senha? Solicite a redefinição à Rocket-Tec." presente em `/Login`.
- [X] T058 [P] [US4] Testes de contrato em `tests/APICondominio.Tests/Contract/InterfaceWebContratoTests.cs`, cobrindo a tabela "Páginas" de [contracts/interface-web.md](./contracts/interface-web.md):
  - rotas, acesso e rótulos (**Usuário**, **Senha**, **Entrar**, **Nova senha**, **Confirmação**, **Enviar arquivo**, **Sair**);
  - cookie de sessão `HttpOnly`, `Secure`, `SameSite=Strict`;
  - cabeçalho HSTS;
  - inexistência de rotas de cadastro e de recuperação (`/Identity/Account/Register`, `/Identity/Account/ForgotPassword`, `/Register` → 404).

### Implementation for User Story 4

- [X] T059 [P] [US4] Criar `src/APICondominio/Identidade/Usuario.cs` (`Usuario : IdentityUser`, com `bool TrocaSenhaObrigatoria`) e `src/APICondominio/Identidade/ContextoIdentidade.cs` (`IdentityDbContext<Usuario>`):
  - SQLite em `<DiretorioDados>\database.db`;
  - interceptor de conexão que executa `PRAGMA journal_mode=DELETE;` e `PRAGMA busy_timeout=<Armazenamento:SqliteBusyTimeoutMs>;` ao abrir (data-model §1.2);
  - índice **único** em `NormalizedUserName`.
- [X] T060 [US4] Gerar a migração inicial `src/APICondominio/Identidade/Migrations/*_Inicial.cs` com `dotnet ef migrations add Inicial --project src/APICondominio --output-dir Identidade/Migrations` e conferir a coluna `TrocaSenhaObrigatoria` e o índice único
- [X] T061 [US4] Implementar `src/APICondominio/Identidade/SeedUsuarioInicial.cs`, executado na partida antes de aceitar requisições:
  - `Database.MigrateAsync()`, com falha impedindo a partida;
  - se não existir `NormalizedUserName == "ADMIN"`, criar `Admin` com a senha inicial do SDD RF-04 (`Inter@2027`) via `UserManager.CreateAsync` e `TrocaSenhaObrigatoria = true`;
  - violação do índice único (partida concorrente) é ignorada;
  - nunca altera um usuário existente;
  - abre o span raiz `identidade.seed` (atributo `resultado`: `criado` ou `existente`).
- [X] T062 [P] [US4] Implementar `src/APICondominio/Identidade/ValidadorSenhaInicial.cs` (`IPasswordValidator<Usuario>`), que recusa a senha inicial do SDD com a mensagem "A nova senha não pode ser a senha inicial."
- [X] T063 [P] [US4] Implementar `src/APICondominio/Identidade/FabricaClaims.cs` (`UserClaimsPrincipalFactory<Usuario>` que emite a claim `troca_senha_obrigatoria=true` quando o flag está ligado) e `src/APICondominio/Identidade/FiltroTrocaSenhaObrigatoria.cs` (filtro global de página que redireciona a `/TrocarSenha` quando a claim existe, exceto em `/TrocarSenha` e `/Sair`)
- [X] T064 [US4] Configurar a identidade em `src/APICondominio/Program.cs`:
  - **Identity com cookies**: `AddIdentity<Usuario, IdentityRole>` + `AddEntityFrameworkStores<ContextoIdentidade>`.
  - **Política de senha**: `Senha:TamanhoMinimo`, exigindo maiúscula, minúscula, dígito e símbolo, mais o `ValidadorSenhaInicial`.
  - **Bloqueio**: `Lockout` com `Senha:BloqueioTentativas`/`BloqueioMinutos`.
  - **Sessão**: `SecurityStampValidatorOptions.ValidationInterval = TimeSpan.Zero`; cookie `HttpOnly`, `SecurePolicy=Always`, `SameSite=Strict`, `ExpireTimeSpan=Sessao:ExpiracaoMinutos`, `SlidingExpiration=true`, `LoginPath=/Login`.
  - **Data Protection**: `PersistKeysToFileSystem(<DiretorioDados>\chaves)` e, no Windows, `ProtectKeysWithDpapi(protectToLocalMachine: true)`.
  - **Razor Pages**: `AuthorizeFolder("/")`, `AllowAnonymousToPage("/Login")` e `("/Erro")`; filtro global de T063; `UseAuthentication`/`UseAuthorization`; `UseHttpsRedirection` só para as páginas.
  - **Seed**: registro de `SeedUsuarioInicial`.
- [X] T065 [US4] Criar as páginas com os textos exatos de [contracts/interface-web.md](./contracts/interface-web.md):
  - `src/APICondominio/Pages/Login.cshtml(.cs)`, `Pages/TrocarSenha.cshtml(.cs)`, `Pages/Sair.cshtml(.cs)` (só POST), `Pages/Erro.cshtml(.cs)` (com `correlacao`) e `Pages/Index.cshtml(.cs)` (provisório: só o título e **Sair**; o upload entra na US5);
  - layout `Pages/Shared/_Layout.cshtml` e `Pages/_ViewImports.cshtml`;
  - `wwwroot/css/site.css` responsivo (uma coluna abaixo de 600 px), sem JavaScript obrigatório.
  - Fazer T057 e T058 passarem.
- [X] T066 [US4] Criar `src/APICondominio/Pages/Saude/Detalhe.cshtml(.cs)` (autenticado e sem troca pendente) com o estado do destino, da base de usuários, da auditoria e do circuito `destino`. Estender `GET /saude` (T023) para conferir também a abertura da base. Teste em `tests/APICondominio.Tests/Integration/SaudeDetalheTests.cs`

**Checkpoint**: interface web autenticada pronta, com troca obrigatória e sessões invalidadas na troca

---

## Phase 7: User Story 5 - Upload manual de arquivos (Priority: P2)

**Goal**: um operador autenticado, sem troca pendente, envia um `.txt` ou `.json`, que é gravado com nome e bytes originais em `InputFolder:Path`, com as mensagens do contrato e a auditoria (canal `upload`).

**Independent Test**: autenticado, enviar `lista.txt` e `lista.json` e comparar os bytes; enviar `x.exe` e um arquivo acima do limite e conferir a recusa sem gravação (seção 5 de [quickstart.md](./quickstart.md), item 4).

### Tests for User Story 5 ⚠️

- [X] T067 [P] [US5] Testes de integração em `tests/APICondominio.Tests/Integration/UploadTests.cs`:
  - **Aceitos**: CA-13 (`.txt` e `.json` gravados com o mesmo nome e os mesmos bytes, incluindo BOM e acentos).
  - **Recusados no servidor, sem gravação**:
    - CA-14: `.exe` enviado direto por POST, contornando o `accept` do navegador;
    - arquivo vazio, acima de `Recebimento:TamanhoMaximoBytes`, sem arquivo selecionado ou com nome inválido;
    - POST sem sessão ou com troca pendente;
    - POST sem antiforgery.
  - **Conflitos**: mesmo nome e mesmo conteúdo → mensagem "já havia sido recebido"; mesmo nome e outro conteúdo → mensagem de conflito, com o original intacto.
  - **Auditoria**: linha com `upload | usuario=Admin`.
  - **Exposição**: `GET /<nome>.txt` e qualquer caminho para `DiretorioDados`/`InputFolder` → 404 (FR-015).

### Implementation for User Story 5

- [X] T068 [US5] Implementar o upload em `src/APICondominio/Pages/Index.cshtml(.cs)`:
  - **Formulário**: `multipart/form-data` com um `IFormFile` e `accept=".txt,.json"`; nome do arquivo selecionado e resultado da última operação; **Enviar arquivo** e **Sair**.
  - **Handler POST**:
    - aplica `[RequestSizeLimit(TamanhoMaximoBytes + 65536)]` e a política de rate limiting `recebimento`;
    - recusa arquivo ausente ou vazio;
    - valida o nome com `ValidadorNomeArquivo` (canal upload, sobre `Path.GetFileName(IFormFile.FileName)`);
    - grava com `GravadorDestino.GravarBytesAsync` (stream, sem conversão);
    - registra a auditoria (`upload`, `usuario=<UserName>`), em que a falha num aceite vira "Não foi possível gravar…";
    - exibe a mensagem da tabela "Resultado do upload" do contrato.
  - **Telemetria**: span `recebimento.upload`.
  - Fazer T067 passar.

**Checkpoint**: US4 e US5 completas. O upload manual funciona com os mesmos critérios da integração

---

## Phase 8: User Story 6 - Recuperação de acesso pela Rocket-Tec (Priority: P3)

**Goal**: o comando `gerar-base-recuperacao` produz a cópia inicial da base, e o procedimento documentado restaura o acesso com troca obrigatória e invalidação das sessões.

**Independent Test**: seção 6 de [quickstart.md](./quickstart.md): gerar a cópia, parar, fazer backup, substituir, iniciar. A sessão antiga cai, e o login com a senha inicial exige troca (CA-15).

### Tests for User Story 6 ⚠️

- [X] T069 [P] [US6] Testes de integração em `tests/APICondominio.Tests/Integration/RecuperacaoTests.cs`:
  - **Geração**: `gerar-base-recuperacao --saida <tmp>` gera uma base com as migrações atuais (`__EFMigrationsHistory` igual à da base ativa), só o `Admin`, com `TrocaSenhaObrigatoria=1` e `SecurityStamp` diferente da base ativa. O comando não sobrescreve um arquivo existente (código de saída diferente de 0) e não abre porta HTTP.
  - **Procedimento**: com uma sessão aberta, parar o host, copiar a base para `.bak`, substituir e iniciar → a sessão antiga é rejeitada, e o login com a senha inicial exige troca (CA-15).
  - **Isolamento**: `log_recebimento.log` fica inalterado pela restauração (FR-032), e nenhuma rota web dispara restauração.

### Implementation for User Story 6

- [X] T070 [US6] Implementar `src/APICondominio/Identidade/GeradorBaseRecuperacao.cs` e, em `src/APICondominio/Program.cs`, tratar `args[0] == "gerar-base-recuperacao"` antes de construir o servidor web:
  - **Entrada**: `--saida <arquivo>` obrigatório; recusa se o arquivo já existir.
  - **Geração**: cria a base com `MigrateAsync` e o mesmo seed (T061), e fecha as conexões (`SqliteConnection.ClearAllPools`).
  - **Saída do processo**: código 0 em sucesso e 1 em erro, com mensagem que nunca exibe a senha.
  - **Telemetria**: abre o span raiz `identidade.gerar_recuperacao` com `resultado`.
  - Fazer T069 passar.
- [X] T071 [US6] Escrever `docs/apicondominio/recuperacao.md` (FR-019, research R-13):
  - **Cópia**: gerar a cópia com a versão instalada e guardá-la em local restrito à equipe autorizada.
  - **Restauração no IIS**: parar o site e o pool, fazer backup de `database.db` (e de `-wal`/`-shm`, se existirem) para `database.db.bak-<data>`, substituir, iniciar.
  - **Validação**: login com a senha inicial, troca obrigatória e sessões antigas derrubadas.
  - **Aviso de impacto**: perdem-se os usuários e as alterações posteriores à cópia, e a equipe confirma antes de restaurar.
  - **Restrição**: a restauração nunca é feita por solicitação web.

**Checkpoint**: todas as histórias funcionais e testadas de forma independente

---

## Phase 9: Polish & Cross-Cutting Concerns

**Purpose**: documentação, desempenho, exposição de dados e validação final

- [X] T072 [P] Escrever `docs/apicondominio/instalacao.md` (FR-030, SC-008a):
  - **Pré-requisitos**: Hosting Bundle .NET 10 e `dotnet publish src/APICondominio -c Release -o <pasta>`.
  - **Site e pool**:
    - pool "No Managed Code", máximo de 1 processo, `disallowOverlappingRotation=true`;
    - vínculo **só** HTTPS, com certificado válido;
    - identidade do pool: `ApplicationPoolIdentity`, ou conta de domínio se `InputFolder:Path` for UNC.
  - **Configuração**: `%ProgramData%\APICondominio\appsettings.Local.json` com ACL restrita, `InputFolder:Path` = `{FolderPathCondominio}/Input` do Condomínio e token aleatório de 32 ou mais caracteres. Incluir o comando PowerShell: `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))`.
  - **Permissões**: a identidade do pool precisa de leitura no site, leitura e escrita em `DiretorioDados` e escrita, renomeação e exclusão em `InputFolder`.
  - **Cópia de recuperação**: logo após instalar, gerar a cópia com `APICondominio.exe gerar-base-recuperacao --saida <arquivo>` e guardá-la em local restrito à equipe autorizada da Rocket-Tec (FR-019).
  - **Verificação**: `GET /saude`, o primeiro `curl` e o primeiro login.
  - **Ordem de implantação**: API antes do Inter (R-17).
- [X] T073 [P] Atualizar `docs/operacao.md` e `README.md`:
  - **Entrega**: o Inter entrega via APICondominio (não grava mais em `{FolderPathCondominio}/Input`).
  - **Tabela de chaves**: `APICondominio:BaseUrl`/`Token`/`IntervaloReenvioDefinitivoMinutos` no Inter; `FolderPathCondominio` só no Condomínio; permissões do Inter sem acesso à pasta do Condomínio.
  - **Saúde**: dependência `api-condominio` no `saude.json`.
  - **Alerta `ENTREGA_PENDENTE_ACIMA_LIMITE`**: nova ação, "verificar a APICondominio (endereço, token, certificado) e `log_recebimento.log`".
  - **Ordem de implantação**: API antes do Inter.
  - **Links**: `docs/apicondominio/`.
- [X] T074 [P] Atualizar `src/InativacaoUsuarioInter.Service/appsettings.example.json` (**não** o `appsettings.json`): seção `APICondominio` com `<URL_DA_APICONDOMINIO>`, `<TOKEN>` e `IntervaloReenvioDefinitivoMinutos: 60`, e uma nota de que `FolderPathCondominio` é só do Condomínio
- [X] T075 [P] Acrescentar notas de substituição nos contratos das features anteriores:
  - em `specs/002-ajustes-pastas-fluxo/contracts/replicacao.md`: no modo Inter, o protocolo de escrita foi substituído por `specs/003-api-condominio/contracts/entrega-inter.md`;
  - em `specs/001-inativacao-usuarios-waccess/contracts/saude.md`: a dependência `pasta-replicacao` passou a se chamar `api-condominio`.
- [X] T076 Teste de carga em `tests/APICondominio.Tests/Integration/CargaRecebimentoTests.cs` (SC-004): 10 envios simultâneos de 1 MiB, repetidos por 100 envios, com p95 ≤ 2 s, sem erro e memória do processo ≤ 512 MB. Reexecutar o teste de desempenho existente em `tests/InativacaoUsuarioInter.Tests.Integration/Performance/` e confirmar regressão ≤ 20% (Princípio VI)
- [X] T077 Teste de exposição de dados em `tests/APICondominio.Tests/Integration/ExposicaoDadosTests.cs` (CA-23, SC-007). Depois de um roteiro com envio, recusa, bloqueio, login, troca de senha e upload:
  - nenhum log, span, métrica, corpo de resposta ou linha de auditoria contém o token, as senhas ou o conteúdo dos arquivos;
  - os arquivos estáticos (`wwwroot`) não expõem `DiretorioDados` nem `InputFolder`;
  - `database.db` não é servido.
- [X] T078 Executar a validação final:
  - `dotnet build src/InativacaoUsuarioInter.Service.slnx -warnaserror`;
  - `dotnet test --solution src/InativacaoUsuarioInter.Service.slnx`, com todas as suítes verdes (SC-010);
  - [quickstart.md](./quickstart.md) completo;
  - `(Get-FileHash src/InativacaoUsuarioInter.Service/appsettings.json -Algorithm SHA256).Hash` igual a `674A6BD2DA78AFF82FFFCCAE9B2108C8C953D5F406A370926594EC5A71B60BC5` (CA-22);
  - `git diff --exit-code -- src/InativacaoUsuarioInter.Setup` sem diferenças.
- [X] T079 Escrever `specs/003-api-condominio/relatorio-final.md`, conforme a Definição de Pronto do SDD (seção 10): resumo das alterações, arquivos criados e modificados, decisões técnicas (com referências a research R-xx e ao ADR 0002), resultados dos testes por CA-01 a CA-24 e pendências operacionais (aprovação do ADR, certificado, token de produção)

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: T001 (ADR aprovado) bloqueia toda a implementação. T002 deve rodar **antes** de qualquer outra mudança, porque registra o CA-22
- **Foundational (Phase 2)**: depende do Setup e bloqueia todas as histórias
- **US1 (Phase 3)**: depende da Phase 2
- **US2 (Phase 4)**: depende da Phase 2 e da US1, porque o Inter precisa da API real para os testes e para funcionar
- **US3 (Phase 5)**: depende da US2 (agenda sobre o fluxo de envio)
- **US4 (Phase 6)**: depende só da Phase 2 e pode correr em paralelo com US1 a US3
- **US5 (Phase 7)**: depende da Phase 2 (gravador, validador, auditoria) e da US4 (autenticação)
- **US6 (Phase 8)**: depende da US4 (Identity, seed)
- **Polish (Phase 9)**: depende das histórias desejadas. T076 a T079 só no fim

### User Story Dependencies

```text
Setup ─► Foundational ─┬─► US1 ─► US2 ─► US3
                       └─► US4 ─┬─► US5
                                └─► US6
                                         └─► Polish
```

### Within Each User Story

- Testes primeiro, falhando (red), depois a implementação (green)
- Opções e modelos → serviços → endpoints e páginas → composição em `Program.cs`/`ComposicaoServico.cs`
- Cada história fecha no seu checkpoint antes da próxima prioridade

### Parallel Opportunities

- Setup: T002 e T006 em paralelo com T003 a T005
- Foundational: a fixture T007 primeiro (os testes dependem dela); depois os testes T008 a T011 em paralelo; T012 e T014 a T016 em paralelo; T019 e T022 em paralelo depois de T018/T021
- US1: T024 a T029 em paralelo; T030 e T031 em paralelo
- US2: o injetor T034 e a fixture T035 primeiro; depois T036 a T038 e T041 em paralelo; T047 antes de T048; T042, T044 e T050 em paralelo
- US3: T051, T052 e T054 em paralelo (o injetor T034 já existe desde a US2)
- **Trilhas paralelas entre histórias**: depois da Phase 2, uma pessoa segue US1 → US2 → US3 (entrega automática) e outra segue US4 → US5 → US6 (interface web)
- Polish: T072 a T075 em paralelo

---

## Parallel Example: User Story 1

```text
# Testes da US1 juntos (todos devem falhar antes da implementação):
Task: "T024 Testes de contrato em tests/APICondominio.Tests/Contract/ApiArquivosContratoTests.cs"
Task: "T025 Testes de integração em tests/APICondominio.Tests/Integration/RecebimentoIntegracaoTests.cs"
Task: "T026 Testes unitários em tests/APICondominio.Tests/Unit/{VerificadorToken,LimitadorTentativasToken}Tests.cs"
Task: "T027 Testes de proteção em tests/APICondominio.Tests/Integration/ProtecaoTokenTests.cs"
Task: "T028 Injeção de falhas em tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs"
Task: "T029 Telemetria em tests/APICondominio.Tests/Integration/TelemetriaRecebimentoTests.cs"

# Componentes independentes da US1 juntos:
Task: "T030 VerificadorToken em src/APICondominio/Recebimento/VerificadorToken.cs"
Task: "T031 LimitadorTentativasToken em src/APICondominio/Recebimento/LimitadorTentativasToken.cs"
```

## Parallel Example: User Story 4

```text
Task: "T057 Testes de integração em tests/APICondominio.Tests/Integration/IdentidadeTests.cs"
Task: "T058 Testes de contrato em tests/APICondominio.Tests/Contract/InterfaceWebContratoTests.cs"
Task: "T059 Usuario + ContextoIdentidade em src/APICondominio/Identidade/"
Task: "T062 ValidadorSenhaInicial em src/APICondominio/Identidade/ValidadorSenhaInicial.cs"
Task: "T063 FabricaClaims + FiltroTrocaSenhaObrigatoria em src/APICondominio/Identidade/"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Phase 1: Setup (com o ADR aprovado e a guarda do CA-22)
2. Phase 2: Foundational
3. Phase 3: US1
4. **Parar e validar**: rodar a seção 4 do quickstart. A API recebe arquivos por integração com segurança, mas o Inter ainda não a usa

### Incremental Delivery

1. Setup + Foundational → base pronta
2. US1 → API de integração (MVP)
3. US2 + US3 → o Inter passa a entregar pela API com tolerância a falhas. **Primeira entrega implantável em produção**: instalar a API, depois atualizar o Inter (R-17)
4. US4 + US5 → interface web e upload manual
5. US6 → recuperação documentada e testada
6. Polish → documentação, carga, exposição de dados, relatório final

### Parallel Team Strategy

Depois da Phase 2:

- Desenvolvedor A: US1 → US2 → US3 (entrega automática, serviço do Inter)
- Desenvolvedor B: US4 → US5 → US6 (interface web, identidade)
- Os dois se encontram na Phase 9

---

## Notes

- [P] = arquivos diferentes, sem dependência de tarefa incompleta
- O rótulo [USn] liga a tarefa à história da spec, para rastreabilidade
- Cada tarefa de implementação diz quais testes precisa fazer passar
- Confirmar que os testes falham antes de implementar (Princípio V)
- Commitar por tarefa ou grupo lógico. Nunca commitar `appsettings.json`, `appsettings.Development.json` ou `appsettings.Local.json` com valores reais
- Gates de PR da constituição: build sem avisos, testes unitários, de contrato, de integração e de injeção de falhas verdes, idempotência (execução dupla e retomada), cobertura de telemetria, timeout e resiliência em toda chamada externa, ADR 0002 aprovado e orçamento de desempenho respeitado

## Notas de implementação (registradas durante `/speckit-implement`)

- **Pacotes**: `Microsoft.Extensions.Hosting` e `Hosting.WindowsServices` do serviço Inter subiram de 11.0.0 para 11.0.1. O build já quebrava antes desta feature (NU1903: GHSA-jhxf-6qff-p2jg e GHSA-mr7c-36pq-2g89 no `System.Text.Json` 11.0.0 transitivo). EF Core, Identity e SQLite ficam em **10.0.16**, porque as versões 11.x só têm alvo `net11.0` e o projeto é `net10.0`.
- **Sem `WebApplicationFactory`** (afeta T007 e todos os testes da API): a composição fica em `Aplicacao.Criar(args, ajustar, raizConteudo, ambiente)`. A fixture `FabricaApi` sobe a API em Kestrel real (HTTPS com certificado de teste e HTTP, nas portas 0). Motivos: na factory, o código depois de `Build()` não roda, e a ordem de configuração não é confiável para os testes de configuração. O pacote `Mvc.Testing` foi trocado por `FrameworkReference Microsoft.AspNetCore.App`.
- **Limite de concorrência dentro do handler** (T032, R-15): `LimitadorConcorrencia` usa `System.Threading.RateLimiting.ConcurrencyLimiter` dentro do endpoint, em vez de `RequireRateLimiting("recebimento")`. Assim fica preservada a ordem do contrato (HTTPS → origem bloqueada → capacidade); com o middleware, a capacidade seria avaliada antes das duas primeiras etapas.
- **Registro** (T033): os serviços e os endpoints são registrados em `Aplicacao.cs`, a raiz de composição usada pelo `Program.cs` e pelos testes.
- **Segurança, achado do T027**: com `KnownProxies` e `KnownIPNetworks` vazios, o `ForwardedHeadersMiddleware` confia em qualquer origem. Sem `Rede:ProxiesConfiaveis`, os cabeçalhos encaminhados agora ficam desligados (`ForwardedHeaders.None`); antes, um cliente podia falsificar `X-Forwarded-For` e escapar do bloqueio por origem.
- **Auditoria** (contrato `auditoria-recebimento.md`): o nome enviado entra na linha também nas recusas por token (`NAO_AUTORIZADO`).
- **Testes com corpo acima do limite da requisição** usam `Expect: 100-continue`, como o curl faz: o servidor recusa antes de receber o corpo, e o cliente lê o 413/429 sem ter a conexão derrubada no meio do envio.
- **Ambiente**: o Docker Desktop estava parado e foi iniciado para os testes Testcontainers (SQL Server) do serviço Inter.
- **T029**: concluído nas fases 6 e 8. O span `identidade.seed` é testado em `TelemetriaRecebimentoTests`, e `identidade.gerar_recuperacao` em `RecuperacaoTests` (o comando não sobe o servidor web). A telemetria passou a ser registrada antes dos serviços hospedados, para que o span do seed, aberto na partida, seja coletado.
- **US2, fixture da API** (T034, T035): os testes do Inter sobem a APICondominio real em **HTTPS** em 127.0.0.1 (`ApiCondominioFixture`, certificado autoassinado em memória), e não em `http://localhost`, porque a API exige HTTPS na integração. O serviço confia nesse certificado pela chave `APICondominio:CertificadoTesteThumbprint`, que só vale no ambiente `Testing`. Também aqui não se usa `Mvc.Testing`.
- **Injetor de respostas** (T034): além de forçar status e atrasar a resposta, registra os **nomes** dos campos do formulário (nunca os valores), para o teste de contrato do envio.
- **Cliente HTTP do Inter** (T044): `ClienteApiCondominio` é singleton e pede o `HttpClient` nomeado `api-condominio` à `IHttpClientFactory` a cada envio; o endereço é resolvido de forma tardia, então a instância Condomínio não precisa de `APICondominio:BaseUrl`. O validador `ValidadorApiCondominio` recebe o nome do ambiente (`string`), e não `IHostEnvironment`, como os demais validadores do serviço.
- **Ambiente de teste sem API**: por padrão, `AmbienteTeste` aponta `APICondominio:BaseUrl` para `DestinoRecusado`, um ouvinte local que aceita e derruba a conexão (RST). No Windows, conectar numa porta de loopback fechada leva ~2 s; somado às retentativas, isso estourava as pausas de circuito dos testes de banco.
- **`entrega.ultima_falha` com circuito aberto**: quando o circuito `api-condominio` abre no meio das retentativas, o motivo registrado é o da última tentativa (ex.: `Http503`), e não a categoria da `BrokenCircuitException`.
- **Saúde do Inter** (T054, T073): no `saude.json` a chave continua `dependencias.replicacao` (versão 1 do contrato, formato inalterado; ela nunca carregou `pasta-replicacao`). O identificador `api-condominio` aparece no circuito, nas métricas (`dependencia`) e nos logs. O atributo de span `StatusDetalhado` do serviço continua `resultado.detalhe`.
- **`CopiaParcialTests` removido** (T039): o teste cobria a cópia temporária na pasta do Condomínio, que deixou de existir no modo Inter. A atomicidade agora é da API (`GravadorDestinoTests`, `DestinoFalhasTests`).
- **Identidade** (T059–T064): o seed não passa a senha a `CreateAsync`, porque o `ValidadorSenhaInicial` recusaria a própria senha inicial; o hash é gerado com o `PasswordHasher` do Identity. A base usa `Pooling=False` para que parar o host libere o arquivo (procedimento de restauração). As mensagens do Identity estão em português (`DescritorErrosPortugues`), e o codificador HTML aceita todo o Unicode (acentos sem escape).
- **Páginas** (T065, T068): o `Index` já nasce com o upload (US5); não houve versão provisória. Os modelos de página que dependem de serviços internos (`IndexModel`, `DetalheModel`) são `internal`. O `/saude/detalhe` está em `Pages/Saude/Detalhe.cshtml` com rota explícita.
- **Migração** (T060): gerada com `dotnet ef` 10.0.10 (o runtime é 10.0.16; só um aviso da ferramenta).

## Phase 10: Convergence

**Origem**: `/speckit-converge` de 2026-12-18 (auditoria somente leitura de código e docs contra spec, plan, research e contratos). Sem achados CRITICAL/HIGH; o hash do `appsettings.json` e o `InativacaoUsuarioInter.Setup` estão intactos.

- [X] T080 Liberar a sonda da fila suspensa por 401 quando ela não puder ser enviada (origem ausente em `Output`/`Processed`, `ConteudoInvalido` ou intervalo próprio ainda pendente), para que a próxima entrega elegível vire sonda no mesmo ciclo, em `src/InativacaoUsuarioInter.Service/Replicacao/AgendaReenvio.cs` e `src/InativacaoUsuarioInter.Service/Replicacao/ServicoReplicacao.cs`; testes em `tests/InativacaoUsuarioInter.Tests.Unit/Replicacao/AgendaReenvioTests.cs` e cenário "401 → sonda impossível de enviar → token corrigido → fila drena sem reiniciar" em `tests/InativacaoUsuarioInter.Tests.Integration/InjecaoFalhas/FalhasApiCondominioTests.cs` per FR-023, SC-003a (partial)
- [X] T081 Recusar na partida, com mensagem que cite a chave e nunca o valor, `InputFolder:Path` e `Armazenamento:DiretorioDados` iguais ou contidos no content root ou no web root, e `InputFolder:Path` contido em `Armazenamento:DiretorioDados` (além do inverso já validado), em `src/APICondominio/Configuracao/Validadores.cs`; testes de contrato de configuração em `tests/APICondominio.Tests/Contract/` per FR-027, FR-015, FR-016, FR-031 (partial)
- [X] T082 Fazer o upload manual acima do limite (inclusive acima de `TamanhoMaximoBytes` + 64 KiB, quando a leitura do formulário falha antes do handler) responder na página com a mensagem `GRANDE_DEMAIS` do contrato `interface-web.md` e gravar a linha de auditoria `upload` com `resultado=GRANDE_DEMAIS`, em `src/APICondominio/Pages/Index.cshtml.cs` (e no pipeline em `src/APICondominio/Aplicacao.cs`, se necessário); teste de integração com arquivo maior que `TamanhoMaximoBytes` + 65536 em `tests/APICondominio.Tests/Integration/UploadTests.cs`; registrar em `docs/apicondominio/instalacao.md` que acima de 4 MiB o IIS responde 404.13 per FR-014, US5/AC4, SC-007a (partial)
- [X] T083 Garantir que a faixa aceita de `Recebimento:TamanhoMaximoBytes` mantenha o limite da aplicação (`TamanhoMaximoBytes` + 64 KiB) abaixo do `maxAllowedContentLength` do `src/APICondominio/web.config` (4 MiB), para que o 413 seja sempre da aplicação, em `src/APICondominio/Configuracao/Validadores.cs`; corrigir a faixa em `specs/003-api-condominio/contracts/configuracao.md` e no teste de contrato correspondente per FR-007, plan: R-05 (partial)
- [X] T084 Tornar o `GET /saude` anônimo uma verificação sem gravação (pasta de destino existe e é diretório, auditoria acessível; sem criar `.apicondominio.tmp` nem consultar a base a cada requisição anônima), mantendo a sonda de escrita e da base em `/saude/detalhe`, em `src/APICondominio/Saude/EndpointSaude.cs` e `src/APICondominio/Saude/VerificadorSaude.cs`; ajustar testes de saúde em `tests/APICondominio.Tests/` per plan: R-12, contracts/api-arquivos.md §Saúde (unrequested)
- [X] T085 [P] Recusar com 400 `FORMULARIO_INVALIDO` quando `NomeArquivo`, `Dados` ou `TokenAcesso` aparecer mais de uma vez no formulário, em vez de unir os valores, em `src/APICondominio/Recebimento/EndpointArquivos.cs` (`Unico`); teste de contrato em `tests/APICondominio.Tests/Contract/` per FR-005 (partial)
- [X] T086 [P] Responder 400 `NOME_INVALIDO` (e auditar) quando o nome final no destino for link simbólico ou ponto de reparse, em vez de 409 `CONFLITO`, em `src/APICondominio/Recebimento/GravadorDestino.cs`; atualizar o teste de link simbólico e a nota de R-06 em `specs/003-api-condominio/research.md` per FR-004 (contradicts)
- [X] T087 [P] Mapear para 413 `LIMITE_EXCEDIDO` somente os limites de tamanho (corpo, `MultipartBodyLengthLimit`, `ValueLengthLimit`, `BadHttpRequestException` 413) e para 400 `FORMULARIO_INVALIDO` os demais limites do leitor de formulário (quantidade de campos, tamanho de chave, cabeçalhos multipart), em `src/APICondominio/Recebimento/EndpointArquivos.cs`; teste com formulário pequeno de mais de 1024 campos per contracts/api-arquivos.md §Ordem de processamento (partial)
- [X] T088 Gravar linha de auditoria best-effort `resultado=FALHA` (com `arquivo=-` quando o nome ainda não for conhecido) para requisição abortada pelo cliente e exceção inesperada no endpoint de integração, sem alterar a resposta, em `src/APICondominio/Recebimento/EndpointArquivos.cs`; teste em `tests/APICondominio.Tests/Integration/` per FR-031 (partial)
- [X] T089 [P] Registrar na auditoria uma linha `resultado=BLOQUEADO` com o IP da origem no início de cada bloqueio por token inválido (não só nas requisições recebidas durante o bloqueio), em `src/APICondominio/Recebimento/LimitadorTentativasToken.cs` e `src/APICondominio/Recebimento/EndpointArquivos.cs`; teste em `tests/APICondominio.Tests/` per FR-002a, plan: R-08 (partial)
- [X] T090 [P] Incluir `database.db-journal` (backup e remoção, se existir) no passo 2 de `docs/apicondominio/recuperacao.md` e alinhar o texto de R-13 em `specs/003-api-condominio/research.md` per FR-019, US6/AC1 (partial)
- [X] T091 Classificar explicitamente as respostas não listadas no contrato: 408 como transitória (retry/circuito, `ultima_falha=Timeout`); demais códigos (3xx, 403, 404, 405 etc.) como recusa definitiva por arquivo `Recusada<código>`, em `src/InativacaoUsuarioInter.Service/Replicacao/ClienteApiCondominio.cs`; testes em `tests/InativacaoUsuarioInter.Tests.Unit/Replicacao/ClienteApiCondominioTests.cs`; documentar a regra em `specs/003-api-condominio/contracts/entrega-inter.md`, nos valores de `ultima_falha` de `specs/003-api-condominio/data-model.md` e em `docs/operacao.md` §12 per FR-023 (unrequested)
- [X] T092 [P] Alinhar o atributo do span `replicacao.enviar` em `specs/003-api-condominio/contracts/entrega-inter.md` ao nome implementado `resultado.detalhe` (valor de `ultima_falha`) per contracts/entrega-inter.md (contradicts)
- [X] T093 [P] Documentar a convenção completa de `APICondominio:BaseUrl` (só a base → acrescenta `/api/arquivos` uma vez; endereço completo terminado em `/api/arquivos` → usado como está; sonda de saúde em prefixo + `/saude`) em `docs/operacao.md` §3 e §7, `README.md` e `docs/apicondominio/instalacao.md` §8 per FR-020 (partial)
- [X] T094 Registrar cada requisição HTTP de entrega, inclusive as retentativas do Polly dentro do ciclo (nome do arquivo, situação, número da tentativa HTTP, código de resposta, correlação; sem token, senha ou conteúdo), em `src/InativacaoUsuarioInter.Service/Resiliencia/RegistroPipelines.cs` e `src/InativacaoUsuarioInter.Service/Replicacao/ServicoReplicacao.cs`; teste de log em `tests/InativacaoUsuarioInter.Tests.Integration/` per FR-025 (partial)

**Notas de implementação da Phase 10** (registradas durante `/speckit-implement`, 2026-12-18):

- **T080**: além de descartar a sonda que não pode ser enviada (`DescartarSonda`) e de ignorar a sonda em espera própria, a sonda passa a ser escolhida de novo a cada ciclo (`AgendaReenvio.IniciarCiclo`), para que uma entrega que saiu da lista de pendentes nunca bloqueie a fila. A suspensão de 1 h após o 401 não muda.
- **T082**: a página `/` passou a ler o formulário no próprio handler (`[IgnoreAntiforgeryToken]` + `IAntiforgery.IsRequestValidAsync` logo após a leitura). Quando a leitura falha por tamanho, o antiforgery não pode ser lido; a sessão (cookie `SameSite=Strict`) continua exigida e nada é gravado. O middleware de testes `InjetorRespostasTeste` passou a tolerar formulário inválido (a falha fica em cache no `FormFeature` e o endpoint responde).
- **T083**: faixa de `Recebimento:TamanhoMaximoBytes` reduzida para 1 KiB a 3 MiB (limite da aplicação até 3 MiB + 64 KiB, abaixo dos 4 MiB do `web.config`).
- **T084**: `GET /saude` confere só a existência da pasta de destino, do diretório da auditoria e do arquivo `database.db`; a sonda de escrita e a consulta à base ficam em `/saude/detalhe`.
- **T087/T082**: a classificação das falhas de leitura do formulário ficou em `Recebimento/LimitesFormulario.cs`, comum ao endpoint e à página.
- **T088/T089**: as linhas extras da auditoria (início de bloqueio e tentativa interrompida) foram descritas em `contracts/auditoria-recebimento.md`.

## Phase 11: Convergence

**Origem**: segundo `/speckit-converge` de 2026-12-18 (auditoria somente leitura, com testes e sondagens contra a aplicação compilada). Duas lacunas violam princípios MUST da constituição (CRITICAL); o hash do `appsettings.json` e o `InativacaoUsuarioInter.Setup` estão intactos.

- [X] T095 CRITICAL: registrar no span `destino.gravar` o atributo `resultado` (`sucesso|transitoria|definitiva`, via `Instrumentacao.Classe`/`PipelineDestino.Classificar`) e o atributo `tentativa` (número de tentativas do pipeline `destino`, inclusive retentativas), em `src/APICondominio/Recebimento/GravadorDestino.cs` e no pipeline de resiliência do destino; afirmar os dois atributos em `tests/APICondominio.Tests/Integration/TelemetriaRecebimentoTests.cs` e no cenário de retentativa de `tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs` per Constitution IV (partial)
- [X] T096 CRITICAL: injetar no destino da APICondominio latência acima de `Resiliencia:Destino:TimeoutOperacaoSegundos` (atraso cancelável no `IPontoFalhaApi`) e falha transitória intermitente (bloqueio liberado depois da 1ª tentativa → 201 com retentativa), garantindo que o timeout limite a resposta (operações síncronas `Flush`/`File.Move` não podem ignorar o cancelamento além do orçamento); cada cenário afirma 503 `DESTINO_INDISPONIVEL` ou 201, nenhum arquivo parcial visível, linha de auditoria, classificação do erro e telemetria, em `src/APICondominio/Recebimento/GravadorDestino.cs`, `src/APICondominio/Recebimento/PontoFalhaApi.cs` e `tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs` per Constitution V, Constitution II (partial)
- [X] T097 Com a fila suspensa por 401, tratar 429 (e qualquer resposta em que o token não foi avaliado) na sonda como fim das tentativas da fila no ciclo: manter a suspensão (ou reagendá-la para o `Retry-After`) sem promover a próxima entrega a sonda, em `src/InativacaoUsuarioInter.Service/Replicacao/AgendaReenvio.cs` e `src/InativacaoUsuarioInter.Service/Replicacao/ServicoReplicacao.cs`; testes em `tests/InativacaoUsuarioInter.Tests.Unit/Replicacao/AgendaReenvioTests.cs` e em `tests/InativacaoUsuarioInter.Tests.Integration/InjecaoFalhas/FalhasApiCondominioTests.cs` (401 → sonda recebe 429 → exatamente uma requisição no ciclo) per FR-023, US3/AC3 (contradicts)
- [X] T098 Fazer a própria aplicação responder 413 `LIMITE_EXCEDIDO` (com auditoria) também para requisições acima de 4 MiB no IIS: elevar `maxAllowedContentLength` em `src/APICondominio/web.config` para o máximo do IIS (4294967295) e deixar o limite efetivo no `MaxRequestBodySize` da aplicação; atualizar R-05 em `specs/003-api-condominio/research.md`, `specs/003-api-condominio/contracts/configuracao.md`, a faixa de `Recebimento:TamanhoMaximoBytes` se a restrição de 3 MiB deixar de ser necessária, e `docs/apicondominio/instalacao.md` (§2 e "Se algo der errado") per FR-007, SC-007a (contradicts)
- [X] T099 [P] Na página de upload, responder 400 sem efeito (sem gravação) quando o POST em `/` não tiver conteúdo de formulário (`!Request.HasFormContentType`, ex.: `text/plain` ou corpo vazio), em vez do 500 atual, em `src/APICondominio/Pages/Index.cshtml.cs`; casos em `tests/APICondominio.Tests/Integration/UploadTests.cs` per FR-018, contracts/interface-web.md (contradicts)
- [X] T100 Gravar linha de auditoria best-effort `upload | usuario=<usuário> | arquivo=<nome ou -> | ... | resultado=FALHA` quando o upload for abortado pelo cliente ou terminar em exceção inesperada (leitura do formulário, espera do limitador ou processamento), relançando a exceção, em `src/APICondominio/Pages/Index.cshtml.cs`; teste com o `PontoFalhaControlado` em `tests/APICondominio.Tests/Integration/UploadTests.cs` per FR-031 (partial)
- [X] T101 Registrar em melhor esforço a recusa por antiforgery do upload autenticado (`upload | usuario=<usuário> | arquivo=- | sha256=- | resultado=INVALIDO`) mantendo o 400 sem gravação, em `src/APICondominio/Pages/Index.cshtml.cs`; ajustar `tests/APICondominio.Tests/Integration/UploadTests.cs` e a regra "sem token → 400, sem efeito" em `specs/003-api-condominio/contracts/interface-web.md` (sem efeito no destino; a tentativa é auditada) per SC-007a, FR-031 (contradicts)
- [X] T102 [P] Incluir o motivo "formulário inválido" na lista de motivos de `INVALIDO` em `specs/003-api-condominio/contracts/interface-web.md` (ou mapear o caso para um motivo listado em `src/APICondominio/Pages/Index.cshtml.cs`) per contracts/interface-web.md (contradicts)
- [X] T103 Liberar a fila suspensa por 401 somente com resposta que prove que o token foi aceito (201/200, 409 e 400/413 com código posterior à checagem do token: `CAMPO_AUSENTE`, `DADOS_VAZIOS`, `NOME_INVALIDO`, `EXTENSAO_NAO_ACEITA`, `LIMITE_EXCEDIDO` da etapa de campos); nos demais casos (400 `FORMULARIO_INVALIDO`, 413 da leitura do formulário, 3xx/403/404/405) manter a suspensão e aplicar só o reagendamento do arquivo, em `src/InativacaoUsuarioInter.Service/Replicacao/ClienteApiCondominio.cs` (expor o `codigo` da resposta) e `src/InativacaoUsuarioInter.Service/Replicacao/ServicoReplicacao.cs`; testes unitários e de integração; documentar em `specs/003-api-condominio/contracts/entrega-inter.md` per FR-023 (contradicts)
- [X] T104 [P] Recusar também os nomes reservados do Windows `COM¹`, `COM²`, `COM³`, `LPT¹`, `LPT²`, `LPT³`, `CONIN$` e `CONOUT$` (comparados na parte antes do primeiro ponto, após aparar), em `src/APICondominio/Recebimento/ValidadorNomeArquivo.cs`; casos em `tests/APICondominio.Tests/Unit/ValidadorNomeArquivoTests.cs`; atualizar a lista em R-07 de `specs/003-api-condominio/research.md` e em `specs/003-api-condominio/contracts/api-arquivos.md` per FR-004 (partial)
- [X] T105 [P] Incluir `"TimeoutConexaoSegundos": 15` no bloco `Resiliencia.Replicacao` de `src/InativacaoUsuarioInter.Service/appsettings.example.json` (sem tocar no `appsettings.json`), com a asserção correspondente em `tests/InativacaoUsuarioInter.Tests.Contract/Configuracao/ConfiguracaoContratoTests.cs` per contracts/configuracao.md §2 (partial)

**Notas de implementação da Phase 11** (registradas durante `/speckit-implement`, 2026-12-18):

- **T095**: o span `destino.gravar` leva `resultado` (`sucesso|transitoria|definitiva`, pela mesma regra do span raiz) e `tentativa` (número de execuções do pipeline do destino; 0 quando a barreira de caminho recusa antes de gravar).
- **T096**: `IPontoFalhaApi` ganhou o ponto assíncrono e cancelável `AtingidoAsync(DuranteEscrita)`, entre a escrita e o `Flush` do temporário. `Flush` e `File.Move`, síncronos, só começam se o orçamento do timeout ainda não acabou; esgotado, o temporário é apagado e a resposta é 503 `DESTINO_INDISPONIVEL`. O `PontoFalhaControlado` dos testes ganhou `Latencia` e `SimularBloqueioTransitorio` (HResult 32).
- **T097/T103**: `ResultadoEnvio` expõe o `codigo` do corpo da resposta e `ClienteApiCondominio.TokenAceito` decide se a resposta prova o token. Sem prova, com a fila suspensa, `AgendaReenvio.ManterSuspensao` renova a suspensão (até o `Retry-After` no 429; senão pelo intervalo) e não há nova sonda no ciclo. O 413 da leitura do formulário traz o mesmo `LIMITE_EXCEDIDO` da etapa de campos e não pode ser distinguido pelo Inter: conta como prova (no pior caso, um 401 a mais, que suspende a fila de novo; o contrário poderia travar a fila atrás de um arquivo sempre grande demais).
- **T098**: com `maxAllowedContentLength` no máximo do IIS, a restrição de 3 MiB da T083 deixou de ser necessária; a faixa de `Recebimento:TamanhoMaximoBytes` voltou a 1 KiB a 16 MiB.
- **T099/T101**: POST em `/` sem conteúdo de formulário segue a mesma recusa do antiforgery (não há token sem formulário): 400, nada gravado, linha `upload | usuario=<u> | arquivo=- | sha256=- | resultado=INVALIDO` em melhor esforço.
- **T100**: a queda simulada depois do temporário deixa o `.apicondominio.tmp` (como um crash real), limpo na partida; o teste confere que o nome final não aparece.

## Phase 12: Convergence

- [X] T106 CRITICAL: Completar os spans da APICondominio no caminho de exceção: no catch de `src/APICondominio/Recebimento/EndpointArquivos.cs`, marcar o span `recebimento.integracao` com `resultado` (`Instrumentacao.Classe(500)`), `status_detalhado=ERRO_INTERNO` e `http.response.status_code=500` e registrar `recebimentos`/`recebimento.duracao`; em `src/APICondominio/Recebimento/GravadorDestino.cs`, marcar `destino.gravar` com `resultado` e `tentativa` também quando a gravação é interrompida; incluir o atributo de domínio `instancia` (valor fixo `apicondominio`) nos spans raiz e de dependência via `src/APICondominio/Telemetria/Instrumentacao.cs`; asserções em `tests/APICondominio.Tests/Integration/TelemetriaRecebimentoTests.cs` com `PontoFalhaControlado.SimularQueda` per Constitution IV (partial)
- [X] T107 CRITICAL: Abrir o span raiz `recebimento.upload` no início do POST de `src/APICondominio/Pages/Index.cshtml.cs`, de modo que a recusa por antiforgery, o POST sem formulário e a falha inesperada também tenham span com `resultado`, `status_detalhado` e as métricas `recebimentos`/`recebimento.duracao`; asserções para esses três caminhos em `tests/APICondominio.Tests/Integration/UploadTests.cs` per Constitution IV (partial)
- [X] T108 CRITICAL: Fazer cada cenário de `tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs` (destino sem permissão, destino removido, queda entre temporário e `Move`, circuito aberto, auditoria sem permissão) afirmar linha de auditoria, classificação do erro (`resultado` do span e `status_detalhado`) e telemetria (`retentativas`, `circuito_estado`); acrescentar o teste de queda entre temporário e `Move` seguida de reenvio que recebe 201 com exatamente um arquivo final e nenhum temporário visível per Constitution V, plan: Constitution Check III (partial)
- [X] T109 CRITICAL: Coletar telemetria (`ColetorTelemetria`) em cada cenário de `tests/InativacaoUsuarioInter.Tests.Integration/InjecaoFalhas/FalhasApiCondominioTests.cs` e afirmar o span `replicacao.enviar` (`resultado`, `resultado.detalhe`, `http.response.status_code`) e, nos transitórios, a métrica `retentativas` da dependência `api-condominio`, como já faz `FalhasBancoTests.cs` per Constitution V (missing)
- [X] T110 Limitar pelo timeout do pipeline do destino também as chamadas síncronas de E/S (abertura `CreateNew`, `Flush(true)`, `File.Move`, `LinkTarget`/`Exists`) em `src/APICondominio/Recebimento/GravadorDestino.cs` (ex.: executar fora da thread da requisição e aguardar com `WaitAsync(ct)`, removendo o temporário depois), sem nunca deixar o nome final aparecer após uma resposta 503; teste em `tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs` com um passo síncrono travado per T096, Constitution II (partial)
- [X] T111 Classificar como `FALHA` (e não `INVALIDO`/`FORMULARIO_INVALIDO`) a leitura de formulário interrompida porque o cliente desistiu (`RequestAborted` cancelado ou fim inesperado do corpo), em `src/APICondominio/Recebimento/LimitesFormulario.cs`, para `POST /api/arquivos` e para o upload; testes que cortam a conexão no meio do corpo em `tests/APICondominio.Tests/Integration/` afirmando `resultado=FALHA` e nada gravado per FR-031, contracts/auditoria-recebimento.md "Tentativa interrompida", T088, T100 (partial)
- [X] T112 Com a fila suspensa por 401, tratar resposta transitória da sonda (timeout, conexão, 408, 5xx) como resposta sem prova do token: chamar `AgendaReenvio.ManterSuspensao` no tratamento de falha transitória de `src/InativacaoUsuarioInter.Service/Replicacao/ServicoReplicacao.cs`, para que haja no máximo uma sonda por intervalo; atualizar a linha "transitória" da tabela "Fila suspensa por 401" em `specs/003-api-condominio/contracts/entrega-inter.md`; testes em `tests/InativacaoUsuarioInter.Tests.Unit/Replicacao/AgendaReenvioTests.cs` e `tests/InativacaoUsuarioInter.Tests.Integration/InjecaoFalhas/FalhasApiCondominioTests.cs` (401 → após 60 min a sonda recebe 503 → nenhuma requisição nos ciclos seguintes até o fim do novo intervalo) per FR-023, spec: caso de borda "no máximo uma tentativa por hora após 401" (partial)
- [X] T113 Documentar em `specs/003-api-condominio/contracts/interface-web.md` e em R-03 de `specs/003-api-condominio/research.md` a exceção à regra "sem token → 400" do upload: formulário grande demais ou ilegível não permite ler o token, nada é gravado, a tentativa é auditada (`GRANDE_DEMAIS`/`INVALIDO`) e a página responde 200 com a mensagem; teste em `tests/APICondominio.Tests/Integration/UploadTests.cs` que envia um formulário acima do limite sem token per contracts/interface-web.md, FR-018 (contradicts)
- [X] T114 [P] Registrar em `specs/003-api-condominio/contracts/entrega-inter.md` ("Fila suspensa por 401") que, após uma resposta sem prova do token, a mesma entrega volta a ser a sonda no intervalo seguinte (as causas anteriores ao token conhecidas valem para qualquer requisição), com teste em `tests/InativacaoUsuarioInter.Tests.Unit/Replicacao/AgendaReenvioTests.cs` per contracts/entrega-inter.md (partial)
- [X] T115 [P] Alinhar `docs/operacao.md` §12, `README.md` e `specs/003-api-condominio/data-model.md` §3 à tabela "Fila suspensa por 401" de `specs/003-api-condominio/contracts/entrega-inter.md` (`HTTPS_OBRIGATORIO`, 400/413 sem código, conteúdo inválido e transitória; `suspensao_dependencia_ate` também renovada por 429 e respostas anteriores ao token; `Recusada<código>` na agenda por arquivo) e trocar "corrija e reinicie o serviço do Inter" por "corrija o token; a fila é entregue na sonda seguinte, sem reiniciar" per contracts/entrega-inter.md, SC-003a (contradicts)
- [X] T116 [P] Alinhar a documentação da APICondominio ao código: `docs/apicondominio/instalacao.md` §7.1 (o `/saude` anônimo confere só existência; permissão de escrita se confirma em `/saude/detalhe` ou no envio da §7.2), `HTTPS_OBRIGATORIO` na linha `INVALIDO` de `specs/003-api-condominio/data-model.md` §2.2, os caminhos de teste em `specs/003-api-condominio/contracts/interface-web.md` (`Contract/InterfaceWebContratoTests.cs`, `Integration/IdentidadeTests.cs`, `Integration/UploadTests.cs`) e a menção a `WebApplicationFactory` em `specs/003-api-condominio/research.md` (Kestrel real via `Aplicacao.Criar`) per T084, contracts/api-arquivos.md, contracts/interface-web.md (contradicts)

**Notas de implementação da Phase 12** (registradas durante `/speckit-implement`, 2026-12-18):

- **T106**: todos os spans da APICondominio levam `instancia=apicondominio` (a API tem uma única instância), aplicado em `Instrumentacao.IniciarRaiz`/`Iniciar`. O catch do endpoint registra `resultado`, `status_detalhado=ERRO_INTERNO`, status 500 e as métricas uma única vez (`Processo.TelemetriaRegistrada`).
- **T107**: o span `recebimento.upload` abre no início do POST. A recusa por antiforgery usa `status_detalhado=ANTIFORGERY_INVALIDO` (só telemetria; não é código de resposta da API).
- **T108**: a linha de auditoria da tentativa interrompida traz `sha256=-`, porque o hash só chega ao endpoint no resultado da gravação (permitido pelo contrato "Tentativa interrompida").
- **T109**: escrever as asserções revelou que o Inter classificava o 429 como `definitiva`; 409 e 429 passaram a ser `transitoria` no span `replicacao.enviar` (contrato atualizado). No 503 intermitente, a entrega termina em `sucesso` e o 503 aparece só na métrica `retentativas`.
- **T110**: abertura, `Flush`, `Move` e consultas de existência e de link rodam fora da requisição e são aguardadas até o timeout da tentativa (`GravadorDestino.LimitadoAsync`/`Concluir`). Um trabalho abandonado confere o cancelamento antes do `Move` e apaga o próprio temporário. Só um `Move` já iniciado pode concluir depois do 503; nesse caso o arquivo **não** é apagado (apagar arriscaria perder uma entrega que o reenvio já confirmou como `IDENTICO`), e o reenvio recebe 200. Threads presas num compartilhamento parado são limitadas pelo circuito do destino, que abre após falhas seguidas.
- **T111**: com RST o Kestrel já cancelava `RequestAborted`; o defeito estava no fechamento educado (FIN) antes do `Content-Length`, que chega como `BadHttpRequestException` "Unexpected end of request content" e virava `INVALIDO` no upload. `LimitesFormulario.Interrompida` trata os dois casos como `FALHA`.
- **T112**: resposta transitória (inclusive circuito aberto) da sonda renova a suspensão por mais um intervalo. Um 503 com código posterior ao token (`DESTINO_INDISPONIVEL`) também não libera a fila: a regra fica simples e conservadora, com no máximo uma sonda por intervalo.
- **T115**: o Inter lê `APICondominio:Token` só na partida (`IOptions`). Corrigido o token na API, a fila é entregue na sonda seguinte sem reiniciar; corrigido no Inter, o reinício é necessário. A documentação separa os dois casos.

## Phase 13: Convergence

**Origem**: quarto `/speckit-converge`, de 2026-12-19 (auditoria somente leitura, suítes completas verdes e sondagem descartável contra a aplicação compilada). T119 e T120 foram reproduzidas na sondagem; T117, T118, T121 e T122 vêm da leitura do código.

- [X] T117 CRITICAL: Limitar pelo timeout da tentativa também a limpeza que roda depois de uma falha ou de um timeout em `src/APICondominio/Recebimento/GravadorDestino.cs` (`GravarUmaVezAsync`: `escrita.DisposeAsync()` e `ApagarTemporario`, hoje síncronos no caminho da requisição; e o fechamento do arquivo em `CompararAsync`): o timeout do Polly é cooperativo e só termina quando a limpeza termina, então um compartilhamento parado ainda segura a resposta. Fazer a limpeza fora da requisição, em melhor esforço (o que sobrar fica para `LimpezaTemporarios`), sem nunca apagar o nome final; teste em `tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs` com a limpeza travada, afirmando 503 `DESTINO_INDISPONIVEL` dentro do orçamento, auditoria e telemetria per Constitution II, T110 (partial)
- [X] T118 CRITICAL: Dar timeout explícito e configurável aos acessos a `InputFolder:Path` fora da gravação: `DestinoExiste` e `DestinoGravavel` em `src/APICondominio/Saude/EndpointSaude.cs` (e `src/APICondominio/Pages/Saude/Detalhe.cshtml.cs`) e a enumeração e exclusão em `src/APICondominio/Recebimento/LimpezaTemporarios.cs`. Esgotado o timeout, `/saude` responde 503 `indisponivel`; requisições anônimas simultâneas a `/saude` MUST NOT acumular threads presas (compartilhar uma única verificação em andamento). Na limpeza, um arquivo bloqueado não pode impedir a remoção dos demais. Testes em `tests/APICondominio.Tests/` para destino travado e para um temporário bloqueado entre outros removíveis per Constitution II, Constitution VI (partial)
- [X] T119 Conferir de novo se a origem está bloqueada depois de ler o formulário e imediatamente antes de validar o token, em `src/APICondominio/Recebimento/EndpointArquivos.cs`, respondendo 429 `ORIGEM_BLOQUEADA` com `Retry-After` e auditoria `BLOQUEADO`: hoje as requisições já abertas quando o bloqueio começa ainda têm o token validado e podem receber 201. A checagem e o registro da falha MUST ser atômicos por origem, para que requisições paralelas não passem de `Protecao:TentativasTokenInvalido` validações. Teste em `tests/APICondominio.Tests/Integration/ProtecaoTokenTests.cs` com requisições abertas antes do bloqueio (o `InjetorRespostasTeste` do ambiente `Testing` lê o formulário antes do endpoint e mascara o caso: usar o ambiente `Development` ou impedir essa leitura no teste); atualizar a ordem de processamento em `specs/003-api-condominio/contracts/api-arquivos.md` e R-08 em `specs/003-api-condominio/research.md` per FR-002a (contradicts)
- [X] T120 Devolver como `correlacao` do 500 `ERRO_INTERNO` o TraceId do span `recebimento.integracao` (hoje `ResponderErroApiAsync`, em `src/APICondominio/Aplicacao.cs`, usa o trace da instrumentação ASP.NET Core, que é outro), e na página `/Erro` (`src/APICondominio/Pages/Erro.cshtml.cs`) o do span `recebimento.upload` quando a falha vier do upload; asserção de igualdade entre `correlacao` e TraceId em `tests/APICondominio.Tests/Integration/TelemetriaRecebimentoTests.cs` e `tests/APICondominio.Tests/Integration/UploadTests.cs` per plan: R-04 (contradicts)
- [X] T121 Reconhecer a desistência do cliente também pelo tipo da exceção (`ConnectionResetException`, inclusive como exceção interna), sem depender de `RequestAborted` já estar cancelado nem só da mensagem do Kestrel, em `src/APICondominio/Recebimento/LimitesFormulario.cs`, para que a tentativa seja auditada como `FALHA` também no IIS in-process; não tratar como `FORMULARIO_INVALIDO` uma `IOException` local do servidor (ex.: disco temporário cheio ao receber o upload). Testes unitários da classificação em `tests/APICondominio.Tests/Unit/` per FR-031, T111 (partial)
- [X] T122 [P] Gravar a nova senha e `TrocaSenhaObrigatoria=false` numa única atualização, ou conferir o resultado de `UpdateAsync` e mostrar o erro em vez de "Senha alterada.", em `src/APICondominio/Pages/TrocarSenha.cshtml.cs`; teste em `tests/APICondominio.Tests/Integration/IdentidadeTests.cs` per FR-018 (partial)

**Notas de implementação da Phase 13** (registradas durante `/speckit-implement`, 2026-12-19):

- **Testes primeiro**: os testes novos falharam antes da correção pelo motivo esperado (limpeza travada: resposta em 31 s; `/saude` travado: 200 depois de 30 s; 401 em vez de 429; correlação diferente; duas atualizações na troca de senha).
- **T117**: a limpeza depois de uma falha (`GravadorDestino.DescartarAsync`) roda fora da requisição e só é aguardada enquanto houver prazo da tentativa. A escrita e a leitura para comparação, que dependiam de o sistema operacional atender ao cancelamento, também passaram a ser aguardadas com `WaitAsync`. Consequência: depois de um timeout, o temporário pode sumir um instante **depois** do 503, e o teste `T096_latencia` passou a esperar por isso. Novo ponto de falha `AntesLimpeza`; no `PontoFalhaControlado`, quedas e bloqueios valem só para `AposTemporario`.
- **T118**: nova chave `Saude:TimeoutSegundos` (padrão 5, faixa 1–60), porque os 30 s da gravação são longos demais para uma sonda. `VerificadorDestino` (singleton) mantém uma única consulta em andamento por tipo. A limpeza reaproveita `Resiliencia:Destino:TimeoutOperacaoSegundos` como prazo da execução inteira. A consulta de partida (validação e `CriarSeAusente`) continua síncrona: roda antes de a aplicação atender, e falhar ali impede a partida, como previsto em FR-027.
- **T119**: a checagem, a conferência do token e o registro da falha ficam sob a mesma trava em `LimitadorTentativasToken.Tentar`. O teste usa o ambiente `Development`, com requisições que seguram o campo `TokenAcesso` (`CorpoSegurado`).
- **T120**: `CorrelacaoRequisicao` guarda o TraceId do span raiz em `HttpContext.Items`; `ResponderErroApiAsync` e `/Erro` leem de lá e, fora de um recebimento, usam o trace corrente.
- **T121**: `ConnectionResetException` e `ConnectionAbortedException` (também como exceção interna) contam como tentativa interrompida. Uma `IOException` só é formulário inválido quando não traz código do sistema operacional (`HResult` genérico `COR_E_IO`), que é como o leitor multipart informa corpo truncado. O comportamento no IIS in-process foi conferido só por teste unitário da classificação.
- **T122**: a marca é desligada antes de `ChangePasswordAsync`, que grava tudo num único `UPDATE`; conflito de concorrência aparece como erro na página.

## Phase 14: Convergence

**Origem**: quinto `/speckit-converge`, de 2026-12-19 (leitura do código contra spec, plan, contratos e constituição, e sondagem descartável contra a aplicação compilada). T123 e T126 foram reproduzidas na sondagem; T124 e T125 vêm da leitura do código.

- [X] T123 CRITICAL: Dar prazo explícito e configurável à leitura do formulário e à espera por uma vaga em `src/APICondominio/Recebimento/EndpointArquivos.cs` (etapas 3 e 4) e `src/APICondominio/Recebimento/LimitadorConcorrencia.cs`, e à leitura do formulário do upload em `src/APICondominio/Pages/Index.cshtml.cs`. Hoje a vaga é ocupada antes da leitura e nada limita a duração dela: na sondagem, 16 conexões sem token enviando cerca de 400 bytes/s ocuparam todas as vagas e um envio válido ficou sem resposta por 30 s; com 48, ele recebeu 503 `SOBRECARGA`. Esgotado o prazo, liberar a vaga, responder com um código já previsto no FR-010 que o Inter trate como transitório (503), auditar a tentativa e registrar o span com `resultado=transitoria`; tratar do mesmo modo o 408 que o servidor gera por corpo lento, hoje classificado como `FORMULARIO_INVALIDO` em `src/APICondominio/Recebimento/LimitesFormulario.cs`. Chave nova com faixa validada em `src/APICondominio/Configuracao/{Opcoes,Validadores}.cs` e `src/APICondominio/appsettings.json`, documentada em `specs/003-api-condominio/contracts/{configuracao,api-arquivos}.md` e em R-15 de `specs/003-api-condominio/research.md`. Teste em `tests/APICondominio.Tests/InjecaoFalhas/` com todas as vagas ocupadas por corpos lentos, afirmando que elas são liberadas no prazo, que um envio válido posterior recebe 201, e a auditoria e a telemetria das tentativas encerradas per Constitution II, Constitution VI, plan: R-15 (partial)
- [X] T124 CRITICAL: Dar prazo explícito e configurável às consultas a `InputFolder:Path` na partida: `Directory.Exists` de `ValidadorInputFolder` em `src/APICondominio/Configuracao/Validadores.cs` e `Directory.Exists`/`CreateDirectory` em `src/APICondominio/InicializacaoAplicacao.cs`. Esgotado o prazo, impedir a partida com mensagem que cita a chave e a regra, sem exibir o caminho. A nota da T118 deixou essas chamadas sem prazo, mas a constituição só admite exceção registrada em ADR. Teste em `tests/APICondominio.Tests/` com a consulta travada na partida per Constitution II, FR-027 (partial)
- [X] T125 CRITICAL: Usar em `src/APICondominio/Identidade/SeedUsuarioInicial.cs` os valores de `resultado` da constituição no span `identidade.seed`: `sucesso` quando o usuário foi criado ou já existia, com `criado`/`existente` em `status_detalhado`, e `transitoria` ou `definitiva` quando a migração ou a criação falha (hoje o span termina sem `resultado`). Ajustar `Seed_abre_span_raiz_identidade_seed_com_resultado` em `tests/APICondominio.Tests/Integration/TelemetriaRecebimentoTests.cs` e cobrir a falha per Constitution IV (contradicts)
- [X] T126 Fazer os redirecionamentos para a página inicial respeitarem o diretório virtual (`https://host/APICondominio/`, aceito no contrato de endereço e no manual): `LocalRedirect("/")` em `src/APICondominio/Pages/Login.cshtml.cs` (já autenticado e depois do login) e `src/APICondominio/Pages/TrocarSenha.cshtml.cs` leva para a raiz do servidor, fora da aplicação; usar `~/` ou `RedirectToPage("/Index")`. Teste em `tests/APICondominio.Tests/Integration/IdentidadeTests.cs` com `UsePathBase("/APICondominio")` (via `IStartupFilter`), cobrindo login, troca de senha e login já autenticado per contracts/entrega-inter.md "Endereço", US4/AC6 (partial)

**Notas de implementação da Phase 14** (registradas durante `/speckit-implement`, 2026-12-19):

- **Testes primeiro**: os testes novos de T123, T125 e T126 falharam antes da correção pelo motivo esperado (400 em vez de 503, envio na fila sem resposta em 60 s, span sem `resultado`, `Location: /` em vez de `/APICondominio/`). A exceção foi o do `/Login` lento, que passava porque o Kestrel encerrava o corpo aos 5 s; ele passou a exigir resposta antes disso. O teste da T124 foi escrito junto com a correção, porque depende do ponto de falha novo (`ConsultaPartida`).
- **T123**: nova chave `Recebimento:TimeoutRecepcaoSegundos` (padrão 20, faixa 1–300), aplicada em separado à espera por vaga e à leitura do corpo. O padrão fica abaixo do timeout de envio do Inter (30 s). O prazo fica em `CorpoComPrazo`, que envolve `Request.Body`: cancelar o token de `ReadFormAsync` aborta a conexão, e o 503 não sairia. Nas páginas, ele é aplicado a todo POST no pipeline, o que cobre também o `/Login` anônimo (400 do antiforgery). `LimitadorConcorrencia.AdquirirAsync` devolve nulo quando não há vaga.
- **T124**: a conferência da existência de `InputFolder:Path` saiu de `ValidadorInputFolder` (a validação de options é síncrona) e foi para `InicializacaoAplicacao`, com a mesma mensagem e antes de o servidor aceitar requisições. Prazo: `Resiliencia:Destino:TimeoutOperacaoSegundos`. A criação de `Armazenamento:DiretorioDados` recebeu o mesmo prazo.
- **T125**: `status_detalhado` traz `criado`/`existente` ou, na falha, `SQLITE_<código>` ou o tipo da exceção, nunca a mensagem, que pode conter o caminho da base. Base ocupada, erro de E/S, prazo e cancelamento são `transitoria`; o restante é `definitiva`.
- **T126**: os redirecionamentos usam `~/`. `returnUrl` de outro site continua recusado.
- **Não verificado**: o comportamento de `CorpoComPrazo` no IIS in-process. Os testes usam Kestrel; a conferência fica para a homologação.

## Phase 15: Convergence

**Origem**: sexto `/speckit-converge`, de 2026-12-19 (leitura do código contra spec, plan, contratos e constituição, e sondagem descartável contra a aplicação compilada). T127 e T128 foram reproduzidas na sondagem; T129, T130 e T131 vêm da leitura do código.

- [X] T127 CRITICAL: Dar prazo configurável à migração da base na partida e recuperar a trava órfã do EF Core em `src/APICondominio/Identidade/SeedUsuarioInicial.cs`. `MigrateAsync` grava uma linha em `__EFMigrationsLock` a cada partida e, se o processo morrer antes de apagá-la, toda partida seguinte repete a tentativa sem fim: na sondagem, a aplicação não ficou pronta em 45 s, com e sem migração pendente. Uma trava órfã MUST ser removida com segurança (duas partidas simultâneas continuam sem duplicar o usuário nem migrar em paralelo); esgotado o prazo, impedir a partida com mensagem que cita a causa, sem o caminho, e encerrar o span `identidade.seed` como `transitoria`. Documentar em `specs/003-api-condominio/contracts/configuracao.md` e `docs/apicondominio/instalacao.md`. Testes em `tests/APICondominio.Tests/Integration/IdentidadeTests.cs` com trava órfã em base completa, em base sem migrações aplicadas e com trava de uma partida em andamento per Constitution II, Constitution III, FR-017 (partial)
- [X] T128 CRITICAL: Fazer `Armazenamento:SqliteBusyTimeoutMs` limitar de fato a espera por uma base bloqueada em `src/APICondominio/Identidade/ContextoIdentidade.cs`. Hoje vale o tempo de comando implícito de 30 s do provedor, que repete a tentativa por conta própria: na sondagem, com 500 ms configurados e a base bloqueada, o login respondeu 500 depois de 30,3 s. Declarar explicitamente o tempo de comando a partir da configuração e conferir o efeito em `/Login`, `/saude/detalhe` e na validação do carimbo de segurança a cada requisição. Teste em `tests/APICondominio.Tests/InjecaoFalhas/` com a base bloqueada por outra conexão, afirmando o tempo de resposta, a ausência de efeito e a recuperação depois do desbloqueio per Constitution II, plan: restrições técnicas, contracts/configuracao.md (contradicts)
- [X] T129 CRITICAL: Dar teto à fila e prazo à gravação da auditoria, ambos configuráveis, em `src/APICondominio/Auditoria/EscritorAuditoria.cs`. Hoje todas as respostas esperam o mesmo `SemaphoreSlim` sem limite de espera nem de quantidade, e a gravação com `Flush` até o disco não tem prazo: um disco parado segura todas as requisições, e recusas anônimas, que não passam pelo limite de concorrência, acumulam sem teto. Esgotado o teto ou o prazo, manter o contrato: recusa segue com a mesma resposta e registro no log técnico; aceite responde 500 `AUDITORIA_INDISPONIVEL`. Uma gravação abandonada MUST NOT misturar nem truncar linhas. Atualizar `specs/003-api-condominio/contracts/{configuracao,auditoria-recebimento}.md` e R-09 de `specs/003-api-condominio/research.md`. Teste em `tests/APICondominio.Tests/InjecaoFalhas/` com a gravação travada per Constitution II, Constitution VI, FR-032 (partial)
- [X] T130 CRITICAL: Abrir span, com `instancia`, `resultado` e `status_detalhado`, nas chamadas a `InputFolder:Path` feitas fora do recebimento: consulta e sonda de escrita em `src/APICondominio/Saude/VerificadorDestino.cs` (um por verificação executada, e não por requisição que a compartilha) e conferência ou criação da pasta em `src/APICondominio/InicializacaoAplicacao.cs` (span raiz). Timeout e falha MUST terminar como `transitoria` ou `definitiva`. Teste em `tests/APICondominio.Tests/Integration/TelemetriaRecebimentoTests.cs` com sucesso, falha e destino parado per Constitution IV (missing)
- [X] T131 CRITICAL: Em `src/APICondominio/Identidade/GeradorBaseRecuperacao.cs`, usar `Armazenamento:SqliteBusyTimeoutMs` no lugar dos 5000 ms fixos no código e classificar a falha no span `identidade.gerar_recuperacao` com a regra de `SeedUsuarioInicial.Classificar` (hoje toda exceção vira `transitoria`, inclusive falta de permissão). Testes em `tests/APICondominio.Tests/Integration/RecuperacaoTests.cs` per Constitution II, plan: restrições técnicas (partial)

**Notas de implementação da Phase 15** (registradas durante `/speckit-implement`, 2026-12-19):

- **Testes primeiro**: os 15 casos de comportamento falharam antes da correção pelo motivo esperado (partida sem fim, login em 30,3 s, envio sem resposta em 60 s com a auditoria travada, spans ausentes, `transitoria` no lugar de `definitiva`). Os pontos de falha `MigracaoBase` e `GravacaoAuditoria` e as chaves novas entraram antes, só para os testes compilarem.
- **T127**: nova chave `Armazenamento:TimeoutMigracaoSegundos` (60, faixa 1–600) e trava por arquivo em `TravaMigracao` (research R-03). O prazo cobre também o usuário inicial e o comando de recuperação. Conferido também com a aplicação compilada, com a trava órfã em base completa e em base sem migrações: pronta em 3 a 4 s.
- **T128**: a primeira correção (só o tempo de comando) ainda esperava 3 vezes o valor configurado: 15 s para 5000 ms. O `PRAGMA journal_mode` de cada conexão esperava a base e tinha o erro engolido, e cada espera do `busy_timeout` dura cerca de 1,5 vez o pedido no Windows. Por isso o modo de journal passou para depois das migrações, e o `busy_timeout` virou um décimo do valor. Medido depois na aplicação compilada: 500 ms → 1,4 s; 2000 ms → 2,5 s; 5000 ms → 6,2 s. O teste com 3000 ms reprova uma segunda espera.
- **T128, página de erro**: com a sessão aberta e a base bloqueada, o usuário recebia um 500 vazio, porque `/Erro` repetia a autenticação que tinha falhado. `AutenticacaoNaPaginaErro` trata essa falha como usuário anônimo, só durante o tratamento de um erro.
- **T129**: novas chaves `Armazenamento:TimeoutAuditoriaSegundos` (5, faixa 1–60) e `Armazenamento:FilaMaximaAuditoria` (1024, faixa 1–10000). `AuditoriaIndisponivelException` é uma `IOException`, então os chamadores não mudaram.
- **T130**: spans `partida.preparar_destino`, `destino.consultar` e `destino.sondar_escrita`. Pasta ausente é `definitiva` na partida (configuração a corrigir) e `transitoria` na saúde (o compartilhamento pode voltar).
- **T131**: o comando lê as mesmas fontes de configuração da aplicação e recusa valores fora da faixa antes de criar o arquivo. O span ganhou `status_detalhado`.
- **Não verificado**: disco ou compartilhamento realmente parado e o comportamento no IIS; os testes simulam a parada por pontos de falha. Fica para a homologação.

## Phase 16: Convergence

- [X] T132 CRITICAL: Declarar o prazo de desligamento da APICondominio, vindo da configuração e validado na partida, em `src/APICondominio/Aplicacao.cs`, `src/APICondominio/Configuracao/{Opcoes,Validadores}.cs`, `src/APICondominio/appsettings.json` e `src/APICondominio/web.config`. Hoje valem dois padrões implícitos: 30 s do host e 10 s do `shutdownTimeLimit` do módulo do IIS. Na sondagem com IIS Express in-process, um envio que ainda precisava de 15 s quando a parada começou foi cortado sem resposta; com `shutdownTimeLimit="60"`, terminou com 201. O prazo do IIS MUST ser maior que o da aplicação, e o da aplicação MUST cobrir ao menos `Recebimento:TimeoutRecepcaoSegundos` mais uma tentativa de gravação e a auditoria; o que passar dele continua abandonado sem arquivo parcial e com a linha `FALHA` em melhor esforço. Documentar a chave e a relação com o `web.config` e com o limite do pool em `specs/003-api-condominio/contracts/configuracao.md` e `docs/apicondominio/instalacao.md`. Testes em `tests/APICondominio.Tests/`: parada com um envio em andamento que conclui dentro do prazo, envio que passa do prazo, e coerência entre o `web.config` publicado e o padrão da aplicação per Constitution: Restrições Técnicas (Shutdown gracioso, Configuração), plan: restrições técnicas (partial)
- [X] T133 CRITICAL: Aplicar `Saude:TimeoutSegundos` às consultas a `Armazenamento:DiretorioDados` em `GET /saude` e `/saude/detalhe`: `VerificadorSaude.AuditoriaDisponivel` em `src/APICondominio/Saude/EndpointSaude.cs` e o `File.Exists` de `src/APICondominio/Identidade/VerificacaoBaseUsuarios.cs`. Hoje rodam na própria requisição, sem prazo: na sondagem, com o volume de dados parado, 40 consultas anônimas levaram até 21,1 s com 5 s configurados e prenderam threads. Requisições simultâneas MUST compartilhar a verificação em andamento, como em `src/APICondominio/Saude/VerificadorDestino.cs`; esgotado o prazo, 503 `indisponivel` sem detalhes. Atualizar `specs/003-api-condominio/contracts/{api-arquivos,configuracao}.md`. Teste em `tests/APICondominio.Tests/InjecaoFalhas/` com a consulta travada e várias requisições simultâneas per Constitution II, Constitution VI (partial)
- [X] T134 CRITICAL: Dar prazo efetivo e teto de espera aos acessos à base de usuários quando o volume está parado, em `src/APICondominio/Identidade/` (login, conferência do carimbo de segurança a cada requisição, troca de senha e a consulta de `/saude/detalhe`). O tempo de comando da T128 só limita uma base bloqueada; a abertura do arquivo é síncrona e não observa prazo nem cancelamento. Na sondagem, 10 logins simultâneos responderam 500 depois de 21,2 s com `Armazenamento:SqliteBusyTimeoutMs` de 5000. O prazo MUST vir da configuração, o número de acessos presos MUST ter teto (o `POST /Login` é anônimo), a resposta MUST ser a página `/Erro` com a correlação, e um acesso abandonado nunca pode deixar a senha trocada pela metade nem reutilizar o contexto em outra requisição. Teste em `tests/APICondominio.Tests/InjecaoFalhas/BaseBloqueadaTests.cs` com a abertura travada, com e sem sessão per Constitution II, Constitution VI, FR-018 (partial)
- [X] T135 CRITICAL: Incluir no prazo `Armazenamento:TimeoutMigracaoSegundos` todo acesso a `--saida` em `src/APICondominio/Identidade/GeradorBaseRecuperacao.cs`: o `File.Exists` inicial, o `Directory.CreateDirectory` e a remoção do arquivo depois de uma falha. A pasta restrita pode ser um compartilhamento de rede: na sondagem, com prazo de 2 s e o compartilhamento parado, o comando só terminou depois de 22,0 s. Esgotado o prazo, código de saída 1, mensagem que cita a chave e span `identidade.gerar_recuperacao` como `transitoria`; um arquivo já existente continua nunca alterado nem apagado. Teste em `tests/APICondominio.Tests/Integration/RecuperacaoTests.cs` per Constitution II, FR-019 (partial)

**Notas de implementação da Phase 16** (registradas durante `/speckit-implement`, 2026-12-19):

- **Testes primeiro**: 16 dos 21 casos falharam antes da correção, pelo motivo esperado (prazo fixo de 30 s no host, `web.config` sem o atributo, chaves sem validação, saúde, login e comando presos até o ponto de falha soltar). Os outros 5 descrevem o que já valia e precisava continuar valendo. Os pontos de falha `ConsultaDados`, `AberturaBase` e `SaidaRecuperacao` e as chaves novas entraram antes, só para os testes compilarem.
- **T132**: nova chave `Desligamento:TimeoutSegundos` (60, faixa 1–590, mínimo de 55 com os padrões) e `shutdownTimeLimit="75"` no `web.config`. O máximo da chave vem do esquema do módulo do IIS, que aceita até 600 s. O host lê o prazo antes da validação da partida; por isso ele é lido direto da configuração, e o valor inválido é recusado logo depois. Os testes de envio lento que aumentam `Recebimento:TimeoutRecepcaoSegundos` passaram a aumentar também a chave nova.
- **T133**: `VerificacaoCompartilhada` saiu de `VerificadorDestino` para arquivo próprio e atende também o novo `VerificadorDados`. As verificações correm juntas, senão dois volumes parados somariam os prazos. Spans `dados.consultar_auditoria` e `dados.consultar_base`.
- **T134**: `AcessoBase` (prazo, vagas e fila; novas chaves `Armazenamento:MaxAcessosBase`, 16, e `Armazenamento:FilaMaximaBase`, 256) e `RepositorioUsuarios`, por onde passam as operações do Identity usadas pela interface. Uma operação nova do Identity precisa ser acrescentada nele. Span `identidade.acessar_base`. Limite conhecido: se o prazo se esgotar durante o próprio `UPDATE` da troca de senha, o usuário vê `/Erro` e a troca pode ter sido gravada, sempre inteira.
- **T135**: todo o acesso a `--saida` é um só trabalho com prazo, e só ele apaga o arquivo que criou. A configuração passou a ser validada antes de qualquer acesso ao arquivo.
- **Conferido com a aplicação publicada no IIS Express in-process**, repetindo as sondagens do sétimo converge: parada com 15 s de envio pela frente → 201 (antes, cortado sem resposta; com `shutdownTimeLimit="10"` o corte volta); 40 consultas a `/saude` com o volume de dados parado → 503 em 5,0 s e 4 threads a mais (antes, até 21,1 s e 17 threads); 10 logins simultâneos → 500 em 5,1 a 5,8 s (antes, 21,2 s); comando de recuperação com prazo de 2 s → 2,8 s, código 1 (antes, 22,0 s).
- **Não verificado**: o IIS do servidor, inclusive o limite de desligamento do pool e a reciclagem. Fica para a homologação.

## Phase 17: Convergence

- [ ] T136 CRITICAL: Dar teto configurável aos acessos a `InputFolder:Path` que ficam presos na gravação e fazer o circuito `destino` abrir também com envios em série, em `src/APICondominio/Recebimento/GravadorDestino.cs`, `src/APICondominio/Resiliencia/PipelineDestino.cs`, `src/APICondominio/Configuracao/{Opcoes,Validadores}.cs` e `src/APICondominio/appsettings.json`. Hoje cada tentativa com o destino parado abandona uma thread, e a requisição devolve a vaga de `Recebimento:MaxConcorrencia` sem que a thread termine. Na sondagem com os valores publicados, 4 envios em série prenderam 16 threads em 8 min e o circuito nunca abriu, porque `TimeoutOperacaoSegundos` (30) é igual a `Circuito:JanelaSegundos` (30) e a janela não chega a juntar `MinimoChamadas` (3). Com um cliente que desiste em 30 s, como o Inter, o circuito abriu aos 120 s, mas as threads presas continuaram crescendo, uma por minuto, a cada meia-abertura. Um acesso abandonado MUST conservar a sua vaga até terminar, como em `src/APICondominio/Identidade/AcessoBase.cs`; sem vaga, responder 503 `DESTINO_INDISPONIVEL` de imediato, com auditoria e span `transitoria`, sem tocar no destino; quando o destino voltar, as vagas são devolvidas sem reiniciar. Recusar na partida uma janela do circuito incapaz de juntar o mínimo de chamadas com o timeout configurado. Corrigir a nota da T110, que conta só com o circuito como limite, por meio de R-06 em `specs/003-api-condominio/research.md`, e documentar as chaves em `specs/003-api-condominio/contracts/configuracao.md` e `docs/apicondominio/instalacao.md`. Testes em `tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs` com o destino travado e envios em série e simultâneos, com e sem desistência do cliente, afirmando o número máximo de acessos presos, o circuito aberto, a auditoria, a telemetria e a recuperação per Constitution II, Constitution VI (partial)
- [ ] T137 Tirar o caminho físico do servidor dos logs técnicos da APICondominio (console, log de eventos do Windows e OTLP), em `src/APICondominio/Aplicacao.cs` e onde mais for preciso. Hoje ele aparece em toda partida (`Microsoft.Hosting.Lifetime`: `Content root path`), com a base de usuários inacessível (`Microsoft.EntityFrameworkCore.Database.Connection`: `on server '<caminho>\database.db'`), com a pasta de chaves ilegível (`Microsoft.AspNetCore.DataProtection`) e em qualquer exceção não tratada cuja mensagem traga um caminho (`ExceptionHandlerMiddleware`, por exemplo no upload sem pasta temporária). O diagnóstico MUST continuar possível: tipo da exceção, código do erro, chave de configuração envolvida e correlação. Testes em `tests/APICondominio.Tests/Integration/ExposicaoDadosTests.cs`, com os níveis de log publicados, procurando as pastas da instância (site, dados, destino e temporária) nos logs, spans e respostas do roteiro completo e de cada uma dessas falhas per SC-007 (contradicts)
- [ ] T138 Limitar o tempo total da gravação (todas as tentativas e esperas do pipeline `destino`) por um prazo configurável menor que o timeout de envio do Inter (`Resiliencia:Replicacao:TimeoutOperacaoSegundos`, 30 s), em `src/APICondominio/Resiliencia/PipelineDestino.cs` e `src/APICondominio/Configuracao/{Opcoes,Validadores}.cs`, levando em conta também `Recebimento:TimeoutRecepcaoSegundos` e o mínimo de `Desligamento:TimeoutSegundos`. Hoje, com o destino parado, o 503 `DESTINO_INDISPONIVEL` só sai depois de 120,8 s (4 tentativas de 30 s): o Inter desiste antes e registra `Timeout`, e no upload o usuário espera 2 min. Erros rápidos (arquivo bloqueado) continuam com as retentativas atuais. Atualizar R-06 em `specs/003-api-condominio/research.md` e `specs/003-api-condominio/contracts/{configuracao,api-arquivos}.md`. Testes em `tests/APICondominio.Tests/InjecaoFalhas/DestinoFalhasTests.cs` (503 dentro do prazo total com as tentativas padrão) e de coerência entre o prazo padrão e o timeout de envio do exemplo de configuração do Inter per FR-010 (partial)
