using APICondominio.Configuracao;
using APICondominio.Telemetria;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>
/// Remove sobras de queda do processo (research R-06, passo 5): na partida e a cada <c>Recebimento:LimpezaIntervaloMinutos</c>,
/// apaga de <c>InputFolder:Path</c> os <c>*.apicondominio.tmp</c> mais velhos que <c>Recebimento:IdadeMinimaTemporarioMinutos</c>.
/// Nunca toca em outros <c>.tmp</c> (o Condomínio tem os seus). Cada execução abre o span raiz
/// <c>manutencao.limpar_temporarios</c> (Princípio IV) e tem prazo, <c>Resiliencia:Destino:TimeoutOperacaoSegundos</c>: num
/// compartilhamento parado, a execução termina como <c>transitoria</c> e o que faltar sai no próximo intervalo. Um arquivo
/// bloqueado não impede a remoção dos outros (T118, Princípio II).
/// </summary>
internal sealed partial class LimpezaTemporarios(
    IOptions<InputFolderOptions> entrada,
    IOptions<RecebimentoOptions> recebimento,
    IOptions<ResilienciaDestinoOptions> resiliencia,
    IPontoFalhaApi pontoFalha,
    TimeProvider relogio,
    ILogger<LimpezaTemporarios> logger) : BackgroundService
{
    private Task? _emAndamento;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalo = TimeSpan.FromMinutes(recebimento.Value.LimpezaIntervaloMinutos);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await LimparAsync(stoppingToken);
                await Task.Delay(intervalo, relogio, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Executa uma limpeza, com prazo, e devolve quantos temporários foram removidos.</summary>
    public async Task<int> LimparAsync(CancellationToken cancelamento)
    {
        using var atividade = Instrumentacao.IniciarRaiz("manutencao.limpar_temporarios");
        var contagem = new Contagem();
        var resultado = "transitoria";
        try
        {
            if (_emAndamento is { IsCompleted: false })
            {
                // A execução anterior segue presa no destino: não prende outra thread (Princípio VI).
                LogFalha(logger, "execução anterior ainda presa no destino");
                return 0;
            }

            using var prazo = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
            prazo.CancelAfter(TimeSpan.FromSeconds(resiliencia.Value.TimeoutOperacaoSegundos));
            var parar = prazo.Token;
            var limite = relogio.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(recebimento.Value.IdadeMinimaTemporarioMinutos);
            var limpeza = Task.Run(() => Remover(limite, contagem, parar), CancellationToken.None);
            _emAndamento = limpeza;
            try
            {
                await limpeza.WaitAsync(parar);
            }
            catch (OperationCanceledException) when (!cancelamento.IsCancellationRequested)
            {
                LogFalha(logger, nameof(TimeoutException));
                return contagem.Removidos;
            }

            if (contagem.Falhas == 0)
            {
                resultado = "sucesso";
            }

            return contagem.Removidos;
        }
        finally
        {
            var removidos = contagem.Removidos;
            atividade?.SetTag(Instrumentacao.Atributos.Resultado, resultado);
            atividade?.SetTag(Instrumentacao.Atributos.ArquivosRemovidos, removidos);
            LogConcluida(logger, removidos);
        }
    }

    /// <summary>E/S síncrona no destino, fora do laço do serviço; confere o prazo entre os arquivos.</summary>
    private void Remover(DateTime limite, Contagem contagem, CancellationToken parar)
    {
        try
        {
            pontoFalha.Atingido(PontoFalhaApi.ConsultaDestino);
            foreach (var arquivo in Directory.EnumerateFiles(entrada.Value.Path!, "*" + GravadorDestino.SufixoTemporario))
            {
                if (parar.IsCancellationRequested)
                {
                    // Prazo esgotado ou parada do serviço: o restante fica para o próximo intervalo.
                    contagem.RegistrarFalha();
                    return;
                }

                // Confere o sufixo de novo: o filtro do Windows também casa nomes curtos 8.3.
                if (arquivo.EndsWith(GravadorDestino.SufixoTemporario, StringComparison.OrdinalIgnoreCase))
                {
                    RemoverSeAntigo(arquivo, limite, contagem);
                }
            }
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            contagem.RegistrarFalha();
            LogFalha(logger, excecao.GetType().Name);
        }
    }

    private void RemoverSeAntigo(string arquivo, DateTime limite, Contagem contagem)
    {
        try
        {
            if (File.GetLastWriteTimeUtc(arquivo) <= limite)
            {
                File.Delete(arquivo);
                contagem.RegistrarRemocao();
            }
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            contagem.RegistrarFalha();
            LogArquivoNaoRemovido(logger, Path.GetFileName(arquivo), excecao.GetType().Name);
        }
    }

    /// <summary>Contadores lidos por quem aguarda mesmo quando o trabalho foi abandonado no prazo.</summary>
    private sealed class Contagem
    {
        private int _removidos;
        private int _falhas;

        public int Removidos => Volatile.Read(ref _removidos);

        public int Falhas => Volatile.Read(ref _falhas);

        public void RegistrarRemocao() => Interlocked.Increment(ref _removidos);

        public void RegistrarFalha() => Interlocked.Increment(ref _falhas);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Temporário {Arquivo} não removido ({Tipo}); nova tentativa no próximo intervalo.")]
    private static partial void LogArquivoNaoRemovido(ILogger logger, string arquivo, string tipo);

    [LoggerMessage(Level = LogLevel.Information, Message = "Limpeza de temporários: {Removidos} arquivo(s) *.apicondominio.tmp removido(s).")]
    private static partial void LogConcluida(ILogger logger, int removidos);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Limpeza de temporários falhou ({Tipo}); nova tentativa no próximo intervalo.")]
    private static partial void LogFalha(ILogger logger, string tipo);
}
