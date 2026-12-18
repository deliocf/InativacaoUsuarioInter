# Feature Specification: APICondominio — Recebimento de Arquivos e Entrega do Modo Inter via HTTP

**Feature Branch**: `main` (nenhum hook de criação de branch registrado; diretório da feature: `specs/003-api-condominio`)

**Created**: 2026-12-18

**Status**: Draft

**Input**: User description: "use Requisitos\APICondominio_Especificacao_SDD.md como base"

**Documento-base**: `Requisitos/APICondominio_Especificacao_SDD.md` (doravante "SDD"). Os identificadores RF-xx, RNF-xx e CA-xx citados abaixo referem-se a esse documento.

**Relação com as features anteriores**: esta spec **altera** a entrega Inter → Condomínio definida em `specs/002-ajustes-pastas-fluxo` (doravante "spec 002"). Tudo o que não for alterado aqui continua valendo como está nas specs 001 e 002: detecção, leitura, validação e inativação de registros, segregação de sucessos/falhas/pendências, pastas `Input`/`Output`/`Processed`/`Logs`/`Fail`, logs contratuais, idempotência, telemetria e o funcionamento da instância Condomínio. Muda apenas **o meio de entrega** do arquivo de sucesso do Inter: deixa de ser a cópia para `{FolderPathCondominio}/Input` e passa a ser um envio à nova aplicação APICondominio, que grava o arquivo na pasta de entrada consumida pelo Condomínio.

## Clarifications

### Session 2026-12-18

- Q: O SDD aceita apenas `.txt` no recebimento por integração, mas o Inter entrega também partes `.json` com nome e formato originais (spec 002), e o Condomínio interpreta o conteúdo pela extensão. Como tratar? → A: Aceitar `.txt` e `.json`, preservando a extensão enviada; nome sem extensão recebe `.txt`; outras extensões são recusadas (400). Ajusta a regra "somente `.txt`" do SDD (RF-01, regra 5). Ver FR-006.
- Q: Como a APICondominio fica exposta na rede e como o recebimento por integração se protege contra quem tenta adivinhar o token? → A: Exposta na internet por HTTPS, sem lista de IPs permitidos, com limite de tentativas de token inválido por origem. Ver FR-002a, FR-010 e FR-023.
- Q: Quando a API recusa uma entrega do Inter com 401, 400 ou 413, como o Inter volta a tentar? → A: Tenta de novo sozinho em intervalo longo e configurável (padrão: 1 vez por hora), registrando cada falha; o alerta de pendência continua valendo. Ver FR-023.
- Q: Como a APICondominio deve ser instalada e executada no servidor do Condomínio? → A: Como site no IIS do servidor do Condomínio, com instalação e manual próprios, separados do instalador atual do serviço de monitoramento. Ver FR-030.
- Q: Os recebimentos da APICondominio devem ficar num registro de auditoria permanente, separado dos logs técnicos? → A: Sim, num arquivo de auditoria em texto, uma linha por recebimento (data e hora, canal, usuário ou origem, nome do arquivo, hash do conteúdo, resultado), fora da pasta publicada e nunca sobrescrito. Ver FR-031.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Receber arquivos de integração com segurança (Priority: P1)

Um sistema cliente autorizado (na prática, o serviço de monitoramento no modo Inter) envia à APICondominio o nome de um arquivo, o seu conteúdo textual e um token de acesso. A aplicação confere o token, valida o nome e grava o arquivo, íntegro, na pasta de entrada configurada (`InputFolder:Path`), de onde o Condomínio o consome. O cliente recebe uma resposta que diz claramente se o arquivo foi criado, se já existia igual, ou por que foi recusado.

**Why this priority**: é o ponto de recebimento de que tudo depende. Sem ele o Inter não tem para onde entregar e o upload manual não tem onde gravar.

**Independent Test**: com a aplicação apontando para uma pasta temporária, enviar uma requisição com os três campos e o token correto e verificar a resposta de criação e o arquivo na pasta, com nome e conteúdo esperados. Repetir com token errado, nome perigoso e conteúdo divergente para o mesmo nome.

**Acceptance Scenarios**:

