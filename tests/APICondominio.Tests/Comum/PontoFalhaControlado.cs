using APICondominio.Recebimento;

namespace APICondominio.Tests.Comum;

/// <summary>Ponto de falha da API para testes: simula queda ou segura a gravação até ser liberado.</summary>
public sealed class PontoFalhaControlado : IPontoFalhaApi, IDisposable
{
    private readonly SemaphoreSlim _liberacao = new(0);
    private readonly SemaphoreSlim _chegada = new(0);
    private int _quedas;
    private volatile bool _segurar;

    /// <summary>As próximas <paramref name="vezes"/> gravações caem entre o temporário e o <c>Move</c>.</summary>
    public void SimularQueda(int vezes = 1) => Interlocked.Exchange(ref _quedas, vezes);

    /// <summary>Gravações passam a esperar <see cref="Liberar"/> depois do temporário.</summary>
    public void Segurar() => _segurar = true;

    public void Liberar()
    {
        _segurar = false;
        _liberacao.Release(1000);
    }

    /// <summary>Espera uma gravação chegar ao ponto (segurada).</summary>
    public Task<bool> EsperarChegadaAsync(TimeSpan limite) => _chegada.WaitAsync(limite);

    public void Atingido(PontoFalhaApi ponto)
    {
        if (Interlocked.Decrement(ref _quedas) >= 0)
        {
            throw new InterrupcaoSimuladaApiException($"Queda simulada em {ponto}.");
        }

        if (_segurar)
        {
            _chegada.Release();
            _liberacao.Wait(TimeSpan.FromSeconds(30));
        }
    }

    public void Dispose()
    {
        _liberacao.Dispose();
        _chegada.Dispose();
    }
}
