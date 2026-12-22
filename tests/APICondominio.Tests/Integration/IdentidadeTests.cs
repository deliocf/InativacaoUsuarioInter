using System.Diagnostics;
using System.Net;
using APICondominio.Identidade;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;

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

    [Theory]
    [InlineData(true)] // queda depois de migrar: base completa, nenhuma migração pendente
    [InlineData(false)] // queda na primeira partida: só a tabela da trava existe
    public async Task T127_trava_orfa_do_EF_Core_eh_removida_e_a_partida_termina(bool baseCompleta)
    {
        var ct = TestContext.Current.CancellationToken;
        var raiz = NovaRaiz();
        if (baseCompleta)
        {
            await using var primeira = await FabricaApi.IniciarAsync(raiz: raiz, cancelamento: ct);
            await GravarTravaAsync(primeira.DiretorioDados);
            await primeira.PararAsync();
            await using var segunda = await PartirComPrazoAsync(raiz, ct);
            await ConferirAsync(segunda);
        }
        else
        {
            await GravarTravaAsync(Path.Combine(raiz, "dados"));
            await using var api = await PartirComPrazoAsync(raiz, ct);
            await ConferirAsync(api);
        }

        static Task<FabricaApi> PartirComPrazoAsync(string raiz, CancellationToken ct) =>
            FabricaApi.IniciarAsync(raiz: raiz, cancelamento: ct).WaitAsync(TimeSpan.FromSeconds(20), ct);

        static async Task ConferirAsync(FabricaApi api)
        {
            Assert.Equal("Admin", Assert.Single(await UsuariosAsync(api)).Nome);
            Assert.Equal(0, await TravasAsync(api.DiretorioDados));
            Assert.Contains(api.Logs.Entradas, e => e.StartsWith("Warning", StringComparison.Ordinal) && e.Contains("Trava de migração", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task T127_trava_de_uma_partida_em_andamento_eh_respeitada_ate_ela_terminar()
    {
        var ct = TestContext.Current.CancellationToken;
        var raiz = NovaRaiz();
        var dados = Path.Combine(raiz, "dados");
        await GravarTravaAsync(dados);
        Task<FabricaApi> partida;

        // Outra partida migrando: ela segura o arquivo de trava enquanto estiver viva, e a linha do EF Core é dela.
        await using (SegurarTrava(dados))
        {
            partida = FabricaApi.IniciarAsync(raiz: raiz, cancelamento: ct);
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            Assert.False(partida.IsCompleted);
            Assert.Equal(1, await TravasAsync(dados));
        }

        await using var api = await partida.WaitAsync(TimeSpan.FromSeconds(20), ct);
        Assert.Single(await UsuariosAsync(api));
        Assert.Equal(0, await TravasAsync(dados));
    }

    [Fact]
    public async Task T127_outra_partida_que_nao_termina_impede_a_partida_no_prazo_com_a_causa()
    {
        var raiz = NovaRaiz();
        var dados = Path.Combine(raiz, "dados");
        Directory.CreateDirectory(dados);
        var spans = new ColecaoSegura<Activity>();
        await using var outra = SegurarTrava(dados);

        var excecao = await FalharPartidaAsync(raiz, spans, null, TestContext.Current.CancellationToken);

        Assert.Contains("outra partida", excecao.Message, StringComparison.Ordinal);
        AssertSeedTransitorio(spans);
    }

    private static FileStream SegurarTrava(string dados) => new(
        Path.Combine(dados, "database.db" + TravaMigracao.Sufixo), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    [Fact]
    public async Task T127_migracao_parada_impede_a_partida_no_prazo_com_a_causa_sem_o_caminho()
    {
        var ct = TestContext.Current.CancellationToken;
        var raiz = NovaRaiz();
        var spans = new ColecaoSegura<Activity>();
        using var ponto = new PontoFalhaControlado();
        ponto.Travar(PontoFalhaApi.MigracaoBase);

        var excecao = await FalharPartidaAsync(raiz, spans, ponto, ct);

        Assert.Contains("disco", excecao.Message, StringComparison.Ordinal);
        AssertSeedTransitorio(spans);
    }

    private static string NovaRaiz() => Path.Combine(Path.GetTempPath(), "apicondominio-testes", Guid.NewGuid().ToString("N")[..12]);

    private static async Task<TimeoutException> FalharPartidaAsync(
        string raiz, ColecaoSegura<Activity> spans, IPontoFalhaApi? ponto, CancellationToken ct)
    {
        var cronometro = Stopwatch.StartNew();
        var excecao = await Assert.ThrowsAsync<TimeoutException>(() => FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Armazenamento:TimeoutMigracaoSegundos"] = "1";
                o.Servicos = s =>
                {
                    s.ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(spans));
                    if (ponto is not null)
                    {
                        s.AddSingleton(ponto);
                    }
                };
            },
            raiz,
            cancelamento: ct).WaitAsync(TimeSpan.FromSeconds(20), ct));

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(15));
        Assert.Contains("Armazenamento:TimeoutMigracaoSegundos", excecao.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(raiz, excecao.Message, StringComparison.OrdinalIgnoreCase);
        return excecao;
    }

    private static void AssertSeedTransitorio(ColecaoSegura<Activity> spans)
    {
        var seed = Assert.Single(spans.Copia(), s => s.DisplayName == "identidade.seed");
        Assert.Equal("transitoria", seed.GetTagItem("resultado"));
        Assert.Equal(nameof(TimeoutException), seed.GetTagItem("status_detalhado"));
    }

    /// <summary>Deixa a linha que o EF Core grava ao migrar, como depois de uma queda do processo no meio da migração.</summary>
    private static async Task GravarTravaAsync(string dados)
    {
        Directory.CreateDirectory(dados);
        await using var conexao = new SqliteConnection($"Data Source={Path.Combine(dados, "database.db")};Pooling=False");
        await conexao.OpenAsync(TestContext.Current.CancellationToken);
        await using var comando = conexao.CreateCommand();
        comando.CommandText = """
            CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY, "Timestamp" TEXT NOT NULL);
            INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp") VALUES (1, '2026-12-19 00:00:00+00:00');
            """;
        await comando.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> TravasAsync(string dados)
    {
        await using var conexao = new SqliteConnection($"Data Source={Path.Combine(dados, "database.db")};Pooling=False;Mode=ReadOnly");
        await conexao.OpenAsync(TestContext.Current.CancellationToken);
        await using var comando = conexao.CreateCommand();
        comando.CommandText = "SELECT COUNT(*) FROM \"__EFMigrationsLock\";";
        return (long)(await comando.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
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
    public async Task T122_nova_senha_e_fim_da_troca_obrigatoria_sao_gravados_numa_unica_atualizacao()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        using (var login = await navegador.EntrarAsync())
        {
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        }

        var antes = Atualizacoes(api);
        using var troca = await navegador.TrocarSenhaAsync(NavegadorTeste.SenhaInicial, NovaSenha);

        Assert.Equal(HttpStatusCode.Redirect, troca.StatusCode);
        Assert.Equal(0, Assert.Single(await UsuariosAsync(api)).Troca);
        Assert.Equal(1, Atualizacoes(api) - antes);
    }

    [Fact]
    public async Task T122_troca_recusada_mantem_a_senha_e_a_troca_obrigatoria()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        using (await navegador.EntrarAsync())
        {
        }

        var antes = Assert.Single(await UsuariosAsync(api));
        using var recusada = await navegador.TrocarSenhaAsync("SenhaErrada@1", NovaSenha);

        Assert.Equal(HttpStatusCode.OK, recusada.StatusCode);
        Assert.Equal(antes, Assert.Single(await UsuariosAsync(api)));
        Assert.Equal(1, antes.Troca);
    }

    [Fact]
    public async Task T126_em_diretorio_virtual_os_redirecionamentos_ficam_dentro_da_aplicacao()
    {
        // Como no IIS com a aplicação em https://host/APICondominio/: o servidor entrega o PathBase já separado.
        const string baseVirtual = "/APICondominio";
        await using var api = await FabricaApi.IniciarAsync(
            o => o.Servicos = s => s.AddSingleton<IStartupFilter>(new DiretorioVirtual(baseVirtual)),
            cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        using (var login = await navegador.PostAsync(baseVirtual + "/Login", [new("Usuario", "Admin"), new("Senha", NavegadorTeste.SenhaInicial)]))
        {
            Assert.Equal(baseVirtual + "/TrocarSenha", login.Headers.Location?.OriginalString);
        }

        using (var troca = await navegador.PostAsync(
            baseVirtual + "/TrocarSenha",
            [new("SenhaAtual", NavegadorTeste.SenhaInicial), new("NovaSenha", NovaSenha), new("Confirmacao", NovaSenha)]))
        {
            Assert.Equal(baseVirtual + "/", troca.Headers.Location?.OriginalString);
        }

        using (var jaAutenticado = await navegador.GetAsync(baseVirtual + "/Login"))
        {
            Assert.Equal(baseVirtual + "/", jaAutenticado.Headers.Location?.OriginalString);
        }

        using (var inicio = await navegador.GetAsync(baseVirtual + "/"))
        {
            Assert.Equal(HttpStatusCode.OK, inicio.StatusCode);
        }

        using var outro = new NavegadorTeste(api);
        using (var comNova = await outro.PostAsync(baseVirtual + "/Login", [new("Usuario", "Admin"), new("Senha", NovaSenha)]))
        {
            Assert.Equal(baseVirtual + "/", comNova.Headers.Location?.OriginalString);
        }

        // Endereço de retorno de outro site continua recusado.
        using var terceiro = new NavegadorTeste(api);
        using var externo = await terceiro.PostAsync(
            baseVirtual + "/Login?returnUrl=https%3A%2F%2Fexemplo.invalid%2F", [new("Usuario", "Admin"), new("Senha", NovaSenha)]);
        Assert.Equal(baseVirtual + "/", externo.Headers.Location?.OriginalString);
    }

    private sealed class DiretorioVirtual(string caminho) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.UsePathBase(caminho);
            app.UseRouting();
            next(app);
        };
    }

    private static int Atualizacoes(FabricaApi api) =>
        api.Logs.Entradas.Count(e => e.Contains("Executed DbCommand", StringComparison.Ordinal)
            && e.Contains("UPDATE \"AspNetUsers\"", StringComparison.Ordinal));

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