1. **Given** a aplicação configurada com um token esperado e uma pasta de destino vazia, **When** chega uma requisição com `NomeArquivo=movimento_001.txt`, `Dados` com texto e `TokenAcesso` correto, **Then** a resposta é "criado" (HTTP 201) e a pasta contém `movimento_001.txt` com exatamente o conteúdo enviado. *(CA-01)*
2. **Given** a mesma configuração, **When** `NomeArquivo` vem sem extensão (`movimento_002`) ou já com a extensão aceita, **Then** o arquivo é gravado com uma única extensão, sem duplicá-la (`movimento_002` → `movimento_002.txt`; nunca `movimento_002.txt.txt`). *(CA-02)*
3. **Given** a mesma configuração, **When** `NomeArquivo` é `movimento_003.json` e `Dados` é um JSON, **Then** o arquivo é gravado como `movimento_003.json`, com o conteúdo idêntico ao enviado.
4. **Given** uma requisição sem token ou com token incorreto, **When** ela chega, **Then** a resposta é "não autorizado" (HTTP 401) e nenhum arquivo é criado, nem mesmo temporário visível. *(CA-03)*
5. **Given** `NomeArquivo` absoluto, com separador de diretório, com `..`, com caracteres inválidos ou com extensão não aceita, **When** a requisição chega com token correto, **Then** a resposta é "requisição inválida" (HTTP 400) e nenhum arquivo é criado, dentro ou fora da pasta de destino. *(CA-04)*
6. **Given** um campo obrigatório ausente, **When** a requisição chega, **Then** a resposta é HTTP 400; **Given** uma requisição acima do limite de tamanho, **Then** a resposta é HTTP 413; em ambos os casos nada é gravado. *(CA-05)*
7. **Given** `Dados` com acentos e várias linhas, **When** o arquivo é gravado, **Then** o conteúdo lido do disco é idêntico, caractere a caractere, ao enviado, na codificação UTF-8. *(CA-06)*
8. **Given** um arquivo já gravado, **When** chega de novo uma requisição com o mesmo nome e o mesmo conteúdo, **Then** a resposta é "já existe igual" (HTTP 200) e nenhum arquivo adicional é criado. *(CA-07)*
9. **Given** um arquivo já gravado, **When** chega uma requisição com o mesmo nome e conteúdo diferente, **Then** a resposta é "conflito" (HTTP 409) e o arquivo original permanece intacto. *(CA-08)*
10. **Given** duas requisições simultâneas com o mesmo nome, **When** são processadas, **Then** exatamente uma cria o arquivo, a outra recebe 200 (conteúdo igual) ou 409 (conteúdo diferente), e o consumidor nunca vê arquivo parcial. *(CA-20)*
11. **Given** a pasta de destino indisponível (sem permissão, disco cheio, compartilhamento fora do ar), **When** chega uma requisição válida, **Then** a resposta é um erro (HTTP 503 quando a indisponibilidade é identificável, senão HTTP 500), nada parcial fica visível e a resposta não revela caminhos, tokens ou detalhes internos. *(CA-24)*

---

### User Story 2 - Inter entrega o resultado à APICondominio (Priority: P1)

O serviço de monitoramento, no modo Inter, continua lendo `{FolderPathInter}/Input` e processando os arquivos exatamente como hoje. Quando um arquivo de sucesso fica pronto para o Condomínio, em vez de copiá-lo para `{FolderPathCondominio}/Input` o serviço o envia à APICondominio (endereço `APICondominio:BaseUrl`, token `APICondominio:Token`). Só depois de a API confirmar o recebimento o serviço conclui a entrega (retira o arquivo da fila `Output`), como já faz hoje após a cópia.

**Why this priority**: é a mudança de negócio pedida: o Inter não precisa mais de acesso à pasta do Condomínio; a entrega passa a ser autenticada e confirmada.

**Independent Test**: com o serviço no modo Inter e uma APICondominio de teste (real ou dublê fiel do contrato), depositar um arquivo em `{FolderPathInter}/Input` e verificar que, após um ciclo, a API recebeu o nome, o conteúdo integral e o token corretos, que o arquivo está em `{FolderPathInter}/Processed`, que `Output` está vazio e que nada foi gravado em `{FolderPathCondominio}/Input`.

**Acceptance Scenarios**:

1. **Given** um arquivo em `{FolderPathInter}/Input` com todos os registros inativados e a API disponível, **When** o ciclo termina, **Then** a API recebeu `NomeArquivo` com o nome do arquivo de sucesso, `Dados` com o seu conteúdo integral e `TokenAcesso` igual a `APICondominio:Token`; a API respondeu 201; o arquivo está em `{FolderPathInter}/Processed` e não está em `Output` nem em `Input`. *(CA-16)*
2. **Given** o mesmo cenário, **When** o ciclo termina, **Then** nenhuma gravação foi feita em `{FolderPathCondominio}/Input` (nem como alternativa em caso de falha). *(CA-17)*
3. **Given** um arquivo com registros mistos (sucessos e falhas definitivas), **When** o ciclo termina, **Then** só a parte de sucesso é enviada à API, com o nome do original (spec 002), e a parte de falhas segue para `{FolderPathInter}/Fail` como hoje.
4. **Given** a API responde 200 ("já existe igual") a um reenvio, **When** o serviço recebe a resposta, **Then** a entrega é considerada concluída da mesma forma que um 201.
5. **Given** o serviço configurado como instância `Condominio`, ou qualquer outro modo, **When** ele executa, **Then** o comportamento é idêntico ao anterior a esta feature. *(CA-21)*

---

### User Story 3 - Falhas na entrega não perdem arquivos (Priority: P1)

Quando a API está fora do ar, lenta, ou recusa o envio, o arquivo de sucesso do Inter permanece na fila `{FolderPathInter}/Output` até ser entregue ou até alguém tratar o problema. Erros transitórios são repetidos com limite e intervalo crescente; erros que não se resolvem sozinhos (token errado, nome inválido, conteúdo grande demais) não ficam sendo repetidos a cada instante: são registrados para a operação corrigir.

**Why this priority**: a entrega por rede pode falhar a qualquer momento; perder um arquivo significa usuários que continuam ativos no Condomínio. Faz parte do mínimo viável da mudança de entrega.

**Independent Test**: com o Inter apontando para uma API de teste que injeta timeout, indisponibilidade, 401, 409 e 413, depositar arquivos e verificar que nenhum some, que as tentativas respeitam limite e intervalo, que nenhum registro é inativado de novo e que a entrega é concluída quando a API volta a responder com sucesso.

**Acceptance Scenarios**:

