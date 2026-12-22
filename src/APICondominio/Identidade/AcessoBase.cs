using System.Diagnostics;
using System.Globalization;
using System.Threading.RateLimiting;
using APICondominio.Configuracao;
using APICondominio.Telemetria;
using Microsoft.Extensions.Options;

namespace APICondominio.Identidade;

/// <summary>
/// Acesso à base de usuários com prazo e teto (T134, Princípios II e VI). O SQLite é síncrono: com o volume de dados parado, nem
/// abrir o arquivo termina, e o tempo de comando não vale para a abertura. Por isso cada acesso roda fora da requisição, num
/// escopo e num <see cref="ContextoIdentidade"/> só dele, e a requisição o aguarda até o prazo de
/// <c>Armazenamento:SqliteBusyTimeoutMs</c>, que inclui a espera por uma vaga.
/// <para>
/// Um acesso abandonado conserva a sua vaga até terminar; assim, no máximo <c>Armazenamento:MaxAcessosBase</c> threads ficam
/// presas. Ele já recebeu o cancelamento e para antes do próximo comando. O contexto dele nunca é usado por outra requisição.
/// </para>
/// </summary>
internal sealed class AcessoBase(IServiceScopeFactory escopos, IOptions<ArmazenamentoOptions> armazenamento) : IDisposable
{
    private readonly int _segundos = ContextoIdentidade.PrazoSegundos(armazenamento.Value.SqliteBusyTimeoutMs);

    private readonly ConcurrencyLimiter _vagas = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = armazenamento.Value.MaxAcessosBase,
        QueueLimit = armazenamento.Value.FilaMaximaBase,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    /// <summary>
    /// Executa <paramref name="trabalho"/> e devolve o resultado. Prazo esgotado ou fila cheia =
    /// <see cref="BaseUsuariosIndisponivelException"/>; as falhas do próprio acesso chegam como são.
    /// </summary>
    public async Task<T> ExecutarAsync<T>(
        Func<ContextoIdentidade, CancellationToken, Task<T>> trabalho, CancellationToken cancelamento)
    {
        using var atividade = Instrumentacao.Iniciar("identidade.acessar_base");
        try
        {
            var resultado = await ComVagaAsync(trabalho, cancelamento);
            Instrumentacao.Concluir(atividade, "sucesso", "CONCLUIDO");
            return resultado;
        }
        catch (Exception excecao)
        {
            var (classe, status) = SeedUsuarioInicial.Classificar(excecao);
            Instrumentacao.Concluir(atividade, classe, status);
            throw;
        }
    }

    public void Dispose() => _vagas.Dispose();

    private async Task<T> ComVagaAsync<T>(Func<ContextoIdentidade, CancellationToken, Task<T>> trabalho, CancellationToken cancelamento)
    {
        var prazo = TimeSpan.FromSeconds(_segundos);
        var inicio = Stopwatch.GetTimestamp();
        var vaga = await ObterVagaAsync(prazo, cancelamento);
        var restante = prazo - Stopwatch.GetElapsedTime(inicio);
        try
        {
            return await SeedUsuarioInicial.ComPrazoAsync(
                async parar =>
                {
                    // A vaga só volta quando o acesso termina de verdade, mesmo que ninguém mais o espere.
                    using (vaga)
                    {
                        await using var escopo = escopos.CreateAsyncScope();
                        parar.ThrowIfCancellationRequested();
                        return await trabalho(escopo.ServiceProvider.GetRequiredService<ContextoIdentidade>(), parar);
                    }
                },
                restante > TimeSpan.Zero ? restante : TimeSpan.Zero,
                cancelamento);
        }
        catch (TimeoutException excecao)
        {
            throw PrazoEsgotado(excecao);
        }
    }

    private async Task<RateLimitLease> ObterVagaAsync(TimeSpan prazo, CancellationToken cancelamento)
    {
        using var espera = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
        espera.CancelAfter(prazo);
        RateLimitLease vaga;
        try
        {
            vaga = await _vagas.AcquireAsync(1, espera.Token);
        }
        catch (OperationCanceledException excecao) when (!cancelamento.IsCancellationRequested)
        {
            throw PrazoEsgotado(excecao);
        }

        if (vaga.IsAcquired)
        {
            return vaga;
        }

        vaga.Dispose();
        throw new BaseUsuariosIndisponivelException(
            "Há acessos demais à base de usuários (Armazenamento:MaxAcessosBase e Armazenamento:FilaMaximaBase).");
    }

    private BaseUsuariosIndisponivelException PrazoEsgotado(Exception causa) => new(
        string.Create(
            CultureInfo.InvariantCulture,
            $"A base de usuários não respondeu em {_segundos} s (Armazenamento:SqliteBusyTimeoutMs)."),
        causa);
}

/// <summary>A base de usuários não respondeu no prazo ou já há acessos demais esperando por ela. Pode passar sozinha.</summary>
public sealed class BaseUsuariosIndisponivelException : IOException
{
    public BaseUsuariosIndisponivelException()
    {
    }

    public BaseUsuariosIndisponivelException(string message)
        : base(message)
    {
    }

    public BaseUsuariosIndisponivelException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
