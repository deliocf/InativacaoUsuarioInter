# Especificação SDD — APICondominio e integração do serviço de monitoramento

**Objetivo:** criar uma aplicação .NET para recebimento de arquivos por integração HTTP e por upload manual, além de alterar o fluxo de entrega de arquivos do serviço de monitoramento no modo Inter.

**Escopo:** novo projeto `APICondominio` e alterações pontuais no serviço de monitoramento existente.

---

## 1. Diretrizes de implementação

1. Antes de implementar, analisar a solução existente, sua organização, dependências, versão do .NET, mecanismos de processamento, tratamento de erros, logs e testes.
2. Criar o projeto `APICondominio` utilizando ASP.NET Core (.NET Core), preferencialmente com uma versão suportada e compatível com a solução e o ambiente de implantação.
3. Manter no mesmo projeto o endpoint de integração e a interface web de upload manual.
4. Reutilizar os padrões de arquitetura e desenvolvimento já adotados pelo sistema quando aplicáveis. Separar responsabilidades de autenticação, validação, persistência e manipulação de arquivos.
5. Preservar os fluxos existentes que não fazem parte desta especificação, especialmente os demais modos do serviço de monitoramento.
6. Não alterar o conteúdo do arquivo `appsettings.json` utilizado no desenvolvimento. As alterações de chaves descritas na seção 5 já foram informadas como realizadas pelo solicitante. Não substituir, remover, mascarar ou reorganizar os valores existentes. Connection strings, paths e senhas desse arquivo foram declarados fictícios pelo solicitante.
7. Não reutilizar credenciais fictícias como credenciais reais de produção. Usar configuração externa segura para segredos reais e não registrá-los nos logs.
8. Elaborar um plano de implementação, registrar decisões técnicas e executar testes antes de concluir a entrega.

## 2. Visão geral da solução

```mermaid
flowchart LR
    A["Pasta Inter/Input"] --> B["Serviço de monitoramento — modo Inter"]
    B -->|"Processa e envia via HTTP POST"| C["APICondominio"]
    D["Usuário autenticado"] -->|"Upload manual .txt ou .json"| C
    C --> E["Diretório InputFolder:Path"]
    C --> F["SQLite — database.db"]
```

A aplicação terá dois canais de entrada independentes:

- **Integração automatizada:** endpoint HTTP POST autenticado por token, que cria um arquivo de texto com o nome e conteúdo informados.
- **Upload manual:** página HTML protegida por autenticação de usuário e senha, que recebe arquivos e os grava no mesmo diretório de destino.

## 3. Novo projeto APICondominio

### RF-01 — Recebimento de arquivos via HTTP POST

Disponibilizar um endpoint POST que receba um formulário com os três campos abaixo.

**Contrato proposto:** `POST /api/arquivos`, com `Content-Type: multipart/form-data`. A rota é uma proposta para implementação; caso seja adotada outra rota, documentá-la e manter o cliente e o servidor consistentes.

| Campo | Tipo | Obrigatório | Descrição |
|---|---|---|---|
| `NomeArquivo` | string | Sim | Nome do arquivo de destino, com ou sem extensão `.txt`. |
| `Dados` | string | Sim | Conteúdo textual integral a ser gravado no arquivo. |
| `TokenAcesso` | string | Sim | Token que autentica a chamada ao endpoint. |

> Correção de redação: a descrição original menciona dois campos, porém enumera três. Este contrato considera os três campos obrigatórios.

#### Regras de negócio

