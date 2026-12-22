# Recuperação de acesso à APICondominio

**Quem executa**: equipe autorizada da Rocket-Tec, com acesso de administrador ao servidor do IIS.
**Quando**: ninguém consegue mais entrar na interface web (senha esquecida, conta bloqueada sem prazo útil).
**Origem**: FR-019, research R-13 (specs/003-api-condominio).

A restauração nunca é feita por solicitação web: não existe página, rota nem API que troque a base. O procedimento é sempre manual, no servidor, com o site parado.

## Impacto (leia antes de começar)

- Todos os usuários e alterações feitos depois da geração da cópia se perdem. Depois da restauração existe só o usuário `Admin`, com a senha inicial e troca obrigatória no primeiro acesso.
- Todas as sessões abertas caem. O carimbo de segurança da cópia é diferente do da base atual.
- Nada muda nos arquivos recebidos (`InputFolder`) nem na auditoria `log_recebimento.log`.
- A equipe confirma com o responsável pelo Condomínio antes de restaurar.

## 1. Gerar a cópia de recuperação

Gere a cópia com a **mesma versão instalada** da APICondominio. Assim o esquema da base confere com o da aplicação. Gere uma cópia nova depois de cada atualização da aplicação.

No servidor, num prompt de administrador:

```bat
cd "<pasta publicada da APICondominio>"
APICondominio.exe gerar-base-recuperacao --saida "D:\RecuperacaoAPICondominio\database.db"
```

- O comando não abre porta nem afeta o site em execução.
- Ele cria a base com as migrações atuais e só o `Admin` (senha em hash, troca obrigatória).
- Ele recusa um arquivo de saída que já exista (código de saída 1). A senha nunca aparece na saída.
- Código de saída 0 = sucesso.
- O prazo é de 60 s (`Armazenamento:TimeoutMigracaoSegundos`), inclusive para alcançar a pasta de `--saida`. Se ela estiver num compartilhamento que não responde, o comando termina com código 1, cita a chave e não deixa arquivo. Se a mensagem pedir para apagar um arquivo incompleto, apague-o antes de repetir: ele não serve para restauração.

Guarde o arquivo gerado em local restrito à equipe autorizada, por exemplo um cofre de arquivos com acesso auditado. Ele dá acesso inicial à interface web.

## 2. Restaurar no IIS

1. **Parar** o site e o pool de aplicativos da APICondominio (Gerenciador do IIS ou `Stop-WebSite` / `Stop-WebAppPool`).
2. **Fazer backup** da base atual. O padrão do diretório de dados é `%ProgramData%\APICondominio` (`Armazenamento:DiretorioDados`):
   - copie `database.db` para `database.db.bak-<AAAAMMDD-HHMM>`;
   - se existir `database.db-journal` (transação interrompida, por exemplo numa queda do servidor), copie-o para o backup junto com a base e remova-o. Se ele ficar ao lado da cópia de recuperação, o SQLite o aplicaria a ela na abertura;
   - se existirem `database.db-wal` ou `database.db-shm` (sobras de versões antigas), copie-os para o backup junto com a base e remova-os.
   - `database.db.migracao` é só uma trava vazia: não precisa de backup e pode ficar onde está.
3. **Substituir**: copie a cópia de recuperação para `<DiretorioDados>\database.db`. A conta do pool de aplicativos (`IIS AppPool\<pool>`) precisa ter leitura e gravação no arquivo, como na instalação.
4. **Iniciar** o pool de aplicativos e o site.

## 3. Validar

1. Abra a interface web. Uma sessão aberta antes da restauração deve voltar para a página **Entrar**.
2. Entre com `Admin` e a senha inicial (SDD RF-04). O sistema abre **Trocar senha** e não deixa acessar outras páginas antes da troca.
3. Troque a senha seguindo a política exibida. A página inicial mostra "Senha alterada.".
4. Confira `GET /saude` (200 `{"status":"ok"}`) e, autenticado, a página **Estado do serviço** (`/saude/detalhe`).
5. Guarde o backup `database.db.bak-*` até confirmar que nada mais é necessário dele e depois apague-o com segurança.

## Se algo der errado

- **O site não inicia** (ex.: a migração falha): pare o site, volte o backup `database.db.bak-*` para `database.db` e inicie de novo. Gere uma cópia nova com a versão instalada.
- **"Usuário ou senha inválidos." com a senha inicial**: confira se a base substituída é mesmo a cópia gerada. Lembre que 5 tentativas erradas bloqueiam a conta por 15 minutos.
