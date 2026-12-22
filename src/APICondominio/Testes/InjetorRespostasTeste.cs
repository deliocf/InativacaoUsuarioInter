using System.Collections.Concurrent;
using System.Globalization;
using APICondominio.Recebimento;

namespace APICondominio.Testes;

/// <summary>
/// Controle, pelos testes do serviço Inter, das respostas de <c>/api/arquivos</c> (T034, research R-14). Registrado
/// <b>somente</b> no ambiente <c>Testing</c>, como o <c>PontoFalhaProcesso</c> do serviço; em produção não existe.
/// </summary>
public interface IInjetorRespostasTeste
{
    /// <summary>As próximas <paramref name="vezes"/> requisições recebem <paramref name="status"/> sem chegar ao endpoint.</summary>
    void ForcarStatus(int status, int vezes = 1, int? retryAfterSegundos = null);

    /// <summary>Atraso aplicado depois que o endpoint gravou e respondeu, antes de a resposta sair (timeout depois de gravar).</summary>
    TimeSpan AtrasoAposGravacao { get; set; }

    /// <summary>Cabeçalhos de cada requisição recebida, em ordem.</summary>
    IReadOnlyList<IReadOnlyDictionary<string, string>> Cabecalhos { get; }

    /// <summary>Nomes (nunca valores) dos campos de formulário de cada requisição não forçada, em ordem.</summary>
    IReadOnlyList<IReadOnlyList<string>> CamposFormulario { get; }

    /// <summary>Quantas requisições chegaram a <c>/api/arquivos</c> (forçadas ou não).</summary>
    int Requisicoes { get; }

    /// <summary>Volta ao comportamento normal.</summary>
    void Limpar();
}

/// <summary>Implementação em memória do <see cref="IInjetorRespostasTeste"/>, aplicada pelo middleware abaixo.</summary>
internal sealed class InjetorRespostasTeste : IInjetorRespostasTeste
{
    private readonly ConcurrentQueue<IReadOnlyDictionary<string, string>> _cabecalhos = new();
    private readonly ConcurrentQueue<IReadOnlyList<string>> _campos = new();
    private readonly Lock _trava = new();
    private int _status;
    private int _vezes;
    private int? _retryAfter;
    private int _requisicoes;

    public TimeSpan AtrasoAposGravacao { get; set; }

    public IReadOnlyList<IReadOnlyDictionary<string, string>> Cabecalhos => [.. _cabecalhos];

    public IReadOnlyList<IReadOnlyList<string>> CamposFormulario => [.. _campos];

    public int Requisicoes => Volatile.Read(ref _requisicoes);

    public void ForcarStatus(int status, int vezes = 1, int? retryAfterSegundos = null)
    {
        lock (_trava)
        {
            _status = status;
            _vezes = vezes;
            _retryAfter = retryAfterSegundos;
        }
    }

    public void Limpar()
    {
        lock (_trava)
        {
            _vezes = 0;
            _retryAfter = null;
        }

        AtrasoAposGravacao = TimeSpan.Zero;
        _cabecalhos.Clear();
        _campos.Clear();
        Interlocked.Exchange(ref _requisicoes, 0);
    }

    public async Task ProcessarAsync(HttpContext contexto, RequestDelegate proximo)
    {
        Interlocked.Increment(ref _requisicoes);
        _cabecalhos.Enqueue(contexto.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase));

        int status;
        int? retryAfter;
        lock (_trava)
        {
            status = _vezes > 0 ? _status : 0;
            retryAfter = _retryAfter;
            if (_vezes > 0)
            {
                _vezes--;
            }
        }

        if (status != 0)
        {
            var (resultado, codigo) = Mapear(status);
            contexto.Response.StatusCode = status;
            if (retryAfter is { } segundos)
            {
                contexto.Response.Headers.RetryAfter = segundos.ToString(CultureInfo.InvariantCulture);
            }

            await contexto.Response.WriteAsJsonAsync(
                RespostaRecebimento.Criar(resultado, codigo, null, Guid.NewGuid().ToString("N")),
                RespostaRecebimento.Json,
                "application/json; charset=utf-8");
            return;
        }

        // Lê o formulário (fica em cache para o endpoint) só para registrar os nomes dos campos enviados.
        if (contexto.Request.HasFormContentType && contexto.Request.ContentLength is <= 2 * 1024 * 1024)
        {
            try
            {
                var formulario = await contexto.Request.ReadFormAsync(contexto.RequestAborted);
                _campos.Enqueue([.. formulario.Keys.Order(StringComparer.Ordinal)]);
            }
            catch (Exception excecao) when (excecao is InvalidDataException or BadHttpRequestException or IOException)
            {
                // Formulário inválido: a falha fica em cache no FormFeature e o endpoint responde conforme o contrato.
            }
        }

        var atraso = AtrasoAposGravacao;
        if (atraso <= TimeSpan.Zero)
        {
            await proximo(contexto);
            return;
        }

        // Segura a resposta já gerada (arquivo gravado e auditado) e só a libera depois do atraso.
        var original = contexto.Response.Body;
        await using var memoria = new MemoryStream();
        contexto.Response.Body = memoria;
        try
        {
            await proximo(contexto);
        }
        finally
        {
            contexto.Response.Body = original;
        }

        await Task.Delay(atraso, CancellationToken.None);
        memoria.Position = 0;
        await memoria.CopyToAsync(original, contexto.RequestAborted);
    }

    private static (ResultadoRecebimento Resultado, string? Codigo) Mapear(int status) => status switch
    {
        400 => (ResultadoRecebimento.Invalido, CodigosRecebimento.FormularioInvalido),
        401 => (ResultadoRecebimento.NaoAutorizado, CodigosRecebimento.TokenInvalido),
        409 => (ResultadoRecebimento.Conflito, CodigosRecebimento.Conflito),
        413 => (ResultadoRecebimento.GrandeDemais, CodigosRecebimento.LimiteExcedido),
        429 => (ResultadoRecebimento.Bloqueado, CodigosRecebimento.OrigemBloqueada),
        503 => (ResultadoRecebimento.Indisponivel, CodigosRecebimento.DestinoIndisponivel),
        _ => (ResultadoRecebimento.Falha, CodigosRecebimento.ErroInterno),
    };
}
