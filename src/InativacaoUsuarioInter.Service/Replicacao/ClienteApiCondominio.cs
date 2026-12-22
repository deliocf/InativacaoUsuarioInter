using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Text;
using System.Text.Json;
using InativacaoUsuarioInter.Service.Configuracao;
using Microsoft.Extensions.Options;

namespace InativacaoUsuarioInter.Service.Replicacao;

/// <summary>Tipo do resultado de um envio que chegou a uma resposta tratada (as transitórias viram exceção).</summary>
public enum TipoResultadoEnvio
{
    /// <summary>201 ou 200: o arquivo está na pasta de entrada do Condomínio.</summary>
    Entregue,

    /// <summary>409: o Condomínio ainda tem outro conteúdo com esse nome.</summary>
    DestinoOcupado,

    /// <summary>429: tentar depois de <see cref="ResultadoEnvio.RetryAfter"/>.</summary>
    Adiada,

    /// <summary>400/413 (definitiva do arquivo) ou 401 (definitiva da dependência).</summary>
    Recusada,

    /// <summary>O arquivo da fila não é UTF-8 válido; nada foi enviado.</summary>
    ConteudoInvalido,
}

/// <summary>
/// Resultado de um envio: código HTTP (nulo se nada foi enviado), espera pedida, correlação e <c>codigo</c> devolvidos pela
/// API (o <c>codigo</c> diz em que etapa a requisição foi recusada; T103).
/// </summary>
public readonly record struct ResultadoEnvio(
    TipoResultadoEnvio Tipo, int? CodigoHttp, TimeSpan? RetryAfter, string? Correlacao, string? Codigo = null);

/// <summary>Cliente da APICondominio (specs/003-api-condominio/contracts/entrega-inter.md).</summary>
public interface IClienteApiCondominio
{
    Task<ResultadoEnvio> EnviarAsync(string nome, byte[] conteudo, CancellationToken cancelamento);

    /// <summary><c>GET …/saude</c>: verdadeiro só com 200.</summary>
    Task<bool> SondarAsync(CancellationToken cancelamento);
}

/// <summary>Resposta 5xx da APICondominio: falha transitória (retry com jitter e circuito <c>api-condominio</c>).</summary>
public sealed class ApiCondominioTransitoriaException : Exception
{
    public ApiCondominioTransitoriaException()
    {
    }

    public ApiCondominioTransitoriaException(string message)
        : base(message)
    {
    }

    public ApiCondominioTransitoriaException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ApiCondominioTransitoriaException(int statusCode, string? correlacao = null)
        : base(FormattableString.Invariant($"APICondominio respondeu HTTP {statusCode}."))
    {
        StatusCode = statusCode;
        Correlacao = correlacao;
    }

    public int StatusCode { get; }

    public string? Correlacao { get; }

    /// <summary>
    /// Valor de <c>entrega.ultima_falha</c>: <c>Http&lt;código&gt;</c> (ex.: <c>Http503</c>); 408 é timeout e registra
    /// <c>Timeout</c> (FR-023, T091).
    /// </summary>
    public string UltimaFalha => StatusCode == 408 ? "Timeout" : FormattableString.Invariant($"Http{StatusCode}");
}

