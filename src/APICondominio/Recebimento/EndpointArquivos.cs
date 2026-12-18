using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using APICondominio.Auditoria;
using APICondominio.Configuracao;
using APICondominio.Telemetria;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>
/// <c>POST /api/arquivos</c> (FR-001 a FR-010, FR-002a, contracts/api-arquivos.md). Executa as etapas na ordem exata do
/// contrato: HTTPS → origem bloqueada (antes de ler o corpo) → capacidade → leitura do formulário com limite → token →
/// campos → gravação atômica → auditoria → resposta. A auditoria é obrigatória antes de responder <c>CRIADO</c>/
/// <c>IDENTICO</c> e de melhor esforço nas recusas (FR-032).
/// </summary>
internal static partial class EndpointArquivos
{
    public const string Rota = "/api/arquivos";
    private const string TipoConteudo = "application/json; charset=utf-8";

    public static IEndpointRouteBuilder MapearArquivos(this IEndpointRouteBuilder rotas)
    {
        rotas.MapPost(Rota, ProcessarAsync).DisableAntiforgery().AllowAnonymous();
        return rotas;
    }

    private static async Task ProcessarAsync(
        HttpContext contexto,
        VerificadorToken verificador,
        LimitadorTentativasToken limitador,
        LimitadorConcorrencia concorrencia,
        IGravadorDestino gravador,
        IEscritorAuditoria auditoria,
        IOptions<RecebimentoOptions> recebimento,
        ILoggerFactory logs)
    {
        var inicio = Stopwatch.GetTimestamp();
        using var atividade = Instrumentacao.IniciarRaiz("recebimento.integracao", ActivityKind.Server);
        atividade?.SetTag(Instrumentacao.Atributos.Canal, "integracao");
        var processo = new Processo(contexto, atividade, auditoria, logs.CreateLogger(typeof(EndpointArquivos).FullName!), inicio);

        // 1. HTTPS: requisição por HTTP simples é recusada sem ler o formulário.
        if (!contexto.Request.IsHttps)
        {
            await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.HttpsObrigatorio);
            return;
        }

        // 2. Origem bloqueada, antes de ler o corpo (FR-002a).
        if (limitador.EstaBloqueada(processo.Ip, out var restante))
        {
            await processo.RecusarAsync(
                ResultadoRecebimento.Bloqueado, CodigosRecebimento.OrigemBloqueada, retryAfter: Math.Max(1, (int)Math.Ceiling(restante.TotalSeconds)));
            return;
        }

        // 3. Capacidade (R-15).
        using var permissao = await concorrencia.AdquirirAsync(contexto.RequestAborted);
        if (!permissao.IsAcquired)
        {
            await processo.RecusarAsync(ResultadoRecebimento.Indisponivel, CodigosRecebimento.Sobrecarga, retryAfter: concorrencia.RetryAfterSegundos);
            return;
        }

        // 4. Leitura do formulário com limite (R-05).
        IFormCollection formulario;
        try
        {
            if (!contexto.Request.HasFormContentType)
            {
                await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.FormularioInvalido);
                return;
            }

