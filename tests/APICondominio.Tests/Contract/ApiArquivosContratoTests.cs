using System.Net;
using System.Text;
using System.Text.Json;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.Contract;

/// <summary>
/// T024 — contrato de <c>POST /api/arquivos</c> (contracts/api-arquivos.md): ordem de processamento, códigos, corpo JSON,
/// <c>Retry-After</c> e sigilo do corpo.
/// </summary>
public sealed class ApiArquivosContratoTests
{
    private const string Conteudo = "12345678901;1;Maria Eduarda";

    [Fact]
    public async Task Corpo_tem_os_cinco_campos_em_JSON_utf8()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync("movimento_001.txt", Conteudo, api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal("application/json; charset=utf-8", resposta.Content.Headers.ContentType?.ToString());
        using var json = JsonDocument.Parse(await resposta.Content.ReadAsStringAsync(ct));
        var raiz = json.RootElement;
        Assert.Equal(
            ["resultado", "codigo", "arquivo", "mensagem", "correlacao"],
            raiz.EnumerateObject().Select(p => p.Name));
        Assert.Equal("CRIADO", raiz.GetProperty("resultado").GetString());
        Assert.Equal(JsonValueKind.Null, raiz.GetProperty("codigo").ValueKind);
        Assert.Equal("movimento_001.txt", raiz.GetProperty("arquivo").GetString());
        Assert.Matches("^[0-9a-f]{32}$", raiz.GetProperty("correlacao").GetString());
        Assert.False(string.IsNullOrWhiteSpace(raiz.GetProperty("mensagem").GetString()));
    }