1. **Given** a API indisponível ou respondendo com timeout, **When** o Inter tenta entregar, **Then** faz um número limitado de tentativas com intervalo crescente, registra a falha, e o arquivo continua em `Output`; no ciclo seguinte em que a API responder, a entrega é concluída sem nova inativação. *(CA-18)*
2. **Given** a API responde 401 ou 400 ou 413, **When** o Inter recebe a resposta, **Then** registra o erro (nome do arquivo, código, tentativa, correlação, sem token nem conteúdo), mantém o arquivo em `Output` e só tenta de novo após o intervalo longo configurado (padrão: 1 hora), registrando cada nova falha; quando a operação corrige a causa (ex.: o token do lado da API), a entrega é concluída na próxima tentativa, sem reiniciar o serviço. *(CA-19)*
3. **Given** várias entregas em `Output` e a API respondendo 401, **When** passam os ciclos, **Then** o Inter faz no máximo uma tentativa por hora para toda a fila (uma entrega serve de sonda) e nunca chega a ser bloqueado pelo limite de tokens inválidos (FR-002a).
4. **Given** a API responde 409 (o Condomínio ainda tem um arquivo com esse nome e outro conteúdo), **When** o Inter recebe a resposta, **Then** o arquivo permanece em `Output` aguardando, como na regra "destino ocupado" da spec 002, com no máximo uma tentativa por ciclo, e é entregue quando o Condomínio consumir o arquivo anterior. *(CA-19)*
5. **Given** a API gravou o arquivo mas a resposta se perdeu (timeout depois da gravação), **When** o Inter reenvia, **Then** recebe 200 se o arquivo ainda está no destino; se o Condomínio já o consumiu, a reentrega gera um arquivo repetido cujo reprocessamento no Condomínio é inofensivo (registros já inativos), sem perda de dados. *(CA-18)*
6. **Given** um arquivo pendente em `Output` há mais tempo que o limite de alerta já existente (`Processamento:AlertaPendenciaHoras`), **When** a saúde do serviço é consultada, **Then** a pendência aparece como alerta, como já ocorre hoje com a entrega por pasta.

---

### User Story 4 - Acesso à interface web com troca obrigatória de senha (Priority: P2)

Um operador abre a interface web da APICondominio, informa usuário e senha e entra. Na primeira instalação existe apenas o usuário `Admin`, com a senha inicial definida no SDD (`Inter@2027`); ao entrar com ela, o operador é levado obrigatoriamente à troca de senha e só depois pode usar o restante da interface. Não há cadastro público nem recuperação automática de senha.

**Why this priority**: o upload manual (US5) depende de autenticação; sem a troca obrigatória, a senha inicial conhecida ficaria permanentemente válida.

**Independent Test**: iniciar a aplicação com a base de usuários inexistente, verificar que `Admin` foi criado, entrar com a senha inicial, verificar o bloqueio na tela de troca, trocar a senha, reiniciar a aplicação e entrar com a nova senha.

**Acceptance Scenarios**:

1. **Given** a base de usuários ainda não existe, **When** a aplicação inicia, **Then** a base é criada com o usuário `Admin`, senha armazenada apenas como hash e troca obrigatória habilitada. *(CA-10)*
2. **Given** a base já existe com `Admin` de senha alterada, **When** a aplicação reinicia, **Then** o usuário não é duplicado e a senha não é redefinida. *(CA-12)*
3. **Given** um visitante não autenticado, **When** tenta abrir a tela de upload ou enviar um arquivo, **Then** é levado ao login ou recebe acesso negado, sem gravação. *(CA-09)*
4. **Given** credenciais inválidas, **When** o operador tenta entrar, **Then** vê uma mensagem genérica que não revela se o usuário existe; após tentativas repetidas, a conta é bloqueada temporariamente.
5. **Given** o primeiro login com a senha inicial, **When** o operador entra, **Then** vê a tela de troca de senha e não consegue acessar o upload até concluí-la. *(CA-11)*
6. **Given** a tela de troca, **When** o operador informa nova senha e confirmação válidas e diferentes da senha inicial, **Then** a senha é trocada, a troca obrigatória é desligada e as sessões anteriores desse usuário deixam de valer; senha fraca, confirmação divergente ou reuso da senha inicial são recusados com mensagem clara.
7. **Given** um operador autenticado, **When** escolhe **Sair**, **Then** a sessão é encerrada e as telas protegidas voltam a exigir login.
8. **Given** a tela de login, **When** o operador esqueceu a senha, **Then** vê a orientação de solicitar a redefinição à Rocket-Tec.

---

### User Story 5 - Upload manual de arquivos (Priority: P2)

Um operador autenticado (e com a senha já trocada) seleciona um arquivo `.txt` ou `.json` no computador e o envia. O arquivo é gravado, com nome e bytes originais, na mesma pasta de entrada usada pela integração, e o operador vê o nome do arquivo e o resultado da operação.

**Why this priority**: dá à operação um caminho de contingência para colocar arquivos no Condomínio sem acesso à pasta do servidor, mas o fluxo automático (US1–US3) é o principal.

**Independent Test**: autenticado, enviar um `.txt` e um `.json` e comparar os bytes gravados com os originais; enviar um `.exe` e um arquivo acima do limite e verificar a recusa sem gravação.

**Acceptance Scenarios**:

1. **Given** um operador autenticado, **When** envia `lista.txt` ou `lista.json`, **Then** o arquivo é gravado em `InputFolder:Path` com o mesmo nome, a mesma extensão e exatamente os mesmos bytes, e a tela mostra sucesso. *(CA-13)*
2. **Given** um arquivo com extensão diferente de `.txt`/`.json` (mesmo que o navegador tenha sido contornado), **When** é enviado, **Then** o servidor o recusa e nada é gravado. *(CA-14)*
3. **Given** um arquivo com o mesmo nome de outro já presente no destino, **When** é enviado, **Then** valem as regras da US1: conteúdo igual → informado como já existente; conteúdo diferente → conflito informado, original preservado.
4. **Given** um arquivo vazio, acima do limite de tamanho, ou com nome inválido, **When** é enviado, **Then** é recusado com mensagem clara e nada é gravado.
5. **Given** qualquer arquivo gravado, **When** alguém tenta acessá-lo pela web, **Then** não há caminho público que o sirva.

---

### User Story 6 - Recuperação de acesso pela Rocket-Tec (Priority: P3)

Se o operador esquecer a senha, a Rocket-Tec restaura uma cópia inicial da base de usuários, guardada em local seguro, seguindo um procedimento documentado. Depois da restauração, o acesso volta a ser feito com a senha inicial e a troca obrigatória é exigida de novo.

**Why this priority**: é um procedimento operacional raro; o sistema funciona sem ele, mas sem documentação e cópia preparada um esquecimento deixaria o upload manual inacessível.

**Independent Test**: em ambiente de teste, seguir o procedimento documentado (parar a aplicação, fazer backup, substituir a base, reiniciar) e verificar o login com a senha inicial, a troca obrigatória e a invalidação das sessões anteriores.

**Acceptance Scenarios**:

1. **Given** a cópia de recuperação preparada e a aplicação parada, **When** a equipe autorizada segue o procedimento, **Then** a base ativa anterior é preservada como backup, a cópia é colocada no lugar (com os arquivos auxiliares tratados de forma consistente), e a aplicação reinicia sem erro. *(CA-15)*
2. **Given** a restauração concluída, **When** o operador entra com a senha inicial, **Then** a troca obrigatória é exigida, e qualquer sessão aberta antes da restauração deixa de valer. *(CA-15)*
3. **Given** a interface web, **When** qualquer pessoa a usa, **Then** não existe nela nenhuma função que dispare a restauração.

---

### Edge Cases

- **Extensão do nome enviado pelo Inter**: o Inter processa arquivos `.json` e `.txt` e, pela spec 002, entrega a parte de sucesso com o nome e o formato do original. Pelo FR-006, o recebimento aceita `.json` e `.txt` e preserva a extensão, de modo que o Condomínio interpreta o arquivo no formato correto.
- **Nome com maiúsculas na extensão** (`ARQ.TXT`): tratado como a extensão aceita, sem gravar `ARQ.TXT.txt`; o mesmo vale para `ARQ.JSON`.
- **Nome só com espaços, nome reservado do sistema operacional, nome muito longo**: recusado com 400.
- **`Dados` vazio**: recusado com 400. O Inter nunca gera parte de sucesso sem registros (spec 001, FR-029), então um envio vazio indica erro do cliente.
- **Upload manual de arquivo vazio**: recusado, pelo mesmo motivo.
- **Token correto mas requisição grande demais**: 413 sem ler o conteúdo inteiro; nada gravado.
- **Requisição interrompida no meio** (cliente cai): nada parcial fica visível no destino; o temporário é descartado.
- **Arquivo temporário de gravação esquecido** após queda da aplicação: não é confundido com arquivo entregue (o Condomínio só lê `.json`/`.txt` estáveis) e é limpo pela aplicação.
- **Condomínio consome o arquivo enquanto o Inter reenvia** após timeout: o reenvio cria um novo arquivo igual; o reprocessamento é idempotente no WAccess do Condomínio (registros já inativos). Risco documentado, sem perda de dados.
- **Mudança do token no servidor sem mudar o cliente**: todas as entregas recebem 401, ficam em `Output`, e a pendência envelhecida aparece no alerta de saúde do Inter. Como o Inter faz no máximo uma tentativa por hora após 401 (FR-023), ele não provoca o bloqueio por tentativas (FR-002a); corrigido o token, a fila é entregue na tentativa seguinte, sem reiniciar o serviço.
- **Tentativas de adivinhar o token pela internet**: após 5 tokens inválidos em 15 minutos, a origem recebe 429 por 15 minutos; outras origens, como o Inter, não são afetadas.
- **`APICondominio:BaseUrl` com ou sem o caminho do recurso**: o serviço compõe o endereço uma única vez, sem duplicar o caminho (FR-020).
- **Base de usuários apagada por engano**: na próxima inicialização a aplicação recria `Admin` com a senha inicial e troca obrigatória (mesmo efeito da recuperação, sem os demais usuários).
- **Falha ao gravar a auditoria** depois de o arquivo ficar visível: a resposta é erro; o reenvio recebe 200 e a auditoria registra `IDENTICO`, de modo que todo arquivo entregue tem ao menos uma linha de auditoria.
- **Arquivos pendentes em `Output` gravados pela versão anterior** (ainda aguardando cópia por pasta): após a atualização, são entregues pela API, sem cópia por pasta.

## Requirements *(mandatory)*

### Functional Requirements

#### Recebimento por integração (SDD RF-01)

