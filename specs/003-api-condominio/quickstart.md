# Quickstart: validar a APICondominio e a entrega do Inter

**Feature**: [spec.md](./spec.md) | **Contratos**: [api-arquivos](./contracts/api-arquivos.md), [entrega-inter](./contracts/entrega-inter.md), [auditoria-recebimento](./contracts/auditoria-recebimento.md), [configuracao](./contracts/configuracao.md), [interface-web](./contracts/interface-web.md)

Guia de validação de ponta a ponta. Todos os valores são fictícios; não use o token ou as senhas daqui em produção.

## 1. Pré-requisitos

- SDK .NET 10 (`global.json`), Docker (testes do serviço com SQL Server em container), Git.
- Para o roteiro em IIS (seção 6): Windows Server com IIS, ASP.NET Core Hosting Bundle .NET 10 e um certificado HTTPS.

## 2. Testes automatizados

```powershell
dotnet build src/InativacaoUsuarioInter.Service.slnx -warnaserror
dotnet test --solution src/InativacaoUsuarioInter.Service.slnx
```

Esperado: todas as suítes verdes —
- `APICondominio.Tests` (Unit, Contract, Integration, InjecaoFalhas): CA-01 a CA-15, CA-20, CA-23, CA-24;
- `InativacaoUsuarioInter.Tests.*`: CA-16 a CA-19, CA-21 (regressão 001/002 inclusive Condomínio) e CA-22 (hash do `appsettings.json` inalterado).

```powershell
# CA-22: o arquivo é ignorado pelo Git (.gitignore), então a prova é o hash registrado antes da feature
(Get-FileHash src/InativacaoUsuarioInter.Service/appsettings.json -Algorithm SHA256).Hash -eq '674A6BD2DA78AFF82FFFCCAE9B2108C8C953D5F406A370926594EC5A71B60BC5'   # True
```

## 3. APICondominio local

Crie fora do repositório `C:\Temp\apicond\appsettings.Local.json`:

```json
{
  "InputFolder": { "Path": "C:\\Temp\\apicond\\Input", "CriarSeAusente": true },
  "Autenticacao": { "TokenAcesso": "token-de-desenvolvimento-com-32-caracteres!" },
  "Armazenamento": { "DiretorioDados": "C:\\Temp\\apicond\\dados" }
}
```

```powershell
$env:APICONDOMINIO_CONFIG = "C:\Temp\apicond\appsettings.Local.json"
dotnet run --project src/APICondominio --launch-profile https
```

Esperado: partida sem erro; `C:\Temp\apicond\dados\database.db` criado com o usuário `Admin`.

## 4. Integração por `curl` (Git Bash; `-k` só para certificado de desenvolvimento)

| # | Comando (resumo) | Esperado |
| --- | --- | --- |
| 1 | `curl -k -X POST https://localhost:<porta>/api/arquivos --form-string "NomeArquivo=movimento_001" --form-string "Dados=12345678901,1,Maria Eduarda" --form-string "TokenAcesso=<token>"` | 201 `CRIADO`; `Input\movimento_001.txt` com o conteúdo exato (CA-01, CA-02) |
| 2 | repetir o #1 | 200 `IDENTICO`; nenhum arquivo novo (CA-07) |
| 3 | #1 com outro `Dados` | 409 `CONFLITO`; original intacto (CA-08) |
| 4 | `NomeArquivo=lista.json`, `Dados=[{"cpf":"12345678901","id_responsavel":"1","nome_responsavel":"Maria"}]` | 201; `Input\lista.json` |
| 5 | `NomeArquivo=..\fora.txt` / `NomeArquivo=a.exe` | 400 `NOME_INVALIDO` / `EXTENSAO_NAO_ACEITA`; nada gravado (CA-04) |
| 6 | sem `TokenAcesso` ou token errado | 401; nada gravado (CA-03) |
| 7 | 6 vezes token errado em sequência | 5× 401, 6ª 429 com `Retry-After` (SC-006a) |
| 8 | `Dados` com 1,1 MiB | 413 `LIMITE_EXCEDIDO` (CA-05) |

Depois de cada comando, confira `C:\Temp\apicond\dados\Logs\log_recebimento.log`: uma linha por tentativa, sem token nem conteúdo (SC-007a, CA-23).

## 5. Interface web

1. Abrir `https://localhost:<porta>/` → redireciona a `/Login` (CA-09).
2. Entrar com `Admin` e a senha inicial do SDD → `/TrocarSenha`; tentar abrir `/` → volta a `/TrocarSenha` (CA-11).
3. Trocar a senha (tentar antes a própria senha inicial → recusada) → `/`.
4. Enviar `lista2.txt` e `lista2.json` → mensagem de sucesso; bytes idênticos em `Input` (CA-13). Enviar `x.exe` → recusado (CA-14).
5. **Sair**; parar e iniciar a aplicação; entrar com a nova senha → funciona; seed não redefiniu (CA-12).

## 6. Recuperação (CA-15)

```powershell
dotnet src/APICondominio/bin/Debug/net10.0/APICondominio.dll gerar-base-recuperacao --saida C:\Temp\apicond\recuperacao.db
```

Com uma sessão aberta no navegador: parar a aplicação → copiar `dados\database.db` para `database.db.bak-<data>` → substituir pela `recuperacao.db` → iniciar. Esperado: a sessão aberta é derrubada; login com a senha inicial exige troca. Roteiro completo para IIS em `docs/apicondominio/recuperacao.md`.

## 7. Inter → APICondominio

Em `src/InativacaoUsuarioInter.Service/appsettings.Development.json` (não versionado; **nunca** no `appsettings.json`), aponte `APICondominio:BaseUrl` para `https://localhost:<porta>` e `APICondominio:Token` para o token da seção 3. Instância `Inter`.

| Cenário | Esperado |
| --- | --- |
| Arquivo válido em `{FolderPathInter}/Input`, API no ar | após 1 ciclo: arquivo em `C:\Temp\apicond\Input`, em `{FolderPathInter}/Processed`, `Output` vazio; nada em `{FolderPathCondominio}/Input` (CA-16, CA-17, SC-001) |
| API parada | arquivo fica em `Output`; log de falha transitória; ao subir a API, entregue em até 2 ciclos sem nova inativação (CA-18, SC-003) |
| Token errado no Inter | 401 registrado; arquivo em `Output`; nova tentativa só após 60 min (ou reinício); nunca bloqueado pela API (CA-19) |
| Arquivo de mesmo nome e conteúdo diferente já em `Input` do destino | 409; espera em `Output`; entregue depois que o Condomínio consumir o anterior |

## 8. Implantação no IIS

Seguir `docs/apicondominio/instalacao.md` (FR-030): Hosting Bundle → `dotnet publish src/APICondominio -c Release -o <pasta>` → site + pool (No Managed Code, 1 processo, sem sobreposição) → vínculo HTTPS → `appsettings.Local.json` em `%ProgramData%\APICondominio` → permissões → `GET https://<host>/saude` = 200 → envio do #1 da seção 4 → primeiro login (SC-008a). Ordem: API primeiro, Inter depois (research R-17).
