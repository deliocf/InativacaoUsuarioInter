# ADR 0002 — APICondominio como processo separado (aplicação web no IIS)

- **Status**: Aceito em 2026-12-18 por deliocf (responsável técnico, conforme Governance da constituição)
- **Data**: 2026-12-18
- **Contexto da feature**: [specs/003-api-condominio](../../specs/003-api-condominio/)
- **Princípios envolvidos**: I (monólito primeiro), II, III, IV, V, VI; seção "Restrições Técnicas" (plataforma Worker Service)

## Contexto

O Inter entrega hoje os arquivos de inativação copiando-os direto na pasta `{FolderPathCondominio}/Input`. Para isso, o servidor do Inter precisa de acesso de escrita ao sistema de arquivos do Condomínio. O solicitante pediu duas coisas (SDD `Requisitos/APICondominio_Especificacao_SDD.md`):

1. O Inter passa a entregar por HTTP autenticado, sem acesso à pasta do Condomínio.
2. Uma interface web para que a operação envie arquivos manualmente.

Ambas exigem um processo que **receba** requisições pela rede do lado do Condomínio. Pelas clarificações de 2026-12-18, esse processo fica publicado na internet e roda no IIS.

O Princípio I proíbe um novo processo ou endpoint de rede sem ADR que demonstre ao menos uma necessidade que o monólito não atende.

## Decisão

Criar a aplicação ASP.NET Core `src/APICondominio`, implantada como site no IIS do servidor do Condomínio, separada do serviço de monitoramento e do seu instalador. O serviço de monitoramento continua sendo um único Worker Service. No modo Inter, ele só troca a cópia de arquivo por um POST à APICondominio.

## Justificativa (critérios do Princípio I)

- **Fronteira organizacional e de segurança**: o Inter e o Condomínio são ambientes distintos. O pedido é justamente **retirar** do Inter a credencial e o acesso de escrita ao sistema de arquivos do Condomínio, trocando-os por um token de escopo único (criar arquivo de entrada) que pode ser revogado. O monólito não pode receber chamadas de rede sem virar ele mesmo um servidor web dentro do serviço Windows do Condomínio, o que misturaria o ciclo de inativação com uma superfície exposta à internet.
- **Isolamento de falha exigido**: a interface publicada na internet não pode derrubar nem atrasar o worker de inativação do Condomínio. Com processos separados, uma queda ou sobrecarga do site deixa o worker intacto, e vice-versa. As entregas esperam na fila `Output` do Inter.

## Alternativas consideradas

| Alternativa | Por que foi rejeitada |
| --- | --- |
| Manter a cópia por pasta compartilhada | Contraria o pedido: o Inter continuaria com acesso de escrita ao Condomínio e não haveria upload manual |
| Hospedar Kestrel dentro do Worker Service do Condomínio | Mistura o ciclo de inativação com uma superfície pública. Uma reciclagem ou vulnerabilidade do site afetaria o worker. E a hospedagem no IIS foi a escolhida |
| Fila ou broker (ex.: RabbitMQ) entre Inter e Condomínio | Infraestrutura nova sem necessidade medida. Não atende ao upload manual |
| SFTP ou compartilhamento com conta restrita | Não atende à interface web nem ao contrato HTTP pedido |

## Consequências e como a constituição continua atendida

- **I**: a nova fronteira de rede é uma só (Inter → APICondominio), e a APICondominio não acessa o estado de outro módulo. Ela só grava na pasta de entrada, que é o mesmo contrato de arquivo que o Condomínio já consome. **Não há** biblioteca compartilhada entre os processos: o contrato HTTP é documentado e testado dos dois lados.
- **II**: o envio do Inter usa o pipeline Polly da dependência `api-condominio` (timeout, retry com jitter só para transitórios, circuit breaker, orçamento do ciclo). A gravação no destino da API tem o pipeline `destino`.
- **III**: a gravação é idempotente por nome + SHA-256 (200 para conteúdo idêntico, 409 para conflito, nunca sobrescreve). A reentrega depois do consumo é inofensiva, porque a inativação no Condomínio é idempotente.
- **IV**: spans e métricas nos dois lados, sem propagar trace Inter → Condomínio (emenda 2.0.0), sem dados pessoais na telemetria.
- **V**: testes de contrato HTTP dos dois lados e injeção de falhas com a API real em Kestrel (latência, porta fechada, 4xx/5xx, destino sem permissão, concorrência, queda entre o temporário e o rename).
- **VI**: limites de corpo (1 MiB), de concorrência (16 + 32 na fila) e de memória do limitador (10.000 origens). Orçamento: p95 ≤ 2 s por envio de até 1 MiB com 10 simultâneos.
- **Restrições técnicas (plataforma)**: a constituição fixa "Worker Service" para o serviço. A APICondominio é uma aplicação web (`Microsoft.NET.Sdk.Web`, .NET 10), e esta é a exceção registrada. As demais restrições valem para ela: `Nullable`, avisos como erro, configuração validada na partida, segredos fora do versionamento, sinal de saúde.
- **Custo operacional**: mais um componente para instalar e monitorar (site no IIS, certificado, Hosting Bundle) e um manual próprio.

## Escopo e validade da exceção

Vale somente para a APICondominio desta feature. Qualquer outro processo ou endpoint precisa de ADR próprio. Revisar este ADR se o Condomínio passar a ter outro canal de entrada ou se a interface web ganhar funções além do upload.
