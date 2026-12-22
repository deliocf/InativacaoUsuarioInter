# Relatório final — Feature 003: APICondominio

**Data**: 2026-12-18
**Base**: `Requisitos/APICondominio_Especificacao_SDD.md` (Definição de Pronto, seção 10), [spec.md](./spec.md), [plan.md](./plan.md), [tasks.md](./tasks.md).
**Decisão de arquitetura**: [ADR 0002](../../docs/adr/0002-apicondominio-processo-separado.md), aceito em 2026-12-18 por deliocf.

## 1. Resumo

- **Nova aplicação `src/APICondominio`** (ASP.NET Core, `net10.0`, hospedada no IIS).
  - Recebe arquivos por integração em `POST /api/arquivos` (multipart: `NomeArquivo`, `Dados`, `TokenAcesso`) e grava em `InputFolder:Path`, a pasta `Input` do Condomínio.
  - Gravação atômica (temporário + renomeação). A decisão entre 201, 200 e 409 vem do SHA-256 do conteúdo.
  - Auditoria local `log_recebimento.log`.
  - Proteção contra força bruta de token (5 falhas em 15 min → 429 por origem) e limite de concorrência.
  - `GET /saude` anônimo, sem detalhes.
- **Interface web (Razor Pages, português)**:
  - login com `Admin` e troca obrigatória da senha inicial;
  - bloqueio após 5 falhas, sessão por cookie seguro, invalidação imediata de sessões pelo carimbo de segurança;
  - upload manual de `.txt`/`.json` e página de estado (`/saude/detalhe`).
- **Base de usuários**: ASP.NET Core Identity sobre SQLite (`database.db`, migração `Inicial`). Seed idempotente.
- **Recuperação**: comando `APICondominio.exe gerar-base-recuperacao --saida <arquivo>` mais o procedimento documentado.
- **Serviço `InativacaoUsuarioInter.Service`**: no modo Inter, entrega cada arquivo da fila `Output` à APICondominio (`ClienteApiCondominio`) e não grava mais em `{FolderPathCondominio}/Input`.
  - Respostas tratadas pelo contrato: 201/200 entregue, 409 espera, 429 respeita `Retry-After`, 400/413/conteúdo inválido reagendam em 60 min, 401 suspende a fila com uma sonda por hora, 5xx/timeout/conexão são transitórias com retentativa e circuito.
  - A agenda de reenvio fica só em memória (`AgendaReenvio`).
  - O modo Condomínio não mudou.

## 2. Arquivos criados e modificados

### Criados

| Área | Arquivos |
| --- | --- |
| APICondominio, composição e configuração | `src/APICondominio/{Program.cs, Aplicacao.cs, InicializacaoAplicacao.cs, APICondominio.csproj, appsettings.json, appsettings.Development.json, web.config, Properties/launchSettings.json}`, `Configuracao/{FontesConfiguracao, Opcoes, Validadores}.cs` |
| Recebimento | `Recebimento/{EndpointArquivos, GravadorDestino, ValidadorNomeArquivo, VerificadorToken, LimitadorTentativasToken, LimitadorConcorrencia, LimpezaTemporarios, PontoFalhaApi, ResultadoRecebimento}.cs`, `Resiliencia/PipelineDestino.cs`, `Auditoria/EscritorAuditoria.cs`, `Saude/{EndpointSaude, VerificadorDestino, VerificadorDados, VerificacaoCompartilhada}.cs`, `Telemetria/Instrumentacao.cs`, `Testes/InjetorRespostasTeste.cs` (só no ambiente `Testing`) |
| Identidade | `Identidade/{Usuario, ContextoIdentidade, ComposicaoIdentidade, SeedUsuarioInicial, ValidadorSenhaInicial, FabricaClaims, FiltroTrocaSenhaObrigatoria, DescritorErrosPortugues, VerificacaoBaseUsuarios, AcessoBase, RepositorioUsuarios, TravaMigracao, AutenticacaoNaPaginaErro, GeradorBaseRecuperacao}.cs`, `Identidade/Migrations/*` |
| Interface web | `Pages/{Login, TrocarSenha, Sair, Erro, Index}.cshtml(.cs)`, `Pages/Saude/Detalhe.cshtml(.cs)`, `Pages/Shared/_Layout.cshtml`, `Pages/_ViewImports.cshtml`, `Pages/_ViewStart.cshtml`, `wwwroot/css/site.css` |
| Serviço Inter | `src/InativacaoUsuarioInter.Service/Replicacao/{ClienteApiCondominio, EnderecoApiCondominio, AgendaReenvio}.cs` |
| Testes da API | `tests/APICondominio.Tests/**` (Unit, Contract, Integration, InjecaoFalhas; fixture `FabricaApi` com Kestrel real e `NavegadorTeste`) |
| Testes do serviço | `Tests.Comum/{ApiCondominioFixture, DestinoRecusado}.cs`; `Tests.Unit/Replicacao/{AgendaReenvio, ClienteApiCondominio, EnderecoApiCondominio}Tests.cs`; `Tests.Contract/Replicacao/EnvioApiContratoTests.cs`; `Tests.Contract/Configuracao/AppSettingsInalteradoTests.cs`; `Tests.Integration/InjecaoFalhas/FalhasApiCondominioTests.cs` |
| Documentação | `docs/adr/0002-apicondominio-processo-separado.md`, `docs/apicondominio/{instalacao, recuperacao}.md`, `specs/003-api-condominio/**` |

