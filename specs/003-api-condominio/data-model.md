# Data Model: APICondominio e entrega do modo Inter via HTTP

**Feature**: [spec.md](./spec.md) | **Research**: [research.md](./research.md)

Três lugares guardam estado:

1. **APICondominio**: a base `database.db` (usuários), o arquivo de auditoria e o estado em memória do limitador de tentativas.
2. **Pasta de destino** (`InputFolder:Path`): os arquivos recebidos.
3. **Serviço do Inter**: o diário SQLite já existente (tabela `entrega`, **sem mudança de esquema**) e a agenda de reenvio em memória.

---

## 1. APICondominio — `database.db`

Esquema do ASP.NET Core Identity (EF Core, migrações versionadas no projeto), com uma coluna a mais em `AspNetUsers`.

### 1.1 Usuario (`AspNetUsers`)

| Campo | Tipo | Regras |
| --- | --- | --- |
| `Id` | texto (GUID) | PK |
| `UserName` / `NormalizedUserName` | texto | obrigatório; `NormalizedUserName` com índice **único** (garante seed idempotente) |
| `PasswordHash` | texto | hash PBKDF2 com salt (Identity v3); nunca a senha |
| `SecurityStamp` | texto | trocado a cada troca de senha; diferente na cópia de recuperação → sessões antigas inválidas |
| `ConcurrencyStamp` | texto | controle otimista do Identity |
| `LockoutEnabled` / `LockoutEnd` / `AccessFailedCount` | bool / data / int | bloqueio após 5 falhas por 15 min (R-03) |
| **`TrocaSenhaObrigatoria`** | bool | **novo**; `true` no seed e na cópia de recuperação; `false` após troca bem-sucedida, gravado na mesma atualização da senha (T122) |
| Demais colunas do Identity (`Email`, `PhoneNumber`, 2FA…) | — | não usadas |

Tabelas `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetUserLogins`, `AspNetUserTokens`, `AspNetRoleClaims` existem pelo esquema padrão e ficam vazias. `__EFMigrationsHistory` registra a versão do esquema.

**Validação**
- Senha: mínimo 8, maiúscula, minúscula, dígito, símbolo (configurável); diferente da senha inicial do SDD (validador próprio).
- Nome de usuário: único sem diferenciar maiúsculas.

**Transições de estado**

```text
(base inexistente) --partida/seed--> Admin[TrocaSenhaObrigatoria=true]
Admin[true]  --login com senha inicial--> sessão restrita a /TrocarSenha e /Sair
Admin[true]  --troca válida--> Admin[false] (SecurityStamp novo, sessões anteriores inválidas)
Admin[false] --troca válida--> Admin[false] (idem)
Admin[*]     --5 falhas de login em sequência--> bloqueado 15 min --tempo--> desbloqueado
Admin[*]     --restauração da cópia (fora da aplicação)--> Admin[true] (SecurityStamp da cópia)
```

### 1.2 Configuração da base

- Local: `<Armazenamento:DiretorioDados>\database.db` (padrão `%ProgramData%\APICondominio`), fora da pasta publicada.
- `PRAGMA journal_mode=DELETE`, gravado na base depois das migrações (o EF Core a cria em WAL).
- Espera por uma base bloqueada: `Armazenamento:SqliteBusyTimeoutMs` (padrão 5000) como tempo de comando, com `PRAGMA busy_timeout` de um décimo dele a cada conexão (T128).
- Volume parado: o mesmo prazo vale para o acesso inteiro, inclusive a abertura do arquivo. No máximo `Armazenamento:MaxAcessosBase` (16) acessos ao mesmo tempo e `Armazenamento:FilaMaximaBase` (256) na fila. Cada acesso usa um contexto só dele; hash da senha, carimbo de segurança e `TrocaSenhaObrigatoria` vão num único `UPDATE` (T134).
- Migrações aplicadas na partida; falha de migração impede a partida (fail-fast). Prazo: `Armazenamento:TimeoutMigracaoSegundos` (T127).
- Trava entre partidas: o arquivo `database.db.migracao`, ao lado da base, aberto sem compartilhamento. Fica vazio e permanece no disco; não faz parte do backup.