- **FR-001**: A APICondominio MUST oferecer um ponto de recebimento por formulário com três campos obrigatórios: `NomeArquivo` (nome de destino), `Dados` (conteúdo textual integral) e `TokenAcesso` (token de autenticação). O recebimento MUST NOT depender de sessão web, usuário ou senha.
- **FR-002**: A aplicação MUST validar o token antes de qualquer gravação, comparando-o, de forma resistente a ataques de tempo, com o token esperado configurado no servidor; token ausente ou diferente MUST resultar em "não autorizado" (401) sem nenhum arquivo criado.
- **FR-002a**: A APICondominio é acessível pela internet, somente por HTTPS (HTTP simples MUST ser recusado ou redirecionado sem processar o formulário), sem lista de IPs permitidos. O recebimento por integração MUST limitar as tentativas com token inválido por origem: após 5 falhas em 15 minutos, a origem MUST ser bloqueada por 15 minutos, recebendo "muitas requisições" (429) com indicação do tempo de espera, sem validar o token nem gravar nada. Os valores MUST ser configuráveis. Bloqueios MUST ser registrados (origem e horário, sem o token tentado).
- **FR-003**: O token MUST NOT ser gravado no arquivo, nem aparecer em endereços, mensagens de erro ou logs.
- **FR-004**: A aplicação MUST gravar o arquivo apenas dentro da pasta configurada em `InputFolder:Path` e MUST recusar (400) nomes absolutos, com separadores de diretório, com segmentos `..`, com caracteres inválidos, reservados ou capazes de escapar da pasta, inclusive por links simbólicos.
- **FR-005**: A aplicação MUST gravar somente o conteúdo de `Dados`, sem reserializar, sem anexar metadados e sem alterar o texto, em UTF-8 sem BOM. `Dados` vazio MUST ser recusado (400).
- **FR-006**: A aplicação MUST aceitar nesse ponto de recebimento as extensões `.txt` e `.json` (sem diferenciar maiúsculas), preservando a extensão enviada; quando o nome não tiver extensão, MUST acrescentar `.txt`; MUST NOT duplicar uma extensão aceita já presente; e MUST recusar (400) qualquer outra extensão. *(Ajusta o SDD RF-01, regra 5, conforme Clarifications 2026-12-18.)*
- **FR-007**: A aplicação MUST recusar com 413 requisições acima do limite de tamanho configurado, sem gravar nada.
- **FR-008**: A aplicação MUST tornar o arquivo visível no destino somente depois de gravado por completo e de forma durável (gravação em temporário + troca atômica), de modo que o consumidor nunca encontre arquivo parcial, e MUST responder sucesso somente depois disso.
- **FR-009**: A aplicação MUST NOT sobrescrever arquivos existentes: mesmo nome e conteúdo idêntico → "já existe igual" (200) sem nova gravação; mesmo nome e conteúdo diferente → "conflito" (409) preservando o original. A comparação e a criação MUST ser seguras sob requisições simultâneas.
- **FR-010**: A aplicação MUST responder conforme a tabela: 201 criado; 200 idêntico já existente; 400 dados ou nome inválidos; 401 token ausente ou inválido; 409 conflito; 413 acima do limite; 429 origem temporariamente bloqueada por tentativas inválidas (FR-002a); 500 erro interno; 503 destino temporariamente indisponível quando identificável. O corpo da resposta MUST ser uma mensagem estruturada e objetiva, sem caminhos físicos, tokens ou detalhes internos de exceção.

#### Upload manual (SDD RF-02)

- **FR-011**: A APICondominio MUST oferecer uma interface web em português, simples e utilizável em telas de computador e celular, com tela de login (usuário, senha, botão **Entrar**, orientação para recuperação com a Rocket-Tec), tela de troca de senha e tela de upload (seleção de um arquivo por envio, botão **Enviar arquivo**, nome do arquivo selecionado, resultado da operação, opção **Sair**).
- **FR-012**: A tela de upload e o envio MUST estar disponíveis somente a usuários autenticados que não tenham troca de senha pendente; os demais MUST ser levados ao login ou à troca de senha, sem gravação.
- **FR-013**: O servidor MUST validar extensão (`.txt` ou `.json`), nome, tamanho (mesmo limite do FR-007), arquivo não vazio e segurança do caminho, independentemente das restrições do navegador.
- **FR-014**: O upload MUST gravar em `InputFolder:Path` com o nome, a extensão e os bytes originais, sem conversão, aplicando as mesmas regras de gravação atômica e de conflito do FR-008 e do FR-009, e MUST informar ao operador o resultado (concluído, já existente, conflito, arquivo inválido ou falha).
- **FR-015**: Os arquivos recebidos, a base de usuários e suas cópias MUST NOT ser acessíveis por nenhum endereço web.

#### Usuários, primeiro acesso e recuperação (SDD RF-03 a RF-05)

- **FR-016**: A aplicação MUST manter uma base local de usuários (arquivo `database.db`) com identificador único, nome de usuário único, senha armazenada apenas como hash com salt e indicador de troca obrigatória, em local persistente, de acesso restrito e fora de qualquer área servida pela web.
- **FR-017**: Ao iniciar sem base existente, a aplicação MUST criar o usuário `Admin` com a senha inicial definida no SDD e troca obrigatória habilitada, de forma idempotente: reinicializações normais MUST NOT duplicar o usuário nem redefinir a senha.
- **FR-018**: A troca de senha MUST exigir nova senha e confirmação, aplicar a política de senha configurada, recusar a senha inicial, atualizar o hash, desligar a troca obrigatória e invalidar as sessões anteriores do usuário. O login MUST usar mensagem genérica para credenciais inválidas e bloquear temporariamente a conta após tentativas repetidas. Formulários autenticados MUST ser protegidos contra envio forjado entre sites (CSRF). Cadastro público e autorrecuperação de senha MUST NOT existir.
- **FR-019**: A entrega MUST incluir o meio de **gerar** a cópia de recuperação da base inicial (apenas `Admin`, senha inicial em hash, troca obrigatória habilitada), e a instalação MUST gerar essa cópia e guardá-la em local restrito à equipe autorizada. A entrega MUST incluir também um procedimento documentado para a Rocket-Tec: parar a aplicação, fazer backup da base ativa e dos arquivos auxiliares, substituir a base, reiniciar, verificar login com troca obrigatória e invalidação das sessões antigas, com o aviso de que a restauração descarta usuários e alterações posteriores à cópia. A restauração MUST NOT poder ser disparada pela web.

