# Research: APICondominio e entrega do modo Inter via HTTP

**Feature**: [spec.md](./spec.md) | **Plano**: [plan.md](./plan.md) | **Data**: 2026-12-18

Cada item registra a decisão, o motivo e as alternativas descartadas. Os itens resolvem os pontos que o SDD (seção 9) deixou para a implementação e as lacunas técnicas do Technical Context.

---

## R-01 — Projeto, SDK e hospedagem no IIS

**Decisão**: novo projeto `src/APICondominio/APICondominio.csproj` com `Microsoft.NET.Sdk.Web`, `net10.0`, `Nullable`, `TreatWarningsAsErrors` e analisadores iguais aos do serviço. Hospedagem **in-process** no IIS pelo ASP.NET Core Module V2 (`hostingModel="inprocess"`), com `web.config` gerado no `dotnet publish`. Pool de aplicativos dedicado `APICondominio`: "No Managed Code", identidade `ApplicationPoolIdentity` (ou conta de domínio quando `InputFolder:Path` for compartilhamento de rede), **sobreposição de reciclagem desabilitada** (`disallowOverlappingRotation=true`) e no máximo 1 processo de trabalho (R-09, R-08). Pré-requisito no servidor: ASP.NET Core Hosting Bundle .NET 10.

**Parada** (T132): três prazos em cadeia, cada um maior que o anterior: a aplicação (`Desligamento:TimeoutSegundos`, 60 s), o módulo (`shutdownTimeLimit` do `web.config`, 75 s) e o pool (90 s por padrão). O padrão do módulo é 10 s: ele encerrava o processo com um envio saudável ainda em andamento. A aplicação exige na partida que o seu prazo cubra a recepção, uma tentativa de gravação e a auditoria; o teste de contrato confere o `web.config` contra o padrão da chave.

**Motivo**: Clarifications 2026-12-18 (IIS, instalação separada). O modo in-process tem o melhor desempenho e o IIS cuida do certificado HTTPS, do reinício após falha e da publicação na internet. Com um único processo, o limitador de tentativas (memória), a gravação da auditoria e o SQLite ficam com um só escritor.

**Alternativas descartadas**: out-of-process (Kestrel atrás do IIS): um salto a mais sem ganho; serviço do Windows com Kestrel: recusado na clarificação; incluir no instalador `.vdproj` atual: recusado na clarificação, e o `.vdproj` não publica sites no IIS.

## R-02 — Configuração e segredos da APICondominio

**Decisão**: `appsettings.json` do projeto com **somente placeholders** (versionado, publicado). Os valores reais (token esperado, `InputFolder:Path`) vêm de um arquivo **fora da pasta publicada**: `%ProgramData%\APICondominio\appsettings.Local.json` (caminho alterável pela variável de ambiente `APICONDOMINIO_CONFIG`), carregado depois do `appsettings.json`, e de variáveis de ambiente (prefixo `APICONDOMINIO_`). Validação na partida (`ValidateOnStart`): configuração inválida impede o início, com mensagem que cita a chave sem exibir o valor. Detalhes em [contracts/configuracao.md](./contracts/configuracao.md).

**Motivo**: FR-027 a FR-029; constituição ("Segredos MUST NOT ser versionados", fail-fast). Um arquivo fora do site sobrevive a republicações e não é servido pelo IIS.

**Alternativas descartadas**: segredos no `web.config` (`environmentVariables`): fica dentro da pasta publicada e é sobrescrito na republicação; User Secrets: só para desenvolvimento; Azure Key Vault ou cofre: infraestrutura que o cliente não tem.

## R-03 — Usuários, senha e sessão

**Decisão**: ASP.NET Core Identity com EF Core SQLite (`Microsoft.AspNetCore.Identity.EntityFrameworkCore`, `Microsoft.EntityFrameworkCore.Sqlite`), conforme preferência do SDD (RF-03).

