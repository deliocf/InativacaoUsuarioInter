using System.Diagnostics;
using System.Globalization;
using System.Net;
using APICondominio.Identidade;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.Integration;

/// <summary>
/// T069 — cópia de recuperação da base (US6, CA-15, FR-019, FR-032, research R-13): geração pelo comando
/// <c>gerar-base-recuperacao</c>, procedimento de troca do arquivo com o host parado e isolamento da auditoria.
/// </summary>
public sealed class RecuperacaoTests : IDisposable
{
    private readonly string _temporario = Path.Combine(Path.GetTempPath(), "apicondominio-recuperacao", Guid.NewGuid().ToString("N")[..12]);

    public RecuperacaoTests() => Directory.CreateDirectory(_temporario);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_temporario, recursive: true);
        }
        catch (IOException)
        {
            // Melhor esforço.
        }
    }

    private static async Task<List<string>> ConsultarAsync(string caminho, string sql)
    {
        await using var conexao = new SqliteConnection($"Data Source={caminho};Pooling=False;Mode=ReadOnly");
        await conexao.OpenAsync(TestContext.Current.CancellationToken);
        await using var comando = conexao.CreateCommand();
        comando.CommandText = sql;
        await using var leitor = await comando.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var linhas = new List<string>();
        while (await leitor.ReadAsync(TestContext.Current.CancellationToken))
        {
            linhas.Add(string.Join('|', Enumerable.Range(0, leitor.FieldCount).Select(i => Convert.ToString(leitor.GetValue(i), CultureInfo.InvariantCulture))));
        }

        return linhas;
    }

    private static async Task<(int Codigo, string Saida, string Erro)> ExecutarComandoAsync(params string[] argumentos)
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "APICondominio.dll");
        var inicio = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        inicio.ArgumentList.Add(dll);
        foreach (var argumento in argumentos)
        {
            inicio.ArgumentList.Add(argumento);
        }

        // Não lê configuração da máquina (arquivo externo inexistente).
        inicio.Environment["APICONDOMINIO_CONFIG"] = Path.Combine(Path.GetTempPath(), "inexistente-" + Guid.NewGuid().ToString("N") + ".json");
        using var processo = Process.Start(inicio)!;
        var saida = processo.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var erro = processo.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await processo.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (processo.ExitCode, await saida, await erro);
    }

    [Fact]
    public async Task Geracao_tem_as_migracoes_atuais_so_o_Admin_com_troca_e_carimbo_diferente_da_base_ativa()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        var ativa = Path.Combine(api.DiretorioDados, "database.db");
        var copia = Path.Combine(_temporario, "copia", "database.db");

        var (codigo, saida, erro) = await ExecutarComandoAsync(GeradorBaseRecuperacao.Comando, "--saida", copia);

        Assert.True(codigo == 0, erro);
        Assert.Contains("Base de recuperação gerada", saida, StringComparison.Ordinal);
        Assert.DoesNotContain(NavegadorTeste.SenhaInicial, saida + erro, StringComparison.Ordinal);
        Assert.False(File.Exists(copia + "-wal"));
        Assert.Equal(
            await ConsultarAsync(ativa, "SELECT MigrationId, ProductVersion FROM __EFMigrationsHistory ORDER BY MigrationId;"),
            await ConsultarAsync(copia, "SELECT MigrationId, ProductVersion FROM __EFMigrationsHistory ORDER BY MigrationId;"));
        var admin = Assert.Single(await ConsultarAsync(copia, "SELECT UserName, TrocaSenhaObrigatoria, SecurityStamp, PasswordHash FROM AspNetUsers;")).Split('|');
        Assert.Equal("Admin", admin[0]);
        Assert.Equal("1", admin[1]);
        Assert.NotEqual(Assert.Single(await ConsultarAsync(ativa, "SELECT SecurityStamp FROM AspNetUsers;")), admin[2]);
        Assert.DoesNotContain(NavegadorTeste.SenhaInicial, admin[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Comando_nao_sobrescreve_arquivo_existente_e_exige_saida()
    {
        var existente = Path.Combine(_temporario, "existente.db");
        await File.WriteAllTextAsync(existente, "nao mexer", TestContext.Current.CancellationToken);

        var (codigo, _, erro) = await ExecutarComandoAsync(GeradorBaseRecuperacao.Comando, "--saida", existente);
        var (semSaida, _, uso) = await ExecutarComandoAsync(GeradorBaseRecuperacao.Comando);

        Assert.NotEqual(0, codigo);
        Assert.Contains("já existe", erro, StringComparison.Ordinal);
        Assert.Equal("nao mexer", await File.ReadAllTextAsync(existente, TestContext.Current.CancellationToken));
        Assert.NotEqual(0, semSaida);
        Assert.Contains("--saida", uso, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Comando_gera_o_span_raiz_identidade_gerar_recuperacao_sem_abrir_porta()
    {
        var spans = new List<Activity>();
        using var ouvinte = new ActivityListener
        {
            ShouldListenTo = f => f.Name == "APICondominio",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                lock (spans)
                {
                    spans.Add(a);
                }
            },
        };
        ActivitySource.AddActivityListener(ouvinte);
        using var saida = new StringWriter();
        using var erro = new StringWriter();

        var codigo = await GeradorBaseRecuperacao.ExecutarAsync(
            ["--saida", Path.Combine(_temporario, "span.db")], saida, erro, TestContext.Current.CancellationToken);

        Assert.Equal(0, codigo);
        Activity[] copia;
        lock (spans)
        {
            copia = [.. spans];
        }

        var span = Assert.Single(copia, a => a.DisplayName == "identidade.gerar_recuperacao" && a.TagObjects.Any(t => t.Value is "sucesso"));
        Assert.Null(span.Parent);
    }

    [Fact]
    public async Task T131_o_comando_usa_SqliteBusyTimeoutMs_da_configuracao_e_recusa_valor_fora_da_faixa()
    {
        var ct = TestContext.Current.CancellationToken;
        var caminho = Path.Combine(_temporario, "configurada.db");
        var tempos = new ColecaoSegura<int>();
        using var assinatura = DiagnosticListener.AllListeners.Subscribe(new ObservadorComandos(caminho, tempos));
        using var saida = new StringWriter();
        using var erro = new StringWriter();

        Assert.Equal(0, await GeradorBaseRecuperacao.ExecutarAsync(["--saida", caminho], saida, erro, ct, Configuracao("7000")));
        var recusada = Path.Combine(_temporario, "recusada.db");
        Assert.Equal(1, await GeradorBaseRecuperacao.ExecutarAsync(["--saida", recusada], saida, erro, ct, Configuracao("50")));

        Assert.NotEmpty(tempos.Copia());
        Assert.All(tempos.Copia(), t => Assert.Equal(7, t));
        Assert.Contains("Armazenamento:SqliteBusyTimeoutMs", erro.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(recusada));
        Assert.Equal([Path.GetFileName(caminho)], Directory.GetFiles(_temporario).Select(Path.GetFileName));

        static IConfiguration Configuracao(string busyTimeoutMs) => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Armazenamento:SqliteBusyTimeoutMs"] = busyTimeoutMs })
            .Build();
    }

    [Fact]
    public async Task T131_falha_que_exige_correcao_termina_o_span_como_definitiva()
    {
        var spans = new ColecaoSegura<Activity>();
        using var ouvinte = new ActivityListener
        {
            ShouldListenTo = f => f.Name == "APICondominio",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        ActivitySource.AddActivityListener(ouvinte);
        using var saida = new StringWriter();
        using var erro = new StringWriter();

        // O caminho é uma pasta: o SQLite não abre o arquivo (SQLITE_CANTOPEN), e tentar de novo não resolve.
        var codigo = await GeradorBaseRecuperacao.ExecutarAsync(
            ["--saida", _temporario], saida, erro, TestContext.Current.CancellationToken);

        Assert.Equal(1, codigo);
        Assert.True(Directory.Exists(_temporario));
        var span = Assert.Single(
            spans.Copia(), s => s.DisplayName == "identidade.gerar_recuperacao" && s.GetTagItem("resultado") is not "sucesso");
        Assert.Equal("definitiva", span.GetTagItem("resultado"));
        Assert.Equal("SQLITE_14", span.GetTagItem("status_detalhado"));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T135_saida_parada_termina_no_prazo_como_transitoria_sem_tocar_no_arquivo_existente(bool existente)
    {
        var ct = TestContext.Current.CancellationToken;
        var caminho = Path.Combine(_temporario, "restrita", "parada.db");
        if (existente)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
            await File.WriteAllTextAsync(caminho, "nao mexer", ct);
        }

        var spans = new ColecaoSegura<Activity>();
        using var ouvinte = new ActivityListener
        {
            ShouldListenTo = f => f.Name == "APICondominio",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        ActivitySource.AddActivityListener(ouvinte);
        using var saida = new StringWriter();
        using var erro = new StringWriter();
        using var ponto = new PontoFalhaControlado();
        ponto.Travar(PontoFalhaApi.SaidaRecuperacao);
        var configuracao = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Armazenamento:TimeoutMigracaoSegundos"] = "1" }).Build();
        var cronometro = Stopwatch.StartNew();

        // Fora do fluxo do teste: antes da correção, o comando prende quem o chama.
        var codigo = await Task.Run(() => GeradorBaseRecuperacao.ExecutarAsync(["--saida", caminho], saida, erro, ct, configuracao, ponto), ct);

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(5));
        Assert.Equal(1, codigo);
        Assert.Contains("Armazenamento:TimeoutMigracaoSegundos", erro.ToString(), StringComparison.Ordinal);
        var span = Assert.Single(spans.Copia(), s => s.DisplayName == "identidade.gerar_recuperacao"
            && s.GetTagItem("status_detalhado") is nameof(TimeoutException));
        Assert.Equal("transitoria", span.GetTagItem("resultado"));

        // Compartilhamento de volta: o trabalho abandonado não cria, altera nem apaga nada.
        ponto.Destravar();
        await Task.Delay(1000, ct);
        Assert.Equal(existente, File.Exists(caminho));
        if (existente)
        {
            Assert.Equal("nao mexer", await File.ReadAllTextAsync(caminho, ct));
        }
    }

    /// <summary>Recolhe o tempo de comando das instruções do EF Core sobre uma base específica.</summary>
    private sealed class ObservadorComandos(string caminho, ColecaoSegura<int> tempos)
        : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == DbLoggerCategory.Name)
            {
                value.Subscribe(this);
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Value is CommandExecutedEventData dados && dados.Command.Connection?.DataSource == caminho)
            {
                tempos.Add(dados.Command.CommandTimeout);
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    [Fact]
    public async Task CA15_restauracao_derruba_a_sessao_antiga_e_exige_troca_com_a_senha_inicial_sem_mexer_na_auditoria()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var antigo = new NavegadorTeste(api);
        await antigo.PrimeiroAcessoAsync("Esquecida@123");
        using (var envio = await antigo.EnviarArquivoAsync("a.txt", "22222222222,1,Maria\r\n"u8.ToArray()))
        {
            Assert.Equal(HttpStatusCode.OK, envio.StatusCode);
        }

        var auditoriaAntes = await File.ReadAllBytesAsync(api.CaminhoAuditoria, ct);
        var copia = Path.Combine(_temporario, "copia.db");
        using (var saida = new StringWriter())
        using (var erro = new StringWriter())
        {
            Assert.Equal(0, await GeradorBaseRecuperacao.ExecutarAsync(["--saida", copia], saida, erro, ct));
        }

        // Procedimento (docs/apicondominio/recuperacao.md): parar, backup, substituir, iniciar.
        await api.PararAsync();
        var ativa = Path.Combine(api.DiretorioDados, "database.db");
        File.Copy(ativa, ativa + ".bak-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
        File.Copy(copia, ativa, overwrite: true);
        await api.IniciarAsync(ct);

        using (var sessaoAntiga = await antigo.GetAsync("/"))
        {
            Assert.Equal(HttpStatusCode.Redirect, sessaoAntiga.StatusCode);
            Assert.StartsWith("/Login", sessaoAntiga.Headers.Location!.PathAndQuery(), StringComparison.OrdinalIgnoreCase);
        }

        using var novo = new NavegadorTeste(api);
        using var login = await novo.EntrarAsync();
        Assert.Equal("/TrocarSenha", login.Headers.Location?.OriginalString);
        Assert.Equal(auditoriaAntes, await File.ReadAllBytesAsync(api.CaminhoAuditoria, ct));
        Assert.Single(Directory.GetFiles(api.DiretorioDados, "database.db.bak-*"));
    }

    [Fact]
    public async Task Nenhuma_rota_web_dispara_restauracao_ou_recuperacao()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);

        var rotas = api.Servicos.GetServices<EndpointDataSource>()
            .SelectMany(f => f.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? string.Empty)
            .ToList();

        Assert.NotEmpty(rotas);
        Assert.DoesNotContain(rotas, r => r.Contains("restaur", StringComparison.OrdinalIgnoreCase)
            || r.Contains("recupera", StringComparison.OrdinalIgnoreCase)
            || r.Contains("Register", StringComparison.OrdinalIgnoreCase)
            || r.Contains("Forgot", StringComparison.OrdinalIgnoreCase));
    }
}
