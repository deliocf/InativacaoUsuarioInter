using System.Net;
using APICondominio.Tests.Comum;

namespace APICondominio.Tests.Contract;

/// <summary>T058 — tabela "Páginas" de specs/003-api-condominio/contracts/interface-web.md: rotas, rótulos, cookie e HSTS.</summary>
public sealed class InterfaceWebContratoTests
{
    [Fact]
    public async Task Login_tem_os_rotulos_do_contrato()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using var resposta = await navegador.GetAsync("/Login");
        var html = await NavegadorTeste.HtmlAsync(resposta);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Contains(">Usuário</label>", html, StringComparison.Ordinal);
        Assert.Contains(">Senha</label>", html, StringComparison.Ordinal);
        Assert.Contains(">Entrar</button>", html, StringComparison.Ordinal);
        Assert.Contains("lang=\"pt-BR\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TrocarSenha_upload_e_Sair_tem_os_rotulos_do_contrato()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        using var login = await navegador.EntrarAsync();

        using (var troca = await navegador.GetAsync("/TrocarSenha"))
        {
            var html = await NavegadorTeste.HtmlAsync(troca);
            Assert.Contains(">Senha atual</label>", html, StringComparison.Ordinal);
            Assert.Contains(">Nova senha</label>", html, StringComparison.Ordinal);
            Assert.Contains(">Confirmação</label>", html, StringComparison.Ordinal);
            Assert.Contains("maiúscula", html, StringComparison.Ordinal);
        }

        using var trocada = await navegador.TrocarSenhaAsync(NavegadorTeste.SenhaInicial, "Nova@Senha123");
        using var inicio = await navegador.GetAsync("/");
        var upload = await NavegadorTeste.HtmlAsync(inicio);
        Assert.Contains(">Enviar arquivo</button>", upload, StringComparison.Ordinal);
        Assert.Contains(">Sair</button>", upload, StringComparison.Ordinal);
        Assert.Contains("accept=\".txt,.json\"", upload, StringComparison.Ordinal);
        Assert.Contains("enctype=\"multipart/form-data\"", upload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cookie_de_sessao_eh_HttpOnly_Secure_e_SameSite_Strict()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using var login = await navegador.EntrarAsync();

        var sessao = Assert.Single(
            login.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".APICondominio.Sessao=", StringComparison.Ordinal));
        Assert.Contains("httponly", sessao, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", sessao, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", sessao, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Paginas_por_HTTPS_com_HSTS_e_HTTP_redireciona()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        using var http = api.CriarCliente(https: false);

        using var seguro = await navegador.GetAsync("/Login");
        using var inseguro = await http.GetAsync(new Uri("/Login", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.True(seguro.Headers.Contains("Strict-Transport-Security"));
        Assert.True(inseguro.StatusCode is HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.Redirect);
        Assert.Equal(Uri.UriSchemeHttps, inseguro.Headers.Location?.Scheme);
    }

    [Theory]
    [InlineData("/Identity/Account/Register")]
    [InlineData("/Identity/Account/ForgotPassword")]
    [InlineData("/Register")]
    [InlineData("/Identity/Account/Login")]
    public async Task Nao_existem_cadastro_nem_recuperacao_pela_web(string caminho)
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using var resposta = await navegador.GetAsync(caminho);

        Assert.Equal(HttpStatusCode.NotFound, resposta.StatusCode);
    }

    [Fact]
    public async Task Erro_eh_anonimo_e_mostra_so_a_correlacao()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using var resposta = await navegador.GetAsync("/Erro");
        var html = await NavegadorTeste.HtmlAsync(resposta);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Matches("<code>[0-9a-f]{32}</code>", html);
    }
}
