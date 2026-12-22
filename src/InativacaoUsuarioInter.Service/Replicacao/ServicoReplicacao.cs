using System.Diagnostics;
using InativacaoUsuarioInter.Service.Arquivos;
using InativacaoUsuarioInter.Service.Ciclo;
using InativacaoUsuarioInter.Service.Configuracao;
using InativacaoUsuarioInter.Service.Estado;
using InativacaoUsuarioInter.Service.Resiliencia;
using InativacaoUsuarioInter.Service.Telemetria;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;

namespace InativacaoUsuarioInter.Service.Replicacao;

/// <summary>
/// Entrega Inter → Condomínio pela APICondominio (feature 003, specs/003-api-condominio/contracts/entrega-inter.md; fila,
/// reconciliação e limpeza como na feature 002).
/// </summary>
public interface IServicoReplicacao
{
    Task EntregarPendentesAsync(CancellationToken cancelamento);
}

/// <summary>
/// Esvazia a fila <c>{FolderPathInter}/Output</c>: reconcilia os arquivos da fila com o diário pelo hash (research R-04)
/// e envia cada pendente à APICondominio (<c>POST …/api/arquivos</c>, contracts/entrega-inter.md) com o nome original.
/// A gravação atômica e a idempotência são da API: 201 ou 200 → <c>Entregue</c> durável, e só então o arquivo sai de
/// <c>Output</c> (ou vai para <c>Processed</c>, se for herdado da versão anterior, FR-004a). 409 (o Condomínio ainda tem
/// outro conteúdo com esse nome) espera na fila. Timeout, conexão e 5xx são transitórios (pipeline <c>api-condominio</c>);
/// 400/413/conteúdo inválido reagendam o arquivo, 429 respeita o <c>Retry-After</c> e 401 suspende a fila com uma sonda
/// (<see cref="AgendaReenvio"/>, só em memória); todos ficam em <c>entrega.ultima_falha</c>. O Inter não grava nada
/// no servidor do Condomínio e não envia <c>traceparent</c>: o contexto fica só no diário (<c>entrega.traceparent</c>).
/// </summary>
internal sealed partial class ServicoReplicacao(
    ConfiguracaoServico configuracao,
    IPoliticaFluxo politica,
    IArmazenamentoEstado estado,
    ProvedorPipelines pipelines,
    IClienteApiCondominio clienteApi,
    AgendaReenvio agenda,
    EstadoDependenciasCiclo dependencias,
    IPontoFalha pontoFalha,
    TimeProvider relogio,
    ILogger<ServicoReplicacao> logger) : IServicoReplicacao
{
    /// <summary>Quantos hashes de <c>Output</c> foram calculados na última reconciliação (os demais vieram do cache, T098).</summary>
    public int HashesCalculadosNoUltimoCiclo { get; private set; }

    /// <summary>Motivo gravado em <c>entrega.ultima_falha</c> quando o nome ainda está ocupado no Condomínio (409).</summary>
    public const string DestinoOcupado = "DestinoOcupado";

    /// <summary>Motivo gravado quando o arquivo da fila não é UTF-8 válido (nada é enviado).</summary>
    public const string ConteudoInvalido = "ConteudoInvalido";

    /// <summary>Motivo gravado em um 429.</summary>
    public const string Adiada429 = "Adiada429";

    public async Task EntregarPendentesAsync(CancellationToken cancelamento)
    {
        HashesCalculadosNoUltimoCiclo = 0;
        if (!politica.Replica || politica.PastaSaida is not { } saida)
        {
            return;
        }

        var orcamento = dependencias.Orcamento;
        try
        {
            dependencias.ArquivosOutputDesconhecidos = await pipelines.ExecutarAsync(
                Dependencias.PastaLocal, ct => new ValueTask<int>(ReconciliarAsync(saida, ct)), orcamento, cancelamento);
        }
        catch (Exception excecao) when (ClassificadorErros.Capturavel(excecao, cancelamento))
        {
            dependencias.MarcarIndisponivel(Dependencias.PastaLocal, pipelines.Classificar(Dependencias.PastaLocal, excecao), relogio.GetUtcNow());
            return;
        }

        agenda.IniciarCiclo();
        foreach (var entrega in await estado.ListarEntregasPendentesAsync(cancelamento))
        {
            if (dependencias.Indisponivel(Dependencias.Replicacao))
            {
                return;
            }

            // Agenda de reenvio (US3): recusas e adiamentos esperam; com a fila suspensa por 401, só a sonda passa.
            if (!agenda.Elegivel(entrega.Hash, entrega.NomeOutput))
            {
                continue;
            }

            var origem = Path.Combine(saida, entrega.NomeOutput);
            if (!File.Exists(origem) && !await RestaurarNaFilaAsync(origem, entrega.Hash, cancelamento))
            {
                LogOrigemAusente(logger, entrega.NomeOutput);
                agenda.DescartarSonda(entrega.Hash, entrega.NomeOutput);
                continue;
            }

            byte[] conteudo;
            try
            {
                conteudo = await pipelines.ExecutarAsync(
                    Dependencias.PastaLocal, ct => new ValueTask<byte[]>(File.ReadAllBytesAsync(origem, ct)), orcamento, cancelamento);
            }
            catch (Exception excecao) when (ClassificadorErros.Capturavel(excecao, cancelamento))
            {
                dependencias.MarcarIndisponivel(Dependencias.PastaLocal, pipelines.Classificar(Dependencias.PastaLocal, excecao), relogio.GetUtcNow());
                return;
            }

            // Nome original, nunca renomeado (bug nome-original-sem-trace). Entregas antigas não guardavam o nome de destino.
            var nome = entrega.NomeDestino ?? entrega.NomeOutput;
            var tentativa = entrega.Tentativas + 1;
            using var atividade = Instrumentacao.Iniciar("replicacao.enviar", configuracao.Instancia.ToString(), ActivityKind.Client);
            atividade?.SetTag(Instrumentacao.Atributos.Arquivo, entrega.NomeOutput);
            atividade?.SetTag(Instrumentacao.Atributos.ChaveIdempotencia, entrega.Hash);
            atividade?.SetTag(Instrumentacao.Atributos.Tentativa, tentativa);
            ResultadoEnvio resultado;
            Exception? falhaTentativa = null;
            var requisicao = 0;
            try
            {
                resultado = await pipelines.ExecutarAsync(
                    Dependencias.Replicacao,
                    async ct =>
                    {
                        // Cada requisição HTTP, inclusive as retentativas do pipeline no ciclo, é registrada (FR-025, T094).
                        requisicao++;
                        try
                        {
                            var resposta = await clienteApi.EnviarAsync(nome, conteudo, ct);
                            if (resposta.Tipo != TipoResultadoEnvio.ConteudoInvalido)
                            {
                                var situacao = resposta.Tipo == TipoResultadoEnvio.Entregue ? "Entregue" : UltimaFalha(resposta);
                                LogRequisicao(
                                    logger,
                                    resposta.Tipo is TipoResultadoEnvio.Entregue or TipoResultadoEnvio.DestinoOcupado ? LogLevel.Information : LogLevel.Warning,
                                    requisicao,
                                    entrega.NomeOutput,
                                    situacao,
                                    tentativa,
                                    ClienteApiCondominio.Descrever(resposta.CodigoHttp),
                                    resposta.Correlacao ?? "-");
                            }

                            return resposta;
                        }
                        catch (Exception falha) when (falha is not OperationCanceledException || !cancelamento.IsCancellationRequested)
                        {
                            falhaTentativa = falha;
                            var http = falha as ApiCondominioTransitoriaException;
                            LogRequisicao(
                                logger,
                                LogLevel.Warning,
                                requisicao,
                                entrega.NomeOutput,
                                http?.UltimaFalha ?? pipelines.Classificar(Dependencias.Replicacao, falha).Categoria.ToString(),
                                tentativa,
                                ClienteApiCondominio.Descrever(http?.StatusCode),
                                http?.Correlacao ?? "-");
                            throw;
                        }
                    },
                    orcamento,
                    cancelamento);
            }
            catch (Exception excecao) when (ClassificadorErros.Capturavel(excecao, cancelamento))
            {
                // Circuito aberto no meio das retentativas: o motivo é a falha da última tentativa (ex.: Http503).
                var causa = excecao is BrokenCircuitException && falhaTentativa is not null ? falhaTentativa : excecao;
                var erro = pipelines.Classificar(Dependencias.Replicacao, causa);
                var http = causa as ApiCondominioTransitoriaException;
                var falha = http?.UltimaFalha ?? erro.Categoria.ToString();
                dependencias.MarcarIndisponivel(Dependencias.Replicacao, erro, relogio.GetUtcNow());

                // Fila suspensa por 401: resposta transitória da sonda não prova o token; a suspensão é renovada e a
                // próxima sonda só sai no intervalo seguinte (no máximo uma por intervalo, FR-023, T112).
                agenda.ManterSuspensao(espera: null);
                await estado.RegistrarFalhaEntregaAsync(entrega.Hash, entrega.NomeOutput, falha, cancelamento);
                Marcar(atividade, "transitoria", falha, http?.StatusCode);
                LogTentativa(logger, LogLevel.Warning, entrega.NomeOutput, falha, tentativa, ClienteApiCondominio.Descrever(http?.StatusCode), http?.Correlacao ?? "-");
                continue;
            }

            if (resultado.Tipo != TipoResultadoEnvio.Entregue)
            {
                // Resposta tratada sem entrega: não é indisponibilidade da API (nunca marca a dependência indisponível).
                var falha = UltimaFalha(resultado);
                await estado.RegistrarFalhaEntregaAsync(entrega.Hash, entrega.NomeOutput, falha, cancelamento);
                Agendar(entrega, resultado);
                // 409 e 429 são condições passageiras do destino (contracts/entrega-inter.md): transitórias (T109).
                var classe = resultado.Tipo is TipoResultadoEnvio.DestinoOcupado or TipoResultadoEnvio.Adiada ? "transitoria" : "definitiva";
                Marcar(atividade, classe, falha, resultado.CodigoHttp);
                LogTentativa(
                    logger,
                    resultado.Tipo == TipoResultadoEnvio.DestinoOcupado ? LogLevel.Information : LogLevel.Warning,
                    entrega.NomeOutput,
                    falha,
                    tentativa,
                    ClienteApiCondominio.Descrever(resultado.CodigoHttp),
                    resultado.Correlacao ?? "-");
                continue;
            }

            // A API já tem o arquivo (201 criado, 200 idêntico): registra Entregue de forma durável. O token foi aceito:
            // se a fila estava suspensa por 401, esta era a sonda e as demais voltam neste mesmo ciclo.
            agenda.RegistrarSucesso(entrega.Hash, entrega.NomeOutput);
            agenda.LiberarDependencia();
            pontoFalha.Atingido(PontoFalha.AposEnvioApi);
            var traceparent = Activity.Current?.IdFormat == ActivityIdFormat.W3C ? Activity.Current.Id : null;
            await estado.RegistrarEntregaAsync(entrega.Hash, entrega.NomeOutput, nome, traceparent, relogio.GetUtcNow(), cancelamento);
            Marcar(atividade, "sucesso", "Entregue", resultado.CodigoHttp);
            LogTentativa(
                logger, LogLevel.Information, entrega.NomeOutput, "Entregue", tentativa, ClienteApiCondominio.Descrever(resultado.CodigoHttp), resultado.Correlacao ?? "-");

            // Entregue de forma durável: só agora sai da fila (FR-008). Falha aqui é retomada na próxima reconciliação.
            pontoFalha.Atingido(PontoFalha.AposRegistrarEntregue);
            try
            {
                await pipelines.ExecutarAsync(
                    Dependencias.PastaLocal, ct => new ValueTask(LimparSaidaAsync(origem, entrega.Hash, ct)), orcamento, cancelamento);
            }
            catch (Exception excecao) when (ClassificadorErros.Capturavel(excecao, cancelamento))
            {
                dependencias.MarcarIndisponivel(Dependencias.PastaLocal, pipelines.Classificar(Dependencias.PastaLocal, excecao), relogio.GetUtcNow());
            }
        }
    }

    private async Task<int> ReconciliarAsync(string saida, CancellationToken cancelamento)
    {
        if (!Directory.Exists(saida))
        {
            return 0;
        }

        var desconhecidos = 0;
        foreach (var caminho in Directory.EnumerateFiles(saida).ToList())
        {
            if (Entrada.LeitorArquivo.FormatoPorExtensao(caminho) is null)
            {
                continue;
            }

            // Só calcula o hash de arquivos novos ou alterados (nome, tamanho e data de escrita), para que o
            // custo do ciclo não cresça com o tamanho da fila (Princípio VI, T098).
            var info = new FileInfo(caminho);
            var escritoEm = new DateTimeOffset(DateTime.SpecifyKind(info.LastWriteTimeUtc, DateTimeKind.Utc));
            var hash = await estado.ObterHashOutputAsync(info.Name, info.Length, escritoEm, cancelamento);
            if (hash is null)
            {
                hash = await HashConteudo.CalcularArquivoAsync(caminho, cancelamento);
                HashesCalculadosNoUltimoCiclo++;
                await estado.RegistrarHashOutputAsync(info.Name, info.Length, escritoEm, hash, cancelamento);
            }

            // Já entregue (reinício entre "Entregue" e a remoção, ou histórico da versão anterior): só limpa a fila.
            // A entrega é do arquivo da fila (nome + conteúdo): o mesmo conteúdo vindo de outra origem tem outro nome
            // e é entregue de novo (bug ja-inativo-sem-replicacao).
            if (await estado.ObterEntregaAsync(hash, info.Name, cancelamento) is { Estado: EstadosEntrega.Entregue } entregue)
            {
                LogJaEntregue(logger, info.Name, entregue.NomeDestino);
                await LimparSaidaAsync(caminho, hash, cancelamento);
                continue;
            }

            var parte = await estado.ObterParteAsync(hash, cancelamento);
            if (parte is { Tipo: TiposParte.Integral or TiposParte.Sucesso })
            {
                await estado.GarantirEntregaAsync(hash, Path.GetFileName(caminho), cancelamento);
                continue;
            }

            // Sem prova de conclusão no Inter: nunca entregar nem remover (FR-011, análise N2).
            desconhecidos++;
            LogDesconhecido(logger, Path.GetFileName(caminho), hash);
        }

        return desconhecidos;
    }

    /// <summary>
    /// Research R-04: remove <paramref name="caminho"/> da fila se <c>Processed</c> já tem o mesmo conteúdo (mesmo nome ou
    /// nome de colisão); senão o move para <c>Processed</c> (arquivo herdado, cujo histórico vivia em <c>Output</c>).
    /// </summary>
    private async Task LimparSaidaAsync(string caminho, string hash, CancellationToken cancelamento)
    {
        if (!File.Exists(caminho))
        {
            return;
        }

        using var atividade = Instrumentacao.Iniciar("replicacao.limpar_output", configuracao.Instancia.ToString());
        var nome = Path.GetFileName(caminho);
        atividade?.SetTag(Instrumentacao.Atributos.Arquivo, nome);
        atividade?.SetTag(Instrumentacao.Atributos.ChaveIdempotencia, hash);
        var noHistorico = Path.Combine(politica.PastaConcluidos, nome);
        var colisao = Path.Combine(politica.PastaConcluidos, NomeadorPartes.Colisao(nome, hash));
        if (await MesmoConteudoAsync(noHistorico, hash, cancelamento)
            || await MesmoConteudoAsync(colisao, hash, cancelamento)
            || await HistoricoGravadoAsync(hash, cancelamento))
        {
            // O histórico já está em Processed (possivelmente mesclado com outra parte do mesmo original).
            File.Delete(caminho);
            ExcluirSeExistir(caminho + GerenciadorArquivos.SufixoTraceparent);
            atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, "removido");
            return;
        }

        // Herdado da versão anterior (histórico vivia em Output): vai para Processed com o nome original; colisão → mescla.
        ExcluirSeExistir(caminho + GerenciadorArquivos.SufixoTraceparent);
        await MescladorHistorico.MoverAsync(caminho, noHistorico, cancelamento);
        atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, "movido_para_processed");
        LogHerdadoMovido(logger, nome);
    }

    /// <summary>
    /// A parte foi gerada pelo serviço e o seu histórico existe fora de <c>Output</c> (em <c>Processed</c>, com o nome
    /// original, possivelmente mesclado com outra parte do mesmo original). Partes herdadas da versão anterior tinham
    /// <c>caminho_final</c> na própria fila; histórico ausente também cai no caminho de mover para <c>Processed</c>.
    /// </summary>
    private async Task<bool> HistoricoGravadoAsync(string hash, CancellationToken cancelamento)
    {
        if (await estado.ObterParteAsync(hash, cancelamento) is not { Tipo: TiposParte.Integral or TiposParte.Sucesso } parte
            || politica.PastaSaida is not { } saida
            || !File.Exists(parte.CaminhoFinal))
        {
            return false;
        }

        var pasta = Path.GetDirectoryName(Path.GetFullPath(parte.CaminhoFinal));
        return !string.Equals(
            pasta?.TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(saida).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Entrega pendente sem o arquivo na fila: recria a cópia a partir de <c>Processed</c>, se o hash conferir.</summary>
    private async Task<bool> RestaurarNaFilaAsync(string origem, string hash, CancellationToken cancelamento)
    {
        try
        {
            return await pipelines.ExecutarAsync(
                Dependencias.PastaLocal,
                async ct =>
                {
                    if (await estado.ObterParteAsync(hash, ct) is not { } parte
                        || !await MesmoConteudoAsync(parte.CaminhoFinal, hash, ct))
                    {
                        return false;
                    }

                    await EscritorAtomico.GravarAsync(origem, await File.ReadAllBytesAsync(parte.CaminhoFinal, ct), ct);
                    return true;
                },
                dependencias.Orcamento,
                cancelamento);
        }
        catch (Exception excecao) when (ClassificadorErros.Capturavel(excecao, cancelamento))
        {
            dependencias.MarcarIndisponivel(Dependencias.PastaLocal, pipelines.Classificar(Dependencias.PastaLocal, excecao), relogio.GetUtcNow());
            return false;
        }
    }

    /// <summary>Aplica a agenda de reenvio a uma resposta tratada sem entrega (contracts/entrega-inter.md).</summary>
    private void Agendar(EntregaPendente entrega, ResultadoEnvio resultado)
    {
        switch (resultado.Tipo)
        {
            case TipoResultadoEnvio.Recusada when resultado.CodigoHttp == 401:
                // Token recusado: vale para a fila inteira; uma sonda por intervalo (nunca leva a API a responder 429).
                agenda.SuspenderDependencia();
                return;
            case TipoResultadoEnvio.ConteudoInvalido:
                // Nada foi enviado, então o token não foi testado: se era a sonda, a próxima entrega assume (T080).
                agenda.RegistrarRecusa(entrega.Hash, entrega.NomeOutput);
                agenda.DescartarSonda(entrega.Hash, entrega.NomeOutput);
                return;
            case TipoResultadoEnvio.Recusada:
                agenda.RegistrarRecusa(entrega.Hash, entrega.NomeOutput);
                break;
            case TipoResultadoEnvio.Adiada:
                agenda.RegistrarAdiamento(entrega.Hash, entrega.NomeOutput, resultado.RetryAfter);
                break;
            case TipoResultadoEnvio.DestinoOcupado:
                // 409: tenta de novo no próximo ciclo (máximo 1 por ciclo).
                break;
        }

        // Fila suspensa por 401: só uma resposta posterior à checagem do token a libera (T103). As demais (429, 400
        // FORMULARIO_INVALIDO, 3xx/403/404/405) encerram as tentativas da fila no ciclo, sem promover outra sonda (T097).
        if (ClienteApiCondominio.TokenAceito(resultado))
        {
            agenda.LiberarDependencia();
        }
        else
        {
            agenda.ManterSuspensao(resultado.Tipo == TipoResultadoEnvio.Adiada ? resultado.RetryAfter : null);
        }
    }

    /// <summary>Valor de <c>entrega.ultima_falha</c> para uma resposta tratada sem entrega.</summary>
    internal static string UltimaFalha(ResultadoEnvio resultado) => resultado.Tipo switch
    {
        TipoResultadoEnvio.DestinoOcupado => DestinoOcupado,
        TipoResultadoEnvio.Adiada => Adiada429,
        TipoResultadoEnvio.ConteudoInvalido => ConteudoInvalido,
        _ => FormattableString.Invariant($"Recusada{resultado.CodigoHttp}"),
    };

    private static void Marcar(Activity? atividade, string resultado, string detalhe, int? codigoHttp)
    {
        atividade?.SetTag(Instrumentacao.Atributos.Resultado, resultado);
        atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, detalhe);
        if (codigoHttp is { } codigo)
        {
            atividade?.SetTag(Instrumentacao.Atributos.StatusHttp, codigo);
        }
    }

    private static async Task<bool> MesmoConteudoAsync(string caminho, string hash, CancellationToken cancelamento) =>
        File.Exists(caminho) && string.Equals(await HashConteudo.CalcularArquivoAsync(caminho, cancelamento), hash, StringComparison.Ordinal);

    private static void ExcluirSeExistir(string caminho)
    {
        if (File.Exists(caminho))
        {
            File.Delete(caminho);
        }
    }

    [LoggerMessage(Message = "Requisição {Requisicao} da entrega de {Arquivo} à APICondominio: {Situacao} (tentativa {Tentativa}, HTTP {CodigoHttp}, correlação {Correlacao}).")]
    private static partial void LogRequisicao(
        ILogger logger, LogLevel level, int requisicao, string arquivo, string situacao, int tentativa, string codigoHttp, string correlacao);

    [LoggerMessage(Message = "Entrega de {Arquivo} à APICondominio: {Situacao} (tentativa {Tentativa}, HTTP {CodigoHttp}, correlação {Correlacao}).")]
    private static partial void LogTentativa(ILogger logger, LogLevel level, string arquivo, string situacao, int tentativa, string codigoHttp, string correlacao);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Arquivo {Arquivo} (hash {Hash}) em Output não foi gerado pelo serviço; não será entregue (ARQUIVO_OUTPUT_DESCONHECIDO).")]
    private static partial void LogDesconhecido(ILogger logger, string arquivo, string hash);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Entrega pendente de {Arquivo} sem origem em Output nem em Processed; ignorada.")]
    private static partial void LogOrigemAusente(ILogger logger, string arquivo);

    [LoggerMessage(Level = LogLevel.Information, Message = "Arquivo {Arquivo} em Output já foi entregue ao Condomínio como {Destino}; sai da fila sem novo envio.")]
    private static partial void LogJaEntregue(ILogger logger, string arquivo, string? destino);

    [LoggerMessage(Level = LogLevel.Information, Message = "Arquivo {Arquivo} já entregue foi movido de Output para Processed (histórico da versão anterior).")]
    private static partial void LogHerdadoMovido(ILogger logger, string arquivo);
}
