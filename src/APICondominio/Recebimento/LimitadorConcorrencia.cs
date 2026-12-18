using System.Threading.RateLimiting;
using APICondominio.Configuracao;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>
/// Teto de recebimentos simultâneos (research R-15, Princípio VI): <c>Recebimento:MaxConcorrencia</c> em execução e
/// <c>Recebimento:FilaMaxima</c> na fila; acima disso, 503 <c>SOBRECARGA</c>. Compartilhado por <c>POST /api/arquivos</c> e
/// pelo upload. Fica dentro do tratamento (e não no middleware de rate limiting) para respeitar a ordem do contrato:
/// HTTPS → origem bloqueada → capacidade.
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

    public ValueTask<RateLimitLease> AdquirirAsync(CancellationToken cancelamento) => _limitador.AcquireAsync(1, cancelamento);

    public void Dispose() => _limitador.Dispose();
}
