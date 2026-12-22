using System.Diagnostics;
using System.Globalization;
using System.Net;
using APICondominio.Identidade;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.InjecaoFalhas;

/// <summary>
/// T128 — base de usuários bloqueada por outra conexão (Princípios II e III): <c>Armazenamento:SqliteBusyTimeoutMs</c> limita
/// a espera no login, na conferência do carimbo de segurança e em <c>/saude/detalhe</c>. T134 — o mesmo prazo, com teto de
/// acessos presos, quando o volume da base está parado e nem a abertura do arquivo termina (Princípio VI).
/// </summary>
public sealed class BaseBloqueadaTests
{
    /// <summary>
    /// O valor configurado é a espera total da requisição, em segundos inteiros para cima: com 3000 ms, uma segunda espera
    /// em sequência (mais de 6 s) reprova o teste.
    /// </summary>
    [Theory]
    [InlineData(500, 0.9, 2.8)]
    [InlineData(3000, 2.9, 5.5)]
    public async Task T128_login_com_a_base_bloqueada_falha_no_prazo_sem_efeito_e_volta_depois(int busyTimeoutMs, double minimo, double maximo)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(
            o => o.Configuracao["Armazenamento:SqliteBusyTimeoutMs"] = busyTimeoutMs.ToString(CultureInfo.InvariantCulture), cancelamento: ct);
        using var navegador = new NavegadorTeste(api);
        using (var aquecimento = await navegador.EntrarAsync("Fulano"))
        {
            Assert.Equal(HttpStatusCode.OK, aquecimento.StatusCode);
        }

        var token = await navegador.TokenAsync("/Login");
        KeyValuePair<string, string>[] campos =
            [new("Usuario", "Admin"), new("Senha", "Errada@123"), new("__RequestVerificationToken", token)];