1. Validar o token antes de realizar qualquer gravação.
2. Comparar o token recebido com o token esperado configurado no servidor. Sugere-se a chave `Autenticacao:TokenAcesso` **no novo projeto**, com valor configurado para corresponder a `APICondominio:Token` do serviço cliente.
3. Rejeitar token ausente ou inválido; nunca armazenar o token no arquivo gerado.
4. Criar o arquivo no diretório definido pela configuração `InputFolder:Path`.
5. Utilizar o valor de `NomeArquivo` como nome do arquivo, assegurando a extensão `.txt`. Acrescentar a extensão quando ausente, não duplicá-la e rejeitar outras extensões neste endpoint.
6. Gravar somente o conteúdo de `Dados`, sem serializá-lo novamente, anexar metadados ou modificar seu conteúdo textual. Adotar UTF-8 sem BOM como padrão proposto; verificar a codificação exigida pelo fluxo atual e manter a compatibilidade com o sistema consumidor.
7. Não permitir nomes absolutos, separadores de diretório, segmentos `..`, caracteres inválidos ou caminhos capazes de escapar da pasta autorizada.
8. Validar a presença dos campos. Aceitar conteúdo vazio somente se for compatível com os arquivos produzidos pelo fluxo existente; documentar e testar essa decisão.
9. Configurar um limite de tamanho compatível com os arquivos existentes.
10. Retornar sucesso apenas após a gravação integral e definitiva do arquivo.
11. Gravar de forma segura, evitando que o consumidor encontre arquivos parcialmente escritos.
12. Não sobrescrever silenciosamente arquivos existentes. Como padrão proposto, se houver um arquivo com o mesmo nome e conteúdo idêntico, tratar como entrega já concluída; se o conteúdo for diferente, retornar conflito e preservar o arquivo existente. A comparação e a gravação devem ser seguras inclusive em chamadas simultâneas.

#### Respostas esperadas

| HTTP | Situação |
|---|---|
| 201 Created | Arquivo criado com sucesso. |
| 200 OK | Arquivo idêntico já existente, sem nova gravação. |
| 400 Bad Request | Campos inválidos, dados incompatíveis ou nome de arquivo inválido. |
| 401 Unauthorized | Token ausente ou inválido. |
| 409 Conflict | Nome já utilizado por arquivo de conteúdo diferente. |
| 413 Payload Too Large | Requisição maior que o limite configurado. |
| 500 Internal Server Error | Erro interno de processamento ou gravação. |
| 503 Service Unavailable | Diretório de destino ou armazenamento temporariamente indisponível, quando identificável. |

Retornar uma mensagem objetiva e estruturada (preferencialmente JSON), sem expor caminhos físicos, tokens ou detalhes internos da exceção.

#### Exemplo ilustrativo

```bash
curl -X POST "https://servidor.exemplo/api/arquivos" \
  --form-string "NomeArquivo=movimento_001.txt" \
  --form-string "Dados=Conteúdo textual do arquivo processado" \
  --form-string "TokenAcesso=TOKEN_CONFIGURADO"
```

O exemplo utiliza dados fictícios. O endpoint não deve depender de sessão web, usuário e senha ou login prévio.

### RF-02 — Upload manual pela interface web

Criar uma interface HTML simples, responsiva e em português, utilizando Razor Pages ou MVC, conforme o padrão adotado na solução.

#### Tela de login

- Campo de usuário.
- Campo de senha.
- Botão **Entrar**.
- Mensagem genérica para credenciais inválidas.
- Após autenticação, encaminhar o usuário para a tela de upload ou para a troca obrigatória de senha, quando aplicável.

#### Tela de upload

- Campo HTML do tipo `file`.
- Permitir a seleção de um arquivo por envio, com extensão `.txt` ou `.json`.
- Botão **Enviar arquivo**.
- Exibir o nome do arquivo selecionado e o resultado da operação.
- Disponibilizar opção de sair da sessão (**Sair**).
- Impedir acesso e envio de arquivos por usuários não autenticados ou que ainda precisam alterar a senha inicial.

#### Regras de negócio

1. Receber o arquivo via formulário HTTP POST do tipo `multipart/form-data`.
2. Validar no servidor as extensões permitidas, o nome, o tamanho e a segurança do caminho. A restrição do campo HTML é apenas um auxílio de interface.
3. Gravar no mesmo diretório `InputFolder:Path`, mantendo a extensão e o conteúdo original do arquivo recebido.
4. Não converter arquivos JSON em TXT nem modificar os bytes do arquivo enviado.
5. Aplicar as mesmas regras de gravação segura e tratamento de conflitos previstas no RF-01.
6. Informar ao usuário se a operação foi concluída, se o arquivo é inválido ou se houve falha.
7. Não disponibilizar acesso público aos arquivos armazenados.

A autenticação da interface web é independente do token utilizado pelo endpoint de integração.

### RF-03 — Persistência de usuários em SQLite

Utilizar um banco de dados SQLite local, denominado `database.db`.

