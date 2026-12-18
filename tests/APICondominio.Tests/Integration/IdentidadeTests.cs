using System.Net;
using APICondominio.Tests.Comum;
using Microsoft.Data.Sqlite;

namespace APICondominio.Tests.Integration;

/// <summary>
/// T057 — identidade da interface web com SQLite real em arquivo temporário e navegador com cookies (US4; CA-09 a CA-12;
/// research R-03; data-model §1.1).
/// </summary>
public sealed class IdentidadeTests
{
    private const string NovaSenha = "Nova@Senha123";

    private static string CaminhoBase(FabricaApi api) => Path.Combine(api.DiretorioDados, "database.db");

    private static async Task<List<(string Nome, string? Hash, long Troca, string? Carimbo)>> UsuariosAsync(FabricaApi api)
    {
        await using var conexao = new SqliteConnection($"Data Source={CaminhoBase(api)};Pooling=False;Mode=ReadOnly");
        await conexao.OpenAsync(TestContext.Current.CancellationToken);
        await using var comando = conexao.CreateCommand();
        comando.CommandText = "SELECT UserName, PasswordHash, TrocaSenhaObrigatoria, SecurityStamp FROM AspNetUsers;";
        await using var leitor = await comando.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var usuarios = new List<(string, string?, long, string?)>();
        while (await leitor.ReadAsync(TestContext.Current.CancellationToken))
        {
            usuarios.Add((leitor.GetString(0), leitor.IsDBNull(1) ? null : leitor.GetString(1), leitor.GetInt64(2), leitor.IsDBNull(3) ? null : leitor.GetString(3)));
        }

        return usuarios;
    }

