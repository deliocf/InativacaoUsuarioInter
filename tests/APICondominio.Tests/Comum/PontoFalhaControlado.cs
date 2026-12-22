using APICondominio.Recebimento;

namespace APICondominio.Tests.Comum;

/// <summary>Ponto de falha da API para testes: simula queda ou segura a gravação até ser liberado.</summary>
public sealed class PontoFalhaControlado : IPontoFalhaApi, IDisposable
{
    private readonly SemaphoreSlim _liberacao = new(0);
    private readonly SemaphoreSlim _chegada = new(0);
    private int _quedas;
    private int _bloqueios;
    private readonly ManualResetEventSlim _pontoLivre = new(initialState: true);
    private volatile bool _segurar;
    private PontoFalhaApi? _pontoTravado;
    private int _travadas;

    /// <summary>Atraso cancelável depois de escrever o temporário (disco ou compartilhamento lento, T096).</summary>
    public TimeSpan Latencia { get; set; }

    /// <summary>As próximas <paramref name="vezes"/> gravações falham com bloqueio transitório (HResult 32, T096).</summary>
    public void SimularBloqueioTransitorio(int vezes = 1) => Interlocked.Exchange(ref _bloqueios, vezes);

    /// <summary>As próximas <paramref name="vezes"/> gravações caem entre o temporário e o <c>Move</c>.</summary>
    public void SimularQueda(int vezes = 1) => Interlocked.Exchange(ref _quedas, vezes);

    /// <summary>Gravações passam a esperar <see cref="Liberar"/> depois do temporário.</summary>
    public void Segurar() => _segurar = true;

    public void Liberar()
    {
        _segurar = false;
        _liberacao.Release(1000);
    }

    /// <summary>Trava toda chamada a <paramref name="ponto"/> (compartilhamento parado) até <see cref="Destravar"/>.</summary>
    public void Travar(PontoFalhaApi ponto)
    {
        _pontoLivre.Reset();
        _pontoTravado = ponto;
    }

    public void Destravar()
    {
        _pontoTravado = null;
        _pontoLivre.Set();
    }

    /// <summary>Quantas chamadas ficaram presas no ponto travado.</summary>
    public int Travadas => Volatile.Read(ref _travadas);

    /// <summary>Espera uma gravação chegar ao ponto (segurada).</summary>
    public Task<bool> EsperarChegadaAsync(TimeSpan limite) => _chegada.WaitAsync(limite);

    public async ValueTask AtingidoAsync(PontoFalhaApi ponto, CancellationToken cancelamento)
    {
        if (ponto == PontoFalhaApi.DuranteEscrita && Latencia > TimeSpan.Zero)
        {
            await Task.Delay(Latencia, cancelamento);
        }
    }

    public void Atingido(PontoFalhaApi ponto)
    {
        if (_pontoTravado == ponto)
        {
            Interlocked.Increment(ref _travadas);
            _pontoLivre.Wait(TimeSpan.FromSeconds(30));
        }

        // Quedas, bloqueios e espera valem só para o passo entre o temporário e o Move.
        if (ponto != PontoFalhaApi.AposTemporario)
        {
            return;
        }

        if (Interlocked.Decrement(ref _quedas) >= 0)
        {
            throw new InterrupcaoSimuladaApiException($"Queda simulada em {ponto}.");
        }

        if (Interlocked.Decrement(ref _bloqueios) >= 0)
        {
            throw new IOException("Bloqueio simulado do destino.", unchecked((int)0x80070020));
        }

        if (_segurar)
        {
            _chegada.Release();
            _liberacao.Wait(TimeSpan.FromSeconds(30));
        }
    }

    public void Dispose()
    {
        Destravar();
        _liberacao.Dispose();
        _chegada.Dispose();
    }
}
