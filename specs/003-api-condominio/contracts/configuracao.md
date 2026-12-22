# Contrato: Configuração — APICondominio e serviço do Inter

**Origem**: FR-020, FR-027 a FR-030; [research.md R-02, R-05, R-08, R-15, R-16](../research.md).
**Testes de contrato**: `tests/APICondominio.Tests/Contract/Configuracao*`, `tests/InativacaoUsuarioInter.Tests.Contract/Configuracao/*`.

## 1. APICondominio

### Fontes (em ordem; a última vence)

1. `appsettings.json` publicado — **só placeholders e padrões**, sem segredo.
2. `appsettings.{Ambiente}.json` (`Development` nunca é publicado).
3. Arquivo externo `%ProgramData%\APICondominio\appsettings.Local.json` (caminho alterável por `APICONDOMINIO_CONFIG`), opcional, fora da pasta do site.
4. Variáveis de ambiente com prefixo `APICONDOMINIO_` (`__` como separador).

### Chaves

| Chave | Obrigatória | Padrão | Regra |
| --- | --- | --- | --- |
| `InputFolder:Path` | **sim** | — | caminho absoluto; fora da pasta publicada (content root e web root, validado na partida); criada se ausente quando `InputFolder:CriarSeAusente=true` (padrão `false`), senão falha de partida. A consulta e a criação têm prazo na partida, `Resiliencia:Destino:TimeoutOperacaoSegundos`; esgotado, a partida falha citando a chave, sem o caminho (T124) |
| `InputFolder:CriarSeAusente` | não | `false` | — |
| `Autenticacao:TokenAcesso` | **sim** | — | ≥ 32 caracteres fora de `Development`/`Testing`; igual a `APICondominio:Token` do Inter |
| `Armazenamento:DiretorioDados` | não | `%ProgramData%\APICondominio` | absoluto; contém `database.db`, `Logs\`, `chaves\`; fora da pasta publicada (content root e web root) e sem contenção com `InputFolder:Path` em nenhum sentido (validado na partida) |
| `Recebimento:TamanhoMaximoBytes` | não | `1048576` | 1 KiB a 16 MiB (o `web.config` não limita o tamanho; o 413 é sempre da aplicação, com auditoria — R-05) |
| `Recebimento:MaxConcorrencia` | não | `16` | 1–256 |
| `Recebimento:FilaMaxima` | não | `32` | 0–1024 |
| `Recebimento:LimpezaIntervaloMinutos` | não | `60` | 5–1440; intervalo da limpeza de `*.apicondominio.tmp` |
| `Recebimento:IdadeMinimaTemporarioMinutos` | não | `60` | 5–1440; só temporários mais velhos que isso são removidos |
| `Recebimento:RetryAfterSobrecargaSegundos` | não | `5` | 1–300; `Retry-After` do 503 `SOBRECARGA` |
| `Recebimento:TimeoutRecepcaoSegundos` | não | `20` | 1–300; prazo da espera por uma vaga e, em separado, da leitura do corpo da requisição (integração e formulários das páginas). Esgotado: 503 `SOBRECARGA` na integração. Deve ficar abaixo do timeout de envio do Inter (`Resiliencia:Replicacao:TimeoutOperacaoSegundos`, 30); ao aumentar `TamanhoMaximoBytes`, considere a velocidade do link (T123) |
| `Armazenamento:SqliteBusyTimeoutMs` | não | `5000` | 100–60000; prazo de cada acesso à base de usuários, bloqueada por outro programa (T128) ou num volume parado (T134), inclusive a espera por uma vaga. Arredondado para cima em segundos inteiros (o provedor só aceita segundos). Esgotado: página `/Erro` com a correlação |
| `Armazenamento:TimeoutMigracaoSegundos` | não | `60` | 1–600; prazo da preparação da base na partida (espera por outra partida, migrações e usuário inicial) e do comando `gerar-base-recuperacao`, com todo o acesso a `--saida` (T135). Esgotado, a partida falha citando a chave e a causa, sem o caminho; o comando termina com código 1. Mantenha abaixo do `startupTimeLimit` do IIS (120 s por padrão) (T127) |
| `Armazenamento:TimeoutAuditoriaSegundos` | não | `5` | 1–60; prazo de cada linha de auditoria, somando a espera na fila e a gravação. Esgotado: 500 `AUDITORIA_INDISPONIVEL` no aceite; a recusa mantém a resposta (T129) |
| `Armazenamento:FilaMaximaAuditoria` | não | `1024` | 1–10000; linhas esperando a gravação em andamento. Com a fila cheia, o efeito é o mesmo do prazo esgotado, sem espera (T129) |
| `Armazenamento:MaxAcessosBase` | não | `16` | 1–256; acessos simultâneos à base de usuários. Um acesso preso num volume parado conserva a vaga até terminar: é também o teto de threads presas (T134) |
| `Armazenamento:FilaMaximaBase` | não | `256` | 0–10000; acessos esperando uma vaga. Com a fila cheia, o efeito é o mesmo do prazo esgotado, sem espera (T134) |
| `Protecao:TentativasTokenInvalido` | não | `5` | 1–100 |
| `Protecao:JanelaMinutos` | não | `15` | 1–1440 |
| `Protecao:BloqueioMinutos` | não | `15` | 1–1440 |
| `Protecao:MaxOrigensMonitoradas` | não | `10000` | 100–1.000.000 |
| `Rede:ProxiesConfiaveis` | não | `[]` | lista de IPs; vazia = ignora `X-Forwarded-For` |
| `Sessao:ExpiracaoMinutos` | não | `30` | 5–480, deslizante |
| `Senha:TamanhoMinimo` | não | `8` | ≥ 8 |
| `Senha:BloqueioTentativas` / `Senha:BloqueioMinutos` | não | `5` / `15` | — |
| `Resiliencia:Destino:MaxTentativas` | não | `3` | 0–10 |
| `Resiliencia:Destino:AtrasoBaseMs` / `AtrasoMaximoMs` | não | `200` / `2000` | — |
| `Resiliencia:Destino:TimeoutOperacaoSegundos` | não | `30` | 1–300; prazo de cada tentativa de gravação, de cada execução da limpeza de temporários e de cada preparação de pasta na partida |
| `Resiliencia:Destino:Circuito:*` | não | `TaxaFalha 0.5`, `JanelaSegundos 30`, `MinimoChamadas 3`, `PausaSegundos 60` | mesmo formato do serviço |
| `Saude:TimeoutSegundos` | não | `5` | 1–60; prazo das consultas a `InputFolder:Path` (T118) e a `Armazenamento:DiretorioDados` (T133) em `/saude` e `/saude/detalhe`, feitas ao mesmo tempo; esgotado, o item é informado como indisponível. A consulta à base em `/saude/detalhe` segue `Armazenamento:SqliteBusyTimeoutMs` |
| `Desligamento:TimeoutSegundos` | não | `60` | 1–590 e pelo menos `Recebimento:TimeoutRecepcaoSegundos` + `Resiliencia:Destino:TimeoutOperacaoSegundos` + `Armazenamento:TimeoutAuditoriaSegundos` (55 com os padrões); prazo para concluir as requisições em andamento quando a aplicação para. O que passar dele é abandonado, sem arquivo parcial no destino, e o cliente reenvia. Precisa ser menor que o `shutdownTimeLimit` do `web.config` (T132) |
| `Telemetria:OtlpEndpoint` | não | vazio | vazio = sem exportação; instrumentação sempre ativa |

Validação na partida (`ValidateOnStart`); mensagens citam a chave e a regra, **nunca o valor** de `Autenticacao:TokenAcesso`. O `ToString()` de qualquer objeto de configuração omite o token.

### IIS (`web.config` gerado na publicação)

- `hostingModel="inprocess"`; `requestFiltering/requestLimits@maxAllowedContentLength` = 4294967295 (máximo do IIS: o limite efetivo é o da aplicação, que responde 413 com auditoria — R-05, T098).
- `aspNetCore@shutdownTimeLimit` = 75 s: maior que `Desligamento:TimeoutSegundos` (60) e menor que o limite de desligamento do pool (`processModel.shutdownTimeLimit`, 90 s por padrão). O padrão do módulo é 10 s e cortaria um envio em andamento. Ao aumentar a chave, aumente também os outros dois, mantendo essa ordem; o máximo do módulo é 600 s (T132).
- Pool: "No Managed Code", máx. 1 processo, `disallowOverlappingRotation=true`, identidade com: leitura na pasta do site; leitura/escrita em `Armazenamento:DiretorioDados`; escrita, renomeação e exclusão de `*.apicondominio.tmp` em `InputFolder:Path`.

## 2. Serviço de monitoramento

### Chaves alteradas

| Chave | Inter | Condomínio |
| --- | --- | --- |
| `APICondominio:BaseUrl` | **obrigatória**; URL absoluta `https` (`http://localhost` só em `Development`/`Testing`) | ignorada |
| `APICondominio:Token` | **obrigatória**, não vazia | ignorada |
| `APICondominio:IntervaloReenvioDefinitivoMinutos` | opcional, padrão `60` (5–1440) | ignorada |
| `APICondominio:EsperaPadrao429Minutos` | opcional, padrão `15` (1–1440); usada quando o 429 vem sem `Retry-After` | ignorada |
| `Resiliencia:Replicacao:TimeoutConexaoSegundos` | reaproveitada como `ConnectTimeout` do cliente HTTP (padrão 15) | não usada |
| `SharePointFolder:FolderPathCondominio` | **não usada** (pode existir; é ignorada) | obrigatória (raiz própria) |
| `SharePointFolder:FolderPathInter` | obrigatória | ignorada |
| `Resiliencia:Replicacao:*` | reaproveitada pelo pipeline `api-condominio` | não usada |

### Restrição

O arquivo `src/InativacaoUsuarioInter.Service/appsettings.json` **não é alterado** (FR-028). As chaves novas com padrão no código e o modelo completo ficam em `appsettings.example.json` e em `docs/operacao.md`. Um teste de contrato confere que o SHA-256 do `appsettings.json` continua `674a6bd2da78aff82fffccae9b2108c8c953d5f406a370926594ec5a71b60bc5` (CA-22). O arquivo é ignorado pelo Git, então o hash é a prova.
