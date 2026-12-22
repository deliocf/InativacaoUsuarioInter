using APICondominio.Configuracao;
using APICondominio.Recebimento;
using Microsoft.Extensions.Options;

namespace APICondominio.Saude;

/// <summary>
/// Verificações de <c>Armazenamento:DiretorioDados</c> para a saúde, com <c>Saude:TimeoutSegundos</c> (T133, Princípios II e
/// VI). O volume de dados pode parar como o destino: cada verificação roda fora da requisição e é compartilhada, e no máximo
/// uma thread por verificação fica presa. Não grava nem consulta a base.
/// </summary>
internal sealed class VerificadorDados
{
    private readonly ArmazenamentoOptions _armazenamento;
    private readonly TimeSpan _timeout;
    private readonly IPontoFalhaApi _pontoFalha;
    private readonly VerificacaoCompartilhada _auditoria;
    private readonly VerificacaoCompartilhada _base;

    public VerificadorDados(IOptions<ArmazenamentoOptions> armazenamento, IOptions<SaudeOptions> saude, IPontoFalhaApi pontoFalha)
    {
        ArgumentNullException.ThrowIfNull(armazenamento);
        ArgumentNullException.ThrowIfNull(saude);
        _armazenamento = armazenamento.Value;
        _timeout = TimeSpan.FromSeconds(saude.Value.TimeoutSegundos);
        _pontoFalha = pontoFalha;
        _auditoria = new VerificacaoCompartilhada(
            "dados.consultar_auditoria", () => Consultar(() => Directory.Exists(_armazenamento.DiretorioLogs), "PASTA_AUSENTE"));
        _base = new VerificacaoCompartilhada(
            "dados.consultar_base", () => Consultar(() => File.Exists(_armazenamento.CaminhoBase), "BASE_AUSENTE"));
    }

    /// <summary>Diretório da auditoria existe; falso no timeout.</summary>
    public Task<bool> AuditoriaExisteAsync(CancellationToken cancelamento) => _auditoria.ObterAsync(_timeout, cancelamento);

    /// <summary>Arquivo da base de usuários existe; falso no timeout.</summary>
    public Task<bool> BaseExisteAsync(CancellationToken cancelamento) => _base.ObterAsync(_timeout, cancelamento);

    private Desfecho Consultar(Func<bool> existe, string ausente)
    {
        _pontoFalha.Atingido(PontoFalhaApi.ConsultaDados);

        // Também é falso quando o volume está fora do ar: pode voltar sozinho.
        return existe() ? Desfecho.Sucesso : new Desfecho("transitoria", ausente);
    }
}
