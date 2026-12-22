# Instalação da APICondominio no IIS

**Quem executa**: técnico com acesso de administrador ao servidor do Condomínio.
**Quando**: primeira instalação da APICondominio e cada atualização da aplicação.
**Origem**: FR-030, SC-008a, research R-01, R-02, R-05, R-08 e R-17 (specs/003-api-condominio); [ADR 0002](../adr/0002-apicondominio-processo-separado.md).

A APICondominio é um site do IIS no servidor do Condomínio. Ela recebe arquivos por HTTPS (`POST /api/arquivos`, usado pelo serviço do Inter) e pela interface web (envio manual de `.txt`/`.json`). Ela grava cada arquivo em `InputFolder:Path`, que é a pasta `{FolderPathCondominio}/Input` lida pelo serviço do Condomínio.

A APICondominio **não faz parte** do instalador MSI do serviço (`InativacaoUsuarioInter.Setup`). Ela tem pacote e manual próprios.

Neste manual, `<URL_DA_APICONDOMINIO>` é o endereço público do site, com `https://` (ex.: `https://nome.do.host`), e `<TOKEN>` é o token gerado na seção 4. Nunca copie para este manual, para tickets ou para e-mail um token ou senha reais.

## Ordem de implantação (leia antes de começar)

1. Instalar e validar a APICondominio (este manual, até a seção 7).
2. Só depois atualizar o Inter com `APICondominio:BaseUrl` e `APICondominio:Token` (seção 8 e [docs/operacao.md](../operacao.md), seção 12).

O serviço do Condomínio não muda. Se o Inter for atualizado antes de a API estar no ar, as entregas esperam na fila `Output` do Inter, sem perda. Depois de 24 h, o alerta `ENTREGA_PENDENTE_ACIMA_LIMITE` aparece no `saude.json` do Inter.

## 1. Pré-requisitos

- Windows Server com a função IIS (Servidor Web) instalada.
- **ASP.NET Core Hosting Bundle .NET 10**, instalado **depois** do IIS. Se o IIS foi instalado depois do Hosting Bundle, execute o instalador do Hosting Bundle de novo e escolha **Reparar**. Ao final, reinicie o IIS (`iisreset` num prompt de administrador).
- Certificado HTTPS **válido** para o nome público do site, emitido por autoridade confiável, instalado em `Computador Local\Pessoal` (`Cert:\LocalMachine\My`). O Inter recusa certificado autoassinado, vencido ou com nome diferente.
- Porta 443 liberada no firewall para a internet (a aplicação é publicada sem restrição por IP).
- A pasta `{FolderPathCondominio}/Input` do serviço do Condomínio já existente. O serviço do Condomínio a cria no primeiro ciclo. A API não a cria, a menos que `InputFolder:CriarSeAusente` seja `true`.

## 2. Publicar a aplicação

Numa máquina com o SDK .NET 10 e o repositório:

```powershell
dotnet publish src/APICondominio -c Release -o C:\Publicacao\APICondominio
```

Copie o conteúdo de `C:\Publicacao\APICondominio` para a pasta do site no servidor, por exemplo `C:\inetpub\APICondominio`.

- A publicação traz o `web.config` (hospedagem in-process) com `maxAllowedContentLength` = 4294967295, o máximo do IIS. **Não reduza esse valor.** Quem limita o tamanho é a própria aplicação (`Recebimento:TamanhoMaximoBytes`, padrão 1 MiB, máximo aceito 16 MiB, mais 64 KiB para o envelope): ela responde 413 com o JSON do contrato (ou, no upload pela tela, a mensagem "Arquivo maior que o limite") e registra a auditoria em qualquer tamanho, sem ler o corpo inteiro. Com um valor menor no `web.config`, o IIS responderia 404.13 acima dele, sem auditoria (research R-05).
- O `web.config` também traz `shutdownTimeLimit="75"`. Ao parar o site ou reciclar o pool, a aplicação usa até 60 s (`Desligamento:TimeoutSegundos`) para terminar os envios em andamento, e o IIS precisa esperar mais do que isso. **Não reduza esse valor.** Se aumentar `Desligamento:TimeoutSegundos`, aumente também o `shutdownTimeLimit` do `web.config` (no máximo 600) e o "Limite de Tempo de Desligamento" do pool (90 s por padrão), sempre nesta ordem: aplicação < `web.config` < pool. Cada republicação traz o `web.config` de volta: refaça o ajuste.
- O `appsettings.json` publicado só tem placeholders. **Não coloque valores reais nele**: cada republicação o sobrescreve. Os valores reais ficam fora da pasta do site (seção 4).