### Modificados

- **Serviço**:
  - `Configuracao/{Opcoes, ValidadoresConfiguracao, ValidacaoPartida, ConfiguracaoServico}.cs`, `ComposicaoServico.cs`;
  - `Replicacao/ServicoReplicacao.cs` (reescrito para a API);
  - `Resiliencia/{ClassificadorErros, RegistroPipelines}.cs`, `Saude/SondaDependencias.cs`, `Telemetria/Instrumentacao.cs`;
  - `Ciclo/{IPontoFalha, PoliticasFluxo}.cs`, `Arquivos/GerenciadorArquivos.cs` (comentário);
  - `InativacaoUsuarioInter.Service.csproj` (Hosting 11.0.1, Extensions.Http), `appsettings.example.json` (seção `APICondominio`).
- **Solução e repositório**: `src/InativacaoUsuarioInter.Service.slnx`, `.gitignore`.
- **Testes existentes adaptados à entrega pela API**: `Tests.Comum/{AmbienteTeste, Cenario, ProxyTcpFalhas}.cs` e testes de Contract e Integration de replicação, fluxo Inter, idempotência, queda e retomada, saúde, telemetria e ponta a ponta. `CopiaParcialTests.cs` foi **removido**: cobria a cópia temporária na pasta do Condomínio, que deixou de existir no modo Inter.
- **Documentação**: `docs/operacao.md`, `README.md`, notas de substituição em `specs/002-ajustes-pastas-fluxo/contracts/replicacao.md` e `specs/001-inativacao-usuarios-waccess/contracts/saude.md`.
- **Não modificados (restrições)**: `src/InativacaoUsuarioInter.Service/appsettings.json` (SHA-256 conferido) e `src/InativacaoUsuarioInter.Setup/` (sem diferenças).

## 3. Decisões técnicas

| Decisão | Referência |
| --- | --- |
| Aplicação web separada no IIS, e não dentro do Worker Service | ADR 0002, research R-01 |
| Configuração em camadas com segredo fora do versionamento (`appsettings.Local.json` em `%ProgramData%` ou `APICONDOMINIO_CONFIG`, variáveis `APICONDOMINIO_*`) | R-02 |
| Identity + EF Core SQLite com migrações, `journal_mode=DELETE`, carimbo de segurança validado a cada requisição, Data Protection com DPAPI | R-03 |
| Gravação atômica com SHA-256 decidindo 201/200/409; temporários `*.apicondominio.tmp` limpos por idade | R-04, R-06 |
| Limites de corpo na aplicação (413 antes do IIS) | R-05 |
| Validação de nome de arquivo (travessia, reservados, extensões) | R-07 |
| Bloqueio por origem com `X-Forwarded-For` só de proxies confiáveis; sem a lista, cabeçalho desligado | R-08 |
| Agenda de reenvio do Inter em memória; 401 suspende a fila com sonda | R-10 |
| `GET /saude` anônimo sem detalhes; spans raiz sem `traceparent` vindo do Inter | R-12 |
| Cópia de recuperação gerada pela versão instalada | R-13 |
| Testes com Kestrel real, SQLite real e falhas injetadas (sem `WebApplicationFactory`) | R-14 e notas de implementação em tasks.md |
| Concorrência limitada dentro do handler, preservando a ordem do contrato | R-15 |
| Implantação: API antes do Inter | R-17 |

