# Contrato: Interface web da APICondominio

**Origem**: FR-011 a FR-019; SDD RF-02, RF-04, RF-05; [research.md R-03](../research.md).
**Testes**: `tests/APICondominio.Tests/Contract/InterfaceWebContratoTests.cs`, `tests/APICondominio.Tests/Integration/IdentidadeTests.cs`, `tests/APICondominio.Tests/Integration/UploadTests.cs` e `tests/APICondominio.Tests/Integration/AbortoClienteTests.cs`.

Razor Pages em português, layout responsivo (uma coluna em telas estreitas), sem JavaScript obrigatório. Todas as páginas por HTTPS; HSTS habilitado.

## Páginas

| Rota | Acesso | Conteúdo | Ações |
| --- | --- | --- | --- |
| `/Login` | anônimo | campos **Usuário**, **Senha**; botão **Entrar**; texto "Esqueceu a senha? Solicite a redefinição à Rocket-Tec." | POST: sucesso → `/TrocarSenha` se troca obrigatória, senão `/` ; falha → "Usuário ou senha inválidos." (mesma mensagem para usuário inexistente, senha errada e conta bloqueada) |
| `/TrocarSenha` | autenticado | **Senha atual**, **Nova senha**, **Confirmação**; regras da política exibidas | POST: sucesso → `/` com aviso "Senha alterada."; erros: confirmação divergente, política, reuso da senha inicial, senha atual incorreta |
| `/` (Upload) | autenticado **e** sem troca pendente | campo arquivo (`accept=".txt,.json"`), nome do arquivo selecionado, botão **Enviar arquivo**, resultado da última operação, link **Sair** | POST `multipart/form-data`: um arquivo; resultado conforme tabela abaixo |
| `/Sair` | autenticado | — | POST: encerra a sessão → `/Login` |
| `/saude/detalhe` | autenticado sem troca pendente | estado das dependências | — |
| `/Erro` | anônimo | mensagem genérica, `correlacao`; aparece mesmo que a sessão não possa ser conferida (base de usuários bloqueada, T128, ou num volume parado, T134), dentro do prazo de cada acesso à base | — |

Regras gerais:
- Não autenticado em página protegida → redireciona a `/Login` (sem gravação). POST de upload sem sessão → redireciona/401, nunca grava.
- Com `TrocaSenhaObrigatoria=true`, qualquer página protegida exceto `/TrocarSenha` e `/Sair` → redireciona a `/TrocarSenha`.
- Todos os POST com token antiforgery; sem token (ou POST sem conteúdo de formulário) → 400, sem efeito no destino. No upload autenticado, a tentativa é auditada em melhor esforço: `upload | usuario=<u> | arquivo=- | sha256=- | resultado=INVALIDO` (T101).
- Exceção no upload: quando o formulário não pode ser lido por ser grande demais ou ilegível (erro de disco do próprio servidor não conta: segue como exceção, T121), o token antiforgery também não pode ser lido. Nesse caso nada é gravado no destino, a tentativa é auditada (`GRANDE_DEMAIS` ou `INVALIDO`, motivo "formulário inválido") e a página responde 200 com a mensagem correspondente. A sessão autenticada (cookie `SameSite=Strict`) continua exigida; sem efeito no destino, a regra "sem token → 400" se mantém para todo formulário legível (T082, T113).
- Upload que termina em exceção inesperada (cliente desistiu, falha imprevista) grava em melhor esforço `upload | usuario=<u> | arquivo=<nome ou -> | sha256=- | resultado=FALHA` antes do tratamento global de erro (T100). O código mostrado na página `/Erro` é o TraceId do span `recebimento.upload` (T120).
- Não existe página de cadastro, recuperação de senha, listagem ou download de arquivos, nem ação de restauração da base.

## Resultado do upload (mensagens)

| Resultado | Mensagem exibida |
| --- | --- |
| `CRIADO` | "Arquivo `<nome>` recebido com sucesso." |
| `IDENTICO` | "O arquivo `<nome>` já havia sido recebido com o mesmo conteúdo." |
| `CONFLITO` | "Já existe um arquivo `<nome>` com conteúdo diferente aguardando processamento. Renomeie o arquivo ou aguarde." |
| `INVALIDO` | "Arquivo inválido: <motivo>" — motivos: extensão não permitida (somente .txt e .json), nome inválido, arquivo vazio, nenhum arquivo selecionado, formulário inválido |
| `GRANDE_DEMAIS` | "Arquivo maior que o limite de <N> KB." |
| `INDISPONIVEL` / `FALHA` | "Não foi possível gravar o arquivo agora. Tente novamente; se persistir, contate o suporte (código <correlacao>)." Inclui o envio que não chega em `Recebimento:TimeoutRecepcaoSegundos` (T123) |

O upload usa o mesmo `GravadorDestino` e a mesma auditoria da integração (canal `upload`, `usuario=<UserName>`), grava os bytes sem conversão e mantém nome e extensão.

## Sessão

Cookie `HttpOnly`, `Secure`, `SameSite=Strict`, expiração deslizante `Sessao:ExpiracaoMinutos` (30). Carimbo de segurança validado a cada requisição: troca de senha ou restauração da base derrubam sessões anteriores imediatamente. Login: 5 falhas → conta bloqueada por 15 min.
