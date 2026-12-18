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
| `InputFolder:Path` | **sim** | — | caminho absoluto; fora da pasta publicada; criada se ausente quando `InputFolder:CriarSeAusente=true` (padrão `false`), senão falha de partida |
| `InputFolder:CriarSeAusente` | não | `false` | — |
| `Autenticacao:TokenAcesso` | **sim** | — | ≥ 32 caracteres fora de `Development`/`Testing`; igual a `APICondominio:Token` do Inter |
| `Armazenamento:DiretorioDados` | não | `%ProgramData%\APICondominio` | absoluto; contém `database.db`, `Logs\`, `chaves\`; fora da pasta publicada e de `InputFolder:Path` |
| `Recebimento:TamanhoMaximoBytes` | não | `1048576` | 1 KiB a 16 MiB |
| `Recebimento:MaxConcorrencia` | não | `16` | 1–256 |
| `Recebimento:FilaMaxima` | não | `32` | 0–1024 |
| `Recebimento:LimpezaIntervaloMinutos` | não | `60` | 5–1440; intervalo da limpeza de `*.apicondominio.tmp` |
| `Recebimento:IdadeMinimaTemporarioMinutos` | não | `60` | 5–1440; só temporários mais velhos que isso são removidos |
| `Recebimento:RetryAfterSobrecargaSegundos` | não | `5` | 1–300; `Retry-After` do 503 `SOBRECARGA` |
| `Armazenamento:SqliteBusyTimeoutMs` | não | `5000` | 100–60000; `PRAGMA busy_timeout` da base de usuários |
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
| `Resiliencia:Destino:TimeoutOperacaoSegundos` | não | `30` | 1–300 |
| `Resiliencia:Destino:Circuito:*` | não | `TaxaFalha 0.5`, `JanelaSegundos 30`, `MinimoChamadas 3`, `PausaSegundos 60` | mesmo formato do serviço |
| `Telemetria:OtlpEndpoint` | não | vazio | vazio = sem exportação; instrumentação sempre ativa |

Validação na partida (`ValidateOnStart`); mensagens citam a chave e a regra, **nunca o valor** de `Autenticacao:TokenAcesso`. O `ToString()` de qualquer objeto de configuração omite o token.

### IIS (`web.config` gerado na publicação)

- `hostingModel="inprocess"`; `requestFiltering/requestLimits@maxAllowedContentLength` = 4194304 (acima do limite da aplicação, para que ela responda 413 — R-05).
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