## 2. APICondominio — outros estados

### 2.1 Arquivo Recebido (pasta `InputFolder:Path`)

| Atributo | Regra |
| --- | --- |
| Nome | validado (research R-07); extensão `.txt` ou `.json`; sem extensão na integração → `.txt` |
| Conteúdo | integração: `Dados` em UTF-8 sem BOM; upload: bytes originais |
| Identidade | (nome, SHA-256 do conteúdo) |
| Visibilidade | só aparece com o nome final depois de gravado e descarregado (`.apicondominio.tmp` → `Move` sem sobrescrita) |

**Transições**: `inexistente --gravação--> visível (imutável para a aplicação) --consumo pelo Condomínio--> inexistente`. Mesmo nome + mesmo hash → `IDENTICO` sem gravação; mesmo nome + hash diferente → `CONFLITO`, original intacto.

### 2.2 Resultado de Recebimento

Enumeração usada na resposta HTTP, na tela de upload, na auditoria e na telemetria:

| Resultado | HTTP | Código(s) |
| --- | --- | --- |
| `CRIADO` | 201 | — |
| `IDENTICO` | 200 | — |
| `INVALIDO` | 400 | `CAMPO_AUSENTE`, `DADOS_VAZIOS`, `NOME_INVALIDO`, `EXTENSAO_NAO_ACEITA`, `FORMULARIO_INVALIDO`, `HTTPS_OBRIGATORIO` |
| `NAO_AUTORIZADO` | 401 | `TOKEN_INVALIDO` |
| `CONFLITO` | 409 | `CONFLITO` |
| `GRANDE_DEMAIS` | 413 | `LIMITE_EXCEDIDO` |
| `BLOQUEADO` | 429 | `ORIGEM_BLOQUEADA` |
| `FALHA` | 500 | `ERRO_INTERNO`, `AUDITORIA_INDISPONIVEL` |
| `INDISPONIVEL` | 503 | `DESTINO_INDISPONIVEL`, `SOBRECARGA` |

### 2.3 Linha de Auditoria (`<DiretorioDados>\Logs\log_recebimento.log`)

| Campo | Origem | Regra |
| --- | --- | --- |
| data e hora | relógio do servidor | ISO 8601 com fuso |
| canal | `integracao` ou `upload` | — |
| origem / usuário | IP da conexão (integração) ou `UserName` (upload) | IP só aqui, nunca em telemetria |
| arquivo | nome enviado (ou final, quando aceito) | sanitizado: controles, `\|` e quebras → `_`; máx. 200 caracteres; `-` se ausente |
| sha256 | hash do conteúdo gravado/comparado | `-` quando não chegou a ser calculado (401, 413, 429, 400 de campo) |
| resultado | §2.2 | — |

Somente acréscimo; independente de `database.db`. Layout contratual em [contracts/auditoria-recebimento.md](./contracts/auditoria-recebimento.md).

### 2.4 Origem Monitorada (memória, `LimitadorTentativasToken`)

| Campo | Regra |
| --- | --- |
| IP | chave |
| falhas | horários das falhas de token na janela (máx. `TentativasTokenInvalido`) |
| bloqueada_ate | instante opcional; enquanto no futuro → 429 |

O IP em claro nunca vai para logs técnicos ou telemetria; os logs de bloqueio usam `origem_hash` (12 hex do SHA-256 do IP).

Capacidade máxima `Protecao:MaxOrigensMonitoradas` (10.000); expiradas removidas periodicamente; zera ao reciclar o processo (research R-08).

```text
livre --falha de token--> com_falhas(n) --n = 5 na janela--> bloqueada --15 min--> livre
com_falhas --janela expira--> livre
```