            formulario = await contexto.Request.ReadFormAsync(contexto.RequestAborted);
        }
        catch (BadHttpRequestException excecao) when (excecao.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            await processo.RecusarAsync(ResultadoRecebimento.GrandeDemais, CodigosRecebimento.LimiteExcedido);
            return;
        }
        catch (InvalidDataException excecao) when (excecao.Message.Contains("limit", StringComparison.OrdinalIgnoreCase))
        {
            await processo.RecusarAsync(ResultadoRecebimento.GrandeDemais, CodigosRecebimento.LimiteExcedido);
            return;
        }
        catch (Exception excecao) when (excecao is InvalidDataException or BadHttpRequestException
            || (excecao is IOException && !contexto.RequestAborted.IsCancellationRequested))
        {
            await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.FormularioInvalido);
            return;
        }

        // A auditoria registra o nome enviado (sanitizado) mesmo nas recusas de token (contracts/auditoria-recebimento.md).
        var nomeEnviado = Unico(formulario, "NomeArquivo");
        processo.ArquivoEnviado = nomeEnviado;

        // 5. Token (conferido antes dos demais campos; a falha conta para a origem).
        if (!verificador.Valido(Unico(formulario, "TokenAcesso")))
        {
            limitador.RegistrarFalha(processo.Ip);
            await processo.RecusarAsync(ResultadoRecebimento.NaoAutorizado, CodigosRecebimento.TokenInvalido);
            return;
        }

        // 6. Campos.
        var dados = Unico(formulario, "Dados");
        if (nomeEnviado is null || dados is null)
        {
            await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.CampoAusente);
            return;
        }

        if (dados.Length == 0)
        {
            await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.DadosVazios);
            return;
        }

        if (Encoding.UTF8.GetByteCount(dados) > recebimento.Value.TamanhoMaximoBytes)
        {
            await processo.RecusarAsync(ResultadoRecebimento.GrandeDemais, CodigosRecebimento.LimiteExcedido);
            return;
        }

        var (valido, nomeFinal, codigoNome) = ValidadorNomeArquivo.Validar(nomeEnviado, CanalRecebimento.Integracao);
        if (!valido)
        {
            await processo.RecusarAsync(ResultadoRecebimento.Invalido, codigoNome);
            return;
        }

        // 7. Gravação atômica. Sem o cancelamento da requisição: uma gravação iniciada termina de forma consistente.
        var gravacao = await gravador.GravarTextoAsync(nomeFinal!, dados, CancellationToken.None);
        processo.ArquivoEnviado = gravacao.NomeFinal;
        processo.Sha256 = gravacao.Sha256;

        // 8 e 9. Auditoria e resposta.
        if (gravacao.Resultado.Aceito())
        {
            await processo.AceitarAsync(gravacao.Resultado, gravacao.NomeFinal);
            return;
        }

        await processo.RecusarAsync(
            gravacao.Resultado,
            gravacao.Codigo,
            arquivoResposta: gravacao.Resultado == ResultadoRecebimento.Conflito ? gravacao.NomeFinal : null);
    }

    /// <summary>Valor único de um campo; ausente → nulo; repetido → todos os valores unidos (inválido para nome/token).</summary>
    private static string? Unico(IFormCollection formulario, string campo) =>
        formulario.TryGetValue(campo, out var valores) ? valores.ToString() : null;

    /// <summary>IP da conexão (depois de <c>ForwardedHeaders</c>), sem o mapeamento IPv4-em-IPv6.</summary>
    private static string ObterIp(HttpContext contexto)
    {
        var ip = contexto.Connection.RemoteIpAddress;
        if (ip is null)
        {
            return "-";
        }

        return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Recebimento integração de {Arquivo}: {Resultado} {Codigo} (HTTP {Status}).")]
    private static partial void LogRecebimento(ILogger logger, string arquivo, string resultado, string? codigo, int status);

    [LoggerMessage(Level = LogLevel.Error, Message = "Auditoria indisponível ao aceitar {Arquivo} ({Tipo}); resposta 500 AUDITORIA_INDISPONIVEL.")]
    private static partial void LogAuditoriaObrigatoria(ILogger logger, string arquivo, string tipo);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Auditoria de recusa não gravada ({Tipo}); a resposta segue inalterada.")]
    private static partial void LogAuditoriaRecusa(ILogger logger, string tipo);

    /// <summary>Estado de um recebimento: monta a resposta, a auditoria, o span, as métricas e o log.</summary>
    private sealed class Processo(HttpContext contexto, Activity? atividade, IEscritorAuditoria auditoria, ILogger logger, long inicio)
    {
        public string Ip { get; } = ObterIp(contexto);

        public string Correlacao { get; } = atividade?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N");

        public string? ArquivoEnviado { get; set; }

        public string? Sha256 { get; set; }

        public async Task AceitarAsync(ResultadoRecebimento resultado, string nomeFinal)
        {
            try
            {
                await auditoria.RegistrarAsync(LinhaAuditoria.Integracao(Ip, nomeFinal, Sha256, resultado), CancellationToken.None);
            }
            catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
            {
                // FR-032: sem auditoria, o aceite não é confirmado; o reenvio recebe 200 e gera a linha IDENTICO.
                LogAuditoriaObrigatoria(logger, nomeFinal, excecao.GetType().Name);
                await ResponderAsync(ResultadoRecebimento.Falha, CodigosRecebimento.AuditoriaIndisponivel, null, null);
                return;
            }

            await ResponderAsync(resultado, null, nomeFinal, null);
        }

        public async Task RecusarAsync(ResultadoRecebimento resultado, string? codigo, int? retryAfter = null, string? arquivoResposta = null)
        {
            try
            {
                await auditoria.RegistrarAsync(LinhaAuditoria.Integracao(Ip, ArquivoEnviado, Sha256, resultado), CancellationToken.None);
            }
            catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
            {
                LogAuditoriaRecusa(logger, excecao.GetType().Name);
            }

            await ResponderAsync(resultado, codigo, arquivoResposta, retryAfter);
        }

        private async Task ResponderAsync(ResultadoRecebimento resultado, string? codigo, string? arquivo, int? retryAfter)
        {
            var status = resultado.StatusHttp();
            var arquivoTelemetria = EscritorAuditoria.Sanitizar(ArquivoEnviado);
            atividade?.SetTag(Instrumentacao.Atributos.Arquivo, arquivoTelemetria);
            atividade?.SetTag(Instrumentacao.Atributos.Resultado, Instrumentacao.Classe(status));
            atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, codigo ?? resultado.Texto());
            atividade?.SetTag(Instrumentacao.Atributos.StatusHttp, status);
            if (Sha256 is not null)
            {
                atividade?.SetTag(Instrumentacao.Atributos.ChaveIdempotencia, Sha256);
            }

            var tags = new TagList
            {
                { Instrumentacao.Atributos.Canal, "integracao" },
                { Instrumentacao.Atributos.Resultado, resultado.Texto() },
            };
            Instrumentacao.Recebimentos.Add(1, tags);
            Instrumentacao.DuracaoRecebimento.Record(Stopwatch.GetElapsedTime(inicio).TotalMilliseconds, tags);
            LogRecebimento(logger, arquivoTelemetria, resultado.Texto(), codigo, status);

            contexto.Response.StatusCode = status;
            if (retryAfter is { } segundos)
            {
                contexto.Response.Headers.RetryAfter = segundos.ToString(CultureInfo.InvariantCulture);
            }

            await contexto.Response.WriteAsJsonAsync(
                RespostaRecebimento.Criar(resultado, codigo, arquivo, Correlacao), RespostaRecebimento.Json, TipoConteudo);
        }
    }
}