#### Entrega do modo Inter (SDD RF-06 a RF-08)

- **FR-020**: No modo Inter, o serviço de monitoramento MUST manter inalterados a detecção, o processamento, a segregação de resultados, a cópia em `Processed` e a fila `Output` da spec 002, substituindo apenas a cópia para `{FolderPathCondominio}/Input` pelo envio à APICondominio, com `NomeArquivo` = nome do arquivo de sucesso (conforme FR-006), `Dados` = conteúdo integral lido na codificação original e `TokenAcesso` = `APICondominio:Token`. O endereço vem de `APICondominio:BaseUrl`: se a configuração contiver só a base do servidor, o caminho do recurso é acrescentado uma única vez; se já contiver o endereço completo, é usado como está. A convenção adotada MUST ser documentada.
- **FR-021**: O serviço MUST considerar a entrega concluída somente ao receber 201 ou 200, e só então MUST executar as ações finais já previstas (retirar o arquivo de `Output`, marcar como entregue no diário).
- **FR-022**: No modo Inter, o serviço MUST NOT gravar em `{FolderPathCondominio}/Input`, nem como alternativa em caso de falha da API.
- **FR-023**: Erros de envio MUST ser classificados: timeout, falha de conexão e 5xx (inclusive 500 e 503) são **transitórios** (tentativas limitadas, intervalo crescente com variação aleatória, proteção contra chamadas repetidas a um destino fora do ar); 429 é **adiamento** (a próxima tentativa só depois do tempo de espera informado em `Retry-After`; não é repetido no ciclo nem conta como falha da dependência); 400, 401 e 413 são **definitivos** (registrados, arquivo mantido em `Output`, sem repetição imediata; nova tentativa automática somente após um intervalo longo configurável, padrão 1 hora, registrando cada falha. Como 401 indica problema do token e não do arquivo, após um 401 o Inter MUST fazer no máximo uma tentativa por intervalo para toda a fila, usando uma entrega como sonda e liberando as demais quando ela tiver sucesso; 400 e 413 contam o intervalo por arquivo. O reinício do serviço também dispara uma tentativa); 409 é **destino ocupado** (arquivo mantido em `Output`, no máximo uma tentativa por ciclo, como na spec 002).
- **FR-024**: Em nenhuma falha de entrega o arquivo pode ser descartado, e a nova tentativa MUST NOT reexecutar a inativação nem duplicar auditoria (a entrega reenvia apenas o arquivo já processado).
- **FR-025**: Cada tentativa de entrega MUST registrar nome do arquivo, situação, número da tentativa, código de resposta e identificador de correlação, sem token, senha ou conteúdo do arquivo.
- **FR-026**: Os demais modos do serviço, em especial a instância Condomínio (que continua lendo `{FolderPathCondominio}/Input`), MUST manter o comportamento atual.

#### Configuração (SDD seção 5)

- **FR-027**: A APICondominio MUST ler a pasta de destino de `InputFolder:Path` (obrigatória) e, da sua própria configuração, o token esperado (`Autenticacao:TokenAcesso`, com o mesmo valor de `APICondominio:Token` do cliente), o limite de tamanho, o local da base de usuários e as opções de sessão. Configuração obrigatória ausente ou inválida MUST impedir a partida com mensagem clara. A pasta de destino MUST ficar fora da área servida pela web.
- **FR-028**: O `appsettings.json` de desenvolvimento existente do serviço de monitoramento MUST permanecer intacto (sem edição, reformatação, remoção ou mascaramento). Se alguma configuração necessária estiver ausente ou incompatível, a necessidade MUST ser registrada e levada ao responsável antes de qualquer alteração nesse arquivo.
- **FR-029**: Credenciais fictícias do ambiente de desenvolvimento MUST NOT ser usadas como credenciais de produção; segredos reais (tokens, senhas) MUST vir de configuração externa segura e MUST NOT aparecer em logs.
- **FR-030**: A APICondominio MUST ser entregue para execução como site no IIS do servidor do Condomínio, com pacote de publicação e manual de instalação próprios, separados do instalador atual do serviço de monitoramento (`InativacaoUsuarioInter.Setup`), que MUST permanecer inalterado por esta feature. O manual MUST cobrir: pré-requisitos do servidor, criação do site e do pool de aplicativos, vínculo HTTPS com certificado válido, identidade do pool com escrita em `InputFolder:Path` e acesso à base de usuários, local da configuração e dos segredos fora da pasta publicada, verificação pós-instalação e o procedimento de recuperação do FR-019 (parar o site ou o pool, substituir a base, iniciar de novo).

#### Auditoria de recebimentos

