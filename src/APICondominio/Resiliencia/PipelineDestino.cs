using APICondominio.Configuracao;
using APICondominio.Recebimento;
using APICondominio.Telemetria;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace APICondominio.Resiliencia;

/// <summary>
/// Pipeline Polly <c>destino</c> da gravação em <c>InputFolder:Path</c> (Princípio II, research R-06): retry exponencial com
/// jitter só para transitórios → circuit breaker → timeout por tentativa. Usa o relógio do sistema, nunca um relógio
/// simulado, para que esperas e timeouts reais funcionem nos testes.
/// </summary>
internal sealed class PipelineDestino
{
    public const string Nome = "destino";

    private readonly ResiliencePipeline _pipeline;
    private readonly CircuitBreakerStateProvider _circuito = new();

    public PipelineDestino(IOptions<ResilienciaDestinoOptions> opcoes)
    {
        ArgumentNullException.ThrowIfNull(opcoes);
        var o = opcoes.Value;
        var construtor = new ResiliencePipelineBuilder { Name = Nome };
        if (o.MaxTentativas > 0)
        {
            construtor.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = o.MaxTentativas,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = TimeSpan.FromMilliseconds(o.AtrasoBaseMs),
                MaxDelay = TimeSpan.FromMilliseconds(o.AtrasoMaximoMs),
                ShouldHandle = args => ValueTask.FromResult(args.Outcome.Exception is { } e && Transitoria(e)),
                OnRetry = _ =>
                {
                    Instrumentacao.Retentativas.Add(1, new KeyValuePair<string, object?>(Instrumentacao.Atributos.Dependencia, Nome));
                    return default;
                },
            });
        }

        construtor.AddCircuitBreaker(new CircuitBreakerStrategyOptions
        {
            FailureRatio = o.Circuito.TaxaFalha,
            SamplingDuration = TimeSpan.FromSeconds(Math.Max(1, o.Circuito.JanelaSegundos)),
            MinimumThroughput = Math.Max(2, o.Circuito.MinimoChamadas),
            BreakDuration = TimeSpan.FromSeconds(Math.Max(1, o.Circuito.PausaSegundos)),
            StateProvider = _circuito,
            ShouldHandle = args => ValueTask.FromResult(args.Outcome.Exception is { } e && FalhaDoDestino(e)),
            OnOpened = _ => Estado(1),
            OnHalfOpened = _ => Estado(2),
            OnClosed = _ => Estado(0),
        });

        construtor.AddTimeout(TimeSpan.FromSeconds(o.TimeoutOperacaoSegundos));
        _pipeline = construtor.Build();
        Instrumentacao.Circuitos[Nome] = 0;
    }

    /// <summary>Estado atual do circuito do destino.</summary>
    public CircuitState EstadoCircuito => _circuito.CircuitState;

    public ValueTask<T> ExecutarAsync<T>(Func<CancellationToken, ValueTask<T>> operacao, CancellationToken cancelamento) =>
        _pipeline.ExecuteAsync(operacao, cancelamento);

    /// <summary>
    /// Classifica a falha que sobrou depois do pipeline: destino inacessível (sem permissão, disco cheio, pasta ausente,
    /// circuito aberto, bloqueio persistente, timeout) → 503 <c>DESTINO_INDISPONIVEL</c>; o restante → 500 <c>ERRO_INTERNO</c>.
    /// </summary>
    public static (ResultadoRecebimento Resultado, string Codigo) Classificar(Exception excecao) =>
        FalhaDoDestino(excecao)
            ? (ResultadoRecebimento.Indisponivel, CodigosRecebimento.DestinoIndisponivel)
            : (ResultadoRecebimento.Falha, CodigosRecebimento.ErroInterno);

    /// <summary>Transitórias: compartilhamento ou bloqueio (HResult 32/33), erros de rede em caminho UNC e timeout.</summary>
    public static bool Transitoria(Exception excecao) => excecao switch
    {
        TimeoutRejectedException => true,
        IOException io when io is not FileNotFoundException and not DirectoryNotFoundException =>
            (io.HResult & 0xFFFF) is 32 or 33 or 53 or 59 or 64 or 67 or 121 or 1231,
        _ => false,
    };

    /// <summary>Falhas atribuídas ao destino (contam para o circuito e viram 503).</summary>
    public static bool FalhaDoDestino(Exception excecao) => excecao switch
    {
        BrokenCircuitException or TimeoutRejectedException or UnauthorizedAccessException => true,
        DirectoryNotFoundException => true,
        IOException io => Transitoria(io) || (io.HResult & 0xFFFF) is 112 or 39 or 3 or 5,
        _ => false,
    };

    private static ValueTask Estado(int valor)
    {
        Instrumentacao.Circuitos[Nome] = valor;
        return default;
    }
}