    [Fact]
    public async Task CA10_base_nova_cria_Admin_com_hash_e_troca_obrigatoria()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);

        var admin = Assert.Single(await UsuariosAsync(api));

        Assert.Equal("Admin", admin.Nome);
        Assert.NotNull(admin.Hash);
        Assert.DoesNotContain(NavegadorTeste.SenhaInicial, admin.Hash, StringComparison.Ordinal);
        Assert.Equal(1, admin.Troca);
        Assert.DoesNotContain(NavegadorTeste.SenhaInicial, api.Logs.TextoCompleto(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Duas_partidas_simultaneas_nao_duplicam_o_usuario()
    {
        var ct = TestContext.Current.CancellationToken;
        var raiz = Path.Combine(Path.GetTempPath(), "apicondominio-testes", Guid.NewGuid().ToString("N")[..12]);
        var partidas = await Task.WhenAll(
            FabricaApi.IniciarAsync(raiz: raiz, cancelamento: ct),
            FabricaApi.IniciarAsync(raiz: raiz, cancelamento: ct));
        try
        {
            Assert.Single(await UsuariosAsync(partidas[0]));
        }
        finally
        {
            foreach (var partida in partidas)
            {
                await partida.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task CA12_depois_da_troca_e_de_um_reinicio_o_seed_nao_redefine_a_senha()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using (var navegador = new NavegadorTeste(api))
        {
            await navegador.PrimeiroAcessoAsync(NovaSenha);
        }

        var antes = Assert.Single(await UsuariosAsync(api));
        await api.PararAsync();
        await api.IniciarAsync(TestContext.Current.CancellationToken);

        var depois = Assert.Single(await UsuariosAsync(api));
        Assert.Equal(antes.Hash, depois.Hash);
        Assert.Equal(0, depois.Troca);
        using var outro = new NavegadorTeste(api);
        using var inicial = await outro.EntrarAsync();
        Assert.Contains("Usuário ou senha inválidos.", await NavegadorTeste.HtmlAsync(inicial), StringComparison.Ordinal);
        using var nova = await outro.EntrarAsync(senha: NovaSenha);
        Assert.Equal(HttpStatusCode.Redirect, nova.StatusCode);
        Assert.Equal("/", nova.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/TrocarSenha")]
    [InlineData("/saude/detalhe")]
    public async Task CA09_pagina_protegida_sem_sessao_redireciona_ao_Login(string pagina)
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using var resposta = await navegador.GetAsync(pagina);

        Assert.Equal(HttpStatusCode.Redirect, resposta.StatusCode);
        Assert.StartsWith("/Login", resposta.Headers.Location!.PathAndQuery(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mesma_mensagem_para_usuario_inexistente_senha_errada_e_conta_bloqueada_e_bloqueio_apos_5_falhas()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using (var inexistente = await navegador.EntrarAsync("Fulano", NavegadorTeste.SenhaInicial))
        {
            Assert.Equal(HttpStatusCode.OK, inexistente.StatusCode);
            Assert.Contains("Usuário ou senha inválidos.", await NavegadorTeste.HtmlAsync(inexistente), StringComparison.Ordinal);
        }

        for (var i = 0; i < 5; i++)
        {
            using var errada = await navegador.EntrarAsync(senha: "Errada@123");
            Assert.Contains("Usuário ou senha inválidos.", await NavegadorTeste.HtmlAsync(errada), StringComparison.Ordinal);
        }

        // Bloqueada por 15 min: nem a senha certa entra, e a mensagem é a mesma.
        using var bloqueada = await navegador.EntrarAsync();
        Assert.Equal(HttpStatusCode.OK, bloqueada.StatusCode);
        Assert.Contains("Usuário ou senha inválidos.", await NavegadorTeste.HtmlAsync(bloqueada), StringComparison.Ordinal);
        await using var conexao = new SqliteConnection($"Data Source={CaminhoBase(api)};Pooling=False;Mode=ReadOnly");
        await conexao.OpenAsync(TestContext.Current.CancellationToken);
        await using var comando = conexao.CreateCommand();
        comando.CommandText = "SELECT LockoutEnd FROM AspNetUsers WHERE NormalizedUserName = 'ADMIN';";
        var fim = DateTimeOffset.Parse((string)(await comando.ExecuteScalarAsync(TestContext.Current.CancellationToken))!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(fim - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15.5));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/saude/detalhe")]
    public async Task CA11_com_troca_pendente_toda_pagina_redireciona_a_TrocarSenha(string pagina)
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        using var login = await navegador.EntrarAsync();
        Assert.Equal("/TrocarSenha", login.Headers.Location?.OriginalString);

        using var resposta = await navegador.GetAsync(pagina);

        Assert.Equal(HttpStatusCode.Redirect, resposta.StatusCode);
        Assert.Equal("/TrocarSenha", resposta.Headers.Location?.OriginalString);
        using var troca = await navegador.GetAsync("/TrocarSenha");
        Assert.Equal(HttpStatusCode.OK, troca.StatusCode);
        using var sair = await navegador.GetAsync("/Sair");
        Assert.Equal(HttpStatusCode.OK, sair.StatusCode);
    }

    [Theory]
    [InlineData("Curta@1", "Curta@1", "A senha deve ter pelo menos 8 caracteres.")]
    [InlineData("semmaiuscula@1", "semmaiuscula@1", "A senha deve ter ao menos uma letra maiúscula.")]
    [InlineData("SEMMINUSCULA@1", "SEMMINUSCULA@1", "A senha deve ter ao menos uma letra minúscula.")]
    [InlineData("SemDigito@abc", "SemDigito@abc", "A senha deve ter ao menos um dígito.")]
    [InlineData("SemSimbolo123", "SemSimbolo123", "A senha deve ter ao menos um símbolo.")]
    [InlineData("Valida@12345", "Outra@12345", "A confirmação não confere com a nova senha.")]
    [InlineData("Inter@2027", "Inter@2027", "A nova senha não pode ser a senha inicial.")]
    public async Task Politica_de_senha_recusa_e_a_troca_continua_pendente(string nova, string confirmacao, string mensagem)
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        using var login = await navegador.EntrarAsync();

        using var resposta = await navegador.TrocarSenhaAsync(NavegadorTeste.SenhaInicial, nova, confirmacao);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Contains(mensagem, await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(await UsuariosAsync(api)).Troca);
    }

    [Fact]
    public async Task Senha_atual_incorreta_eh_recusada()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        using var login = await navegador.EntrarAsync();

        using var resposta = await navegador.TrocarSenhaAsync("Errada@123", NovaSenha);

        Assert.Contains("Senha atual incorreta.", await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Troca_valida_libera_as_paginas_avisa_e_derruba_a_sessao_aberta_antes()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var outraSessao = new NavegadorTeste(api);
        using (var login = await outraSessao.EntrarAsync())
        {
            Assert.Equal("/TrocarSenha", login.Headers.Location?.OriginalString);
        }

        var carimboAntes = Assert.Single(await UsuariosAsync(api)).Carimbo;
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync(NovaSenha);

        using var inicio = await navegador.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, inicio.StatusCode);
        Assert.Contains("Senha alterada.", await NavegadorTeste.HtmlAsync(inicio), StringComparison.Ordinal);
        var usuario = Assert.Single(await UsuariosAsync(api));
        Assert.Equal(0, usuario.Troca);
        Assert.NotEqual(carimboAntes, usuario.Carimbo);

        // A sessão aberta antes da troca é rejeitada na requisição seguinte.
        using var antiga = await outraSessao.GetAsync("/TrocarSenha");
        Assert.Equal(HttpStatusCode.Redirect, antiga.StatusCode);
        Assert.StartsWith("/Login", antiga.Headers.Location!.PathAndQuery(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sair_encerra_a_sessao()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync(NovaSenha);

        using var sair = await navegador.PostAsync("/Sair", [], paginaToken: "/");

        Assert.Equal(HttpStatusCode.Redirect, sair.StatusCode);
        Assert.Equal("/Login", sair.Headers.Location?.OriginalString);
        using var depois = await navegador.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, depois.StatusCode);
        Assert.StartsWith("/Login", depois.Headers.Location!.PathAndQuery(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task POST_sem_antiforgery_responde_400_sem_efeito()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using (var login = await navegador.PostAsync("/Login", [new("Usuario", "Admin"), new("Senha", NavegadorTeste.SenhaInicial)], comToken: false))
        {
            Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
        }

        using (var protegida = await navegador.GetAsync("/"))
        {
            Assert.Equal(HttpStatusCode.Redirect, protegida.StatusCode);
        }

        await navegador.PrimeiroAcessoAsync(NovaSenha);
        using var sair = await navegador.PostAsync("/Sair", [], comToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, sair.StatusCode);
        using var aindaDentro = await navegador.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, aindaDentro.StatusCode);

        using var troca = await navegador.PostAsync(
            "/TrocarSenha", [new("SenhaAtual", NovaSenha), new("NovaSenha", "Terceira@123"), new("Confirmacao", "Terceira@123")], comToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, troca.StatusCode);
        using var outro = new NavegadorTeste(api);
        using var comNova = await outro.EntrarAsync(senha: NovaSenha);
        Assert.Equal("/", comNova.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Login_orienta_a_procurar_a_Rocket_Tec()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using var resposta = await navegador.GetAsync("/Login");

        Assert.Contains("Esqueceu a senha? Solicite a redefinição à Rocket-Tec.", await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
    }
}

internal static class UriExtensoes
{
    /// <summary>Caminho e consulta de um <c>Location</c> relativo ou absoluto.</summary>
    public static string PathAndQuery(this Uri uri) => uri.IsAbsoluteUri ? uri.PathAndQuery : uri.OriginalString;
}
