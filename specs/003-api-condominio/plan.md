# Implementation Plan: APICondominio — Recebimento de Arquivos e Entrega do Modo Inter via HTTP

**Branch**: `main` (nenhum hook de branch; diretório `specs/003-api-condominio`) | **Date**: 2026-12-18 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `specs/003-api-condominio/spec.md`, baseada em `Requisitos/APICondominio_Especificacao_SDD.md`

## Summary

A feature tem duas partes:

1. **Nova aplicação `APICondominio`**: ASP.NET Core .NET 10, Razor Pages e Minimal API, hospedada no IIS do servidor do Condomínio e publicada na internet por HTTPS.
   - Recebe arquivos por `POST /api/arquivos` (formulário `NomeArquivo`/`Dados`/`TokenAcesso`).
   - Recebe arquivos por upload manual autenticado.
   - Grava tudo de forma atômica e idempotente em `InputFolder:Path`, a pasta que o Condomínio já lê.
   - Usuários ficam no ASP.NET Core Identity com SQLite (`database.db`), com seed do `Admin`, troca obrigatória de senha e cópia de recuperação gerada por comando.
   - Proteções: limite de 5 tokens inválidos por origem em 15 min (429), auditoria permanente em `log_recebimento.log`, limites de corpo e de concorrência.
2. **Serviço de monitoramento, modo Inter**: só o passo "copiar para `{FolderPathCondominio}/Input`" do `ServicoReplicacao` muda e vira um POST à API por `IHttpClientFactory`, dentro do pipeline Polly existente (renomeado `api-condominio`).
   - Fila `Output`, reconciliação, diário (sem mudança de esquema), alerta de pendência e o Condomínio ficam como estão.
   - 409 espera o próximo ciclo; 400/401/413 voltam a ser tentados após 60 min (401 suspende a fila inteira, com uma sonda); 429 respeita `Retry-After`.
   - `FolderPathCondominio` deixa de ser exigida no Inter. O `appsettings.json` de desenvolvimento não é tocado.

Decisões detalhadas em [research.md](./research.md) (R-01 a R-17).

## Technical Context

**Language/Version**: C# / .NET 10 (`global.json` SDK 10.0.404), `Nullable` e `TreatWarningsAsErrors` habilitados nos dois projetos

**Primary Dependencies**:

- **APICondominio (novo)**:
  - `Microsoft.NET.Sdk.Web` (ASP.NET Core, Razor Pages, Minimal API, RateLimiting).
  - `Microsoft.AspNetCore.Identity.EntityFrameworkCore` e `Microsoft.EntityFrameworkCore.Sqlite`, mais `Microsoft.EntityFrameworkCore.Design` só para gerar migrações. Versão compatível com `net10.0`, alinhada aos pacotes 11.0.x que a solução já usa quando suportarem `net10.0`; senão, 10.0.x.
  - `Polly.Core` 8.
  - `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Instrumentation.AspNetCore` e `OpenTelemetry.Exporter.OpenTelemetryProtocol`.
- **Serviço**: acrescenta `Microsoft.Extensions.Http` (IHttpClientFactory). O resto não muda.
- **Testes**: `Microsoft.AspNetCore.Mvc.Testing` (WebApplicationFactory com Kestrel), além de xUnit v3, `Microsoft.Extensions.TimeProvider.Testing` e `OpenTelemetry.Exporter.InMemory`, que já existem.

**Storage**: APICondominio: SQLite `database.db` (Identity, migrações EF, `journal_mode=DELETE`), arquivo de auditoria somente por acréscimo e pasta de destino `InputFolder:Path`. Serviço: diário SQLite existente **sem migração nova**.

**Testing**: xUnit v3 com Microsoft.Testing.Platform. Projeto novo `tests/APICondominio.Tests` (Unit, Contract, Integration, InjecaoFalhas). Os projetos do serviço (Unit, Contract, Integration) ganham testes de envio contra a API real em Kestrel e com `ProxyTcpFalhas` (R-14).

**Target Platform**: APICondominio em Windows Server, IIS in-process (ASP.NET Core Module V2, Hosting Bundle .NET 10). O serviço continua como Windows Service. CI em Windows ou Linux: os testes da API não dependem do IIS.

