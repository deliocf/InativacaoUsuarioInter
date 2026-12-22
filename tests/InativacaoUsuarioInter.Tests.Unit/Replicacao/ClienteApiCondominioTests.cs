using System.Diagnostics;
using System.Net;
using System.Text;
using InativacaoUsuarioInter.Service.Configuracao;
using InativacaoUsuarioInter.Service.Replicacao;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace InativacaoUsuarioInter.Tests.Unit.Replicacao;

/// <summary>
/// T052 — tabela "Tratamento das respostas" de specs/003-api-condominio/contracts/entrega-inter.md, com um
/// <see cref="HttpMessageHandler"/> de teste (sem rede nem persistência).
/// </summary>
public sealed class ClienteApiCondominioTests
{
    private const string Token = "token-de-teste-do-cliente-0123456789";
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 12, 18, 13, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(HttpStatusCode.Created, TipoResultadoEnvio.Entregue)]
    [InlineData(HttpStatusCode.OK, TipoResultadoEnvio.Entregue)]
    [InlineData(HttpStatusCode.Conflict, TipoResultadoEnvio.DestinoOcupado)]
    [InlineData(HttpStatusCode.TooManyRequests, TipoResultadoEnvio.Adiada)]
    [InlineData(HttpStatusCode.BadRequest, TipoResultadoEnvio.Recusada)]
    [InlineData(HttpStatusCode.Unauthorized, TipoResultadoEnvio.Recusada)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, TipoResultadoEnvio.Recusada)]
    [InlineData(HttpStatusCode.Forbidden, TipoResultadoEnvio.Recusada)]
    [InlineData(HttpStatusCode.NotFound, TipoResultadoEnvio.Recusada)]
    [InlineData(HttpStatusCode.MethodNotAllowed, TipoResultadoEnvio.Recusada)]
    [InlineData(HttpStatusCode.Moved, TipoResultadoEnvio.Recusada)]
    public async Task Cada_resposta_tem_o_tipo_do_contrato(HttpStatusCode status, TipoResultadoEnvio tipo)
    {
        var handler = new HandlerTeste(_ => Resposta(status));

        var resultado = await Criar(handler).EnviarAsync("a.txt", Encoding.UTF8.GetBytes("x"), TestContext.Current.CancellationToken);

        Assert.Equal(tipo, resultado.Tipo);
        Assert.Equal((int)status, resultado.CodigoHttp);
        Assert.Equal("c0ffee", resultado.Correlacao);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Erro_5xx_lanca_transitoria_com_o_codigo(HttpStatusCode status)
    {
        var handler = new HandlerTeste(_ => Resposta(status));

        var excecao = await Assert.ThrowsAsync<ApiCondominioTransitoriaException>(
            () => Criar(handler).EnviarAsync("a.txt", Encoding.UTF8.GetBytes("x"), TestContext.Current.CancellationToken));

        Assert.Equal((int)status, excecao.StatusCode);
        Assert.Equal($"Http{(int)status}", excecao.UltimaFalha);
    }

    [Fact]
    public async Task T091_erro_408_eh_timeout_transitorio()
    {
        var handler = new HandlerTeste(_ => Resposta(HttpStatusCode.RequestTimeout));

        var excecao = await Assert.ThrowsAsync<ApiCondominioTransitoriaException>(
            () => Criar(handler).EnviarAsync("a.txt", Encoding.UTF8.GetBytes("x"), TestContext.Current.CancellationToken));

        Assert.Equal(408, excecao.StatusCode);
        Assert.Equal("Timeout", excecao.UltimaFalha);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "CAMPO_AUSENTE")]
    [InlineData(HttpStatusCode.BadRequest, "NOME_INVALIDO")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "LIMITE_EXCEDIDO")]
    [InlineData(HttpStatusCode.BadRequest, null)]
    public async Task T103_expoe_o_codigo_da_resposta(HttpStatusCode status, string? codigo)
    {
        var handler = new HandlerTeste(_ => Resposta(status, codigo));

        var resultado = await Criar(handler).EnviarAsync("a.txt", Encoding.UTF8.GetBytes("x"), TestContext.Current.CancellationToken);

        Assert.Equal(codigo, resultado.Codigo);
        Assert.Equal("c0ffee", resultado.Correlacao);
    }

    [Theory]
    [InlineData(TipoResultadoEnvio.Entregue, 201, null, true)]
    [InlineData(TipoResultadoEnvio.Entregue, 200, null, true)]
    [InlineData(TipoResultadoEnvio.DestinoOcupado, 409, "CONFLITO", true)]
    [InlineData(TipoResultadoEnvio.Recusada, 400, "CAMPO_AUSENTE", true)]
    [InlineData(TipoResultadoEnvio.Recusada, 400, "DADOS_VAZIOS", true)]
    [InlineData(TipoResultadoEnvio.Recusada, 400, "NOME_INVALIDO", true)]
    [InlineData(TipoResultadoEnvio.Recusada, 400, "EXTENSAO_NAO_ACEITA", true)]
    [InlineData(TipoResultadoEnvio.Recusada, 413, "LIMITE_EXCEDIDO", true)]
    [InlineData(TipoResultadoEnvio.Recusada, 400, "FORMULARIO_INVALIDO", false)]
    [InlineData(TipoResultadoEnvio.Recusada, 400, "HTTPS_OBRIGATORIO", false)]
    [InlineData(TipoResultadoEnvio.Recusada, 400, null, false)]
    [InlineData(TipoResultadoEnvio.Recusada, 413, null, false)]
    [InlineData(TipoResultadoEnvio.Recusada, 401, "TOKEN_INVALIDO", false)]
    [InlineData(TipoResultadoEnvio.Recusada, 403, null, false)]
    [InlineData(TipoResultadoEnvio.Recusada, 404, "CAMPO_AUSENTE", false)]
    [InlineData(TipoResultadoEnvio.Recusada, 405, null, false)]
    [InlineData(TipoResultadoEnvio.Recusada, 301, null, false)]
    [InlineData(TipoResultadoEnvio.Adiada, 429, "ORIGEM_BLOQUEADA", false)]
    [InlineData(TipoResultadoEnvio.ConteudoInvalido, null, null, false)]
    public void T103_so_respostas_posteriores_a_checagem_do_token_provam_que_ele_foi_aceito(
        TipoResultadoEnvio tipo, int? codigoHttp, string? codigo, bool aceito)
    {
        Assert.Equal(aceito, ClienteApiCondominio.TokenAceito(new ResultadoEnvio(tipo, codigoHttp, null, null, codigo)));
    }

    [Fact]
    public async Task Retry_After_em_segundos()
    {
        var handler = new HandlerTeste(_ =>
        {
            var resposta = Resposta(HttpStatusCode.TooManyRequests);
            resposta.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(900));
            return resposta;
        });

        var resultado = await Criar(handler).EnviarAsync("a.txt", Encoding.UTF8.GetBytes("x"), TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(900), resultado.RetryAfter);
    }

    [Fact]
    public async Task Retry_After_em_data()
    {
        var handler = new HandlerTeste(_ =>
        {
            var resposta = Resposta(HttpStatusCode.TooManyRequests);
            resposta.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(_relogio.GetUtcNow().AddMinutes(7));
            return resposta;
        });

        var resultado = await Criar(handler).EnviarAsync("a.txt", Encoding.UTF8.GetBytes("x"), TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromMinutes(7), resultado.RetryAfter);
    }

    [Fact]
    public async Task Erro_429_sem_Retry_After_usa_a_espera_padrao()
    {
        var handler = new HandlerTeste(_ => Resposta(HttpStatusCode.TooManyRequests));

        var resultado = await Criar(handler, esperaPadrao429: 15).EnviarAsync("a.txt", Encoding.UTF8.GetBytes("x"), TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromMinutes(15), resultado.RetryAfter);
    }

    [Fact]
    public async Task Bytes_invalidos_em_UTF8_dao_ConteudoInvalido_sem_requisicao()
    {
        var handler = new HandlerTeste(_ => Resposta(HttpStatusCode.Created));

        var resultado = await Criar(handler).EnviarAsync("a.txt", [0x41, 0xC3, 0x28, 0xFF], TestContext.Current.CancellationToken);

        Assert.Equal(TipoResultadoEnvio.ConteudoInvalido, resultado.Tipo);
        Assert.Null(resultado.CodigoHttp);
        Assert.Equal(0, handler.Chamadas);
    }

    [Fact]
    public async Task Envia_os_tres_campos_com_BOM_descartado()
    {
        var handler = new HandlerTeste(_ => Resposta(HttpStatusCode.Created));
        byte[] conteudo = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("22222222222,1,João\r\n")];

        await Criar(handler).EnviarAsync("movimento.txt", conteudo, TestContext.Current.CancellationToken);

        var campos = handler.Campos!;
        Assert.Equal(["Dados", "NomeArquivo", "TokenAcesso"], campos.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("movimento.txt", campos["NomeArquivo"]);
        Assert.Equal("22222222222,1,João\r\n", campos["Dados"]);
        Assert.Equal(Token, campos["TokenAcesso"]);
        Assert.Equal(new Uri("https://api.teste/api/arquivos"), handler.Endereco);
    }

    [Fact]
    public async Task Sonda_eh_GET_saude_e_so_200_eh_disponivel()
    {
        var ok = new HandlerTeste(_ => Resposta(HttpStatusCode.OK));
        var fora = new HandlerTeste(_ => Resposta(HttpStatusCode.ServiceUnavailable));

        Assert.True(await Criar(ok).SondarAsync(TestContext.Current.CancellationToken));
        Assert.False(await Criar(fora).SondarAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new Uri("https://api.teste/saude"), ok.Endereco);
        Assert.Equal(HttpMethod.Get, ok.Metodo);
    }

    [Fact]
    public void Handler_nao_propaga_traceparent_nao_redireciona_e_usa_o_timeout_de_conexao_configurado()
    {
        var configuracao = Configuracao();
        configuracao.Resiliencia.Replicacao.TimeoutConexaoSegundos = 7;
        using var handler = ClienteApiCondominio.CriarHandler(configuracao, new APICondominioOptions(), "Production");
        using var fonte = new ActivitySource("teste-propagacao");
        using var ouvinte = new ActivityListener
        {
            ShouldListenTo = f => f.Name == "teste-propagacao",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(ouvinte);
        using var atividade = fonte.StartActivity("envio");
        var cabecalhos = new List<string>();

        handler.ActivityHeadersPropagator!.Inject(atividade, cabecalhos, (c, nome, _) => ((List<string>)c!).Add(nome));

        Assert.NotNull(atividade);
        Assert.Empty(cabecalhos);
        Assert.False(handler.AllowAutoRedirect);
        Assert.Equal(TimeSpan.FromSeconds(7), handler.ConnectTimeout);
        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
    }

    [Fact]
    public void Certificado_de_teste_so_eh_aceito_no_ambiente_Testing()
    {
        var configuracao = Configuracao();
        var opcoes = new APICondominioOptions { CertificadoTesteThumbprint = "ABCDEF" };

        using var producao = ClienteApiCondominio.CriarHandler(configuracao, opcoes, "Production");
        using var testes = ClienteApiCondominio.CriarHandler(configuracao, opcoes, "Testing");

        Assert.Null(producao.SslOptions.RemoteCertificateValidationCallback);
        Assert.NotNull(testes.SslOptions.RemoteCertificateValidationCallback);
    }

    private static ConfiguracaoServico Configuracao() => new()
    {
        Instancia = InativacaoUsuarioInter.Service.Entrada.Modelos.Instancia.Inter,
        IntervaloSegundos = 60,
        RaizInter = Path.GetTempPath(),
        ConexaoWAccess = "Server=nenhum",
        DiretorioEstado = Path.GetTempPath(),
        Processamento = new ProcessamentoOptions(),
        Resiliencia = new ResilienciaOptions(),
    };

    private static HttpResponseMessage Resposta(HttpStatusCode status, string? codigo = null) => new(status)
    {
        Content = new StringContent(
            "{\"resultado\":\"X\",\"codigo\":" + (codigo is null ? "null" : "\"" + codigo + "\"")
            + ",\"arquivo\":null,\"mensagem\":\"m\",\"correlacao\":\"c0ffee\"}",
            Encoding.UTF8,
            "application/json"),
    };

    private ClienteApiCondominio Criar(HandlerTeste handler, int esperaPadrao429 = 15) => new(
        new FabricaTeste(handler),
        Options.Create(new APICondominioOptions { BaseUrl = "https://api.teste", Token = Token, EsperaPadrao429Minutos = esperaPadrao429 }),
        "Production",
        _relogio);

    private sealed class FabricaTeste(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class HandlerTeste(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int Chamadas { get; private set; }

        public Uri? Endereco { get; private set; }

        public HttpMethod? Metodo { get; private set; }

        public Dictionary<string, string>? Campos { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Chamadas++;
            Endereco = request.RequestUri;
            Metodo = request.Method;
            if (request.Content is MultipartFormDataContent formulario)
            {
                Campos = [];
                foreach (var parte in formulario)
                {
                    var nome = parte.Headers.ContentDisposition!.Name!.Trim('"');
                    Campos[nome] = await parte.ReadAsStringAsync(cancellationToken);
                }
            }

            return responder(request);
        }
    }
}