## 3. Serviço do Inter — diário SQLite (inalterado no esquema)

### 3.1 `entrega` (versão 4 do diário, sem migração nova)

| Coluna | Uso nesta feature |
| --- | --- |
| `hash`, `nome_output` (PK) | inalterado |
| `nome_destino` | nome enviado em `NomeArquivo` (nome do original, spec 002) |
| `estado` | `NaoEntregue` → `Entregue` somente após 201/200 |
| `tentativas` | incrementada a cada envio sem sucesso |
| `ultima_falha` | valores existentes (`Timeout`, `Conexao`, `Permissao`, `Configuracao`, `Bloqueio`, `Desconhecida`, `DestinoOcupado`) **mais** `Recusada400`, `Recusada401`, `Recusada413`, `Adiada429`, `ConteudoInvalido` `Http<código>` para 5xx (ex.: `Http500`, `Http503`; 408 registra `Timeout`) e `Recusada<código>` para qualquer outro código não listado no contrato (ex.: `Recusada404`) |
| `entregue_em`, `traceparent` | gravados na confirmação (traceparent do span `replicacao.enviar`, só no diário) |
| `registrada_em` | inalterado (alerta de pendência) |

**Transições**

```text
NaoEntregue --201/200--> Entregue --limpeza--> (arquivo sai de Output)
NaoEntregue --timeout/conexão/408/5xx--> NaoEntregue [Timeout|Conexao|Http5xx] (retry no ciclo; próximo ciclo)
NaoEntregue --409--> NaoEntregue [DestinoOcupado] (próximo ciclo)
NaoEntregue --429--> NaoEntregue [Adiada429] (após Retry-After)
NaoEntregue --400/413/ConteudoInvalido--> NaoEntregue [Recusada400|Recusada413|ConteudoInvalido] (após 60 min, por arquivo)
NaoEntregue --3xx/403/404/405/outro--> NaoEntregue [Recusada<código>] (após 60 min, por arquivo)
NaoEntregue --401--> NaoEntregue [Recusada401] (fila inteira suspensa 60 min; 1 sonda)
```

Em nenhuma transição o arquivo sai de `Output` sem `Entregue`.

### 3.2 Agenda de Reenvio (memória, `AgendaReenvio`)

| Campo | Regra |
| --- | --- |
| por entrega `(hash, nome_output)` → `proxima_tentativa` | definido por 400/413/429/`ConteudoInvalido` e pelos demais códigos `Recusada<código>` |
| `suspensao_dependencia_ate` | definido por 401; renovado quando a resposta da sonda não prova o token (429 até o `Retry-After`; 400 `FORMULARIO_INVALIDO`/`HTTPS_OBRIGATORIO` ou sem código, 3xx/403/404/405 e falhas transitórias por mais 60 min); limpo por resposta que prova o token (contracts/entrega-inter.md "Fila suspensa por 401"). Enquanto ativo, só uma entrega (a primeira pendente) é tentada por intervalo, como sonda |

Zera ao reiniciar o serviço → reinício dispara tentativa (FR-023).

## 4. Configuração (resumo)

Chaves e regras completas em [contracts/configuracao.md](./contracts/configuracao.md).

| Onde | Chaves |
| --- | --- |
| APICondominio | `InputFolder:Path`, `Autenticacao:TokenAcesso`, `Armazenamento:DiretorioDados`, `Recebimento:*`, `Protecao:*`, `Rede:ProxiesConfiaveis`, `Sessao:*`, `Senha:*`, `Resiliencia:Destino:*`, `Telemetria:OtlpEndpoint` |
| Serviço (Inter) | `APICondominio:BaseUrl`, `APICondominio:Token` (existentes), `APICondominio:IntervaloReenvioDefinitivoMinutos` (padrão no código), `Resiliencia:Replicacao:*` (existente, reaproveitada) |
| Serviço (Condomínio) | inalterado; `SharePointFolder:FolderPathCondominio` continua obrigatória |
