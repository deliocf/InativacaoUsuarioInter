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
| 401 | definitiva da dependência | `tentativas++`, `ultima_falha=Recusada401` | fila inteira suspensa 60 min; depois 1 entrega como sonda; resposta que prova o token libera as demais no mesmo ciclo (ver "Fila suspensa por 401") |
| conteúdo não é UTF-8 válido | definitiva local | `ultima_falha=ConteudoInvalido` | após 60 min |
| timeout (conexão ou operação), 408, conexão recusada/cortada, 5xx (inclui 503) | transitória | `tentativas++`, `ultima_falha=Timeout`/`Conexao`/`Http<código>` (ex.: `Http503`; 408 registra `Timeout`) | retry com jitter no ciclo (pipeline `api-condominio`); circuito pode abrir; próximo ciclo |
| qualquer outro código não listado (3xx sem redirecionamento automático, 403, 404 por endereço errado, 405...) | definitiva do arquivo | `tentativas++`, `ultima_falha=Recusada<código>` (ex.: `Recusada404`) | após `IntervaloReenvioDefinitivoMinutos` (60) para esse arquivo; só o 401 suspende a fila inteira |

### Fila suspensa por 401 (T097, T103)

O `codigo` do corpo da resposta diz em que etapa a API recusou a requisição. Com a fila suspensa, a resposta da sonda decide:

| Resposta da sonda | Prova o token? | Efeito na fila |
| --- | --- | --- |
| 201/200, 409, 400 `CAMPO_AUSENTE`/`DADOS_VAZIOS`/`NOME_INVALIDO`/`EXTENSAO_NAO_ACEITA`, 413 `LIMITE_EXCEDIDO` | sim | liberada; as demais vão no mesmo ciclo (o arquivo da sonda segue sua própria regra da tabela acima) |
| 401 | — (recusado) | suspensa por mais 60 min |
| 429 | não | continua suspensa até o `Retry-After` (ou a espera padrão); nenhuma outra entrega é tentada no ciclo |
| 400 `FORMULARIO_INVALIDO`/`HTTPS_OBRIGATORIO` ou sem `codigo`, 3xx, 403, 404, 405 | não | continua suspensa por mais 60 min; nenhuma outra entrega é tentada no ciclo; o arquivo da sonda é reagendado |
| conteúdo não é UTF-8 válido (nada enviado) | não testado | a próxima entrega elegível assume como sonda no mesmo ciclo |
| transitória (timeout, conexão, 408, 5xx, circuito aberto) | não | a sonda segue no retry do pipeline; ao final, a fila continua suspensa por mais 60 min, sem nova sonda nesse intervalo (T112) |

Depois de uma resposta que não prova o token, a mesma entrega volta a ser a sonda no intervalo seguinte (é a primeira pendente elegível; o reagendamento do arquivo vence junto com a suspensão). As causas anteriores ao token conhecidas (formulário recusado, HTTPS, endereço, método, 429 por origem) valem para qualquer requisição, então trocar de sonda não mudaria o resultado (T114).

O 413 da leitura do formulário traz o mesmo `LIMITE_EXCEDIDO` da etapa de campos e não pode ser distinguido pelo Inter: ele conta como prova. Se o token ainda estiver errado, o custo é um único 401, que suspende a fila de novo; o contrário (manter a suspensão) poderia travar a fila atrás de um arquivo sempre grande demais.

Reinício do serviço zera a agenda: toda pendência é tentada no primeiro ciclo.

Nenhuma resposta remove o arquivo de `Output` sem `Entregue` durável; nenhuma reexecuta inativação ou auditoria.

## Telemetria e logs

- Span `replicacao.enviar` (`ActivityKind.Client`): `arquivo`, `idempotency_key` (hash), `tentativa`, `resultado` (`sucesso|transitoria|definitiva`; 409 e 429 são `transitoria`, 400/401/413/outros códigos e conteúdo inválido são `definitiva`), `http.response.status_code`, `resultado.detalhe` (valor de `ultima_falha`).
- Log por tentativa: nome do arquivo, situação, tentativa, código HTTP, `correlacao` devolvida pela API. Cada requisição HTTP (inclusive as retentativas do pipeline dentro do ciclo) também gera uma linha "Requisição N da entrega de …" com os mesmos campos. **Nunca** token ou conteúdo.

## Mudança no contrato de saúde (`saude.json`)

O identificador da dependência `pasta-replicacao` passa a ser **`api-condominio`** (circuito, indisponibilidade, métricas). No `saude.json` a chave continua `dependencias.replicacao` (contrato de saúde v1 inalterado). A sonda de readiness do Inter faz `GET …/saude`; 200 = disponível. O alerta `ENTREGA_PENDENTE_ACIMA_LIMITE` não muda; a ação recomendada em `docs/operacao.md` passa a ser "verificar a APICondominio (endereço, token, certificado) e a auditoria `log_recebimento.log`".

## Lado Condomínio

Inalterado: a APICondominio grava em `InputFolder:Path` = `{FolderPathCondominio}/Input` do servidor do Condomínio, com o mesmo formato de entrada da spec 001; o serviço do Condomínio processa como qualquer arquivo de entrada.