- **Base**: `<DiretorioDados>\database.db`, esquema por **migrações EF** aplicadas na partida (`MigrateAsync`). `PRAGMA journal_mode=DELETE` (sem arquivos `-wal`/`-shm` persistentes), para que a restauração (R-13) seja a troca de um único arquivo. O modo é aplicado depois das migrações, e não a cada conexão: ele lê o esquema e acrescentava uma segunda espera com a base bloqueada (T128).
- **Base bloqueada** (T128): o provedor do SQLite repete o comando por conta própria até o tempo de comando (30 s por padrão), além do `busy_timeout`. O tempo de comando vem de `Armazenamento:SqliteBusyTimeoutMs`, e o `busy_timeout` é um décimo dele.
- **Volume da base parado** (T134): o tempo de comando não vale para a abertura do arquivo, que é síncrona e não observa cancelamento. `AcessoBase` executa cada acesso fora da requisição, com prazo e número máximo de vagas; `RepositorioUsuarios` faz todas as operações do Identity usadas pela interface passarem por ele. Um acesso abandonado conserva a vaga até terminar e para antes do próximo comando. Se o prazo se esgotar durante o próprio `UPDATE` da troca de senha, o usuário vê `/Erro` e a troca pode ter sido gravada, sempre inteira. Alternativa descartada: prazo só em volta da página, porque o contexto da requisição seria descartado com o acesso ainda em uso.
- **Trava de migração** (T127): o EF Core grava uma linha em `__EFMigrationsLock` a cada partida e espera por ela sem prazo. Se o processo cai antes de apagá-la, a aplicação não sobe mais. Quem decide agora é um arquivo aberto sem compartilhamento, que o sistema operacional libera quando o processo termina: com ele em mãos, a linha que existir é órfã e é apagada. Alternativa descartada: considerar órfã a linha mais velha que um limite, porque uma migração longa poderia ser interrompida por outra partida. Limite conhecido: `dotnet ef database update` não usa o arquivo e não deve ser executado com a aplicação iniciando.
- **Usuário**: `Usuario : IdentityUser` com a coluna extra `TrocaSenhaObrigatoria` (bool).
- **Seed** (FR-017): na partida, se não existir nenhum usuário com `NormalizedUserName = "ADMIN"`, cria `Admin` com a senha inicial do SDD e `TrocaSenhaObrigatoria = true`. Se existir, não faz nada. A operação é idempotente: o nome normalizado tem índice único, então duas partidas simultâneas não duplicam o usuário.
- **Política de senha** (configurável): mínimo de 8 caracteres, com maiúscula, minúscula, dígito e símbolo. Um `IPasswordValidator` adicional recusa a senha inicial do SDD.
- **Bloqueio de login**: 5 tentativas erradas bloqueiam por 15 minutos (`LockoutOptions`). Mensagem genérica.
- **Troca obrigatória**: a claim `troca_senha_obrigatoria` é emitida por um `UserClaimsPrincipalFactory` próprio. Um filtro global de Razor Pages redireciona toda página autenticada para `/TrocarSenha`, exceto a própria página e `/Sair`. Depois da troca: `ChangePasswordAsync` (que atualiza o `SecurityStamp`), `TrocaSenhaObrigatoria = false` e `RefreshSignInAsync`.
- **Invalidação de sessões**: `SecurityStampValidatorOptions.ValidationInterval = TimeSpan.Zero`. Cada requisição autenticada confere o carimbo no banco. Com o tráfego esperado (1 usuário), o custo é desprezível. A troca de senha e a restauração da base (carimbo diferente) derrubam as sessões antigas na hora.
- **Cookie**: `HttpOnly`, `Secure=Always`, `SameSite=Strict`, expiração deslizante de 30 minutos. Chaves de Data Protection persistidas em `<DiretorioDados>\chaves`, protegidas com DPAPI da máquina, para que as sessões sobrevivam a reciclagens.
- **CSRF**: antiforgery padrão das Razor Pages em todos os formulários (FR-018). No upload (`/`), o formulário é lido no próprio handler e o token é validado logo depois da leitura (T082); quando a leitura falha por tamanho ou formato, não há token a validar, nada é gravado e a tentativa é auditada com a mensagem correspondente (T113, contracts/interface-web.md).

**Motivo**: o Identity já entrega hash PBKDF2 com salt, bloqueio, carimbo de segurança e validadores (RNF-02, RNF-04), sem código de criptografia próprio.

**Alternativas descartadas**: armazenamento próprio sobre `Microsoft.Data.Sqlite` com `PasswordHasher<T>`: menos dependências, mas reimplementa bloqueio, carimbo e validação; `EnsureCreated` em vez de migrações: impede a evolução do esquema sem perder dados.

## R-04 — Ponto de recebimento por integração