O banco deve armazenar, no mínimo:

| Informação | Finalidade |
|---|---|
| Identificador | Identificação única do usuário. |
| Nome de usuário | Identificação utilizada no login, com unicidade. |
| Hash da senha | Autenticação segura, sem armazenamento de senha em texto plano. |
| Indicador de troca obrigatória | Controlar a alteração de senha no primeiro acesso. |

Preferir ASP.NET Core Identity com SQLite ou mecanismo equivalente de autenticação segura. O caminho do banco deve apontar para um local persistente, com acesso restrito e fora da raiz pública do site. O banco e suas cópias não devem ser servidos por HTTP.

### RF-04 — Criação do usuário inicial (seed)

Na inicialização de um banco novo, criar automaticamente o seguinte usuário:

| Propriedade | Valor |
|---|---|
| Usuário | `Admin` |
| Senha inicial | `Inter@2027` |
| Troca de senha obrigatória | Sim |

Regras:

- Criar o usuário inicial de maneira idempotente, sem duplicá-lo nem redefinir sua senha em reinicializações normais.
- Persistir apenas o hash seguro da senha inicial.
- Considerar essa senha temporária, destinada exclusivamente à inicialização ou recuperação autorizada.
- No primeiro login, bloquear a tela de upload e outros recursos autenticados até a alteração da senha.
- Solicitar nova senha e confirmação. Validar a política de senha configurada e impedir a reutilização da senha inicial.
- Após alteração bem-sucedida, atualizar o hash e desabilitar o indicador de troca obrigatória.
- Invalidar sessões anteriores quando a credencial for alterada, conforme o mecanismo de autenticação adotado.
- Não introduzir cadastro público de usuários ou autorrecuperação de senha, pois não fazem parte do escopo solicitado.

### RF-05 — Recuperação de senha por meio da Rocket-Tec

Caso o usuário esqueça a senha, a interface de login deve orientá-lo a solicitar a redefinição à Rocket-Tec.

A recuperação será realizada operacionalmente pela restauração de uma cópia de `database.db`.

#### Procedimento de recuperação

1. Preparar uma cópia íntegra e compatível do banco inicial, contendo o usuário `Admin`, a senha inicial definida no RF-04 (armazenada como hash) e a troca obrigatória habilitada.
2. Armazenar essa cópia em local seguro, com acesso restrito à equipe autorizada.
3. Interromper a aplicação ou bloquear o acesso ao banco antes da substituição.
4. Fazer backup do banco ativo e garantir que eventuais arquivos auxiliares do SQLite sejam tratados de forma consistente com a cópia restaurada.
5. Substituir o arquivo ativo `database.db` pela cópia de recuperação.
6. Reiniciar a aplicação e invalidar as sessões de autenticação antigas.
7. Validar o acesso com a credencial inicial e exigir novamente a troca de senha.

**Atenção:** restaurar o banco completo pode remover usuários, alterações de senha e quaisquer outras informações gravadas após a criação da cópia. A equipe deverá confirmar o impacto antes da restauração. Não realizar essa substituição automaticamente por solicitação web.

## 4. Alteração do serviço de monitoramento — modo Inter

### RF-06 — Comportamento atual

O serviço, operando no modo Inter:

1. Monitora a subpasta `Input` da pasta definida por `SharePointFolder:FolderPathInter` (referenciada originalmente como `SharePointFolder:FolderPathInter/Input`).
2. Detecta e processa os arquivos recebidos.
3. Envia o resultado para a subpasta `Input` da pasta definida por `SharePointFolder:FolderPathCondominio` (referenciada originalmente como `SharePointFolder:FolderPathCondominio/Input`).

### RF-07 — Novo comportamento

Manter o monitoramento da pasta de entrada do modo Inter e todas as regras de processamento existentes. Alterar exclusivamente o mecanismo de entrega do arquivo processado:

1. Detectar o arquivo conforme o fluxo atual.
2. Processá-lo utilizando as regras existentes.
3. Obter os valores `APICondominio:BaseUrl` e `APICondominio:Token` da configuração do serviço.
4. Enviar o resultado do processamento à APICondominio por HTTP POST, utilizando o formulário definido no RF-01:

| Campo enviado | Origem |
|---|---|
| `NomeArquivo` | Nome do arquivo resultante do processamento, preservando o nome-base e atendendo ao contrato `.txt`. |
| `Dados` | Conteúdo textual integral do arquivo resultante, respeitando a codificação original na leitura. |
| `TokenAcesso` | Valor da configuração `APICondominio:Token`. |

5. Usar `APICondominio:BaseUrl` como endereço configurado do POST. Se a configuração existente contiver somente a URL-base do servidor, compor a rota do RF-01 uma única vez; se contiver a URL completa do endpoint, utilizá-la diretamente. Inspecionar o formato existente e documentar qual convenção é adotada, sem alterar o arquivo de desenvolvimento.
6. Utilizar um cliente HTTP reutilizável, preferencialmente por meio de `IHttpClientFactory`, com timeout e suporte a cancelamento.
7. Considerar a entrega confirmada apenas após receber uma resposta de sucesso prevista no contrato (201 ou 200 para entrega idêntica).
8. Somente após a confirmação, executar as ações finais de arquivamento, movimentação, exclusão ou marcação como entregue previstas no fluxo atual.
9. **Não realizar mais a entrega na pasta `SharePointFolder:FolderPathCondominio/Input` no modo Inter**, nem mesmo como fallback em caso de falha na API.
10. Garantir que os demais modos continuem funcionando sem mudança de comportamento.

### RF-08 — Falhas na integração

- Em caso de timeout, indisponibilidade da API ou falha transitória identificável, preservar o arquivo ou seu resultado processado de modo que a entrega possa ser retomada sem perda de dados.
- Implementar ou reutilizar um mecanismo de tentativas limitadas, com intervalo progressivo, evitando loops agressivos.
- Não repetir indiscriminadamente erros de validação, autenticação ou conflitos de arquivos (400, 401, 409 e 413); registrar o erro e permitir tratamento operacional.
- Após esgotar as tentativas, manter o arquivo pendente e registrar o motivo.
- Evitar reexecutar efeitos colaterais do processamento original durante uma nova tentativa de entrega.
- Tratar a possibilidade de timeout após a gravação no servidor. O comportamento de arquivos idênticos do RF-01 reduz duplicidades enquanto o arquivo existir no destino; se o consumidor remover arquivos rapidamente, adotar mecanismo complementar de deduplicação compatível com o fluxo, ou documentar o risco de entrega repetida e a estratégia de recuperação. Não presumir garantia de entrega exatamente uma vez apenas com HTTP.
- Registrar informações diagnósticas: nome do arquivo, situação do processamento, tentativa, código HTTP e identificador de correlação, quando disponível. Não registrar tokens, senhas ou conteúdo sensível dos arquivos.

## 5. Configurações

### 5.1. Novo projeto APICondominio

A aplicação deve ler o diretório de destino na chave obrigatória:

```json
{
  "InputFolder": {
    "Path": "/caminho/para/input"
  }
}
```

O caminho é ilustrativo. Além dessa chave, configurar o SQLite, o token esperado, o limite de upload e as opções de autenticação conforme a implementação.

- Chave sugerida para o token esperado no servidor: `Autenticacao:TokenAcesso`.
- Nome do banco local: `database.db`.
- Validar configurações necessárias na inicialização. Criar a pasta de destino quando permitido e previsto para o ambiente ou informar falha de configuração claramente.
- Garantir permissão de escrita à identidade que executa a aplicação e acesso adequado ao processo consumidor. A pasta deve estar fora da raiz pública da aplicação.

### 5.2. Serviço de monitoramento existente

Mudanças de configuração já informadas pelo solicitante:

| Chave | Situação |
|---|---|
| `SharePointFolder:FolderPathInter` | Mantida. |
| `SharePointFolder:FolderPathCondominio` | Removida. |
| `APICondominio:BaseUrl` | Acrescentada; endereço da API. |
| `APICondominio:Token` | Acrescentada; token de autenticação utilizado no POST. |
| Demais configurações | Permanecem inalteradas. |

O serviço deve consumir as novas chaves e deixar de depender de `SharePointFolder:FolderPathCondominio` no modo Inter. Inspecionar todas as referências à chave removida; se outros modos dependerem dela, registrar a incompatibilidade e propor uma solução que preserve seu comportamento antes de remover referências indiscriminadamente.