**Project Type**: o Worker Service existente (monólito modular) mais uma aplicação web nova, separada (exceção do Princípio I, [ADR 0002](../../docs/adr/0002-apicondominio-processo-separado.md))

**Performance Goals**:

- SC-004: p95 ≤ 2 s por recebimento de até 1 MiB, com 10 envios simultâneos.
- SC-001: entrega no mesmo ciclo do Inter (`IntervalSeconds` = 60 s).
- Sem regressão acima de 20% no teste de carga da 001.

**Constraints**:

- Nunca sobrescrever, nunca expor arquivo parcial, nunca perder pendência.
- Token, senha e conteúdo nunca em logs, telemetria ou respostas.
- IP de origem só na auditoria.
- `src/InativacaoUsuarioInter.Service/appsettings.json` intocado (CA-22).
- Instalador `.vdproj` inalterado.

**Scale/Scope**:

- **Volume**: 1 cliente de integração (Inter), 1 usuário web e dezenas de arquivos por dia, cada um com até 1 MiB.
- **APICondominio**: cerca de 25 arquivos de produção (projeto novo) e 1 projeto de testes.
- **Serviço**: cerca de 8 arquivos alterados e 3 novos (`ClienteApiCondominio`, `EnderecoApiCondominio`, `AgendaReenvio`).
- **Documentação**: `docs/apicondominio/{instalacao,recuperacao}.md`, `docs/operacao.md`, `README.md` e `appsettings.example.json`.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Princípio | Avaliação | Status |
| --- | --- | --- |
| I. Monólito modular | **Violação justificada**: a APICondominio é um novo processo com endpoint de rede. Justificada por fronteira de segurança e organizacional e por isolamento de falha. ADR [0002](../../docs/adr/0002-apicondominio-processo-separado.md) **aceito em 2026-12-18 por deliocf** (gate 6). O serviço continua um só processo: a mudança fica no módulo `Replicacao`. Não há biblioteca compartilhada entre os processos. Ver Complexity Tracking. | ✅ justificado (ADR aceito) |
| II. Falhas de rede/E/S | Inter: o POST roda no pipeline `api-condominio` (timeouts de **conexão** — `ConnectTimeout` = `Resiliencia:Replicacao:TimeoutConexaoSegundos`, 15 s — e de **operação** — 30 s por tentativa — declarados e configuráveis, retry exponencial com jitter só para transitórios, circuit breaker, orçamento do ciclo). As respostas são classificadas em transitória, definitiva ou adiamento (R-10), e a pendência nunca é descartada. API: pipeline `destino` para a gravação, 503 com o circuito aberto, `CancellationToken` em toda E/S. A configuração vem de arquivos e é validada na partida. | ✅ |
| III. Idempotência | Recebimento por nome + SHA-256: 201, 200 (idêntico) ou 409 (conflito), nunca sobrescreve, `Move` sem sobrescrita como exclusão mútua (R-06). Inter: `Entregue` só após 201/200 e reconciliação inalterada. Seed idempotente por índice único. A auditoria `log_recebimento.log` é um registro de **tentativas** (FR-031), não de efeitos de negócio: um reenvio gera nova linha `IDENTICO` por exigência da spec, sem repetir nenhum efeito, e por isso fica fora da regra "reprocessar MUST NOT duplicar auditoria". Testes planejados: envio duplo, 20 envios simultâneos, queda entre `.tmp` e `Move` com retomada, reinício do Inter entre o envio e o registro de `Entregue` (a API devolve 200). | ✅ |
| IV. Telemetria | Spans `recebimento.integracao`, `recebimento.upload`, `destino.gravar` e `replicacao.enviar` com os atributos obrigatórios, e spans raiz nos trabalhos fora de requisição (`manutencao.limpar_temporarios`, `identidade.seed`, `identidade.gerar_recuperacao`); métricas de recebimentos, duração, retentativas do pipeline `destino`, origens bloqueadas e circuitos; `ILogger` com `LoggerMessage`; nenhum `traceparent` propagado Inter → API (emenda 2.0.0); sem CPF, conteúdo, token ou IP na telemetria nem nos logs exportados (bloqueios registrados com `origem_hash`; IP em claro só na auditoria local); teste de cobertura de spans nos dois lados. | ✅ |
| V. Contrato e injeção de falhas | Contratos: [api-arquivos](./contracts/api-arquivos.md), [entrega-inter](./contracts/entrega-inter.md), [auditoria-recebimento](./contracts/auditoria-recebimento.md), [configuracao](./contracts/configuracao.md), [interface-web](./contracts/interface-web.md), cada um com teste. Dependências reais: Kestrel, SQLite e sistema de arquivos, sem mock de persistência. Caos: latência, porta fechada, corte de conexão, 4xx/5xx, destino sem permissão, arquivo bloqueado, concorrência e queda no meio. | ✅ |
| VI. Performance | Orçamento declarado (SC-004, SC-001); corpo limitado a 1 MiB e lido com limite; concorrência limitada (16 em execução + 32 na fila); limitador de memória com teto; I/O assíncrono sem `.Result`/`.Wait()`; teste de carga de 10 envios simultâneos de 1 MiB antes do release. | ✅ |
| Restrições técnicas | "Plataforma: Worker Service": a API é `Sdk.Web`, exceção registrada no ADR 0002. As demais restrições se aplicam: `Nullable`, avisos como erro, `ValidateOnStart`, todo timeout e intervalo vindo da configuração (incluindo limpeza de temporários, `busy_timeout` do SQLite, `Retry-After` da sobrecarga e espera padrão do 429 no Inter), segredos fora do versionamento (R-02), sinal de saúde (`/saude`), shutdown gracioso (o IIS encerra o processo depois de concluir as requisições em andamento). | ⚠️ justificado (ADR 0002) |