**Decisão**: Minimal API `POST /api/arquivos`, lendo o corpo como formulário (`multipart/form-data`; `application/x-www-form-urlencoded` também é aceito, porque o mesmo leitor de formulário cobre os dois). Como a autenticação é por token no corpo, sem cookie, o endpoint chama `.DisableAntiforgery()`; os formulários das Razor Pages continuam protegidos. A validação segue a ordem do contrato ([contracts/api-arquivos.md](./contracts/api-arquivos.md)): bloqueio da origem → capacidade → leitura com limite → bloqueio de novo e token → campos → gravação → auditoria → resposta.

**Comparação do token**: `CryptographicOperations.FixedTimeEquals` sobre o SHA-256 dos bytes UTF-8 do token recebido e do esperado. Os dois resumos têm o mesmo tamanho, então a comparação não vaza o comprimento do token (RNF-03).

**Respostas**: JSON único `{ resultado, codigo, arquivo, mensagem, correlacao }`, sem caminhos, tokens ou exceções. `correlacao` é o TraceId do span do recebimento, inclusive no 500 `ERRO_INTERNO` do tratador global: o valor fica guardado na requisição, porque o trace da instrumentação ASP.NET Core é outro (T120). A página `/Erro` mostra do mesmo modo o TraceId de `recebimento.upload`.

**Motivo**: SDD RF-01. Os campos do formulário definem o contrato, e o Minimal API dá controle explícito da ordem de validação e dos códigos de resposta.

**Alternativas descartadas**: token em cabeçalho `Authorization`: contraria o contrato do SDD (campo `TokenAcesso`), embora seja mais comum; controller MVC: mais cerimônia sem ganho.

## R-05 — Limite de tamanho com IIS

**Decisão**: o limite efetivo é `Recebimento:TamanhoMaximoBytes` (padrão 1 MiB, igual a `Processamento:TamanhoMaximoBytes` do serviço). A requisição inteira pode ter esse limite mais 64 KiB de margem para os outros campos e o envelope multipart (`IISServerOptions.MaxRequestBodySize`, `FormOptions.MultipartBodyLengthLimit` e `ValueLengthLimit`). No `web.config`, o `requestFiltering/requestLimits@maxAllowedContentLength` fica no **máximo do IIS** (4294967295, T098). Assim, quem rejeita é sempre a aplicação, em qualquer tamanho, com **413**, o corpo JSON do contrato e a linha de auditoria; o corpo é cortado pelo `MaxRequestBodySize` assim que passa do limite, sem ser lido inteiro. A verificação final compara o tamanho em bytes UTF-8 de `Dados`, e o upload compara `IFormFile.Length`, com o mesmo limite.

**Motivo**: o filtro do IIS responde **404.13**, e não 413, quando o corpo passa de `maxAllowedContentLength`. Isso quebraria o FR-007 e a classificação de erros do Inter.

**Alternativas descartadas**: deixar o IIS rejeitar: código e corpo errados; `maxAllowedContentLength` fixo em 4 MiB (versão anterior): acima dele o IIS responde 404.13 sem auditoria (SC-007a) e a faixa de `TamanhoMaximoBytes` precisaria ficar abaixo de 3 MiB. Corpos gigantes não chegam a ser lidos: o `MaxRequestBodySize` da aplicação interrompe a leitura no limite.

## R-06 — Gravação atômica, idempotência e concorrência

**Decisão** (serviço `GravadorDestino`, compartilhado pela integração e pelo upload):

1. Caminho final = `Path.GetFullPath(Path.Combine(raiz, nome))`, que precisa começar com `raiz + separador`. Senão, `NOME_INVALIDO` (R-07).
2. **Caminho rápido**: se o arquivo final existe, compara o SHA-256 → `IDENTICO` (200) ou `CONFLITO` (409). Um arquivo final que seja link simbólico ou ponto de reparse (`LinkTarget != null`) nunca é lido: o nome é recusado com `INVALIDO`/`NOME_INVALIDO` (400, FR-004) e o caso é registrado.
3. Grava em `<raiz>\<guid>.apicondominio.tmp` (`FileMode.CreateNew`, `FileOptions.WriteThrough`, `Flush(true)`), calculando o hash durante a escrita.
4. `File.Move(tmp, final, overwrite: false)`. No NTFS, a criação do nome final é atômica: se outra requisição criou o arquivo antes, o `Move` falha com `IOException` (arquivo existente). Nesse caso, o temporário é apagado e o resultado é decidido pelo passo 2.
5. O temporário é apagado em qualquer falha, em melhor esforço e fora da requisição: num destino parado, a limpeza não segura a resposta (T117). Na partida e a cada `Recebimento:LimpezaIntervaloMinutos` (padrão 60), a aplicação remove `*.apicondominio.tmp` mais velhos que `Recebimento:IdadeMinimaTemporarioMinutos` (padrão 60), que são sobras de queda do processo. Cada execução abre o span raiz `manutencao.limpar_temporarios` (Princípio IV) e tem o prazo de `Resiliencia:Destino:TimeoutOperacaoSegundos`; um arquivo bloqueado não impede a remoção dos outros, e uma execução presa impede que outra comece (T118). Nunca toca em outros `.tmp`, porque o Condomínio tem os seus (spec 002).

