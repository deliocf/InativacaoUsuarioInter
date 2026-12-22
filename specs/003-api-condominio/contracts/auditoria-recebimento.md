# Contrato: Auditoria de recebimentos — `log_recebimento.log`

**Origem**: FR-031, FR-032; [research.md R-09](../research.md).
**Teste de contrato**: `tests/APICondominio.Tests/Contract/Auditoria*`.

## Local

`<Armazenamento:DiretorioDados>\Logs\log_recebimento.log` (padrão `%ProgramData%\APICondominio\Logs\log_recebimento.log`). Fora da pasta publicada e de `InputFolder:Path`. Criado na primeira gravação.

## Layout

Uma linha por tentativa de recebimento (integração ou upload), UTF-8 sem BOM, terminada em `\r\n`, campos separados por ` | `:

```text
<data-hora> | <canal> | <ator> | arquivo=<nome> | sha256=<hash> | resultado=<RESULTADO>
```

| Campo | Formato |
| --- | --- |
| `<data-hora>` | ISO 8601 com fuso do servidor, precisão de segundos: `2026-12-18T10:30:00-03:00` |
| `<canal>` | `integracao` \| `upload` |
| `<ator>` | `origem=<IP>` (integração) \| `usuario=<UserName>` (upload) |
| `arquivo=` | nome final quando aceito; senão o nome enviado, sanitizado (controles, `\|`, CR/LF → `_`; máx. 200); `-` se ausente |
| `sha256=` | 64 hex minúsculos do conteúdo gravado ou comparado; `-` quando não calculado |
| `resultado=` | `CRIADO` \| `IDENTICO` \| `CONFLITO` \| `INVALIDO` \| `NAO_AUTORIZADO` \| `BLOQUEADO` \| `GRANDE_DEMAIS` \| `FALHA` \| `INDISPONIVEL` |

Linhas além das respostas comuns:

- **Início de bloqueio**: quando a 5ª falha de token da origem inicia o bloqueio, logo depois da linha `NAO_AUTORIZADO` dessa requisição vem uma linha `arquivo=- | sha256=- | resultado=BLOQUEADO` com o IP da origem (FR-002a, R-08). As requisições recebidas durante o bloqueio também geram linhas `BLOQUEADO`; nas que já estavam abertas quando ele começou, o formulário foi lido e a linha traz o nome enviado em `arquivo=` (T119).
- **Corpo lento ou espera por vaga além do prazo** (`Recebimento:TimeoutRecepcaoSegundos`, T123): uma linha `resultado=INDISPONIVEL`, com `arquivo=-`, porque o formulário não chegou a ser lido.
- **Tentativa interrompida**: requisição abortada pelo cliente ou falha inesperada no recebimento (inclusive conexão derrubada durante a leitura e erro de disco do servidor, T121) gera, em melhor esforço, uma linha `resultado=FALHA` (com `arquivo=-` se o nome ainda não era conhecido); a resposta continua 500 `ERRO_INTERNO` quando ainda pode ser enviada (FR-031).

Exemplos (fictícios):

```text
2026-12-18T10:30:00-03:00 | integracao | origem=203.0.113.10 | arquivo=movimento_001.txt | sha256=9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08 | resultado=CRIADO
2026-12-18T10:31:12-03:00 | integracao | origem=198.51.100.7 | arquivo=- | sha256=- | resultado=NAO_AUTORIZADO
2026-12-18T10:40:05-03:00 | upload | usuario=Admin | arquivo=lista.json | sha256=2c26b46b68ffc68ff99b453c1d30413413422d706483bfa0f98a5e886266e7ae | resultado=CRIADO
```

## Regras

- Somente acréscimo; a aplicação nunca trunca, reescreve ou rotaciona o arquivo.
- Nunca contém token, senha ou conteúdo de arquivo.
- Recebimento aceito (`CRIADO`/`IDENTICO`): a linha é gravada e descarregada **antes** da resposta; falha → resposta 500 `AUDITORIA_INDISPONIVEL` (o reenvio gera `IDENTICO`).
- A fila tem teto (`Armazenamento:FilaMaximaAuditoria`) e cada linha tem prazo (`Armazenamento:TimeoutAuditoriaSegundos`). Fila cheia ou prazo esgotado conta como falha de gravação (T129).
- Quem desiste na fila não grava nada. Uma gravação já iniciada nunca é interrompida: se o disco voltar, a linha sai inteira, mesmo que a resposta já tenha sido 500. Por isso um arquivo pode ter a linha `CRIADO` de um envio respondido com 500 e, depois, a `IDENTICO` do reenvio.
- Recusas: a linha é gravada com o melhor esforço; falha ao gravá-la vai para o log técnico e não altera a resposta da recusa.
- Linhas nunca se misturam (um escritor por processo, uma gravação por linha; pool sem sobreposição — R-01).
- Independente de `database.db`: a restauração da base não afeta a auditoria.
- Leitura pela operação: abrir com qualquer editor; o arquivo é compartilhado para leitura.
