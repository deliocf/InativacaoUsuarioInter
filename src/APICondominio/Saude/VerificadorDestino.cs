using APICondominio.Configuracao;
using APICondominio.Recebimento;
using Microsoft.Extensions.Options;

namespace APICondominio.Saude;

/// <summary>
/// Verificações de <c>InputFolder:Path</c> para a saúde, com <c>Saude:TimeoutSegundos</c> (T118, Princípio II). A pasta
/// pode ser um compartilhamento de rede parado, que trava a chamada por tempo indeterminado: ela roda fora da requisição, e
/// requisições simultâneas compartilham a mesma verificação em andamento. Assim, no máximo uma thread por tipo de
/// verificação fica presa, por mais requisições anônimas que cheguem (Princípio VI).
/// </summary>
internal sealed class VerificadorDestino
{
    private readonly string _pasta;
    private readonly TimeSpan _timeout;
    private readonly IPontoFalhaApi _pontoFalha;
    private readonly VerificacaoCompartilhada _existe;
    private readonly VerificacaoCompartilhada _gravavel;

    public VerificadorDestino(IOptions<InputFolderOptions> entrada, IOptions<SaudeOptions> saude, IPontoFalhaApi pontoFalha)
    {
        ArgumentNullException.ThrowIfNull(entrada);
        ArgumentNullException.ThrowIfNull(saude);
        _pasta = entrada.Value.Path!;
        _timeout = TimeSpan.FromSeconds(saude.Value.TimeoutSegundos);
        _pontoFalha = pontoFalha;
        _existe = new VerificacaoCompartilhada("destino.consultar", Existe);
        _gravavel = new VerificacaoCompartilhada("destino.sondar_escrita", Gravavel);
    }

    /// <summary>Pasta de destino existe como diretório (sem gravar nada); falso no timeout.</summary>
    public Task<bool> ExisteAsync(CancellationToken cancelamento) => _existe.ObterAsync(_timeout, cancelamento);

    /// <summary>
    /// Destino gravável: cria e apaga um <c>&lt;guid&gt;.apicondominio.tmp</c> em <c>InputFolder:Path</c>; falso no timeout.
    /// </summary>
    public Task<bool> GravavelAsync(CancellationToken cancelamento) => _gravavel.ObterAsync(_timeout, cancelamento);

    private Desfecho Existe()
    {
        _pontoFalha.Atingido(PontoFalhaApi.ConsultaDestino);

        // Também é falso quando o compartilhamento está fora do ar: pode voltar sozinho.
        return Directory.Exists(_pasta) ? Desfecho.Sucesso : new Desfecho("transitoria", "PASTA_AUSENTE");
    }

    private Desfecho Gravavel()
    {
        _pontoFalha.Atingido(PontoFalhaApi.ConsultaDestino);
        var sonda = Path.Combine(_pasta, Guid.NewGuid().ToString("N") + GravadorDestino.SufixoTemporario);
        try
        {
            using (new FileStream(sonda, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return Desfecho.Sucesso;
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            return Desfecho.De(excecao);
        }
    }
}