O conteúdo da integração é gravado em UTF-8 sem BOM (FR-005). O upload grava os bytes recebidos sem conversão (FR-014). O Condomínio só lê `.json`/`.txt` estáveis, então o `.apicondominio.tmp` nunca é consumido.

**Resiliência** (Princípio II): os passos 2 a 4 rodam num pipeline Polly próprio (`destino`): timeout por operação de 30 s, até 3 tentativas com backoff exponencial e jitter só para erros transitórios (compartilhamento, arquivo bloqueado, rede), e circuit breaker. Com o circuito aberto ou o destino sem acesso, a resposta é **503** `DESTINO_INDISPONIVEL`. Falta de permissão e disco cheio também dão 503, por serem identificáveis. O restante dá 500.

**Motivo**: FR-008, FR-009, CA-20; Princípio III: a mesma requisição N vezes produz o mesmo arquivo. O desenho não precisa de trava: a exclusividade vem do `Move` sem sobrescrita.

**Alternativas descartadas**: `SemaphoreSlim` por nome: não cobre dois processos (reciclagem do IIS); `FileMode.CreateNew` direto no nome final: expõe arquivo parcial ao Condomínio.

## R-07 — Validação do nome do arquivo

**Decisão**: o nome é recusado (`NOME_INVALIDO`) se:

- estiver vazio ou só com espaços, ou tiver mais de 200 caracteres;
- `Path.GetFileName(nome) != nome`, ou seja, contiver `/`, `\`, unidade, `..` ou for um caminho absoluto;
- contiver caracteres de `Path.GetInvalidFileNameChars()` ou caracteres de controle;
- terminar em ponto ou espaço;
- tiver como base um nome reservado do Windows (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`, `COM¹`, `COM²`, `COM³`, `LPT¹`, `LPT²`, `LPT³`, `CONIN$`, `CONOUT$`, com qualquer extensão; comparado na parte antes do primeiro ponto, sem espaços no fim);
- começar com `.` (arquivo oculto ou só extensão);
- usar a extensão de temporário (`.tmp`).

**Extensão (integração, FR-006)**: sem extensão → acrescenta `.txt`. `.txt`/`.json` (sem diferenciar maiúsculas) → mantém como enviado, sem duplicar. Qualquer outra extensão → `EXTENSAO_NAO_ACEITA` (400), por exemplo `movimento.2026`. **Upload (FR-013)**: a extensão é obrigatória e precisa ser `.txt` ou `.json`. O nome vem de `Path.GetFileName(IFormFile.FileName)` e passa pelas mesmas regras.

**Motivo**: FR-004, RNF-05, CA-04. A conferência final do prefixo da raiz (R-06, passo 1) é a segunda barreira.

## R-08 — Limite de tentativas com token inválido por origem

**Decisão**: serviço em memória `LimitadorTentativasToken` (singleton, `TimeProvider`):

- Por IP de origem, guarda os horários das falhas de token dos últimos 15 minutos. Na 5ª falha dentro da janela, a origem fica bloqueada por 15 minutos.
- Enquanto a origem está bloqueada, toda requisição dela recebe **429** `ORIGEM_BLOQUEADA` com cabeçalho `Retry-After` em segundos. A verificação acontece **antes** de ler o corpo e **de novo** logo antes de conferir o token, para alcançar as requisições que já estavam abertas. Essa segunda checagem, a conferência do token e o registro da falha acontecem sob a mesma trava (`LimitadorTentativasToken.Tentar`, T119).
- Os valores são configuráveis (`Protecao:*`). A memória é limitada (Princípio VI): no máximo 10.000 origens monitoradas. Ao atingir o teto, as entradas mais antigas sem bloqueio ativo são descartadas, e uma limpeza periódica remove entradas expiradas.
- O início e o fim de cada bloqueio vão para o log técnico com `origem_hash` (12 primeiros caracteres hexadecimais do SHA-256 do IP) e para a auditoria (`resultado=BLOQUEADO`, com o IP em claro), sem o token tentado. O IP em claro fica **só** na auditoria, porque os logs técnicos são exportados (R-12).
- **IP de origem**: `HttpContext.Connection.RemoteIpAddress` (no IIS in-process, é o cliente real). Se houver balanceador ou proxy na frente, `Rede:ProxiesConfiaveis` habilita `ForwardedHeaders` só para esses endereços. Sem essa configuração, cabeçalhos `X-Forwarded-For` são ignorados, para que ninguém forje a origem.

