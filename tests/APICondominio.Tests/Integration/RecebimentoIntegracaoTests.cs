using System.Net;
using System.Text;
using System.Text.Json;
using APICondominio.Tests.Comum;

namespace APICondominio.Tests.Integration;

/// <summary>T025 — cenários 1 a 11 da US1 (CA-01 a CA-08, CA-20) contra a API real em Kestrel.</summary>
public sealed class RecebimentoIntegracaoTests
{
    [Fact]
    public async Task CA01_envio_valido_responde_201_e_grava_o_conteudo_exato()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        const string dados = "12345678901;1;Maria Eduarda";

        using var resposta = await api.EnviarAsync("movimento_001.txt", dados, api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal(["movimento_001.txt"], api.ArquivosEntrada());
        Assert.Equal(Encoding.UTF8.GetBytes(dados), await File.ReadAllBytesAsync(Path.Combine(api.InputFolder, "movimento_001.txt"), ct));
        Assert.EndsWith("resultado=CRIADO", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CA02_nome_sem_extensao_ganha_txt_unico()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync("movimento_002", "x", api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal(["movimento_002.txt"], api.ArquivosEntrada());
        Assert.Equal("movimento_002.txt", Json(await resposta.Content.ReadAsStringAsync(ct)).GetProperty("arquivo").GetString());
    }

    [Fact]
    public async Task Cenario3_json_mantem_a_extensao()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync("movimento_003.json", """[{"cpf":"12345678901"}]""", api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal(["movimento_003.json"], api.ArquivosEntrada());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("token-errado")]
    public async Task CA03_sem_token_ou_token_errado_responde_401_sem_nenhum_arquivo(string? token)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync("a.txt", "x", token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
        Assert.Empty(Directory.GetFiles(api.InputFolder, "*", SearchOption.AllDirectories));
        Assert.EndsWith("resultado=NAO_AUTORIZADO", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("..\\fora.txt")]
    [InlineData("../fora.txt")]
    [InlineData("a.exe")]
    public async Task CA04_nome_perigoso_ou_extensao_proibida_responde_400_sem_gravar_dentro_nem_fora(string nome)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        using var resposta = await api.EnviarAsync(nome, "x", api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Empty(Directory.GetFiles(api.InputFolder, "*", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(api.Raiz, "fora.txt")));
    }

    [Fact]
    public async Task CA05_campo_ausente_400_e_acima_do_limite_413()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(o => o.Configuracao["Recebimento:TamanhoMaximoBytes"] = "1024", cancelamento: ct);

        using var semDados = await api.EnviarAsync("a.txt", null, api.Token, cancelamento: ct);
        using var grande = await api.EnviarAsync("b.txt", new string('x', 1025), api.Token, cancelamento: ct);
        using var noLimite = await api.EnviarAsync("c.txt", new string('x', 1024), api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.BadRequest, semDados.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, grande.StatusCode);
        Assert.Equal(HttpStatusCode.Created, noLimite.StatusCode);
        Assert.Equal(["c.txt"], api.ArquivosEntrada());
    }

    [Fact]
    public async Task CA06_acentos_e_varias_linhas_preservados_em_UTF8_sem_BOM()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        const string dados = "12345678901;1;João Conceição\r\n98765432100;2;Ângela Müller\nÚltima linha ção";

        using var resposta = await api.EnviarAsync("acentos.txt", dados, api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(api.InputFolder, "acentos.txt"), ct);
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(new UTF8Encoding(false).GetBytes(dados), bytes);
    }

    [Fact]
    public async Task CA07_repeticao_responde_200_sem_arquivo_novo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        (await api.EnviarAsync("a.txt", "x", api.Token, cancelamento: ct)).Dispose();

        using var resposta = await api.EnviarAsync("a.txt", "x", api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("IDENTICO", Json(await resposta.Content.ReadAsStringAsync(ct)).GetProperty("resultado").GetString());
        Assert.Equal(["a.txt"], api.ArquivosEntrada());
        Assert.EndsWith("resultado=IDENTICO", api.LerAuditoria()[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task CA08_conteudo_diferente_responde_409_com_original_intacto()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        (await api.EnviarAsync("a.txt", "original", api.Token, cancelamento: ct)).Dispose();

        using var resposta = await api.EnviarAsync("a.txt", "outro", api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Conflict, resposta.StatusCode);
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(api.InputFolder, "a.txt"), ct));
        Assert.EndsWith("resultado=CONFLITO", api.LerAuditoria()[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task CA20_vinte_envios_simultaneos_criam_exatamente_um_arquivo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();

        var respostas = await Task.WhenAll(Enumerable.Range(0, 20).Select(
            _ => api.EnviarAsync("simultaneo.txt", "mesmo conteudo", api.Token, cliente: cliente, cancelamento: ct)));

        Assert.Single(respostas, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(19, respostas.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(["simultaneo.txt"], api.ArquivosEntrada());
        Assert.Equal(20, api.LerAuditoria().Length);
        foreach (var resposta in respostas)
        {
            resposta.Dispose();
        }
    }

    [Fact]
    public async Task Cada_tentativa_gera_uma_linha_de_auditoria_com_o_resultado()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        foreach (var (nome, dados, token) in new (string?, string?, string?)[]
        {
            ("a.txt", "1", api.Token),
            ("a.txt", "1", api.Token),
            ("a.txt", "2", api.Token),
            ("b.exe", "1", api.Token),
            ("c.txt", "1", "errado"),
            ("d.txt", new string('x', 1_048_577), api.Token),
        })
        {
            (await api.EnviarAsync(nome, dados, token, cancelamento: ct)).Dispose();
        }

        Assert.Equal(
            ["CRIADO", "IDENTICO", "CONFLITO", "INVALIDO", "NAO_AUTORIZADO", "GRANDE_DEMAIS"],
            api.LerAuditoria().Select(l => l[(l.LastIndexOf('=') + 1)..]));
    }

    private static JsonElement Json(string texto) => JsonDocument.Parse(texto).RootElement.Clone();
}