        await using (var bloqueio = await BloquearAsync(api, ct))
        {
            var cronometro = Stopwatch.StartNew();
            using var resposta = await navegador.PostAsync("/Login", campos, comToken: false);
            cronometro.Stop();

            Assert.Equal(HttpStatusCode.InternalServerError, resposta.StatusCode);
            Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(minimo), TimeSpan.FromSeconds(maximo));
            Assert.Contains("código", await NavegadorTeste.HtmlAsync(resposta), StringComparison.OrdinalIgnoreCase);
        }

        // Sem efeito: a tentativa não contou como falha de senha; e, sem o bloqueio, o login funciona.
        Assert.Equal(0, await FalhasAsync(api, ct));
        using var depois = await navegador.EntrarAsync();
        Assert.Equal(HttpStatusCode.Redirect, depois.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/saude/detalhe")]
    public async Task T128_sessao_aberta_com_a_base_bloqueada_responde_no_prazo_e_continua_valida_depois(string pagina)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(o => o.Configuracao["Armazenamento:SqliteBusyTimeoutMs"] = "500", cancelamento: ct);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();

        await using (var bloqueio = await BloquearAsync(api, ct))
        {
            var cronometro = Stopwatch.StartNew();
            using var resposta = await navegador.GetAsync(pagina);
            cronometro.Stop();

            // O carimbo de segurança não pôde ser conferido: a página não é entregue.
            Assert.Equal(HttpStatusCode.InternalServerError, resposta.StatusCode);
            Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(2.8));
            Assert.Contains("código", await NavegadorTeste.HtmlAsync(resposta), StringComparison.OrdinalIgnoreCase);
        }

        using var depois = await navegador.GetAsync(pagina);
        Assert.Equal(HttpStatusCode.OK, depois.StatusCode);
    }

    [Fact]
    public async Task T134_volume_parado_os_logins_anonimos_falham_no_prazo_e_so_o_teto_de_acessos_fica_preso()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await IniciarComPontoAsync(ponto, ct);
        using var navegador = new NavegadorTeste(api);
        using (var aquecimento = await navegador.EntrarAsync("Fulano"))
        {
            Assert.Equal(HttpStatusCode.OK, aquecimento.StatusCode);
        }

        var token = await navegador.TokenAsync("/Login");
        KeyValuePair<string, string>[] campos =
            [new("Usuario", "Admin"), new("Senha", "Errada@123"), new("__RequestVerificationToken", token)];
        ponto.Travar(PontoFalhaApi.AberturaBase);
        var cronometro = Stopwatch.StartNew();

        var respostas = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => navegador.PostAsync("/Login", campos, comToken: false)));

        cronometro.Stop();
        foreach (var resposta in respostas)
        {
            Assert.Equal(HttpStatusCode.InternalServerError, resposta.StatusCode);
            Assert.Contains("código", await NavegadorTeste.HtmlAsync(resposta), StringComparison.OrdinalIgnoreCase);
            resposta.Dispose();
        }

        // 10 logins, 2 vagas e 4 lugares na fila: 2 presos, os demais saem sem tocar na base.
        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(4));
        Assert.Equal(2, ponto.Travadas);

        ponto.Destravar();
        await EsperarLoginAsync(navegador, ct);
        Assert.Equal(0, await FalhasAsync(api, ct));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/saude/detalhe")]
    public async Task T134_volume_parado_com_sessao_aberta_mostra_o_erro_no_prazo_e_a_sessao_continua_valida(string pagina)
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await IniciarComPontoAsync(ponto, ct);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();
        ponto.Travar(PontoFalhaApi.AberturaBase);
        var cronometro = Stopwatch.StartNew();

        using (var resposta = await navegador.GetAsync(pagina))
        {
            Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(4));
            Assert.Equal(HttpStatusCode.InternalServerError, resposta.StatusCode);
            Assert.Contains("código", await NavegadorTeste.HtmlAsync(resposta), StringComparison.OrdinalIgnoreCase);
        }

        ponto.Destravar();
        using var depois = await navegador.GetAsync(pagina);
        Assert.Equal(HttpStatusCode.OK, depois.StatusCode);
    }

    [Fact]
    public async Task T134_troca_de_senha_abandonada_no_volume_parado_nao_muda_nada_quando_ele_volta()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await IniciarComPontoAsync(ponto, ct);
        await using (var escopo = api.Servicos.CreateAsyncScope())
        {
            var usuarios = escopo.ServiceProvider.GetRequiredService<UserManager<Usuario>>();
            var admin = (await usuarios.FindByNameAsync("Admin"))!;
            admin.TrocaSenhaObrigatoria = false;
            ponto.Travar(PontoFalhaApi.AberturaBase);
            var cronometro = Stopwatch.StartNew();

            var falha = await Assert.ThrowsAnyAsync<IOException>(
                () => usuarios.ChangePasswordAsync(admin, NavegadorTeste.SenhaInicial, "Nova@Senha123"));

            Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(4));
            Assert.Contains("Armazenamento:SqliteBusyTimeoutMs", falha.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(api.DiretorioDados, falha.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        // O escopo da requisição já foi descartado; o acesso preso termina sozinho, sem efeito.
        ponto.Destravar();
        using var navegador = new NavegadorTeste(api);
        await EsperarLoginAsync(navegador, ct, NavegadorTeste.SenhaInicial);
        Assert.Equal(1L, await EscalarAsync(api, "SELECT TrocaSenhaObrigatoria FROM AspNetUsers;", ct));
    }

    /// <summary>Espera máxima de 1 s por acesso, 2 acessos simultâneos e 4 na fila.</summary>
    private static Task<FabricaApi> IniciarComPontoAsync(PontoFalhaControlado ponto, CancellationToken ct) => FabricaApi.IniciarAsync(
        o =>
        {
            o.Configuracao["Armazenamento:SqliteBusyTimeoutMs"] = "1000";
            o.Configuracao["Armazenamento:MaxAcessosBase"] = "2";
            o.Configuracao["Armazenamento:FilaMaximaBase"] = "4";
            o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
        },
        cancelamento: ct);

    /// <summary>Entra assim que os acessos presos liberarem as vagas.</summary>
    private static async Task EsperarLoginAsync(NavegadorTeste navegador, CancellationToken ct, string senha = NavegadorTeste.SenhaInicial)
    {
        var limite = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            using var resposta = await navegador.EntrarAsync(senha: senha);
            if (resposta.StatusCode == HttpStatusCode.Redirect)
            {
                return;
            }

            Assert.True(DateTime.UtcNow < limite, $"Login não voltou: {(int)resposta.StatusCode}.");
            await Task.Delay(100, ct);
        }
    }

    private static string Cadeia(FabricaApi api) => $"Data Source={Path.Combine(api.DiretorioDados, "database.db")};Pooling=False";

    /// <summary>Outra conexão com bloqueio exclusivo (leituras e gravações da aplicação esperam) até ser descartada.</summary>
    private static async Task<SqliteConnection> BloquearAsync(FabricaApi api, CancellationToken ct)
    {
        var conexao = new SqliteConnection(Cadeia(api));
        await conexao.OpenAsync(ct);
        await using var comando = conexao.CreateCommand();
        comando.CommandText = "BEGIN EXCLUSIVE;";
        await comando.ExecuteNonQueryAsync(ct);
        return conexao;
    }

    private static Task<long> FalhasAsync(FabricaApi api, CancellationToken ct) =>
        EscalarAsync(api, "SELECT AccessFailedCount FROM AspNetUsers;", ct);

    private static async Task<long> EscalarAsync(FabricaApi api, string sql, CancellationToken ct)
    {
        await using var conexao = new SqliteConnection(Cadeia(api));
        await conexao.OpenAsync(ct);
        await using var comando = conexao.CreateCommand();
        comando.CommandText = sql;
        return (long)(await comando.ExecuteScalarAsync(ct))!;
    }
}