**Motivo**: FR-002a (Clarifications 2026-12-18). O `RateLimiter` nativo do ASP.NET Core limita requisições, não falhas de autenticação, e não sabe que uma origem está bloqueada antes de ler o corpo.

**Consequência aceita**: o bloqueio zera quando o pool recicla (estado em memória). O efeito é só dar a um atacante uma nova janela de 5 tentativas. Com um token de 32 ou mais caracteres aleatórios, isso não muda o risco.

**Alternativas descartadas**: guardar o estado no SQLite: escrita em toda falha, o que abre um vetor de negação de serviço no disco; IP Restrictions dinâmico do IIS: configurado por requisições/segundo, não por falhas de token.

## R-09 — Auditoria de recebimentos

**Decisão**: `EscritorAuditoria` acrescenta uma linha por tentativa em `<DiretorioDados>\Logs\log_recebimento.log`, no layout de [contracts/auditoria-recebimento.md](./contracts/auditoria-recebimento.md).

- O arquivo é aberto com `FileMode.Append` e `FileShare.Read`, um `SemaphoreSlim` serializa as gravações no processo, e cada linha sai num único `Write` + `Flush(true)`.
- Com o pool limitado a 1 processo e sem sobreposição na reciclagem (R-01), há um só escritor.
- Num recebimento bem-sucedido, a linha é gravada **antes** da resposta. Se a gravação falhar, a resposta é **500** `AUDITORIA_INDISPONIVEL`, e o reenvio recebe 200 com a linha `IDENTICO` (FR-032).
- **Teto e prazo** (T129): `Armazenamento:FilaMaximaAuditoria` (1024) e `Armazenamento:TimeoutAuditoriaSegundos` (5). A gravação roda fora da requisição; abandonada no prazo, ela termina sozinha e só então libera a vez. Um disco parado prende uma thread, e não todas as respostas.
- **Sanitização**: o nome enviado tem caracteres de controle, `|` e quebras de linha trocados por `_` e é truncado em 200 caracteres.
- **Rotação**: nenhuma. O volume esperado é de dezenas de linhas por dia, menos de 1 MB por ano. O manual orienta o arquivamento manual.

**Motivo**: FR-031/FR-032. O formato segue o padrão `log_inativacao.log` que a operação já conhece.

**Alternativas descartadas**: tabela no `database.db`: recusada na clarificação, porque a restauração da base apagaria a auditoria; Serilog ou sink de arquivo: logs técnicos têm rotação e retenção que não servem como prova.

## R-10 — Cliente HTTP do Inter

**Decisão**: o `ServicoReplicacao` continua orquestrando a fila `Output`. Só o passo "copiar para `{FolderPathCondominio}/Input`" vira `IClienteApiCondominio.EnviarAsync(nome, conteudo)`.

