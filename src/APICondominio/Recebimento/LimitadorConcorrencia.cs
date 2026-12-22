using System.Threading.RateLimiting;
using APICondominio.Configuracao;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>
/// Teto de recebimentos simultâneos (research R-15, Princípio VI): <c>Recebimento:MaxConcorrencia</c> em execução e
/// <c>Recebimento:FilaMaxima</c> na fila; acima disso, 503 <c>SOBRECARGA</c>. Compartilhado por <c>POST /api/arquivos</c> e
/// pelo upload. Fica dentro do tratamento (e não no middleware de rate limiting) para respeitar a ordem do contrato:
/// HTTPS → origem bloqueada → capacidade. A espera na fila tem prazo, <c>Recebimento:TimeoutRecepcaoSegundos</c> (T123).
/// </summary>
internal sealed class LimitadorConcorrencia(IOptions<RecebimentoOptions> opcoes) : IDisposable
{
    private readonly ConcurrencyLimiter _limitador = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = opcoes.Value.MaxConcorrencia,
        QueueLimit = opcoes.Value.FilaMaxima,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    /// <summary><c>Retry-After</c> do 503 <c>SOBRECARGA</c>, em segundos.</summary>
    public int RetryAfterSegundos => opcoes.Value.RetryAfterSobrecargaSegundos;

    /// <summary>Recebimentos em execução agora (diagnóstico e testes).</summary>
    public int EmExecucao => opcoes.Value.MaxConcorrencia - (int)(_limitador.GetStatistics()?.CurrentAvailablePermits ?? 0);

    /// <summary>
    /// Obtém uma vaga, esperando na fila no máximo o prazo de recepção. Nulo = sem capacidade (fila cheia ou prazo esgotado).
    /// </summary>
    public async Task<RateLimitLease?> AdquirirAsync(CancellationToken cancelamento)
    {
        using var prazo = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
        prazo.CancelAfter(TimeSpan.FromSeconds(opcoes.Value.TimeoutRecepcaoSegundos));
        try
        {
            var vaga = await _limitador.AcquireAsync(1, prazo.Token);
            if (vaga.IsAcquired)
            {
                return vaga;
            }

            vaga.Dispose();
            return null;
        }
        catch (OperationCanceledException) when (!cancelamento.IsCancellationRequested)
        {
            return null;
        }
    }

    public void Dispose() => _limitador.Dispose();
}