- **FR-031**: A APICondominio MUST registrar cada tentativa de recebimento, por integração ou por upload manual, num arquivo de auditoria em texto (`log_recebimento.log`), somente por acréscimo (nunca sobrescrito nem truncado pela aplicação), em local configurável fora da pasta publicada e fora de `InputFolder:Path`, com uma linha por tentativa no layout:
  `<data e hora ISO 8601 com fuso> | <integracao|upload> | <origem=<IP> ou usuario=<nome>> | arquivo=<nome> | sha256=<hash do conteúdo ou -> | resultado=<CRIADO|IDENTICO|CONFLITO|INVALIDO|NAO_AUTORIZADO|BLOQUEADO|GRANDE_DEMAIS|FALHA|INDISPONIVEL>`
  Exemplo: `2026-12-18T10:30:00-03:00 | integracao | origem=203.0.113.10 | arquivo=movimento_001.txt | sha256=9f86d0…0a08 | resultado=CRIADO`
  A linha MUST NOT conter token, senha nem conteúdo do arquivo; o nome do arquivo enviado MUST ser registrado de forma segura (caracteres de controle e o separador `|` neutralizados). Na integração, o usuário é desconhecido e registra-se a origem; no upload, o usuário autenticado.
- **FR-032**: Num recebimento bem-sucedido, a aplicação MUST gravar a linha de auditoria antes de responder sucesso; se a gravação da auditoria falhar, MUST responder erro (500 ou 503) mesmo com o arquivo já visível, de modo que o reenvio do cliente receba 200 e registre a linha com resultado `IDENTICO`. Linhas concorrentes MUST NOT se misturar. A restauração da base de usuários (FR-019) MUST NOT afetar a auditoria.

### Key Entities *(include if feature involves data)*

- **Arquivo Recebido**: arquivo gravado em `InputFolder:Path`; tem nome (com extensão aceita), conteúdo (identificado por hash para detectar igualdade) e origem (integração ou upload manual). Uma vez visível, é imutável para a aplicação.
- **Requisição de Integração**: os três campos enviados pelo cliente (`NomeArquivo`, `Dados`, `TokenAcesso`) e o resultado devolvido (criado, idêntico, inválido, não autorizado, conflito, grande demais, falha, indisponível).
- **Registro de Auditoria de Recebimento**: uma linha por tentativa de recebimento, com data e hora, canal, origem ou usuário, nome do arquivo, hash do conteúdo e resultado; somente acréscimo, independente da base de usuários.
- **Usuário**: identificador, nome de usuário único, hash da senha, indicador de troca obrigatória, controle de bloqueio por tentativas e marca de segurança que invalida sessões ao trocar a senha.
- **Cópia de Recuperação da Base**: base inicial pronta para restauração (só `Admin`, troca obrigatória), guardada fora do servidor web com acesso restrito à equipe autorizada.
- **Entrega Pendente** (existente, spec 002): arquivo de sucesso na fila `{FolderPathInter}/Output` com hash, número de tentativas, última falha e situação; passa a registrar em `ultima_falha` a classificação (transitória, definitiva, adiamento, destino ocupado) e, quando houver, o código HTTP (ex.: `Recusada401`, `Http503`), sem mudança de esquema do diário.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Com a API disponível, 100% dos arquivos de sucesso do Inter chegam à pasta de entrada do Condomínio no mesmo ciclo em que são processados (até `Settings:IntervalSeconds`, hoje 60 s), sem nenhuma gravação em `{FolderPathCondominio}/Input` pelo Inter.
- **SC-002**: Em testes de injeção de falha (timeout, API fora do ar, erro intermitente, 401, 409, 413, queda no meio da gravação, requisições simultâneas), 0 arquivos são perdidos, 0 arquivos parciais ficam visíveis ao consumidor, 0 arquivos são sobrescritos e 0 registros são inativados de novo no Inter.
- **SC-003**: Após o retorno da API, toda entrega pendente por falha transitória é concluída em até 2 ciclos, sem intervenção manual.
- **SC-003a**: Após a correção de uma causa definitiva do lado da API (ex.: token), as entregas pendentes são concluídas em até 1 hora e 1 ciclo, sem reiniciar o serviço do Inter.
- **SC-004**: 95% das requisições de integração com conteúdo de até 1 MiB recebem resposta em até 2 s, com até 10 requisições simultâneas, sem erro.
- **SC-005**: Um operador conclui o primeiro acesso (login com senha inicial, troca de senha, upload de um arquivo) em menos de 3 minutos, sem ajuda.
- **SC-006**: 100% das tentativas de acesso ao upload sem autenticação ou com troca de senha pendente são recusadas, e 100% dos nomes de arquivo perigosos da suíte de testes são recusados sem gravação fora do destino.
- **SC-006a**: Em teste, a 6ª tentativa com token inválido da mesma origem dentro de 15 minutos recebe 429, e uma origem diferente com token válido continua recebendo 201 normalmente.
- **SC-007**: A inspeção de logs, respostas, telemetria e endereços públicos encontra 0 ocorrências de token, senha, conteúdo de arquivo, caminho físico do servidor ou acesso à base de usuários. *(CA-23)*
- **SC-007a**: Para 100% dos arquivos presentes na pasta de destino (por integração ou upload), existe ao menos uma linha de auditoria com o mesmo nome e o mesmo hash, e 100% das tentativas recusadas (400, 401, 409, 413, 429) também aparecem na auditoria.
- **SC-008**: Ao final, o SHA-256 do `appsettings.json` de desenvolvimento existente continua igual ao registrado antes da feature (`674a6bd2…`). O arquivo é ignorado pelo Git, por isso a prova é o hash, e não a comparação do repositório. *(CA-22)*
- **SC-008a**: Seguindo apenas o manual de instalação, um técnico publica a APICondominio no IIS de um servidor limpo e conclui com sucesso o primeiro envio por integração e o primeiro login em menos de 1 hora.
- **SC-009**: Com uma cópia de recuperação preparada, a Rocket-Tec restaura o acesso seguindo o procedimento documentado em menos de 15 minutos, com troca obrigatória exigida no primeiro login.
- **SC-010**: A suíte de regressão das specs 001 e 002 (instância Condomínio e demais comportamentos do Inter) continua 100% verde.