- **Cliente**: typed client via `IHttpClientFactory` (pacote `Microsoft.Extensions.Http`). `HttpClient.Timeout = Infinite`: o timeout por tentativa vem do pipeline Polly existente (`Resiliencia:Replicacao:TimeoutOperacaoSegundos`, 30 s), dentro do orçamento do ciclo. O timeout de **conexão** é declarado à parte: `SocketsHttpHandler.ConnectTimeout` = `Resiliencia:Replicacao:TimeoutConexaoSegundos` (15 s), chave que já existe (Princípio II: "connect e operação"). O `CancellationToken` é propagado.
- **Endereço** ([contracts/entrega-inter.md](./contracts/entrega-inter.md)): `APICondominio:BaseUrl` precisa ser uma URL absoluta `https`. Exceção para `http` com `localhost`, só no ambiente de desenvolvimento ou de testes. Se o caminho da URL já termina em `/api/arquivos`, a URL é usada como está. Senão, `api/arquivos` é acrescentado ao caminho uma única vez, o que preserva diretório virtual (ex.: `https://host/APICondominio` → `https://host/APICondominio/api/arquivos`). O `appsettings.json` atual (`https://api.condominio.com.br`) cai no segundo caso.
- **Conteúdo**: o arquivo da fila é lido como bytes e decodificado como UTF-8, com o BOM descartado. Bytes inválidos em UTF-8 contam como falha definitiva local (`ConteudoInvalido`). A requisição é `MultipartFormDataContent` com três `StringContent` (`NomeArquivo`, `Dados`, `TokenAcesso`).
- **Mapeamento das respostas**:
  - 201 e 200 → `Entregue`.
  - 409 → `DestinoOcupado`: tentativa no próximo ciclo, como hoje.
  - 429 → adiada até `Retry-After` (sem o cabeçalho, `APICondominio:EsperaPadrao429Minutos`, padrão 15). Não conta como falha da dependência.
  - 400 e 413 → definitivas **por arquivo**: próxima tentativa daqui a `APICondominio:IntervaloReenvioDefinitivoMinutos`, padrão 60.
  - 401 → definitiva **da dependência**: suspende toda a fila por 60 minutos. Depois, uma entrega serve de sonda e, se der certo, as demais seguem no mesmo ciclo.
  - 5xx, timeout e falha de conexão → exceção transitória: retry com jitter e circuit breaker, como hoje.
- **Agendamento em memória** (`AgendaReenvio`): o reinício do serviço zera a agenda e faz uma nova tentativa (FR-023). Não há mudança de esquema no diário: `entrega.ultima_falha` passa a receber também `Recusada400`, `Recusada401`, `Recusada413`, `Adiada429` e `ConteudoInvalido` (data-model §3).
- **Trace**: o handler do cliente usa `DistributedContextPropagator.CreateNoOutputPropagator()`, então **não** envia `traceparent` (constituição 2.0.0, Princípio IV). O span `replicacao.enviar` registra o resultado, o código HTTP e o `traceparent` da entrega no diário, como hoje.

**Motivo**: FR-020 a FR-025 e as respostas da clarificação. Reaproveita a reconciliação, a fila, o diário, o alerta de pendência e o orçamento do ciclo da spec 002 sem tocar no esquema.

**Alternativas descartadas**: guardar `proxima_tentativa_em` no diário: exige migração v5, e a clarificação pede justamente que o reinício gere uma nova tentativa; Polly tratando 4xx: o retry automático contrariaria a regra de não repetir erros definitivos.

## R-11 — Dependência renomeada e sonda de saúde do Inter

**Decisão**: o pipeline e o identificador da dependência passam de `pasta-replicacao` para `api-condominio` (métricas, `saude.json`, spans). A política continua lida de `Resiliencia:Replicacao`, porque o `appsettings.json` não pode mudar (FR-028). A sonda de readiness do Inter faz `GET {base}/saude` anônimo (R-12) em vez de criar a pasta remota. Uma resposta 200 indica dependência disponível.

**Motivo**: o nome antigo descreveria errado a dependência nos alertas. A mudança no contrato de saúde fica registrada em [contracts/entrega-inter.md](./contracts/entrega-inter.md).

**Alternativa descartada**: manter `pasta-replicacao`: zero mudança de contrato, mas engana a operação.

## R-12 — Saúde e telemetria da APICondominio

**Decisão**:

- **Saúde**:
  - `GET /saude` (anônimo) devolve só `{"status":"ok"}` ou 503, sem detalhes: a aplicação está publicada na internet. A consulta à pasta de destino roda fora da requisição com prazo `Saude:TimeoutSegundos` (padrão 5), e requisições simultâneas compartilham a mesma consulta: um compartilhamento parado prende no máximo uma thread, e não uma por requisição anônima (T118). As consultas a `Armazenamento:DiretorioDados` (diretório da auditoria e arquivo da base) seguem a mesma regra, ao mesmo tempo que a do destino (T133).
  - `GET /saude/detalhe` (autenticado na interface web) mostra o estado do destino (escrita e remoção de um arquivo de sonda `.apicondominio.tmp`), da base de usuários e da auditoria, com o mesmo prazo.
