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
        try
        {
            await ProcessarEtapasAsync(processo, contexto, verificador, limitador, concorrencia, gravador, recebimento);
        }
        catch (Exception)
        {
            // Requisição abortada pelo cliente ou falha inesperada: a tentativa também fica na auditoria (FR-031, T088).
            // A resposta não muda: o tratador de exceções da API responde 500 ERRO_INTERNO.
            if (!processo.Auditado)
            {
                await processo.AuditarFalhaAsync();
            }

            // Princípio IV (T106): o span raiz e as métricas também registram a tentativa que terminou em exceção.
            processo.RegistrarFalhaTelemetria();
            throw;
        }
    }

    private static async Task ProcessarEtapasAsync(
        Processo processo,
        HttpContext contexto,
        VerificadorToken verificador,
        LimitadorTentativasToken limitador,
        LimitadorConcorrencia concorrencia,
        IGravadorDestino gravador,
        IOptions<RecebimentoOptions> recebimento)
    {
        // 1. HTTPS: requisição por HTTP simples é recusada sem ler o formulário.
        if (!contexto.Request.IsHttps)
        {
            await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.HttpsObrigatorio);
            return;
        }

        // 2. Origem bloqueada, antes de ler o corpo (FR-002a).
        if (limitador.EstaBloqueada(processo.Ip, out var restante))
        {
            await processo.RecusarBloqueioAsync(restante);
            return;
        }

        // 3. Capacidade, com espera limitada na fila (R-15, T123).
        using var permissao = await concorrencia.AdquirirAsync(contexto.RequestAborted);
        if (permissao is null)
        {
            await processo.RecusarSobrecargaAsync(concorrencia);
            return;
        }

        // 4. Leitura do formulário com limite de tamanho (R-05) e de tempo: a vaga já está ocupada (T123).
        IFormCollection formulario;
        try
        {
            if (!contexto.Request.HasFormContentType)
            {
                await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.FormularioInvalido);
                return;
            }

            CorpoComPrazo.Aplicar(contexto);
            formulario = await contexto.Request.ReadFormAsync(contexto.RequestAborted);
        }
        catch (Exception excecao) when (LimitesFormulario.EsgotouPrazo(excecao))
        {
            await processo.RecusarSobrecargaAsync(concorrencia);
            return;
        }
        catch (Exception excecao) when (LimitesFormulario.ExcedeuTamanho(excecao))
        {
            await processo.RecusarAsync(ResultadoRecebimento.GrandeDemais, CodigosRecebimento.LimiteExcedido);
            return;
        }
        catch (Exception excecao) when (LimitesFormulario.FalhaDeLeitura(excecao, contexto.RequestAborted))
        {
            await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.FormularioInvalido);
            return;
        }

        // Cada campo aparece uma única vez: valores repetidos nunca são unidos (FR-005, T085).
        if (Repetido(formulario, "NomeArquivo") || Repetido(formulario, "Dados") || Repetido(formulario, "TokenAcesso"))
        {
            await processo.RecusarAsync(ResultadoRecebimento.Invalido, CodigosRecebimento.FormularioInvalido);
            return;
        }

        // A auditoria registra o nome enviado (sanitizado) mesmo nas recusas de token (contracts/auditoria-recebimento.md).
        var nomeEnviado = Unico(formulario, "NomeArquivo");
        processo.ArquivoEnviado = nomeEnviado;

        // 5. Token (conferido antes dos demais campos; a falha conta para a origem). O bloqueio é conferido de novo aqui: ele
        // pode ter começado enquanto o corpo desta requisição era lido (FR-002a, T119).
        var tentativa = limitador.Tentar(processo.Ip, () => verificador.Valido(Unico(formulario, "TokenAcesso")), out restante);
        if (tentativa == TentativaToken.OrigemBloqueada)
        {
            await processo.RecusarBloqueioAsync(restante);
            return;
        }

        if (tentativa != TentativaToken.Aceita)
        {
            await processo.RecusarAsync(ResultadoRecebimento.NaoAutorizado, CodigosRecebimento.TokenInvalido);
            if (tentativa == TentativaToken.RecusadaComBloqueio)
            {
                // Início do bloqueio na auditoria, com o IP em claro (FR-002a, R-08, T089).
                await processo.AuditarBloqueioAsync();
            }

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

    /// <summary>Valor do campo; ausente → nulo. Campos repetidos são recusados antes (<see cref="Repetido"/>).</summary>
    private static string? Unico(IFormCollection formulario, string campo) =>
        formulario.TryGetValue(campo, out var valores) ? valores.ToString() : null;

    private static bool Repetido(IFormCollection formulario, string campo) =>
        formulario.TryGetValue(campo, out var valores) && valores.Count > 1;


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

        public string Correlacao { get; } = CorrelacaoRequisicao.Definir(contexto, atividade);

        public string? ArquivoEnviado { get; set; }

        public string? Sha256 { get; set; }

        /// <summary>Indica se a linha de auditoria desta tentativa já foi gravada (ou tentada).</summary>
        public bool Auditado { get; private set; }

        /// <summary>Indica se o resultado já foi registrado no span e nas métricas.</summary>
        public bool TelemetriaRegistrada { get; private set; }

        /// <summary>Exceção inesperada: o tratador global responde 500 <c>ERRO_INTERNO</c>; registra isso uma vez.</summary>
        public void RegistrarFalhaTelemetria()
        {
            if (!TelemetriaRegistrada)
            {
                RegistrarTelemetria(ResultadoRecebimento.Falha, CodigosRecebimento.ErroInterno);
            }
        }

        public async Task AceitarAsync(ResultadoRecebimento resultado, string nomeFinal)
        {
            Auditado = true;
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

        /// <summary>429 <c>ORIGEM_BLOQUEADA</c> com <c>Retry-After</c> em segundos inteiros, no mínimo 1.</summary>
        public Task RecusarBloqueioAsync(TimeSpan restante) => RecusarAsync(
            ResultadoRecebimento.Bloqueado, CodigosRecebimento.OrigemBloqueada, retryAfter: Math.Max(1, (int)Math.Ceiling(restante.TotalSeconds)));

        /// <summary>503 <c>SOBRECARGA</c> com <c>Retry-After</c>: sem vaga, ou corpo que não chegou no prazo.</summary>
        public Task RecusarSobrecargaAsync(LimitadorConcorrencia concorrencia) => RecusarAsync(
            ResultadoRecebimento.Indisponivel, CodigosRecebimento.Sobrecarga, retryAfter: concorrencia.RetryAfterSegundos);

        public async Task RecusarAsync(ResultadoRecebimento resultado, string? codigo, int? retryAfter = null, string? arquivoResposta = null)
        {
            Auditado = true;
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

        /// <summary>Melhor esforço: tentativa interrompida por aborto ou falha inesperada (<c>resultado=FALHA</c>).</summary>
        public Task AuditarFalhaAsync()
        {
            Auditado = true;
            return AuditarMelhorEsforcoAsync(LinhaAuditoria.Integracao(Ip, ArquivoEnviado, Sha256, ResultadoRecebimento.Falha));
        }

        /// <summary>Melhor esforço: início do bloqueio da origem (<c>arquivo=-</c>, <c>resultado=BLOQUEADO</c>).</summary>
        public Task AuditarBloqueioAsync() =>
            AuditarMelhorEsforcoAsync(LinhaAuditoria.Integracao(Ip, null, null, ResultadoRecebimento.Bloqueado));

        private async Task AuditarMelhorEsforcoAsync(LinhaAuditoria linha)
        {
            try
            {
                await auditoria.RegistrarAsync(linha, CancellationToken.None);
            }
            catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
            {
                LogAuditoriaRecusa(logger, excecao.GetType().Name);
            }
        }

        private async Task ResponderAsync(ResultadoRecebimento resultado, string? codigo, string? arquivo, int? retryAfter)
        {
            RegistrarTelemetria(resultado, codigo);
            contexto.Response.StatusCode = resultado.StatusHttp();
            if (retryAfter is { } segundos)
            {
                contexto.Response.Headers.RetryAfter = segundos.ToString(CultureInfo.InvariantCulture);
            }

            await contexto.Response.WriteAsJsonAsync(
                RespostaRecebimento.Criar(resultado, codigo, arquivo, Correlacao), RespostaRecebimento.Json, TipoConteudo);
        }

        private void RegistrarTelemetria(ResultadoRecebimento resultado, string? codigo)
        {
            TelemetriaRegistrada = true;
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
        }
    }
}