**Gate**: **aprovado**. As violações estão justificadas e registradas, e o ADR 0002 foi aceito em 2026-12-18 por deliocf, antes da implementação.

**Pós-design (Phase 1)**: reavaliado depois de research, data-model e contratos. Nenhuma violação nova. O diário do Inter não muda de esquema. Não surgiu biblioteca compartilhada, fila nem serviço além da APICondominio. O contrato de saúde do Inter muda só o identificador da dependência (`api-condominio`), o que está documentado.

## Project Structure

### Documentation (this feature)

```text
specs/003-api-condominio/
├── plan.md              # Este arquivo
├── research.md          # Phase 0 (R-01 a R-17)
├── data-model.md        # Phase 1
├── quickstart.md        # Phase 1
├── contracts/
│   ├── api-arquivos.md           # POST /api/arquivos, /saude
│   ├── entrega-inter.md          # substitui o protocolo de escrita da replicação v2 (modo Inter)
│   ├── auditoria-recebimento.md  # log_recebimento.log
│   ├── configuracao.md           # chaves da API e do serviço
│   └── interface-web.md          # login, troca de senha, upload, sair
├── checklists/requirements.md
└── tasks.md             # Phase 2 (/speckit-tasks)

docs/adr/0002-apicondominio-processo-separado.md   # Aceito
```

### Source Code (repository root)

