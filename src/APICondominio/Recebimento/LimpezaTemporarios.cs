using APICondominio.Configuracao;
using APICondominio.Telemetria;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>
/// Remove sobras de queda do processo (research R-06, passo 5): na partida e a cada <c>Recebimento:LimpezaIntervaloMinutos</c>,
/// apaga de <c>InputFolder:Path</c> os <c>*.apicondominio.tmp</c> mais velhos que <c>Recebimento:IdadeMinimaTemporarioMinutos</c>.
/// Nunca toca em outros <c>.tmp</c> (o Condomínio tem os seus). Cada execução abre o span raiz
/// <c>manutencao.limpar_temporarios</c> (Princípio IV).
/// </summary>
internal sealed partial class LimpezaTemporarios(
    IOptions<InputFolderOptions> entrada,
    IOptions<RecebimentoOptions> recebimento,
    TimeProvider relogio,
    ILogger<LimpezaTemporarios> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalo = TimeSpan.FromMinutes(recebimento.Value.LimpezaIntervaloMinutos);
        while (!stoppingToken.IsCancellationRequested)
        {
            Limpar();
            try
            {
                await Task.Delay(intervalo, relogio, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Executa uma limpeza e devolve quantos temporários foram removidos.</summary>
    public int Limpar()
    {
        using var atividade = Instrumentacao.IniciarRaiz("manutencao.limpar_temporarios");
        var limite = relogio.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(recebimento.Value.IdadeMinimaTemporarioMinutos);
        var removidos = 0;
        var resultado = "sucesso";
        try
        {
            foreach (var arquivo in Directory.EnumerateFiles(entrada.Value.Path!, "*" + GravadorDestino.SufixoTemporario))
            {
                // Confere o sufixo de novo: o filtro do Windows também casa nomes curtos 8.3.
                if (arquivo.EndsWith(GravadorDestino.SufixoTemporario, StringComparison.OrdinalIgnoreCase)
                    && File.GetLastWriteTimeUtc(arquivo) <= limite)
                {
                    File.Delete(arquivo);
                    removidos++;
                }
            }
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            resultado = "transitoria";
            LogFalha(logger, excecao.GetType().Name);
        }

        atividade?.SetTag(Instrumentacao.Atributos.Resultado, resultado);
        atividade?.SetTag(Instrumentacao.Atributos.ArquivosRemovidos, removidos);
        LogConcluida(logger, removidos);
        return removidos;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Limpeza de temporários: {Removidos} arquivo(s) *.apicondominio.tmp removido(s).")]
    private static partial void LogConcluida(ILogger logger, int removidos);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Limpeza de temporários falhou ({Tipo}); nova tentativa no próximo intervalo.")]
    private static partial void LogFalha(ILogger logger, string tipo);
}