## 3. Criar o pool de aplicativos e o site

Configuração obrigatória do pool:

| Item | Valor |
| --- | --- |
| Versão do CLR .NET | **Sem Código Gerenciado** ("No Managed Code") |
| Número máximo de processos de trabalho | **1** |
| Desabilitar a sobreposição na reciclagem | **Sim** (`disallowOverlappingRotation=true`) |
| Limite de tempo de desligamento | **90 s** ou mais (padrão do IIS; maior que o `shutdownTimeLimit` do `web.config`) |
| Identidade | `ApplicationPoolIdentity`. Use uma **conta de domínio** se `InputFolder:Path` for um caminho de rede (UNC, `\\servidor\...`) |

Com um único processo e sem sobreposição, a auditoria, a base de usuários e o limitador de tentativas têm um só escritor (research R-01, R-08).

No servidor, num PowerShell de administrador:

```powershell
Import-Module WebAdministration

New-WebAppPool -Name "APICondominio"
Set-ItemProperty IIS:\AppPools\APICondominio -Name managedRuntimeVersion -Value ""
Set-ItemProperty IIS:\AppPools\APICondominio -Name processModel.maxProcesses -Value 1
Set-ItemProperty IIS:\AppPools\APICondominio -Name recycling.disallowOverlappingRotation -Value $true
Set-ItemProperty IIS:\AppPools\APICondominio -Name processModel.identityType -Value ApplicationPoolIdentity

# Site somente com vínculo HTTPS (1 = SNI)
New-Website -Name "APICondominio" -PhysicalPath "C:\inetpub\APICondominio" -ApplicationPool "APICondominio" `
  -Port 443 -Ssl -SslFlags 1 -HostHeader "<NOME_DO_HOST>"
(Get-WebBinding -Name "APICondominio" -Protocol https).AddSslCertificate("<IMPRESSAO_DIGITAL_DO_CERTIFICADO>", "My")

# Pare o site até concluir a configuração
Stop-Website -Name "APICondominio"
```

Se `InputFolder:Path` for UNC, troque a identidade por uma conta de domínio dedicada:

```powershell
Set-ItemProperty IIS:\AppPools\APICondominio -Name processModel `
  -Value @{ identityType = "SpecificUser"; userName = "<DOMINIO\CONTA_DO_POOL>"; password = "<SENHA_DA_CONTA>" }
```

- O site tem **só** o vínculo HTTPS. Não crie vínculo HTTP. Uma requisição de integração por HTTP simples recebe 400 `HTTPS_OBRIGATORIO`, mas isso é só uma defesa adicional.
- Pelo Gerenciador do IIS, os mesmos itens ficam em **Pools de Aplicativos → Configurações Avançadas** e em **Sites → Associações**.

## 4. Configuração e token

### 4.1 Gerar o token

O token é o segredo compartilhado entre o Inter e a API. Ele precisa ter **32 ou mais caracteres** e ser aleatório. Gere-o com:

```powershell
[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
```

O resultado tem 44 caracteres. O **mesmo valor** vai para `Autenticacao:TokenAcesso` (API) e para `APICondominio:Token` (Inter). Passe-o à equipe do Inter por canal seguro, nunca em e-mail ou chat em texto claro, e nunca o coloque no repositório.

### 4.2 Arquivo de configuração externo

Crie o diretório de dados e o arquivo `%ProgramData%\APICondominio\appsettings.Local.json` (normalmente `C:\ProgramData\APICondominio\appsettings.Local.json`):

```json
{
  "InputFolder": { "Path": "<PASTA_INPUT_DO_CONDOMINIO>" },
  "Autenticacao": { "TokenAcesso": "<TOKEN>" }
}
```