## Assumptions

- **Onde a API roda**: a APICondominio é instalada do lado do Condomínio, e `InputFolder:Path` aponta para a mesma pasta que a instância Condomínio lê (`{FolderPathCondominio}/Input` daquele servidor). O Condomínio continua sem saber como o arquivo chegou. A aplicação (integração e interface web) é publicada na internet por HTTPS com certificado válido, sem restrição por IP (Clarifications 2026-12-18).
- **`SharePointFolder:FolderPathCondominio`**: o SDD a dá como "removida" da configuração do serviço. Assume-se que deixa de ser exigida **apenas na instância Inter**; a instância Condomínio continua precisando dela como raiz das suas pastas. O `appsettings.json` atual ainda contém a chave; como ele não pode ser alterado (FR-028), o Inter simplesmente deixa de usá-la. A validação de configuração do Inter deve parar de exigi-la.
- **Resiliência do envio**: sem poder alterar o `appsettings.json`, o envio reutiliza a seção de resiliência já existente para a entrega (`Resiliencia:Replicacao`: tentativas, intervalos, timeout e circuito); novas chaves, se necessárias, terão valores padrão no código e serão levadas ao responsável (FR-028).
- **Limite de tamanho**: o padrão é o mesmo limite de entrada já usado pelo processamento (`Processamento:TamanhoMaximoBytes`, hoje 1 MiB), com margem para os campos do formulário.
- **Codificação**: UTF-8 sem BOM na gravação pela integração; o Condomínio já aceita UTF-8 com ou sem BOM (spec 001).
- **Política de senha e de sessão**: padrões de mercado: mínimo de 8 caracteres com maiúscula, minúscula, dígito e símbolo; bloqueio de 15 minutos após 5 tentativas erradas; sessão encerrada após 30 minutos sem uso; tudo configurável.
- **Usuários**: apenas `Admin` é necessário; gestão de outros usuários está fora do escopo.
- **Entrega exatamente uma vez**: não é garantida só por HTTP. A detecção de arquivo idêntico (FR-009) evita duplicatas enquanto o arquivo está no destino; depois que o Condomínio o consome, uma reentrega é possível e inofensiva, porque a inativação no Condomínio é idempotente. Não haverá deduplicação adicional.
- **Telemetria**: o Inter registra cada envio no seu trace, como já faz com a entrega por pasta; a APICondominio não grava arquivo de trace no destino (constituição 2.0.0, Princípio IV), e o Condomínio continua abrindo trace próprio.
- **Hospedagem**: site no IIS do servidor do Condomínio (Clarifications 2026-12-18); o reinício automático após falha e o certificado HTTPS ficam a cargo do IIS.
- **Escolhas técnicas do SDD** (ASP.NET Core, Razor Pages ou MVC conforme o padrão da solução, ASP.NET Core Identity com SQLite, cliente HTTP reutilizável com timeout e cancelamento, HTTPS e cookies seguros) são levadas ao plano como restrições do solicitante, não decididas aqui.
- **Fora do escopo**: cadastro público, autorrecuperação de senha, gestão de múltiplos usuários, consulta ou download dos arquivos recebidos pela web, alterações no processamento do Condomínio.

## Dependencies & Constraints

- **Constituição, Princípio I (monólito primeiro)**: a APICondominio é um novo processo implantável com pontos de rede, o que a constituição só permite com ADR aprovado. O pedido do solicitante (Inter sem acesso à pasta do Condomínio, entrega autenticada) é a justificativa de fronteira organizacional/de segurança; o ADR MUST ser registrado e aprovado antes da implementação e referenciado no plano.
- **Constituição, Princípios II, III, IV e V**: o envio HTTP precisa de timeout explícito, tentativas com variação aleatória, proteção contra destino fora do ar e classificação de erro; a gravação na API precisa ser idempotente (FR-009); envio e recebimento precisam de spans e logs estruturados; o contrato do formulário precisa de teste de contrato e de testes de injeção de falha. A APICondominio é uma aplicação web, não um Worker Service; o plano deve registrar como as restrições técnicas da constituição se aplicam a ela.
- **Spec 002**: a fila `Output`, o diário de entregas e a regra de "destino ocupado" são reaproveitados; FR-006 a FR-011 da spec 002 (cópia por pasta) ficam substituídos, no modo Inter, pelos FR-020 a FR-025 desta spec.
- **Ambiente**: a identidade do pool de aplicativos do IIS que executa a APICondominio precisa de permissão de escrita em `InputFolder:Path`, e a instância Condomínio precisa de permissão de leitura e movimentação ali; a base de usuários e a pasta de destino precisam persistir entre reinicializações e implantações, com backup documentado.
