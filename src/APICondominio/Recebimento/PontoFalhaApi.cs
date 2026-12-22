namespace APICondominio.Recebimento;

/// <summary>Pontos onde os testes de injeção de falhas interrompem a gravação (research R-14).</summary>
public enum PontoFalhaApi
{
    /// <summary>Depois de gravar e descarregar o temporário, antes do <c>Move</c> para o nome final.</summary>
    AposTemporario,

    /// <summary>Depois de escrever o temporário, antes do <c>Flush</c> (latência cancelável do destino, T096).</summary>
    DuranteEscrita,

    /// <summary>Antes de apagar um temporário depois de uma falha (limpeza travada num compartilhamento parado, T117).</summary>
    AntesLimpeza,

    /// <summary>Antes de consultar a pasta de destino na saúde e na limpeza periódica (T118).</summary>
    ConsultaDestino,

    /// <summary>Antes de consultar ou criar a pasta de destino na partida (T124).</summary>
    ConsultaPartida,

    /// <summary>Antes de migrar a base de usuários na partida, já com a trava da migração (T127).</summary>
    MigracaoBase,

    /// <summary>Antes de abrir e gravar o arquivo de auditoria (disco parado, T129).</summary>
    GravacaoAuditoria,

    /// <summary>Antes de consultar <c>Armazenamento:DiretorioDados</c> na saúde (volume de dados parado, T133).</summary>
    ConsultaDados,

    /// <summary>Antes de abrir a base de usuários (volume de dados parado, T134).</summary>
    AberturaBase,

    /// <summary>Antes de acessar o arquivo de <c>--saida</c> no comando de recuperação (T135).</summary>
    SaidaRecuperacao,
}

/// <summary>Ponto de injeção de falhas. Fora dos testes é no-op (<see cref="PontoFalhaApiNulo"/>).</summary>
public interface IPontoFalhaApi
{
    void Atingido(PontoFalhaApi ponto);

    /// <summary>Ponto assíncrono e cancelável (latência). Padrão: nada.</summary>
    ValueTask AtingidoAsync(PontoFalhaApi ponto, CancellationToken cancelamento) => default;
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