> **Restrição obrigatória:** não editar, sobrescrever ou reformatar o `appsettings.json` de desenvolvimento existente. Caso alguma configuração necessária esteja ausente ou incompatível, registrar a necessidade e solicitar orientação antes de alterar esse arquivo. A criação de configurações próprias do novo projeto não autoriza modificar o arquivo existente.

## 6. Requisitos não funcionais

| ID | Requisito |
|---|---|
| RNF-01 | Utilizar HTTPS nas comunicações e cookies de sessão com configurações de segurança apropriadas. |
| RNF-02 | Armazenar senhas com hash seguro e salt, preferencialmente pelo mecanismo do ASP.NET Core Identity. |
| RNF-03 | Validar tokens sem expô-los em URLs, mensagens de erro ou logs; realizar comparação segura. |
| RNF-04 | Proteger formulários web autenticados contra CSRF e aplicar limitação de tentativas de login. |
| RNF-05 | Impedir path traversal e acesso fora da pasta autorizada, inclusive por links simbólicos ou redirecionamentos de caminho não confiáveis. |
| RNF-06 | Aplicar limites de tamanho e validar extensões no servidor; arquivos devem ser tratados como dados, nunca executados. |
| RNF-07 | Garantir integridade na gravação e lidar com operações concorrentes, sem arquivos parciais visíveis ao consumidor. |
| RNF-08 | Manter logs estruturados, sem exposição de dados sensíveis. |
| RNF-09 | Utilizar operações assíncronas de I/O e padrões de tratamento de exceção compatíveis com a solução. |
| RNF-10 | Manter compatibilidade com a execução e o processamento existentes, evitando alterações não relacionadas ao escopo. |
| RNF-11 | Persistir o SQLite e o diretório de entrada entre reinicializações e implantações; documentar permissões, backups e recuperação. |

## 7. Critérios de aceitação e cenários de teste

Implementar testes automatizados unitários e de integração quando aplicáveis. Utilizar diretórios temporários, SQLite isolado e credenciais fictícias nos testes.

| ID | Cenário | Resultado esperado |
|---|---|---|
| CA-01 | POST com os três campos válidos e token correto | HTTP 201 e arquivo .txt criado em `InputFolder:Path` com nome e conteúdo esperados. |
| CA-02 | Nome sem extensão ou com `.txt` | Extensão .txt única no destino. |
| CA-03 | Token ausente ou incorreto | HTTP 401; nenhum arquivo criado. |
| CA-04 | Nome inválido, tentativa de acessar pasta externa ou extensão diferente | HTTP 400; nenhum arquivo criado fora do destino. |
| CA-05 | Campo obrigatório ausente ou tamanho excedido | Requisição rejeitada com código adequado. |
| CA-06 | Dados com acentos e múltiplas linhas | Conteúdo textual preservado, com codificação compatível. |
| CA-07 | Repetição do POST com mesmo nome e conteúdo | HTTP 200; nenhum arquivo adicional enquanto o original existir. |
| CA-08 | Mesmo nome com conteúdo diferente | HTTP 409; arquivo original preservado. |
| CA-09 | Acesso web sem autenticação | Redirecionamento ao login ou acesso negado, sem upload. |
| CA-10 | Primeira inicialização do SQLite | Usuário Admin criado com hash e troca obrigatória. |
| CA-11 | Primeiro login com a senha inicial | Tela de troca obrigatória; upload bloqueado. |
| CA-12 | Alteração válida de senha e reinicialização | Login com nova senha; seed não redefine a credencial. |
| CA-13 | Upload manual de .txt e .json | Arquivo salvo no destino com nome e bytes preservados. |
| CA-14 | Upload manual de extensão não permitida | Rejeição no servidor, sem gravação. |
| CA-15 | Restauração autorizada da cópia inicial do SQLite | Acesso com senha inicial, nova troca obrigatória e sessões anteriores invalidadas. |
| CA-16 | Processamento bem-sucedido no modo Inter | Conteúdo resultante entregue por POST com os campos e token corretos. |
| CA-17 | Entrega bem-sucedida no modo Inter | Nenhuma gravação de entrega na antiga pasta de condomínio; finalização conforme fluxo existente. |
| CA-18 | API indisponível, timeout ou erro transitório | Tentativas controladas, registro de falha e arquivo preservado até confirmação. |
| CA-19 | API retorna erro de autenticação ou conflito | Falha registrada, sem descarte do arquivo ou repetição indiscriminada. |
| CA-20 | Falha ou concorrência durante a gravação | Sem exposição de arquivo parcial ou sobrescrita indevida. |
| CA-21 | Execução dos outros modos de monitoramento | Comportamento original preservado. |
| CA-22 | Inspeção do Git diff ao final | `appsettings.json` de desenvolvimento existente permanece intacto. |
| CA-23 | Verificação de logs, respostas e diretórios públicos | Nenhum token, senha, banco de dados ou arquivo recebido indevidamente exposto. |
| CA-24 | Gravação falha por indisponibilidade de armazenamento | API retorna erro; serviço não confirma a entrega nem descarta o arquivo. |