```text
src/
├── InativacaoUsuarioInter.Service.slnx            # + APICondominio, + APICondominio.Tests
├── APICondominio/                                 # NOVO (Microsoft.NET.Sdk.Web, net10.0)
│   ├── Program.cs                                 # composição; comando "gerar-base-recuperacao"
│   ├── appsettings.json                           # placeholders e padrões, sem segredo
│   ├── appsettings.Development.json               # não publicado
│   ├── Configuracao/                              # Opcoes, Validadores (ValidateOnStart), fontes externas (R-02)
│   ├── Recebimento/
│   │   ├── EndpointArquivos.cs                    # POST /api/arquivos (ordem do contrato)
│   │   ├── VerificadorToken.cs                    # comparação em tempo constante
│   │   ├── LimitadorTentativasToken.cs            # 5 falhas / 15 min → 429 (R-08)
│   │   ├── ValidadorNomeArquivo.cs                # R-07 + composição de extensão
│   │   ├── GravadorDestino.cs                     # .apicondominio.tmp → Move sem sobrescrita, hash (R-06)
│   │   ├── LimpezaTemporarios.cs                  # BackgroundService: *.apicondominio.tmp > 1 h
│   │   └── ResultadoRecebimento.cs                # enum + mapeamento HTTP/JSON
│   ├── Auditoria/EscritorAuditoria.cs             # log_recebimento.log (R-09)
│   ├── Identidade/
│   │   ├── Usuario.cs, ContextoIdentidade.cs, Migrations/
│   │   ├── SeedUsuarioInicial.cs                  # idempotente
│   │   ├── ValidadorSenhaInicial.cs               # recusa a senha inicial
│   │   ├── FabricaClaims.cs                       # claim troca_senha_obrigatoria
│   │   ├── FiltroTrocaSenhaObrigatoria.cs         # redireciona a /TrocarSenha
│   │   └── GeradorBaseRecuperacao.cs              # R-13
│   ├── Pages/ (Login, TrocarSenha, Index[upload], Sair, Erro, Saude/Detalhe, Shared/_Layout)
│   ├── Saude/EndpointSaude.cs                     # /saude anônimo, sem detalhes
│   ├── Resiliencia/PipelineDestino.cs             # Polly: timeout, retry+jitter, circuito (R-06)
│   └── Telemetria/Instrumentacao.cs               # ActivitySource/Meter "APICondominio"
└── InativacaoUsuarioInter.Service/
    ├── InativacaoUsuarioInter.Service.csproj      # + Microsoft.Extensions.Http
    ├── appsettings.json                           # NÃO ALTERAR (FR-028)
    ├── appsettings.example.json                   # + APICondominio:*; FolderPathCondominio só Condomínio
    ├── Configuracao/{Opcoes,ValidadoresConfiguracao,ConfiguracaoServico}.cs  # APICondominioOptions; RaizCondominio opcional (R-16)
    ├── ComposicaoServico.cs                       # AddHttpClient<IClienteApiCondominio>, sem propagação de trace
    ├── Replicacao/
    │   ├── ServicoReplicacao.cs                   # CopiarAsync → EnviarAsync; agenda; mapeamento de respostas
    │   ├── ClienteApiCondominio.cs                # NOVO: multipart, resultado tipado
    │   ├── EnderecoApiCondominio.cs               # NOVO: composição da URL
    │   └── AgendaReenvio.cs                       # NOVO: 400/413/429/401 em memória (R-10)
    ├── Resiliencia/{RegistroPipelines,ClassificadorErros}.cs  # "api-condominio"; HttpRequestException, 5xx
    ├── Saude/SondaDependencias.cs                 # GET …/saude em vez de criar a pasta remota
    └── Ciclo/PoliticasFluxo.cs, Arquivos/GerenciadorArquivos.cs  # comentários/refs a FolderPathCondominio no Inter

tests/
├── APICondominio.Tests/                           # NOVO
│   ├── Unit/ (ValidadorNomeArquivo, VerificadorToken, LimitadorTentativasToken, EscritorAuditoria)
│   ├── Contract/ (ApiArquivos, Auditoria, Configuracao, InterfaceWeb)
│   ├── Integration/ (Recebimento, Upload, Identidade, Recuperacao, Saude, Telemetria)
│   └── InjecaoFalhas/ (DestinoSemPermissao, Concorrencia, QuedaEntreTmpEMove, AuditoriaIndisponivel, CircuitoDestino)
├── InativacaoUsuarioInter.Tests.Comum/            # + fábrica da APICondominio em Kestrel para os testes do serviço
├── InativacaoUsuarioInter.Tests.Unit/Replicacao/  # EnderecoApiCondominio, mapeamento, AgendaReenvio
├── InativacaoUsuarioInter.Tests.Contract/{Replicacao,Configuracao}/  # requisição enviada; hash do appsettings.json (CA-22)
└── InativacaoUsuarioInter.Tests.Integration/{Replicacao,InjecaoFalhas,PontaAPonta,FluxoCondominio}/

docs/
├── adr/0002-apicondominio-processo-separado.md
├── apicondominio/instalacao.md                    # NOVO: IIS, pool, HTTPS, permissões, config externa (FR-030)
├── apicondominio/recuperacao.md                   # NOVO: procedimento Rocket-Tec (FR-019)
└── operacao.md + README.md                        # entrega via API, chaves, alerta, ordem de implantação
```

