using System.Globalization;
using APICondominio.Configuracao;
using APICondominio.Identidade;
using APICondominio.Recebimento;
using APICondominio.Telemetria;
using Microsoft.Extensions.Options;

namespace APICondominio;

/// <summary>Etapa de partida executada antes do servidor aceitar requisições (ex.: migrações e seed da base, US4).</summary>
internal interface IEtapaPartida
{
    Task ExecutarAsync(CancellationToken cancelamento);
}

/// <summary>
/// Preparação na partida, antes do servidor web (os <c>IHostedService</c> do usuário iniciam antes dele): cria
/// <c>DiretorioDados</c> e <c>Logs</c>, exige que <c>InputFolder:Path</c> exista (ou a cria, só com
/// <c>CriarSeAusente=true</c>) e executa as etapas registradas. Qualquer falha impede a partida (fail-fast). As options já
/// foram validadas (<c>ValidateOnStart</c>). Os acessos às pastas têm prazo,
/// <c>Resiliencia:Destino:TimeoutOperacaoSegundos</c>: um compartilhamento parado impede a partida com uma mensagem, em vez
/// de travá-la (T124, Princípio II).
/// </summary>
internal sealed partial class InicializacaoAplicacao(
    IOptions<InputFolderOptions> entrada,
    IOptions<ArmazenamentoOptions> armazenamento,
    IOptions<ResilienciaDestinoOptions> resiliencia,
    IEnumerable<IEtapaPartida> etapas,
    IPontoFalhaApi pontoFalha,
    ILogger<InicializacaoAplicacao> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // DiretorioLogs fica dentro de DiretorioDados: uma chamada cria os dois.
        await ComPrazoAsync<ArmazenamentoOptions, bool>(
            () => Directory.CreateDirectory(armazenamento.Value.DiretorioLogs).Exists, "Armazenamento:DiretorioDados", cancellationToken);
        await PrepararDestinoAsync(cancellationToken);

        foreach (var etapa in etapas)
        {
            await etapa.ExecutarAsync(cancellationToken);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Confere ou cria <c>InputFolder:Path</c> dentro do span raiz <c>partida.preparar_destino</c> (T130).</summary>
    private async Task PrepararDestinoAsync(CancellationToken cancelamento)
    {
        using var atividade = Instrumentacao.IniciarRaiz("partida.preparar_destino");
        EstadoPasta estado;
        try
        {
            estado = await ComPrazoAsync<InputFolderOptions, EstadoPasta>(PrepararEntrada, "InputFolder:Path", cancelamento);
        }
        catch (OptionsValidationException)
        {
            // ComPrazoAsync só a lança no prazo esgotado: o compartilhamento pode voltar.
            Instrumentacao.Concluir(atividade, "transitoria", nameof(TimeoutException));
            throw;
        }
        catch (Exception excecao)
        {
            var (resultado, status) = SeedUsuarioInicial.Classificar(excecao);
            Instrumentacao.Concluir(atividade, resultado, status);
            throw;
        }

        switch (estado)
        {
            case EstadoPasta.Ausente:
                // Na partida é tratada como configuração a corrigir: ninguém tenta de novo sozinho.
                Instrumentacao.Concluir(atividade, "definitiva", "PASTA_AUSENTE");
                throw Falha<InputFolderOptions>("InputFolder:Path não existe. Crie a pasta ou defina InputFolder:CriarSeAusente=true.");
            case EstadoPasta.Criada:
                Instrumentacao.Concluir(atividade, "sucesso", "CRIADA");
                LogPastaCriada(logger);
                break;
            default:
                Instrumentacao.Concluir(atividade, "sucesso", "EXISTENTE");
                break;
        }
    }

    private EstadoPasta PrepararEntrada()
    {
        pontoFalha.Atingido(PontoFalhaApi.ConsultaPartida);
        if (Directory.Exists(entrada.Value.Path))
        {
            return EstadoPasta.Existente;
        }

        if (!entrada.Value.CriarSeAusente)
        {
            return EstadoPasta.Ausente;
        }

        Directory.CreateDirectory(entrada.Value.Path!);
        return EstadoPasta.Criada;
    }

    /// <summary>Roda a E/S síncrona fora da partida e a aguarda só até o prazo; a mensagem cita a chave, nunca o caminho.</summary>
    private async Task<TResultado> ComPrazoAsync<TOpcoes, TResultado>(Func<TResultado> operacao, string chave, CancellationToken cancelamento)
    {
        var segundos = resiliencia.Value.TimeoutOperacaoSegundos;
        try
        {
            return await Task.Run(operacao, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(segundos), cancelamento);
        }
        catch (TimeoutException)
        {
            throw Falha<TOpcoes>(string.Create(
                CultureInfo.InvariantCulture,
                $"{chave} não respondeu em {segundos} s (Resiliencia:Destino:TimeoutOperacaoSegundos). Verifique o disco ou o compartilhamento de rede."));
        }
    }

    private static OptionsValidationException Falha<TOpcoes>(string mensagem) => new(Options.DefaultName, typeof(TOpcoes), [mensagem]);

    private enum EstadoPasta
    {
        Existente,
        Ausente,
        Criada,
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "InputFolder:Path não existia e foi criada (InputFolder:CriarSeAusente=true).")]
    private static partial void LogPastaCriada(ILogger logger);
}
