# Contrato: Entrega Inter → Condomínio via APICondominio (v3)

**Origem**: FR-020 a FR-026; [research.md R-10, R-11, R-16, R-17](../research.md).
**Substitui**: no modo Inter, o protocolo de escrita de `specs/002-ajustes-pastas-fluxo/contracts/replicacao.md` (passos 0–5 e a regra de destino indisponível). Fila `Output`, reconciliação, limpeza (passo 7), arquivos desconhecidos e alerta de pendência **continuam** como na v2.
**Testes de contrato**: `tests/InativacaoUsuarioInter.Tests.Contract/Replicacao/*`.

## O que é entregue

Cada arquivo da fila `{FolderPathInter}/Output` com entrega `NaoEntregue`, enviado a `POST <endereço>` conforme [api-arquivos.md](./api-arquivos.md):

| Campo | Valor |
| --- | --- |
| `NomeArquivo` | `entrega.nome_destino` (nome do original, com `.txt` ou `.json`); `nome_output` se nulo |
| `Dados` | bytes do arquivo da fila decodificados como UTF-8 (BOM descartado) |
| `TokenAcesso` | `APICondominio:Token` |

O Inter **não grava nada** em `{FolderPathCondominio}/Input`, nem como alternativa. Nenhum cabeçalho `traceparent` é enviado.

Timeouts: conexão = `Resiliencia:Replicacao:TimeoutConexaoSegundos` (15 s, `SocketsHttpHandler.ConnectTimeout`); operação = `Resiliencia:Replicacao:TimeoutOperacaoSegundos` (30 s, pipeline Polly).

## Endereço

`APICondominio:BaseUrl` (absoluta, `https`; `http://localhost` só nos ambientes `Development`/`Testing`):

| `BaseUrl` | Endereço do POST |
| --- | --- |
| `https://api.condominio.com.br` | `https://api.condominio.com.br/api/arquivos` |
| `https://host/APICondominio/` | `https://host/APICondominio/api/arquivos` |
| `https://host/api/arquivos` | usado como está |

Sonda de saúde: mesmo prefixo + `/saude` (ex.: `https://api.condominio.com.br/saude`).

## Quando

Inalterado (spec 002): no mesmo ciclo, depois de processar a `Input`, cada entrega pendente **elegível pela agenda** é tentada; o tempo gasto entra no orçamento do ciclo.

## Tratamento das respostas

| Resposta | Classe | Efeito no diário | Próxima tentativa |
| --- | --- | --- | --- |
| 201 / 200 | sucesso | `Entregue`, `nome_destino`, `entregue_em`, `traceparent` | — ; arquivo sai de `Output` (passo 7 da v2) |
| 409 | destino ocupado | `tentativas++`, `ultima_falha=DestinoOcupado` | próximo ciclo (máx. 1 por ciclo) |
| 429 | adiamento | `tentativas++`, `ultima_falha=Adiada429` | após `Retry-After` (sem o cabeçalho: `APICondominio:EsperaPadrao429Minutos`, padrão 15) |
| 400 / 413 | definitiva do arquivo | `tentativas++`, `ultima_falha=Recusada400`/`Recusada413` | após `IntervaloReenvioDefinitivoMinutos` (60) para esse arquivo |
| 401 | definitiva da dependência | `tentativas++`, `ultima_falha=Recusada401` | fila inteira suspensa 60 min; depois 1 entrega como sonda; sucesso libera as demais no mesmo ciclo |
| conteúdo não é UTF-8 válido | definitiva local | `ultima_falha=ConteudoInvalido` | após 60 min |
| timeout (conexão ou operação), conexão recusada/cortada, 5xx (inclui 503) | transitória | `tentativas++`, `ultima_falha=Timeout`/`Conexao`/`Http<código>` (ex.: `Http503`) | retry com jitter no ciclo (pipeline `api-condominio`); circuito pode abrir; próximo ciclo |

Reinício do serviço zera a agenda: toda pendência é tentada no primeiro ciclo.

Nenhuma resposta remove o arquivo de `Output` sem `Entregue` durável; nenhuma reexecuta inativação ou auditoria.

## Telemetria e logs

- Span `replicacao.enviar` (`ActivityKind.Client`): `arquivo`, `idempotency_key` (hash), `tentativa`, `resultado` (`sucesso|transitoria|definitiva`), `http.response.status_code`, `status_detalhado` (valor de `ultima_falha`).
- Log por tentativa: nome do arquivo, situação, tentativa, código HTTP, `correlacao` devolvida pela API. **Nunca** token ou conteúdo.

## Mudança no contrato de saúde (`saude.json`)

O identificador da dependência `pasta-replicacao` passa a ser **`api-condominio`** (circuito, indisponibilidade, métricas). No `saude.json` a chave continua `dependencias.replicacao` (contrato de saúde v1 inalterado). A sonda de readiness do Inter faz `GET …/saude`; 200 = disponível. O alerta `ENTREGA_PENDENTE_ACIMA_LIMITE` não muda; a ação recomendada em `docs/operacao.md` passa a ser "verificar a APICondominio (endereço, token, certificado) e a auditoria `log_recebimento.log`".

## Lado Condomínio

Inalterado: a APICondominio grava em `InputFolder:Path` = `{FolderPathCondominio}/Input` do servidor do Condomínio, com o mesmo formato de entrada da spec 001; o serviço do Condomínio processa como qualquer arquivo de entrada.