Os desvios em relação às tarefas estão registrados em [tasks.md, "Notas de implementação"](./tasks.md#notas-de-implementação-registradas-durante-speckit-implement).

## 4. Resultados dos testes

Execução final em 2026-12-19, depois da Phase 16 (Convergence, T132–T135): `dotnet build src/InativacaoUsuarioInter.Service.slnx -warnaserror` → 0 avisos, 0 erros; `dotnet test` em cada projeto de teste com Docker Desktop ativo (SQL Server em Testcontainers).

| Suíte | Total | Aprovados | Ignorados | Falhas |
| --- | --- | --- | --- | --- |
| `InativacaoUsuarioInter.Tests.Unit` | 217 | 217 | 0 | 0 |
| `InativacaoUsuarioInter.Tests.Contract` | 83 | 83 | 0 | 0 |
| `InativacaoUsuarioInter.Tests.Integration` (inclui injeção de falhas e `Performance/CargaTests`) | 116 | 115 | 1 | 0 |
| `APICondominio.Tests` (Unit, Contract, Integration, InjecaoFalhas) | 367 | 367 | 0 | 0 |
| **Total** | **783** | **782** | **1** | **0** |

O teste ignorado é o cenário opcional com LocalDb (habilitado só por variável de ambiente), o mesmo das features 001/002.

Verificações adicionais:

- CA-22: SHA-256 de `src/InativacaoUsuarioInter.Service/appsettings.json` = `674a6bd2…b60bc5`, igual ao valor registrado antes da feature.
- FR-030: `git diff --exit-code -- src/InativacaoUsuarioInter.Setup` sem diferenças.
- Quickstart manual (seções 3–5, executável compilado, HTTPS local com certificado de desenvolvimento): `/saude` 200; `/Login` 200; `/` sem sessão → 302 para `/Login`; POST válido 201 `CRIADO` com o arquivo idêntico em `Input`; repetição 200 `IDENTICO`; conteúdo divergente 409 `CONFLITO`; token errado 401 `TOKEN_INVALIDO`; quatro linhas de auditoria em `Logs/log_recebimento.log`; nenhuma ocorrência do token ou da senha inicial no log do processo. `gerar-base-recuperacao --saida` gerou a base com `Admin` (troca obrigatória e bloqueio ativos), recusou sobrescrever (código 1) e exigiu `--saida` (código 1), sem imprimir a senha.
- IIS Express in-process, com a aplicação publicada e HTTPS: respostas do contrato (201, 200, 413 pequeno e de 5 MB, 503 no envio lento), envio abortado auditado como `FALHA` e parada com um envio em andamento concluído com 201 (T132).
- O roteiro no IIS do servidor (seção 6 do quickstart) não foi executado: a estação de desenvolvimento só tem o IIS Express. Ele fica para a homologação, seguindo `docs/apicondominio/instalacao.md`.

### Convergência (`/speckit-converge`)

Uma auditoria somente leitura de código e docs contra spec, plan, research e contratos encontrou 15 lacunas (nenhuma CRITICAL/HIGH; 5 MEDIUM, 10 LOW), registradas como T080–T094 em [tasks.md](./tasks.md) e implementadas com testes: sonda do 401 que podia travar a fila do Inter (T080), pastas dentro da área publicada (T081), upload muito acima do limite sem mensagem nem auditoria (T082), faixa de tamanho acima do limite do IIS (T083), `/saude` anônimo que gravava e consultava a base (T084), campos repetidos (T085), link simbólico com 409 em vez de 400 (T086), limites do formulário que não são de tamanho (T087), auditoria de tentativa interrompida e de início de bloqueio (T088, T089), arquivo `-journal` na recuperação (T090), classificação de 408 e de códigos não listados (T091), alinhamentos de contrato e documentação (T092, T093) e log por requisição HTTP (T094).

Uma segunda convergência encontrou 11 lacunas, registradas como T095–T105 e implementadas com testes:
- duas violações da constituição (CRITICAL): o span `destino.gravar` sem `resultado`/`tentativa` (T095, Princípio IV) e a falta de injeção de latência acima do timeout e de bloqueio intermitente no destino da API (T096, Princípio V);
- a sonda do 401 que, ao receber 429 ou outra resposta anterior à checagem do token, promovia outra entrega ou liberava a fila (T097, T103);
- o `maxAllowedContentLength` de 4 MiB que fazia o IIS responder 404.13 sem auditoria (T098);
- no upload, POST sem formulário com 500 (T099), exceção inesperada sem auditoria (T100) e recusa por antiforgery sem auditoria (T101), além do motivo "formulário inválido" no contrato da interface (T102);
- os nomes reservados `COM¹–³`, `LPT¹–³`, `CONIN$` e `CONOUT$` (T104);
- `TimeoutConexaoSegundos` no `appsettings.example.json` (T105).

Uma terceira convergência, feita por três revisores independentes e somente leitura (API, interface web e Inter), encontrou 11 lacunas. Elas foram registradas como T106–T116 e implementadas com testes:
- quatro violações da constituição (CRITICAL):
  - spans da API sem `resultado` e sem métricas no caminho de exceção, e sem o atributo `instancia` (T106);
  - recusas e falhas do upload fora do span raiz (T107);
  - cenários de falha do destino sem asserção de auditoria, classificação e telemetria, e sem o teste de queda seguida de reenvio (T108);
  - cenários de falha da APICondominio no Inter sem asserção de telemetria (T109). Ao escrever esses testes apareceu um defeito: o 429 era classificado como `definitiva`.
- E/S síncrona do destino que ignorava o timeout (T110);
- cliente que desiste no meio do corpo auditado como `INVALIDO` em vez de `FALHA` (T111);
- sonda com erro transitório repetida a cada ciclo durante a suspensão do 401 (T112);
- exceção à regra do antiforgery para formulário ilegível, documentada (T113);
- alinhamentos de documentação (T114–T116).

Uma quarta convergência, em 2026-12-19, encontrou 6 lacunas, registradas como T117–T122 e implementadas com testes:
- duas violações da constituição (CRITICAL), ambas com o destino parado (compartilhamento de rede que não responde):
  - a limpeza depois de uma falha segurava a resposta além do timeout (T117);
  - `/saude`, `/saude/detalhe` e a limpeza de temporários não tinham prazo, e cada requisição anônima prendia uma thread (T118, nova chave `Saude:TimeoutSegundos`);
- requisições já abertas quando o bloqueio da origem começava ainda tinham o token conferido e podiam receber 201 (T119);
- a `correlacao` do 500 e da página `/Erro` não localizava o trace do recebimento (T120);
- conexão derrubada e erro de disco do servidor podiam ser auditados como formulário inválido (T121);
- a troca de senha era gravada em duas atualizações, e a falha da segunda era ignorada (T122).

Uma quinta convergência, em 2026-12-19, encontrou 4 lacunas, registradas como T123–T126 e implementadas com testes:
- três violações da constituição (CRITICAL):
  - a leitura do formulário e a espera por uma vaga não tinham prazo: 16 conexões lentas e sem token paravam o recebimento (T123, nova chave `Recebimento:TimeoutRecepcaoSegundos`);
  - a consulta a `InputFolder:Path` na partida não tinha prazo (T124);
  - o span `identidade.seed` usava valores de `resultado` fora dos previstos e terminava sem classificação na falha (T125);
- os redirecionamentos para a página inicial saíam da aplicação quando ela está num diretório virtual (T126).

Uma sexta convergência, em 2026-12-19, encontrou 5 lacunas, registradas como T127–T131 e implementadas com testes. Todas violavam a constituição (CRITICAL):
- uma queda no meio da partida deixava uma trava de migração que impedia a aplicação de subir de novo (T127, nova chave `Armazenamento:TimeoutMigracaoSegundos`);
- `Armazenamento:SqliteBusyTimeoutMs` não limitava a espera por uma base bloqueada: o login levava 30 s (T128). Na correção apareceu outro defeito, também resolvido: com a sessão aberta, a página de erro saía vazia;
- a auditoria não tinha teto de fila nem prazo, e um disco parado segurava todas as respostas (T129, novas chaves `Armazenamento:TimeoutAuditoriaSegundos` e `Armazenamento:FilaMaximaAuditoria`);
- as consultas ao destino na partida e na saúde não tinham span (T130);
- o comando de recuperação usava um prazo fixo e classificava toda falha como transitória (T131).

Uma sétima convergência, em 2026-12-19, sondou a aplicação no IIS Express e encontrou 4 lacunas, registradas como T132–T135 e implementadas com testes. Todas violavam a constituição (CRITICAL):
- o prazo de desligamento era implícito, e o IIS cortava em 10 s um envio em andamento (T132, nova chave `Desligamento:TimeoutSegundos` e `shutdownTimeLimit` no `web.config`);
- a saúde consultava o diretório de dados sem prazo: com o volume parado, 5 s configurados viravam 21 s (T133);
- o prazo da base de usuários não valia para a abertura do arquivo, nem havia teto de acessos presos: logins anônimos levavam 21 s (T134, novas chaves `Armazenamento:MaxAcessosBase` e `Armazenamento:FilaMaximaBase`);
- o comando de recuperação acessava `--saida` fora do prazo (T135).

Riscos conhecidos, fora da spec atual: não há limite de conexões por origem, então uma origem insistente pode voltar a ocupar as vagas; e o Inter considera entregue qualquer HTTP 200, sem conferir o corpo da resposta (FR-021).

### Critérios de aceitação

| CA | Critério | Evidência (testes) | Resultado |
| --- | --- | --- | --- |
| CA-01 | Envio válido → 201 e arquivo com o conteúdo enviado | `ApiArquivosContratoTests`, `RecebimentoIntegracaoTests` | ✅ |
| CA-02 | Nome sem extensão recebe `.txt`, sem duplicar extensão | `ValidadorNomeArquivoTests`, `RecebimentoIntegracaoTests` | ✅ |
| CA-03 | Sem token ou token incorreto → 401, nada gravado | `ApiArquivosContratoTests`, `ProtecaoTokenTests`, `VerificadorTokenTests` | ✅ |
| CA-04 | Nome perigoso ou extensão não aceita → 400, nada gravado | `ValidadorNomeArquivoTests`, `RecebimentoIntegracaoTests` | ✅ |
| CA-05 | Campo ausente → 400; acima do limite → 413 | `ApiArquivosContratoTests`, `RecebimentoIntegracaoTests` | ✅ |
| CA-06 | Acentos e várias linhas preservados em UTF-8 | `RecebimentoIntegracaoTests`, `GravadorDestinoTests` | ✅ |
| CA-07 | Mesmo nome e conteúdo → 200, sem arquivo adicional | `RecebimentoIntegracaoTests`, `ReplicacaoTests` (Inter) | ✅ |
| CA-08 | Mesmo nome e conteúdo diferente → 409, original intacto | `RecebimentoIntegracaoTests`, `FalhasApiCondominioTests` (Inter) | ✅ |
| CA-09 | Sem sessão → login, sem gravação | `IdentidadeTests`, `UploadTests` | ✅ |
| CA-10 | Base nova → `Admin` com hash e troca obrigatória | `IdentidadeTests`, `TelemetriaRecebimentoTests` (span do seed) | ✅ |
| CA-11 | Troca pendente bloqueia o upload | `IdentidadeTests`, `UploadTests` | ✅ |
| CA-12 | Reinício não duplica nem redefine | `IdentidadeTests` | ✅ |
| CA-13 | Upload grava o mesmo nome e os mesmos bytes | `UploadTests` | ✅ |
| CA-14 | Extensão não aceita recusada no servidor | `UploadTests` | ✅ |
| CA-15 | Recuperação: backup, troca, sessão antiga derrubada, troca obrigatória | `RecuperacaoTests` | ✅ |
| CA-16 | Inter entrega à API o arquivo de sucesso no mesmo ciclo | `ReplicacaoTests`, `FluxoInterTests`, `InterCondominioTests`, `EnvioApiContratoTests` | ✅ |
| CA-17 | Inter nunca grava em `{FolderPathCondominio}/Input` | `ReplicacaoTests`, `ReplicacaoContratoTests` | ✅ |
| CA-18 | API indisponível: tentativas limitadas, arquivo em `Output`, entrega em até 2 ciclos | `FalhasApiCondominioTests`, `ReplicacaoTests`, `AlertaPendenciaTests` | ✅ |
| CA-19 | 400/401/413: erro registrado sem segredo, reenvio só depois do intervalo | `FalhasApiCondominioTests`, `AgendaReenvioTests`, `ClienteApiCondominioTests`, `AlertaPendenciaTests` | ✅ |
| CA-20 | Requisições simultâneas com o mesmo nome: uma cria, a outra 200/409, nada parcial | `GravadorDestinoTests`, `DestinoFalhasTests` | ✅ |
| CA-21 | Modo Condomínio idêntico ao anterior | `FluxoCondominioTests` e regressão das specs 001/002 | ✅ |
| CA-22 | `appsettings.json` inalterado (SHA-256) | `AppSettingsInalteradoTests` + conferência manual (T078) | ✅ |
| CA-23 | Nenhum token, senha, conteúdo ou caminho exposto | `ExposicaoDadosTests`, `TelemetriaRecebimentoTests`, `UploadTests` (FR-015) | ✅ |
| CA-24 | Destino indisponível → 503/500, nada parcial, resposta sem detalhe | `DestinoFalhasTests`, `ReplicacaoTests` (CA10, via Inter) | ✅ |

### Critérios de sucesso medidos

- **SC-004**: 100 envios de 1 MiB, 10 simultâneos, sem erro, p95 ≤ 2 s e memória ≤ 512 MB (`CargaRecebimentoTests`).
- **Princípio VI**: os testes de desempenho do serviço (`Performance/CargaTests`, linha de base `linha-base.json`) continuam dentro da tolerância de 20%.
- **SC-006a**: a 6ª tentativa com token inválido da mesma origem recebe 429, e outra origem segue com 201 (`ProtecaoTokenTests`).
- **SC-010**: a regressão das specs 001 e 002 passa integralmente (seção 4).

## 5. Pendências operacionais

1. **Certificado HTTPS** válido para o endereço público da APICondominio no IIS (o vínculo deve ser só HTTPS).
2. **Token de produção**: gerar um valor aleatório de 32+ caracteres (comando em `docs/apicondominio/instalacao.md`) e configurá-lo nos dois lados: `Autenticacao:TokenAcesso` na API e `APICondominio:Token` no Inter, sempre fora do versionamento.
3. **Instalação no IIS** seguindo `docs/apicondominio/instalacao.md`, com a **API antes do Inter** (R-17). Depois:
   - atualizar a configuração do Inter (`APICondominio:BaseUrl` e `Token`);
   - retirar do Inter o acesso à pasta do Condomínio.
4. **Cópia de recuperação**: gerar logo após a instalação, e de novo a cada atualização, e guardá-la em local restrito (`docs/apicondominio/recuperacao.md`).
5. **Primeiro acesso**: trocar a senha inicial do `Admin` imediatamente após a publicação.
6. **ADR 0002**: aprovado em 2026-12-18 (deliocf). Não há pendência de aprovação.
7. **Ambiente de testes**: as suítes de integração do serviço usam Testcontainers (SQL Server) e precisam do Docker em execução.
