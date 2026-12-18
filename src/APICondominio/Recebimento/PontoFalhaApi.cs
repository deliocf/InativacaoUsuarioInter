namespace APICondominio.Recebimento;

/// <summary>Pontos onde os testes de injeção de falhas interrompem a gravação (research R-14).</summary>
public enum PontoFalhaApi
{
    /// <summary>Depois de gravar e descarregar o temporário, antes do <c>Move</c> para o nome final.</summary>
    AposTemporario,
}

/// <summary>Ponto de injeção de falhas. Fora dos testes é no-op (<see cref="PontoFalhaApiNulo"/>).</summary>
public interface IPontoFalhaApi
{
    void Atingido(PontoFalhaApi ponto);
}

/// <summary>Implementação de produção: não faz nada.</summary>
public sealed class PontoFalhaApiNulo : IPontoFalhaApi
{
    public void Atingido(PontoFalhaApi ponto)
    {
    }
}

/// <summary>
/// Queda simulada do processo. Nunca é capturada nem retentada: o temporário fica no disco, como numa queda real, e é
/// removido depois pela <see cref="LimpezaTemporarios"/>.
/// </summary>
public sealed class InterrupcaoSimuladaApiException : Exception
{
    public InterrupcaoSimuladaApiException()
    {
    }

    public InterrupcaoSimuladaApiException(string message)
        : base(message)
    {
    }

    public InterrupcaoSimuladaApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