## 8. Plano de implementação sugerido

1. **Análise:** mapear a arquitetura e o fluxo atual do modo Inter, formato do arquivo processado, codificação, ações de finalização e referências às configurações alteradas.
2. **Novo projeto:** criar APICondominio e configurar ASP.NET Core, SQLite, autenticação e opções.
3. **Recepção:** implementar serviço compartilhado de gravação segura e o endpoint POST.
4. **Interface web:** implementar login, troca de senha, logout e upload manual.
5. **Recuperação:** preparar e testar a cópia inicial do SQLite e documentar o procedimento da Rocket-Tec.
6. **Integração:** substituir apenas a etapa de entrega do modo Inter pelo cliente HTTP.
7. **Resiliência:** implementar o tratamento de falhas, confirmação de entrega, tentativas e proteção contra duplicidades.
8. **Validação:** executar os testes de integração e regressão e revisar as diferenças no repositório.
9. **Documentação:** atualizar o README, com instruções de execução, exemplo de requisição, configuração, publicação e recuperação.

## 9. Decisões e pontos de validação antes da implementação

- Confirmar a versão do .NET e os padrões de arquitetura após análise da solução.
- Confirmar a rota definitiva da API e a composição da URL usando o valor de `APICondominio:BaseUrl` já existente.
- Confirmar a configuração do token esperado no servidor e a correspondência com o token do cliente.
- Confirmar se o arquivo resultante do modo Inter é textual e compatível com a extensão .txt e com a codificação adotada.
- Confirmar política de arquivos vazios, limite de tamanho, colisões de nomes e deduplicação após consumo do arquivo de destino.
- Confirmar o local persistente e seguro do SQLite e da sua cópia de recuperação.
- Definir quantitativo de tentativas, timeout e intervalos conforme o comportamento do ambiente.

Os pontos acima são decisões técnicas propostas ou condições ainda não especificadas; não devem modificar os requisitos explícitos. Se uma decisão bloquear a implementação ou exigir mudança de comportamento existente fora do escopo, solicitar validação ao responsável.

## 10. Definição de pronto (Definition of Done)

A entrega estará concluída quando:

- [ ] Projeto `APICondominio` criado, compilando e executando em ASP.NET Core.
- [ ] Endpoint POST validado e integração funcionando com os três campos acordados.
- [ ] Interface web autenticada permitindo upload de .txt e .json.
- [ ] SQLite local com usuário inicial, hash de senha e troca obrigatória implementados.
- [ ] Procedimento de recuperação da Rocket-Tec documentado e testado.
- [ ] Serviço de monitoramento atualizado no modo Inter para entrega via HTTP POST.
- [ ] Antiga entrega em pasta de condomínio desativada exclusivamente no modo Inter.
- [ ] Falhas de entrega não causam perda do arquivo nem sobrescrita silenciosa.
- [ ] Testes previstos executados, com resultados registrados e regressões corrigidas.
- [ ] Demais funcionalidades e modos preservados.
- [ ] Arquivo `appsettings.json` de desenvolvimento existente integralmente preservado.
- [ ] README atualizado com procedimentos de execução, configuração e operação.
- [ ] Relatório final contendo resumo das alterações, arquivos modificados, decisões técnicas e resultados dos testes.
