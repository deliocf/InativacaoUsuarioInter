using APICondominio.Identidade;
using APICondominio.Telemetria;

namespace APICondominio.Saude;

/// <summary>Classe (Princípio IV) e detalhe de uma verificação.</summary>
internal sealed record Desfecho(string Resultado, string Status)
{
    public static readonly Desfecho Sucesso = new("sucesso", "DISPONIVEL");

    public bool Disponivel => this == Sucesso;

    public static Desfecho De(Exception excecao)
    {
        var (resultado, status) = SeedUsuarioInicial.Classificar(excecao);
        return new Desfecho(resultado, status);
    }
}

/// <summary>
/// Uma verificação síncrona por vez, compartilhada por quem chegar enquanto ela não termina. Cada verificação executada
/// abre um span <paramref name="nomeSpan"/>, encerrado no prazo mesmo que a chamada continue presa (T130).
/// </summary>
internal sealed class VerificacaoCompartilhada(string nomeSpan, Func<Desfecho> verificar)
{
    private readonly Lock _trava = new();
    private Task<Desfecho>? _emAndamento;

    public async Task<bool> ObterAsync(TimeSpan timeout, CancellationToken cancelamento)
    {
        Task<Desfecho> verificacao;
        lock (_trava)
        {
            if (_emAndamento is null or { IsCompleted: true })
            {
                _emAndamento = new Task<Desfecho>(verificar);
                _ = IniciarComSpanAsync(_emAndamento, timeout);
            }

            verificacao = _emAndamento;
        }

        try
        {
            return (await verificacao.WaitAsync(timeout, cancelamento)).Disponivel;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Inicia a verificação e registra o desfecho; uma falha imprevista também chega a quem a aguarda.</summary>
    private async Task IniciarComSpanAsync(Task<Desfecho> verificacao, TimeSpan timeout)
    {
        using var atividade = Instrumentacao.Iniciar(nomeSpan);
        Desfecho desfecho;
        try
        {
            verificacao.Start(TaskScheduler.Default);
            desfecho = await verificacao.WaitAsync(timeout);
        }
        catch (Exception excecao)
        {
            desfecho = Desfecho.De(excecao);
        }

        Instrumentacao.Concluir(atividade, desfecho.Resultado, desfecho.Status);
    }
}