- `InputFolder:Path` (obrigatória): caminho absoluto da pasta `Input` do Condomínio. É o valor de `SharePointFolder:FolderPathCondominio` do serviço do Condomínio seguido de `\Input` (ex.: `D:\Condominio\Input` ou `\\servidor\compartilhamento\Condominio\Input`). Precisa ficar fora da pasta do site. Em JSON, a barra invertida é escrita dobrada (`D:\\Condominio\\Input`).
- `Autenticacao:TokenAcesso` (obrigatória): o token da seção 4.1.
- `Armazenamento:DiretorioDados` (opcional): padrão `%ProgramData%\APICondominio`. Precisa ser absoluto e ficar fora da pasta do site e de `InputFolder:Path`. Use disco local. A aplicação cria nele `database.db` (usuários), `Logs\log_recebimento.log` (auditoria), `chaves\` (chaves de Data Protection das sessões) e `database.db.migracao` (arquivo vazio que impede duas partidas de prepararem a base ao mesmo tempo; não o apague com o site no ar).
- `Rede:ProxiesConfiaveis` (opcional): lista de IPs de balanceador ou proxy reverso à frente do IIS. Sem ela, o cabeçalho `X-Forwarded-For` é ignorado. **Se houver proxy e esta lista ficar vazia**, todas as requisições parecem vir do IP do proxy, e 5 tokens errados de qualquer cliente bloqueiam todos por 15 minutos, inclusive o Inter.
- As demais chaves (limites, sessão, senha, resiliência, telemetria) têm padrão e estão em [contracts/configuracao.md](../../specs/003-api-condominio/contracts/configuracao.md), seção 1.

**Fontes de configuração** (nesta ordem, a última vence):

1. `appsettings.json` publicado (só placeholders e padrões);
2. `appsettings.{Ambiente}.json`;
3. o arquivo externo: `%ProgramData%\APICondominio\appsettings.Local.json` ou o caminho completo indicado na variável de ambiente `APICONDOMINIO_CONFIG`;
4. variáveis de ambiente com prefixo `APICONDOMINIO_` e `__` como separador de seção. Exemplo: `APICONDOMINIO_InputFolder__Path`.

Variáveis de ambiente do sistema só valem para o pool depois de reiniciar o IIS (`iisreset`).

Com configuração ausente ou inválida, o site não inicia. A mensagem cita a chave e a regra violada, nunca o valor do token (veja "Se algo der errado").

## 5. Permissões

`IIS AppPool\APICondominio` é a identidade do pool com `ApplicationPoolIdentity`. Com conta de domínio, use a conta no lugar dela.

| Caminho | Identidade do pool | Outros |
| --- | --- | --- |
| Pasta do site (`C:\inetpub\APICondominio`) | leitura e execução | administradores |
| `Armazenamento:DiretorioDados` (`%ProgramData%\APICondominio`) | leitura e gravação | **somente** Administradores e SYSTEM. Contém hashes de senha, IPs de origem na auditoria e as chaves das sessões |
| `appsettings.Local.json` | **somente leitura** | somente Administradores e SYSTEM (contém o token) |
| `InputFolder:Path` | gravação, renomeação e exclusão (Modificar). A leitura também é usada para comparar um arquivo que já exista com o mesmo nome | a conta do serviço do Condomínio mantém o acesso que já tinha ([docs/operacao.md](../operacao.md), seção 4) |

Atenção: `%ProgramData%` concede leitura ao grupo Users por padrão. Remova a herança no diretório de dados.

```powershell
$pool  = "IIS AppPool\APICondominio"          # ou "<DOMINIO\CONTA_DO_POOL>"
$dados = "$env:ProgramData\APICondominio"

icacls "C:\inetpub\APICondominio" /grant "${pool}:(OI)(CI)RX"

# *S-1-5-32-544 = Administradores, *S-1-5-18 = SYSTEM (funciona em Windows em qualquer idioma)
icacls $dados /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" "${pool}:(OI)(CI)M"
icacls "$dados\appsettings.Local.json" /inheritance:r /grant:r "*S-1-5-32-544:F" "*S-1-5-18:F" "${pool}:R"