    [Fact]
    public async Task Dados_acima_do_limite_respondem_413_com_JSON_e_nada_gravado()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync("grande.txt", new string('x', 1_048_577), api.Token, cancelamento: ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.RequestEntityTooLarge, "GRANDE_DEMAIS", "LIMITE_EXCEDIDO", ct);
        Assert.Empty(api.ArquivosEntrada());
    }

    [Fact]
    public async Task Corpo_muito_acima_do_limite_responde_413_com_JSON_e_nunca_404()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync("enorme.txt", new string('x', 3 * 1_048_576), api.Token, cancelamento: ct, esperarContinue: true);

        await AssertRespostaAsync(resposta, HttpStatusCode.RequestEntityTooLarge, "GRANDE_DEMAIS", "LIMITE_EXCEDIDO", ct);
        Assert.Empty(api.ArquivosEntrada());
    }

    [Fact]
    public async Task HTTP_simples_responde_400_HTTPS_OBRIGATORIO()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var http = api.CriarCliente(https: false);

        using var resposta = await api.EnviarAsync("a.txt", Conteudo, api.Token, cliente: http, cancelamento: ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.BadRequest, "INVALIDO", "HTTPS_OBRIGATORIO", ct);
        Assert.Empty(api.ArquivosEntrada());
    }

    [Fact]
    public async Task Formulario_urlencoded_eh_aceito()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        using var formulario = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["NomeArquivo"] = "url.txt",
            ["Dados"] = Conteudo,
            ["TokenAcesso"] = api.Token,
        });

        using var resposta = await cliente.PostAsync("/api/arquivos", formulario, ct);

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal(Conteudo, await File.ReadAllTextAsync(Path.Combine(api.InputFolder, "url.txt"), ct));
    }

    [Theory]
    [InlineData("NomeArquivo", "b.txt")]
    [InlineData("Dados", "outro conteudo")]
    [InlineData("TokenAcesso", null)]
    public async Task T085_campo_repetido_responde_400_FORMULARIO_INVALIDO_sem_gravar(string campo, string? segundoValor)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        using var conteudo = FabricaApi.Formulario("a.txt", Conteudo, api.Token);
        conteudo.Add(new StringContent(segundoValor ?? api.Token, Encoding.UTF8), campo);

        using var resposta = await cliente.PostAsync("/api/arquivos", conteudo, ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.BadRequest, "INVALIDO", "FORMULARIO_INVALIDO", ct);
        Assert.Empty(api.ArquivosEntrada());
        Assert.EndsWith("resultado=INVALIDO", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T087_formulario_pequeno_com_campos_demais_responde_400_e_nao_413()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        using var conteudo = FabricaApi.Formulario("a.txt", Conteudo, api.Token);
        for (var i = 0; i < 1100; i++)
        {
            conteudo.Add(new StringContent("x"), FormattableString.Invariant($"extra{i}"));
        }

        using var resposta = await cliente.PostAsync("/api/arquivos", conteudo, ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.BadRequest, "INVALIDO", "FORMULARIO_INVALIDO", ct);
        Assert.Empty(api.ArquivosEntrada());
    }

    [Fact]
    public async Task T088_excecao_inesperada_no_recebimento_responde_500_e_deixa_linha_FALHA_na_auditoria()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(o => o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto), cancelamento: ct);
        ponto.SimularQueda();

        using var resposta = await api.EnviarAsync("movimento_001.txt", Conteudo, api.Token, cancelamento: ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.InternalServerError, "FALHA", "ERRO_INTERNO", ct);
        var linha = Assert.Single(api.LerAuditoria());
        Assert.Contains("| arquivo=movimento_001.txt |", linha, StringComparison.Ordinal);
        Assert.EndsWith("resultado=FALHA", linha, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outro_content_type_responde_400_FORMULARIO_INVALIDO()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        using var json = new StringContent($$"""{"NomeArquivo":"a.txt","Dados":"x","TokenAcesso":"{{api.Token}}"}""", Encoding.UTF8, "application/json");

        using var resposta = await cliente.PostAsync("/api/arquivos", json, ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.BadRequest, "INVALIDO", "FORMULARIO_INVALIDO", ct);
    }

    [Fact]
    public async Task Token_e_conferido_antes_dos_campos()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync("..\\fora.exe", null, "errado", cancelamento: ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.Unauthorized, "NAO_AUTORIZADO", "TOKEN_INVALIDO", ct);
    }

    [Theory]
    [InlineData(null, Conteudo, "CAMPO_AUSENTE")]
    [InlineData("a.txt", null, "CAMPO_AUSENTE")]
    [InlineData("a.txt", "", "DADOS_VAZIOS")]
    [InlineData("..\\fora.txt", Conteudo, "NOME_INVALIDO")]
    [InlineData("a.exe", Conteudo, "EXTENSAO_NAO_ACEITA")]
    public async Task Campos_invalidos_respondem_400_com_o_codigo(string? nome, string? dados, string codigo)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync(nome, dados, api.Token, cancelamento: ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.BadRequest, "INVALIDO", codigo, ct);
        Assert.Empty(api.ArquivosEntrada());
    }

    [Fact]
    public async Task Conflito_responde_409_com_o_nome_final()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        (await api.EnviarAsync("a", "original", api.Token, cancelamento: ct)).Dispose();

        using var resposta = await api.EnviarAsync("a", "outro", api.Token, cancelamento: ct);

        var json = await AssertRespostaAsync(resposta, HttpStatusCode.Conflict, "CONFLITO", "CONFLITO", ct);
        Assert.Equal("a.txt", json.GetProperty("arquivo").GetString());
    }

    [Fact]
    public async Task Origem_bloqueada_responde_429_com_Retry_After()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        for (var i = 0; i < 5; i++)
        {
            (await api.EnviarAsync("a.txt", Conteudo, "errado", cancelamento: ct)).Dispose();
        }

        using var resposta = await api.EnviarAsync("a.txt", Conteudo, api.Token, cancelamento: ct);

        await AssertRespostaAsync(resposta, HttpStatusCode.TooManyRequests, "BLOQUEADO", "ORIGEM_BLOQUEADA", ct);
        var segundos = Assert.IsType<TimeSpan>(resposta.Headers.RetryAfter?.Delta).TotalSeconds;
        Assert.InRange(segundos, 1, 15 * 60);
    }

    [Fact]
    public async Task Sobrecarga_responde_503_SOBRECARGA_com_Retry_After_configurado()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Recebimento:MaxConcorrencia"] = "1";
                o.Configuracao["Recebimento:FilaMaxima"] = "0";
                o.Configuracao["Recebimento:RetryAfterSobrecargaSegundos"] = "7";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);
        ponto.Segurar();
        var primeiro = api.EnviarAsync("primeiro.txt", Conteudo, api.Token, cancelamento: ct);
        Assert.True(await ponto.EsperarChegadaAsync(TimeSpan.FromSeconds(20)));

        try
        {
            using var resposta = await api.EnviarAsync("segundo.txt", Conteudo, api.Token, cancelamento: ct);

            await AssertRespostaAsync(resposta, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "SOBRECARGA", ct);
            Assert.Equal(TimeSpan.FromSeconds(7), resposta.Headers.RetryAfter?.Delta);
        }
        finally
        {
            ponto.Liberar();
        }

        using var respostaPrimeiro = await primeiro;
        Assert.Equal(HttpStatusCode.Created, respostaPrimeiro.StatusCode);
    }

    [Fact]
    public async Task Corpo_nunca_contem_caminho_token_conteudo_ou_excecao()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(o => o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto), cancelamento: ct);
        const string sigiloso = "CONTEUDO-SIGILOSO-123";
        var corpos = new List<string>();
        async Task Coletar(Task<HttpResponseMessage> envio)
        {
            using var resposta = await envio;
            corpos.Add(await resposta.Content.ReadAsStringAsync(ct));
        }

        await Coletar(api.EnviarAsync("a.txt", sigiloso, api.Token, cancelamento: ct));
        await Coletar(api.EnviarAsync("a.txt", sigiloso + "x", api.Token, cancelamento: ct));
        await Coletar(api.EnviarAsync("b.exe", sigiloso, api.Token, cancelamento: ct));
        await Coletar(api.EnviarAsync("c.txt", sigiloso, "token-errado-" + sigiloso, cancelamento: ct));
        ponto.SimularQueda();
        await Coletar(api.EnviarAsync("d.txt", sigiloso, api.Token, cancelamento: ct));
        Directory.Delete(api.InputFolder, recursive: true);
        await Coletar(api.EnviarAsync("e.txt", sigiloso, api.Token, cancelamento: ct));

        Assert.Contains(corpos, c => c.Contains("ERRO_INTERNO", StringComparison.Ordinal));
        Assert.Contains(corpos, c => c.Contains("DESTINO_INDISPONIVEL", StringComparison.Ordinal));
        foreach (var corpo in corpos)
        {
            Assert.DoesNotContain(api.Raiz, corpo, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(api.Raiz.Replace("\\", "\\\\", StringComparison.Ordinal), corpo, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(api.Token, corpo, StringComparison.Ordinal);
            Assert.DoesNotContain(sigiloso, corpo, StringComparison.Ordinal);
            Assert.DoesNotContain("Exception", corpo, StringComparison.Ordinal);
            Assert.DoesNotContain("APICondominio.", corpo, StringComparison.Ordinal);
        }
    }

    internal static async Task<JsonElement> AssertRespostaAsync(
        HttpResponseMessage resposta, HttpStatusCode status, string resultado, string? codigo, CancellationToken ct)
    {
        var texto = await resposta.Content.ReadAsStringAsync(ct);
        Assert.True(status == resposta.StatusCode, $"Esperado {(int)status}, recebido {(int)resposta.StatusCode}: {texto}");
        Assert.Equal("application/json; charset=utf-8", resposta.Content.Headers.ContentType?.ToString());
        var json = JsonDocument.Parse(texto).RootElement.Clone();
        Assert.Equal(resultado, json.GetProperty("resultado").GetString());
        Assert.Equal(codigo, json.GetProperty("codigo").GetString());
        Assert.Equal(CodigosRecebimento.Mensagem(Enum.Parse<ResultadoRecebimento>(Pascal(resultado)), codigo), json.GetProperty("mensagem").GetString());
        return json;
    }

    private static string Pascal(string resultado) => resultado switch
    {
        "NAO_AUTORIZADO" => nameof(ResultadoRecebimento.NaoAutorizado),
        "GRANDE_DEMAIS" => nameof(ResultadoRecebimento.GrandeDemais),
        _ => resultado[0] + resultado[1..].ToLowerInvariant(),
    };
}