- **OpenTelemetry**:
  - Pacotes `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Instrumentation.AspNetCore` e o exportador OTLP habilitado por `Telemetria:OtlpEndpoint`, como no serviço.
  - Spans das outras chamadas ao destino (T130): `partida.preparar_destino` (raiz), `destino.consultar` (`/saude`) e `destino.sondar_escrita` (`/saude/detalhe`), com `resultado` e `status_detalhado`. Os dois últimos são um por verificação executada, e não por requisição que a compartilha, e terminam no prazo mesmo com a chamada presa.
  - Spans do diretório de dados: `dados.consultar_auditoria` e `dados.consultar_base` (um por verificação executada, T133) e `identidade.acessar_base` (um por acesso à base de usuários, T134), com `resultado` e `status_detalhado`.
  - Spans: `recebimento.integracao`, `recebimento.upload` e `destino.gravar`. Atributos: `canal`, `arquivo`, `resultado`, `http.response.status_code` e `idempotency_key` (o hash).
  - Métricas: `recebimentos{canal,resultado}`, duração (histograma), `origens_bloqueadas` e estado do circuito `destino`.
  - Não vão para a telemetria: conteúdo, token, senha nem IP de origem. O IP fica só na auditoria, que é local e de acesso restrito (LGPD).
  - O cabeçalho `traceparent` recebido não é usado como pai: o recebimento abre trace próprio.
- **Logs**: `ILogger` com `LoggerMessage`, sem `Console.WriteLine`.

**Motivo**: Princípio IV e constituição ("Health"); SC-007 (nenhum segredo exposto).

## R-13 — Cópia de recuperação da base (Rocket-Tec)

**Decisão**: a própria aplicação gera a cópia: `APICondominio.exe gerar-base-recuperacao --saida <arquivo>` cria uma base nova, com as migrações atuais e só o `Admin` (senha inicial em hash e troca obrigatória), sem abrir o servidor web. O procedimento em `docs/apicondominio/recuperacao.md` segue a spec (FR-019):

1. Parar o site e o pool de aplicativos.
2. Copiar `database.db` para `database.db.bak-<data>`.
3. Substituir pela cópia.
4. Iniciar o site e o pool.
5. Entrar com a senha inicial e conferir a troca obrigatória.

Com `journal_mode=DELETE` (R-03), não há `-wal`/`-shm` para tratar. Se existirem, sobras de versões antigas, vão para o backup junto com a base. O arquivo auxiliar desse modo é `database.db-journal`, que só fica no disco se uma transação for interrompida: ele também vai para o backup e é removido antes da troca, para não ser aplicado à cópia restaurada. As sessões antigas caem porque o `SecurityStamp` da cópia é outro (R-03).

**Motivo**: uma cópia gerada pela versão instalada sempre tem o esquema certo. Uma cópia guardada desde a instalação ficaria velha depois de uma migração.

**Alternativa descartada**: guardar só a cópia feita na instalação: risco de esquema incompatível depois de atualizações.

## R-14 — Estratégia de testes

**Decisão**:

- **`tests/APICondominio.Tests`** (xUnit v3, Microsoft.Testing.Platform, igual aos testes do serviço), com pastas `Unit`, `Contract`, `Integration` e `InjecaoFalhas`:
  - **Unit**: validação de nome, composição de extensão, comparação de token, limitador (com `FakeTimeProvider`), formatação da auditoria.
  - **Contract**: o contrato HTTP de [api-arquivos.md](./contracts/api-arquivos.md) (campos, códigos, corpo JSON, `Retry-After`) e o layout da auditoria.
  - **Integration**: a própria aplicação (`Aplicacao.Criar`, sem `WebApplicationFactory`) com **Kestrel real** em porta livre (`FabricaApi`), pasta temporária real e SQLite real em arquivo temporário. Cobre CA-01 a CA-15, CA-20, CA-23 e CA-24, login, troca de senha, upload, CSRF e sessão invalidada.
  - **InjecaoFalhas**: destino sem permissão (ACL negada), destino inexistente, arquivo bloqueado por outro processo, 20 requisições simultâneas com o mesmo nome, queda entre o `.tmp` e o `Move` (ponto de falha, como no serviço), falha na gravação da auditoria, circuito `destino` aberto.
- **Serviço**:
  - `Tests.Unit`: composição da URL, mapeamento das respostas, `AgendaReenvio`.
  - `Tests.Contract/Replicacao`: forma da requisição enviada, conferida contra uma APICondominio real.
  - `Tests.Integration/Replicacao` e `InjecaoFalhas`: o Inter contra uma **APICondominio real** em Kestrel (referência de projeto só nos testes). Para falhas de rede, usa `ProxyTcpFalhas` (latência acima do timeout, porta fechada, corte no meio). Para respostas 401/409/413/429/503, um ponto de falha configurável na API de testes, ativo só no ambiente `Testing`.
  - Regressão completa das suítes 001/002, Condomínio incluído (SC-010).
