# Contrato: Recebimento de arquivos por integração — `POST /api/arquivos`

**Origem**: FR-001 a FR-010, FR-002a, FR-031/FR-032; SDD RF-01; [research.md R-04 a R-08](../research.md).
**Testes de contrato**: `tests/APICondominio.Tests/Contract/ApiArquivos*` (servidor) e `tests/InativacaoUsuarioInter.Tests.Contract/Replicacao/*` (cliente, contra a API real).

## Requisição

```http
POST /api/arquivos HTTP/1.1
Host: <servidor>
Content-Type: multipart/form-data; boundary=...
```

| Campo | Obrigatório | Regras |
| --- | --- | --- |
| `NomeArquivo` | sim | ver "Nome do arquivo" |
| `Dados` | sim | texto não vazio; tamanho em bytes UTF-8 ≤ `Recebimento:TamanhoMaximoBytes` (padrão 1.048.576) |
| `TokenAcesso` | sim | comparado em tempo constante com `Autenticacao:TokenAcesso` |

- Nomes dos campos com essa grafia exata (o leitor de formulário não diferencia maiúsculas, mas o cliente MUST enviá-los assim).
- `application/x-www-form-urlencoded` também é aceito; qualquer outro `Content-Type` → 400 `FORMULARIO_INVALIDO`.
- Somente HTTPS. Requisição recebida por HTTP simples → 400 `HTTPS_OBRIGATORIO` sem ler o formulário (o site não deve ter vínculo HTTP; isto é defesa adicional).
- Sem cookie, sem sessão, sem antiforgery. Token nunca em URL ou cabeçalho.

### Nome do arquivo

1. Recusado (400 `NOME_INVALIDO`) se: vazio/só espaços; > 200 caracteres; contém `/`, `\`, `:`, `..` como caminho, caractere inválido de nome de arquivo ou de controle; termina em `.` ou espaço; começa com `.`; base reservada do Windows (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`); extensão `.tmp`.
2. Extensão (sem diferenciar maiúsculas):
   - sem extensão → acrescenta `.txt` (`movimento_002` → `movimento_002.txt`);
   - `.txt` ou `.json` → mantida como enviada (`ARQ.TXT` → `ARQ.TXT`; nunca `.txt.txt`);
   - outra → 400 `EXTENSAO_NAO_ACEITA` (inclui `movimento.2026`).

## Ordem de processamento

| # | Etapa | Falha → resposta |
| --- | --- | --- |
| 1 | HTTPS | 400 `HTTPS_OBRIGATORIO` |
| 2 | Origem bloqueada? (antes de ler o corpo) | 429 `ORIGEM_BLOQUEADA` + `Retry-After` |
| 3 | Capacidade (`MaxConcorrencia` 16 em execução, `FilaMaxima` 32) | 503 `SOBRECARGA` + `Retry-After` = `Recebimento:RetryAfterSobrecargaSegundos` (5) |
| 4 | Leitura do formulário com limite (corpo ≤ limite + 64 KiB) | 413 `LIMITE_EXCEDIDO`; 400 `FORMULARIO_INVALIDO` |
| 5 | `TokenAcesso` presente e igual | 401 `TOKEN_INVALIDO` (conta falha para a origem) |
| 6 | `NomeArquivo` e `Dados` presentes; `Dados` não vazio e ≤ limite; nome válido | 400 `CAMPO_AUSENTE` / `DADOS_VAZIOS` / `NOME_INVALIDO` / `EXTENSAO_NAO_ACEITA`; 413 `LIMITE_EXCEDIDO` |
| 7 | Gravação atômica (R-06) | 409 `CONFLITO`; 503 `DESTINO_INDISPONIVEL`; 500 `ERRO_INTERNO` |
| 8 | Linha de auditoria (toda tentativa, inclusive recusas) | em sucesso: 500 `AUDITORIA_INDISPONIVEL` |
| 9 | Resposta | 201 `CRIADO` ou 200 `IDENTICO` |

Nenhuma etapa anterior à 7 cria qualquer arquivo na pasta de destino.

## Respostas

`Content-Type: application/json; charset=utf-8`, corpo sempre neste formato:

```json
{
  "resultado": "CRIADO",
  "codigo": null,
  "arquivo": "movimento_001.txt",
  "mensagem": "Arquivo recebido.",
  "correlacao": "4bf92f3577b34da6a3ce929d0e0e4736"
}
```

| HTTP | `resultado` | `codigo` | `arquivo` | Observação |
| --- | --- | --- | --- | --- |
| 201 | `CRIADO` | `null` | nome final | arquivo novo visível |
| 200 | `IDENTICO` | `null` | nome final | já existia com o mesmo conteúdo; nada gravado |
| 400 | `INVALIDO` | ver tabela acima | `null` | nada gravado |
| 401 | `NAO_AUTORIZADO` | `TOKEN_INVALIDO` | `null` | mesma mensagem para token ausente ou errado |
| 409 | `CONFLITO` | `CONFLITO` | nome final | original preservado |
| 413 | `GRANDE_DEMAIS` | `LIMITE_EXCEDIDO` | `null` | — |
| 429 | `BLOQUEADO` | `ORIGEM_BLOQUEADA` | `null` | cabeçalho `Retry-After: <segundos>` |
| 500 | `FALHA` | `ERRO_INTERNO` / `AUDITORIA_INDISPONIVEL` | `null` | sem detalhe de exceção |
| 503 | `INDISPONIVEL` | `DESTINO_INDISPONIVEL` / `SOBRECARGA` | `null` | `Retry-After` quando `SOBRECARGA` |

O corpo MUST NOT conter caminho físico, token, conteúdo, pilha de exceção ou nome de classe. `mensagem` é texto fixo por código, em português.

## Garantias

- **Atomicidade**: o consumidor vê o arquivo completo ou não o vê; temporários usam `<guid>.apicondominio.tmp`.
- **Idempotência**: repetir a mesma requisição (nome + `Dados`) devolve 200 enquanto o arquivo existir no destino.
- **Concorrência**: N requisições simultâneas com o mesmo nome → exatamente uma 201; as demais 200 (mesmo conteúdo) ou 409 (conteúdo diferente).
- **Sem sobrescrita**: nunca.

## Saúde

| Método e rota | Autenticação | Resposta |
| --- | --- | --- |
| `GET /saude` | anônima | 200 `{"status":"ok"}` ou 503 `{"status":"indisponivel"}` — sem detalhes; usado pela sonda do Inter |
| `GET /saude/detalhe` | sessão da interface web (senha já trocada) | página com estado do destino, da base de usuários, da auditoria e do circuito `destino` |

## Exemplo (dados fictícios)

```bash
curl -X POST "https://servidor.exemplo/api/arquivos" \
  --form-string "NomeArquivo=movimento_001.txt" \
  --form-string "Dados=12345678901,1,Maria Eduarda" \
  --form-string "TokenAcesso=TOKEN_CONFIGURADO"
```