icacls "<PASTA_INPUT_DO_CONDOMINIO>" /grant "${pool}:(OI)(CI)M"
```

- Os arquivos gravados pela API herdam as permissões da pasta `Input`. Confira que a conta do serviço do Condomínio continua com leitura, escrita e exclusão nela.
- Se `InputFolder:Path` for UNC, dê também a permissão **Alterar** no compartilhamento para a conta de domínio do pool.
- Se usar a variável `APICONDOMINIO_CONFIG`, aplique ao arquivo indicado as mesmas permissões do `appsettings.Local.json`.

## 6. Cópia de recuperação

Logo depois de instalar, gere a cópia de recuperação da base de usuários com a versão instalada:

```bat
cd "C:\inetpub\APICondominio"
APICondominio.exe gerar-base-recuperacao --saida "<PASTA_RESTRITA>\database.db"
```

- Código de saída 0 = sucesso. O comando recusa um arquivo de saída que já exista e não afeta o site.
- Guarde o arquivo em local restrito à equipe autorizada da Rocket-Tec (FR-019). Ele dá acesso inicial à interface web.
- Gere uma cópia nova depois de cada atualização da aplicação.

O uso da cópia está em [recuperacao.md](recuperacao.md).

## 7. Verificação

### 7.1 Iniciar e conferir a saúde

```powershell
Start-WebAppPool -Name "APICondominio"
Start-Website -Name "APICondominio"
curl.exe -i "<URL_DA_APICONDOMINIO>/saude"
```

No PowerShell, use `curl.exe` (e não `curl`, que no Windows PowerShell é outro comando).

- Esperado: `200` com `{"status":"ok"}`. A rota é anônima e não mostra detalhes.
- `503` com `{"status":"indisponivel"}`: a aplicação subiu, mas a pasta de destino, o diretório da auditoria ou o arquivo `database.db` não existem. Confira os caminhos (seção 4).
- Se `InputFolder:Path` (compartilhamento de rede parado) ou o disco do diretório de dados não responder em 5 s, o `/saude` devolve `503`. O prazo é `Saude:TimeoutSegundos` (1 a 60).
- Se a aplicação não subir e o log trouxer `InputFolder:Path não respondeu em 30 s`, o disco ou o compartilhamento da pasta está parado. Corrija o acesso e inicie o pool de novo. O prazo é `Resiliencia:Destino:TimeoutOperacaoSegundos`.
- Se a aplicação não subir e o log trouxer `A base de usuários não ficou pronta em 60 s`, a mensagem diz a causa: outra partida ainda prepara a mesma base (confira que só há um processo da aplicação usando o diretório de dados) ou o disco não respondeu. O prazo é `Armazenamento:TimeoutMigracaoSegundos` (1 a 600); mantenha-o abaixo do `startupTimeLimit` do IIS (120 s por padrão). Uma queda no meio da partida não exige ação: a partida seguinte se recupera e registra o aviso `Trava de migração deixada por uma partida interrompida foi removida`.
- O `/saude` anônimo confere só existência, sem gravar nada: com `200`, a permissão de escrita ainda não está provada. Ela é confirmada em **Estado do serviço** (`/saude/detalhe`, na interface web, que faz a sonda de escrita e consulta a base) ou pelo envio de teste da seção 7.2. Se falhar, na maioria dos casos é permissão (seção 5).
- Confira que `database.db` foi criado no diretório de dados.

### 7.2 Primeiro envio por integração

O arquivo enviado vai para a pasta `Input` do Condomínio, e o serviço do Condomínio o processa no ciclo seguinte. **Nunca use um CPF real.** Use um CPF fictício que não exista no WAccess: o registro termina em `Fail` do Condomínio, sem inativar ninguém. Avise a equipe do Condomínio antes do teste.

Em Git Bash ou PowerShell, envie cada campo com `--form-string` (o valor vai como texto, sem interpretar `@` ou `<`):

```powershell
curl.exe -i -X POST "<URL_DA_APICONDOMINIO>/api/arquivos" `
  --form-string "NomeArquivo=teste_instalacao_<AAAAMMDD>.txt" `
  --form-string "Dados=00000000000,0,TESTE INSTALACAO" `
  --form-string "TokenAcesso=<TOKEN>"
```

- Esperado: `201` com `"resultado":"CRIADO"`. O arquivo aparece em `Input` até o serviço do Condomínio consumi-lo.
- `<DiretorioDados>\Logs\log_recebimento.log` ganha uma linha `integracao | origem=<IP> | arquivo=teste_instalacao_<AAAAMMDD>.txt | sha256=... | resultado=CRIADO`, sem token nem conteúdo.
- Repetir o mesmo comando enquanto o arquivo estiver em `Input` devolve `200` `IDENTICO`, sem gravar nada.
- Não teste token errado várias vezes: 5 falhas em 15 minutos bloqueiam a origem por 15 minutos (`429` com `Retry-After`).
- O token fica no histórico do shell. Feche a sessão e apague a linha do histórico depois do teste.

### 7.3 Primeiro login

1. Abra `<URL_DA_APICONDOMINIO>/` no navegador. O sistema mostra a página **Entrar**.
2. Entre com o usuário `Admin` e a senha inicial definida no SDD (RF-04). O sistema abre **Trocar senha** e não deixa acessar outras páginas antes da troca.
3. Troque a senha seguindo a política exibida (mínimo de 8 caracteres, com maiúscula, minúscula, dígito e símbolo; a senha inicial não é aceita). A página inicial mostra "Senha alterada.".
4. Guarde a nova senha no cofre da equipe responsável.
5. Abra **Estado do serviço** (`/saude/detalhe`) e confira o destino, a base de usuários, a auditoria e o circuito `destino`.