- **CA-22**: teste em `Tests.Contract/Configuracao` compara o SHA-256 do `src/InativacaoUsuarioInter.Service/appsettings.json` com o valor registrado antes da feature (`674a6bd2da78aff82fffccae9b2108c8c953d5f406a370926594ec5a71b60bc5`). O arquivo é ignorado pelo Git (`.gitignore`), então `git diff` não serve de prova. Onde o arquivo não existe (CI), o teste é pulado com motivo explícito.

**Motivo**: Princípio V. As dependências são reais (Kestrel, SQLite, sistema de arquivos) e não há mock de persistência.

**Alternativa descartada**: `TestServer` sem sockets: não exercita timeout, conexão recusada nem limites de corpo reais.

## R-15 — Limites de recursos da APICondominio

**Decisão**: `ConcurrencyLimiter` (Microsoft.AspNetCore.RateLimiting) em `/api/arquivos` e no POST de upload: 16 em execução e fila de 32. Acima disso, a resposta é **503** `SOBRECARGA` com `Retry-After` = `Recebimento:RetryAfterSobrecargaSegundos` (padrão 5), e o Inter trata como transitório. A espera na fila e a leitura do corpo têm, cada uma, o prazo `Recebimento:TimeoutRecepcaoSegundos` (padrão 20); esgotado, a vaga é liberada e a resposta é o mesmo 503 (T123). A memória por requisição fica limitada pelo tamanho máximo (R-05). O SQLite usa uma conexão por requisição, com `busy_timeout` de 5 s.

**Motivo**: Princípio VI (todo recurso compartilhado tem teto). SC-004 pede 10 envios simultâneos. Sem prazo de leitura, 16 conexões anônimas lentas ocupavam todas as vagas: a taxa mínima do Kestrel (240 bytes/s) permite mais de uma hora por requisição. O padrão de 20 s fica abaixo do timeout de envio do Inter (30 s) e exige cerca de 55 KB/s para o corpo máximo padrão.

**Como**: o prazo fica no fluxo do corpo (`CorpoComPrazo`), e não no `CancellationToken` de `ReadFormAsync`, porque cancelar aquele token aborta a conexão e o cliente não receberia o 503. Nas páginas, o prazo é aplicado a todo POST, inclusive ao `/Login` anônimo.

**Limite conhecido**: o prazo devolve as vagas, mas não impede que uma origem insistente as ocupe de novo. Um limite de conexões por origem não está na spec.

## R-16 — Configuração do serviço do Inter

**Decisão**:

- `SharePointFolder:FolderPathCondominio` passa a ser obrigatória **só** na instância Condomínio (`ValidadorPastas`), e `ConfiguracaoServico.RaizCondominio` vira opcional.
- O Inter ganha `APICondominioOptions` com:
  - `BaseUrl` e `Token`, obrigatórias no Inter e ignoradas no Condomínio;
  - `IntervaloReenvioDefinitivoMinutos`, com padrão 60 no código.
- O `appsettings.json` de desenvolvimento **não muda** (FR-028): ele já tem as duas chaves novas, e a `FolderPathCondominio` que sobra é ignorada pelo Inter.
- O `appsettings.example.json` (modelo de instalação) é atualizado.
- O token nunca aparece em `ToString`, logs ou mensagens de validação.

**Motivo**: suposições da spec. O validador atual exige `FolderPathCondominio` nas duas instâncias e impediria a partida de um Inter configurado sem ela.

## R-17 — Ordem de implantação

**Decisão**:

1. Instalar e configurar a APICondominio no servidor do Condomínio, apontando `InputFolder:Path` para `{FolderPathCondominio}/Input`.
2. Validar com `curl` e com a interface web.
3. Atualizar o Inter com `APICondominio:BaseUrl`/`Token`.

O serviço do Condomínio não muda. Se o Inter for atualizado antes da API estar no ar, as entregas esperam em `Output` (transitório) sem perda, e o alerta `ENTREGA_PENDENTE_ACIMA_LIMITE` avisa depois de 24 h.

**Motivo**: risco operacional mínimo, registrado no quickstart e em `docs/operacao.md`.