**Structure Decision**: o serviço mantém a estrutura das features 001/002 (um projeto mais os projetos de teste). A APICondominio entra como **projeto separado** na mesma solução (`src/APICondominio`), com um único projeto de testes organizado por pastas. Não há referência de projeto entre o serviço e a API, só nos testes de integração do serviço, que sobem a API real. O instalador `InativacaoUsuarioInter.Setup` não muda.

### Fluxo do Inter (passo 6 do ciclo, alterado)

Reconciliação de `Output` (inalterada) → para cada entrega pendente **elegível na `AgendaReenvio`**: ler o arquivo da fila, enviar pelo pipeline `api-condominio`, depois:

- 201/200 → `Entregue` e limpeza de `Output`;
- 409 → `DestinoOcupado`;
- 429 → adia até o `Retry-After`;
- 400/413 → reagenda o arquivo para daqui a 60 min;
- 401 → suspende a fila por 60 min, com sonda;
- falha transitória → `tentativas++`, e a dependência pode ser marcada indisponível.

A sonda de saúde do passo 7 faz `GET …/saude`.

### Riscos e mitigação

| Risco | Mitigação |
| --- | --- |
| Inter atualizado antes da API estar no ar | Entregas esperam em `Output` (falha transitória). O alerta de 24 h avisa. A ordem de implantação (API primeiro) está no quickstart e em `docs/operacao.md` (R-17) |
| Token diferente nos dois lados | 401 é registrado. O Inter tenta 1 vez por hora e nunca aciona o bloqueio de 5 tentativas em 15 min. O alerta de pendência avisa a operação. Corrigida a configuração da API, a entrega volta sem reiniciar o Inter (SC-003a) |
| IIS rejeitando corpos grandes com 404.13 | `maxAllowedContentLength` acima do limite da aplicação, para que ela responda 413 (R-05). Há teste de contrato com corpo acima do limite |
| Reciclagem sobreposta do pool (2 processos) | `disallowOverlappingRotation=true` e 1 processo, documentados no manual. Mesmo assim, o `Move` sem sobrescrita mantém a gravação correta. Só a auditoria e o limitador dependem de um processo único |
| Timeout depois da gravação + consumo rápido pelo Condomínio | O reenvio cria uma duplicata inofensiva, porque a inativação é idempotente (spec, suposições). O teste de ponta a ponta confirma |
| Senha inicial do SDD conhecida publicamente | Troca obrigatória no primeiro acesso, validador que recusa a reutilização, bloqueio após 5 falhas e aplicação só por HTTPS |
| `appsettings.json` alterado sem querer | O arquivo é ignorado pelo Git (`.gitignore`), então `git diff` não o enxerga. A prova é o teste de contrato que compara com o SHA-256 registrado em 2026-12-18 (`674a6bd2da78…`) e a mesma conferência no quickstart (CA-22) |
| Pacotes 11.0.x de EF Core/Identity não suportarem `net10.0` | Usar a linha 10.0.x desses pacotes. Decisão de versão registrada no `.csproj` com comentário |
| ADR 0002 não aprovado | A implementação não começa. As alternativas estão no ADR para a decisão |

## Complexity Tracking

| Violation | Why Needed | Simpler Alternative Rejected Because |
| --- | --- | --- |
| Novo processo implantável com endpoint de rede (Princípio I) | O Inter precisa entregar sem acesso de escrita ao sistema de arquivos do Condomínio (fronteira de segurança). A operação precisa de upload manual pela web. A superfície publicada na internet precisa ficar isolada do worker de inativação. [ADR 0002](../../docs/adr/0002-apicondominio-processo-separado.md) | Pasta compartilhada: mantém o acesso de escrita que se quer retirar e não oferece upload. Kestrel dentro do Worker do Condomínio: expõe o worker à internet e mistura ciclos de vida. Fila ou broker: infraestrutura nova sem necessidade medida e não atende ao upload |
| Aplicação `Microsoft.NET.Sdk.Web` fora da plataforma "Worker Service" (Restrições Técnicas) | Atender HTTP e páginas web exige o host web do ASP.NET Core. A hospedagem no IIS foi escolhida na clarificação | Worker Service com Kestrel embutido: rejeitado na clarificação (IIS) e mais trabalho para HTTPS e reinício |
