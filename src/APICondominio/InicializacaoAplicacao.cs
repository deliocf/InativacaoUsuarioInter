using APICondominio.Configuracao;
using Microsoft.Extensions.Options;

namespace APICondominio;

/// <summary>Etapa de partida executada antes do servidor aceitar requisições (ex.: migrações e seed da base, US4).</summary>
internal interface IEtapaPartida
{
    Task ExecutarAsync(CancellationToken cancelamento);
}

/// <summary>
/// Preparação na partida, antes do servidor web (os <c>IHostedService</c> do usuário iniciam antes dele): cria
/// <c>DiretorioDados</c> e <c>Logs</c>, cria <c>InputFolder:Path</c> só com <c>CriarSeAusente=true</c> e executa as etapas
/// registradas. Qualquer falha impede a partida (fail-fast). As options já foram validadas (<c>ValidateOnStart</c>).
/// </summary>
internal sealed partial class InicializacaoAplicacao(
    IOptions<InputFolderOptions> entrada,
    IOptions<ArmazenamentoOptions> armazenamento,
    IEnumerable<IEtapaPartida> etapas,
    ILogger<InicializacaoAplicacao> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(armazenamento.Value.DiretorioEfetivo);
        Directory.CreateDirectory(armazenamento.Value.DiretorioLogs);
        if (entrada.Value.CriarSeAusente && !Directory.Exists(entrada.Value.Path))
        {
            Directory.CreateDirectory(entrada.Value.Path!);
            LogPastaCriada(logger);
        }

        foreach (var etapa in etapas)
        {
            await etapa.ExecutarAsync(cancellationToken);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "InputFolder:Path não existia e foi criada (InputFolder:CriarSeAusente=true).")]
    private static partial void LogPastaCriada(ILogger logger);
}