Lembre que 5 tentativas de login erradas bloqueiam a conta por 15 minutos.

## 8. Configurar o Inter

Depois da seção 7 concluída, configure o serviço do Inter (`appsettings.json` da instalação, nunca o do repositório):

| Chave | Valor |
| --- | --- |
| `APICondominio:BaseUrl` | `<URL_DA_APICONDOMINIO>`. Só a base (com diretório virtual, inclua-o, ex.: `https://nome.do.host/APICondominio`): o Inter acrescenta `/api/arquivos` uma única vez. Endereço completo terminado em `/api/arquivos`: usado como está. A sonda de saúde do Inter usa o mesmo prefixo + `/saude` |
| `APICondominio:Token` | o mesmo `<TOKEN>` de `Autenticacao:TokenAcesso` |

Reinicie o serviço do Inter e confira, no `saude.json` do Inter, `dependencias.replicacao.status = Disponivel`. O restante (tratamento das respostas, alertas, permissões do Inter) está em [docs/operacao.md](../operacao.md), seção 12.

## Atualizar a aplicação

1. Publique a nova versão (seção 2).
2. Pare o site e o pool (`Stop-Website` / `Stop-WebAppPool`).
3. Substitua o conteúdo da pasta do site. A configuração, a base, a auditoria e as chaves ficam no diretório de dados e não são tocadas.
4. Inicie o pool e o site. As migrações da base são aplicadas na partida.
5. Refaça `GET /saude` (seção 7.1) e gere uma **nova** cópia de recuperação (seção 6).

## Se algo der errado

- **Página de erro do IIS 500.19 ou 500.31**, ou o site não responde: o Hosting Bundle .NET 10 não está instalado ou não foi reparado depois do IIS (seção 1).
- **Erro 500.30 ("falha ao iniciar")**: configuração ausente ou inválida, ou falta de permissão no diretório de dados. Veja o **Visualizador de Eventos → Logs do Windows → Aplicativo**. A mensagem cita a chave e a regra, nunca o token. Corrija e inicie o pool de novo.
- **`401` `TOKEN_INVALIDO`**: o token enviado difere de `Autenticacao:TokenAcesso`. Confira espaços ou quebras de linha copiados junto.
- **`429` `ORIGEM_BLOQUEADA`**: a origem errou o token 5 vezes. Espere o tempo de `Retry-After`. Se houver proxy, confira `Rede:ProxiesConfiaveis` (seção 4.2).
- **`503` `SOBRECARGA`**: todas as vagas de recebimento ficaram ocupadas, ou o envio não chegou inteiro em 20 s (`Recebimento:TimeoutRecepcaoSegundos`, 1 a 300). O Inter tenta de novo sozinho. Se persistir, procure em `log_recebimento.log` muitas linhas `INDISPONIVEL` com `arquivo=-` da mesma origem: é sinal de conexões lentas segurando o servidor, e a origem deve ser bloqueada no firewall.
- **`503` `DESTINO_INDISPONIVEL`**: a API não consegue gravar em `InputFolder:Path` (permissão, compartilhamento fora do ar, disco cheio). Veja a seção 5 e **Estado do serviço**.
- **`500` `AUDITORIA_INDISPONIVEL`**: o arquivo foi gravado no destino, mas a auditoria não confirmou a linha em 5 s (`Armazenamento:TimeoutAuditoriaSegundos`) ou a fila encheu. Confira o disco e as permissões de `<DiretorioDados>\Logs`. O Inter reenvia sozinho e recebe `200` quando o disco volta.
- **Página "Não foi possível concluir a operação" em toda a interface web**, com a integração funcionando: outro programa está com `database.db` aberto e bloqueado (antivírus, backup, editor de SQLite). Feche-o. O disco do diretório de dados parado tem o mesmo efeito; nesse caso o `/saude` também devolve `503`. O prazo de cada acesso é `Armazenamento:SqliteBusyTimeoutMs` (5 s).
- **O site não inicia e a mensagem cita `Desligamento:TimeoutSegundos`**: um dos prazos que ela soma foi aumentado. Aumente também essa chave e, com ela, os limites do `web.config` e do pool (seção 2).
- **`404.13`**: o `maxAllowedContentLength` do `web.config` foi reduzido (o IIS recusa antes da aplicação, sem auditoria). Volte para 4294967295; o limite efetivo é `Recebimento:TamanhoMaximoBytes`.
- **O Inter registra `Conexao` e o `curl` funciona**: confira o certificado (nome, validade, cadeia) visto do servidor do Inter e o firewall de saída do Inter.