/// <summary>
/// Envia um arquivo da fila como formulário com <c>NomeArquivo</c>, <c>Dados</c> e <c>TokenAcesso</c> (três campos de texto) e
/// traduz a resposta. Os bytes são decodificados como UTF-8 estrito, com o BOM descartado; bytes inválidos dão
/// <see cref="TipoResultadoEnvio.ConteudoInvalido"/> sem requisição. 5xx lança <see cref="ApiCondominioTransitoriaException"/>;
/// timeout e conexão chegam como exceções do <see cref="HttpClient"/>, classificadas pelo pipeline <c>api-condominio</c>.
/// Nenhum <c>traceparent</c> é enviado (o handler usa um propagador sem saída). O token nunca é registrado.
/// </summary>
internal sealed class ClienteApiCondominio(
    IHttpClientFactory fabrica, IOptions<APICondominioOptions> opcoes, string ambiente, TimeProvider relogio) : IClienteApiCondominio
{
    public const string NomeCliente = "api-condominio";

    private static readonly UTF8Encoding Utf8Estrito = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Códigos que a API só devolve depois de conferir o token (contracts/api-arquivos.md, ordem de validação).
    private static readonly HashSet<string> CodigosAposToken =
        new(["CAMPO_AUSENTE", "DADOS_VAZIOS", "NOME_INVALIDO", "EXTENSAO_NAO_ACEITA", "LIMITE_EXCEDIDO"], StringComparer.Ordinal);

    // Resolvido no primeiro uso: a instância Condomínio também constrói o cliente, mas não tem nem usa APICondominio:BaseUrl.
    private readonly Lazy<EnderecoApiCondominio> _endereco = new(() => EnderecoApiCondominio.TentarCriar(
        opcoes.Value.BaseUrl, EnderecoApiCondominio.PermiteHttpLocal(ambiente), out var endereco, out var erro)
        ? endereco!
        : throw new InvalidOperationException(erro));

    public async Task<ResultadoEnvio> EnviarAsync(string nome, byte[] conteudo, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(conteudo);
        if (!TentarDecodificar(conteudo, out var dados))
        {
            return new ResultadoEnvio(TipoResultadoEnvio.ConteudoInvalido, null, null, null);
        }

        using var formulario = new MultipartFormDataContent
        {
            { new StringContent(nome, Encoding.UTF8), "NomeArquivo" },
            { new StringContent(dados, Encoding.UTF8), "Dados" },
            { new StringContent(opcoes.Value.Token ?? string.Empty, Encoding.UTF8), "TokenAcesso" },
        };
        using var cliente = fabrica.CreateClient(NomeCliente);
        using var resposta = await cliente.PostAsync(_endereco.Value.Envio, formulario, cancelamento);
        var codigo = (int)resposta.StatusCode;
        var (correlacao, codigoApi) = await LerCorpoAsync(resposta, cancelamento);
        return resposta.StatusCode switch
        {
            HttpStatusCode.Created or HttpStatusCode.OK => new ResultadoEnvio(TipoResultadoEnvio.Entregue, codigo, null, correlacao, codigoApi),
            HttpStatusCode.Conflict => new ResultadoEnvio(TipoResultadoEnvio.DestinoOcupado, codigo, null, correlacao, codigoApi),
            HttpStatusCode.TooManyRequests => new ResultadoEnvio(
                TipoResultadoEnvio.Adiada, codigo, Espera(resposta.Headers.RetryAfter), correlacao, codigoApi),
            // 5xx e 408 (timeout do lado do servidor ou de um proxy): transitórios, com retry e circuito (FR-023, T091).
            HttpStatusCode.RequestTimeout => throw new ApiCondominioTransitoriaException(codigo, correlacao),
            _ when codigo >= 500 => throw new ApiCondominioTransitoriaException(codigo, correlacao),

            // 400/401/413 e qualquer outra resposta não prevista (3xx sem redirecionamento automático, 403, 404 por endereço
            // errado, 405...): recusa definitiva por arquivo, Recusada<código>; o reenvio é agendado (US3) em vez de insistir.
            // Só o 401 suspende a fila inteira (contracts/entrega-inter.md).
            _ => new ResultadoEnvio(TipoResultadoEnvio.Recusada, codigo, null, correlacao, codigoApi),
        };
    }

    /// <summary>
    /// Indica se a resposta prova que a API aceitou o token (T103): 201/200, 409 e 400/413 com código posterior à checagem
    /// do token. 429, 400 <c>FORMULARIO_INVALIDO</c>/<c>HTTPS_OBRIGATORIO</c>, 3xx, 403, 404, 405 e respostas sem
    /// <c>codigo</c> não provam nada. O 413 da leitura do formulário traz o mesmo <c>LIMITE_EXCEDIDO</c> da etapa de
    /// campos e não pode ser distinguido; se o token estiver errado, isso custa um único 401, que suspende a fila de novo.
    /// </summary>
    internal static bool TokenAceito(ResultadoEnvio resultado) => resultado.Tipo switch
    {
        TipoResultadoEnvio.Entregue or TipoResultadoEnvio.DestinoOcupado => true,
        TipoResultadoEnvio.Recusada => resultado.CodigoHttp is 400 or 413
            && resultado.Codigo is { } codigo
            && CodigosAposToken.Contains(codigo),
        _ => false,
    };

    public async Task<bool> SondarAsync(CancellationToken cancelamento)
    {
        using var cliente = fabrica.CreateClient(NomeCliente);
        using var resposta = await cliente.GetAsync(_endereco.Value.Saude, HttpCompletionOption.ResponseHeadersRead, cancelamento);
        return resposta.StatusCode == HttpStatusCode.OK;
    }

    /// <summary>Decodifica como UTF-8 estrito, sem o BOM.</summary>
    internal static bool TentarDecodificar(byte[] conteudo, out string dados)
    {
        var inicio = conteudo.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        try
        {
            dados = Utf8Estrito.GetString(conteudo, inicio, conteudo.Length - inicio);
            return true;
        }
        catch (DecoderFallbackException)
        {
            dados = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// Handler primário do cliente: <c>ConnectTimeout</c> = <c>Resiliencia:Replicacao:TimeoutConexaoSegundos</c> (o timeout
    /// de operação fica no pipeline Polly; Princípio II), sem propagação de <c>traceparent</c> e sem redirecionamento.
    /// Só no ambiente <c>Testing</c>, aceita o certificado de teste cuja impressão digital estiver em
    /// <c>APICondominio:CertificadoTesteThumbprint</c>.
    /// </summary>
    internal static SocketsHttpHandler CriarHandler(ConfiguracaoServico configuracao, APICondominioOptions opcoes, string ambiente)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(configuracao.Resiliencia.Replicacao.TimeoutConexaoSegundos),
            ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator(),
            AllowAutoRedirect = false,
            UseCookies = false,
        };
        if (string.Equals(ambiente, "Testing", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(opcoes.CertificadoTesteThumbprint))
        {
            var confiavel = opcoes.CertificadoTesteThumbprint.Trim();
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificado, _, erros) =>
                erros == SslPolicyErrors.None
                || (certificado is not null && string.Equals(certificado.GetCertHashString(), confiavel, StringComparison.OrdinalIgnoreCase));
        }

        return handler;
    }

    private TimeSpan Espera(RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta;
        }

        if (retryAfter?.Date is { } data && data - relogio.GetUtcNow() is var restante && restante > TimeSpan.Zero)
        {
            return restante;
        }

        return TimeSpan.FromMinutes(opcoes.Value.EsperaPadrao429Minutos);
    }

    /// <summary>Lê <c>correlacao</c> e <c>codigo</c> do corpo JSON, se houver; corpo inválido não é erro.</summary>
    private static async Task<(string? Correlacao, string? Codigo)> LerCorpoAsync(HttpResponseMessage resposta, CancellationToken cancelamento)
    {
        if (resposta.Content.Headers.ContentType?.MediaType is not "application/json")
        {
            return (null, null);
        }

        try
        {
            await using var corpo = await resposta.Content.ReadAsStreamAsync(cancelamento);
            using var json = await JsonDocument.ParseAsync(corpo, cancellationToken: cancelamento);
            return json.RootElement.ValueKind == JsonValueKind.Object
                ? (Texto(json.RootElement, "correlacao"), Texto(json.RootElement, "codigo"))
                : (null, null);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? Texto(JsonElement objeto, string propriedade) =>
        objeto.TryGetProperty(propriedade, out var valor) && valor.ValueKind == JsonValueKind.String ? valor.GetString() : null;

    /// <summary>Texto de diagnóstico do código HTTP (sem conteúdo nem token).</summary>
    internal static string Descrever(int? codigo) =>
        codigo is { } c ? c.ToString(CultureInfo.InvariantCulture) : "-";
}
